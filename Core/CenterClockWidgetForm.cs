using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using Microsoft.Win32;

// The centre widget section's clock: a click-through layered surface parked on the middle of the
// main display. It is the third module kind -- not one of the right tiles, not one of the left dock
// tabs/boards -- so it takes no dock-queue slot and no layout-editor slot, never accepts input, and
// owns no data source: everything it shows comes from the system clock. See AGENTS.md "Product Scope"
// and Docs/Fable5-CenterWidgets-Architecture.md.
//
// Three things this file is responsible for, in the order they are easy to get wrong:
//
//   precision   One re-armed UI timer aimed at the next second (or minute) boundary of the system
//               clock, never a fixed 1000 ms interval. A fixed interval drifts against the wall clock
//               and can show a second up to a full second late; re-arming from DateTime.Now on every
//               tick makes the error non-accumulating and bounded by the message-loop latency.
//   cost        Nothing runs while the clock is hidden, disabled or the display is suspended. With
//               seconds off the process is woken once a minute. With seconds on, a tick redraws only
//               the seconds layer over a cached per-minute bitmap (see the Layout partial).
//   layering    Desktop layer by default: non-topmost, at the bottom of the z-order, so any
//               application window covers it and occlusion costs this process nothing -- no window
//               tracking, no polling. Only "show desktop" needs help, handled in
//               NotifyForegroundChanged from the foreground events the host already receives.
internal sealed partial class CenterClockWidgetForm : LayeredWidgetFormBase
{
    // A WM_TIMER can arrive a few milliseconds before the boundary it was aimed at (the interval is
    // rounded to the system timer tick). Without a tolerance that early tick would draw the old
    // second and then need a second, near-zero-length tick to catch up; with it, a tick this close
    // to the boundary simply shows the upcoming value, at most EarlyFireToleranceMs early -- far
    // below anything visible.
    internal const int EarlyFireToleranceMs = 20;
    // Aim just past the boundary rather than exactly at it, so the common case lands on the right
    // side without relying on the tolerance.
    private const int TimerGuardMs = 2;
    private const int MinimumTimerIntervalMs = 15;
    // Largest share of the screen's width or height the clock may take, whatever its scale setting.
    private const float MaximumScreenShare = 0.94f;

    private readonly System.Windows.Forms.Timer clockTimer;
    private Func<DateTime> nowProvider;
    private bool hostHidden;
    private bool displaySuspended;
    // True while the clock has been lifted into the topmost band because the shell raised the
    // desktop over it ("show desktop"). Desktop-layer mode only; always false in always-on-top mode.
    private bool raisedForShownDesktop;
    private DateTime shownTime = DateTime.MinValue;
    private string lastRenderSignature = string.Empty;
    private bool timeChangedSubscribed;
    // Diagnostics only (the render harness's live alignment measurement): called with the wall-clock
    // instant of a timer tick and the value it put on screen.
    internal Action<DateTime, DateTime> TickObserver;

    internal CenterClockWidgetForm(WidgetSettings settings)
    {
        this.CurrentSettings = settings.Clone();
        this.CurrentSettings.Normalize();
        ApplicationIcon.ApplyTo(this);
        InitializeLayerScaleFromCurrentDpi();
        ApplyLayerScaleFromSettings(this.CurrentSettings);
        this.FormBorderStyle = FormBorderStyle.None;
        this.Text = "中央时钟";
        this.AccessibleName = "中央时钟";
        this.ShowInTaskbar = false;
        this.StartPosition = FormStartPosition.Manual;
        this.BackColor = Color.Black;
        // Z-order is managed explicitly in ApplyLayer; the WinForms TopMost flag stays off so the
        // framework never re-asserts a band behind this surface's back.
        this.TopMost = false;
        this.clockTimer = new System.Windows.Forms.Timer();
        this.clockTimer.Tick += OnClockTimerTick;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            // Click-through from the first moment the window exists. A clock in the middle of the
            // screen that could take a click would swallow clicks meant for desktop icons or, in
            // always-on-top mode, for whatever application is underneath it.
            cp.ExStyle |= NativeMethods.WS_EX_TRANSPARENT;
            return cp;
        }
    }

    protected override string LayeredWindowLogName
    {
        get { return "center clock"; }
    }

    protected override string LayeredRenderTimingName
    {
        get { return "center_clock.render"; }
    }

    // The clock has its own size setting instead of following the tile/dock compatibility scale:
    // it is typography, and its right size is a matter of wallpaper and taste.
    protected override int WindowScaleOverridePercent
    {
        get
        {
            return this.CurrentSettings == null
                ? WidgetSettings.DefaultCenterClockScalePercent
                : this.CurrentSettings.CenterClockScalePercent;
        }
    }

    // Burn-in dimming is applied while drawing (see ResolveDimPercent in the Layout partial) rather
    // than by the base class's whole-bitmap luminance pass, which would walk every pixel of the
    // surface on each one-second tick for as long as the user is idle. The night schedule still
    // goes through the base path; it is active for hours, not toggled by every mouse move.
    protected override int PresentationLuminancePercent
    {
        get { return 100; }
    }

    // The window is not transparent to the app-wide transparency setting: that setting tunes the
    // tile/dock chrome, and a clock made of thin glyphs with no panel has no chrome to thin out.
    protected override int WindowTransparencyOverridePercent
    {
        get { return 0; }
    }

    protected override bool CanRenderLayeredWindow()
    {
        return !this.displaySuspended;
    }

    internal bool IsClockTimerRunning
    {
        get { return this.clockTimer.Enabled; }
    }

    // Injectable so self-tests and the render harness can pin "now" without touching the system clock.
    internal Func<DateTime> NowProvider
    {
        get { return this.nowProvider; }
        set { this.nowProvider = value; }
    }

    private DateTime Now()
    {
        Func<DateTime> provider = this.nowProvider;
        return provider == null ? DateTime.Now : provider();
    }

    internal void ApplySettings(WidgetSettings settings)
    {
        this.CurrentSettings = settings.Clone();
        this.CurrentSettings.Normalize();
        ApplyLayerScaleFromSettings(this.CurrentSettings);
        if (this.CurrentSettings.CenterClockAlwaysOnTop)
        {
            this.raisedForShownDesktop = false;
        }

        this.lastRenderSignature = string.Empty;
        UpdatePresence();
    }

    // Host-level reasons the clock must be off screen: the global hide hotkey, the layout editor's
    // mask, and -- in always-on-top mode only -- the shared fullscreen/overlap policy.
    internal void SetHostHidden(bool hidden)
    {
        if (this.hostHidden == hidden)
        {
            return;
        }

        this.hostHidden = hidden;
        UpdatePresence();
    }

    internal void SetDisplaySuspended(bool suspended)
    {
        if (this.displaySuspended == suspended)
        {
            return;
        }

        this.displaySuspended = suspended;
        if (suspended)
        {
            // Order matters: stop the clock and leave the screen first, then drop the GDI
            // resources, so no tick can land between the two and redraw into a released surface.
            HideClock();
            ResetDisplayRenderResources();
            return;
        }

        this.lastRenderSignature = string.Empty;
        UpdatePresence();
    }

    // Called by the host when the burn-in visual level changes (idle -> dimmed, activity -> normal).
    // In minutes-only mode the next tick can be most of a minute away, so the clock would otherwise
    // stay bright long after the tiles had dimmed.
    internal void NotifyBurnInLevelChanged()
    {
        if (this.Visible)
        {
            Tick(false);
        }
    }

    // The system clock was set, the time zone changed, or the machine resumed: whatever boundary
    // the timer is currently aimed at is no longer the next one.
    internal void Resync()
    {
        if (this.Visible)
        {
            Tick(true);
        }
    }

    // 桌面层的 Z 序维护。
    // 原因：桌面层时钟平时待在 Z 序最底部，被应用窗口自然遮住；但"显示桌面"（Win+D）会把桌面
    // 外壳窗口抬到所有非置顶窗口之上，时钟恰好在用户想看桌面时被盖住。
    // 边界：只在桌面层模式下生效。抬升必须同时满足三条：前台窗口是桌面外壳；它压在本窗口之上
    // （或本窗口已处于抬升态）；外壳之上没有任何与时钟矩形相交的可见应用窗口。第三条是关键：
    // 时钟沉底后本来就在外壳之下，"外壳在我上面"对普通地点一下桌面同样成立，只凭前两条会把
    // 时钟抬到仍然开着的非最大化窗口之上（2.0.1.23 的缺陷）。每次前台事件都重新求值，不保留
    // "上次是抬升态所以继续抬升"的结论。前台换成任何其他窗口就放回最底部。
    // 约束：完全由宿主已在接收的前台事件驱动——不新增钩子、不轮询；只在前台切到桌面外壳的那一刻
    // 沿 Z 序读一遍窗口属性。前台事件丢失的最坏结果是时钟停留在错误的层一次，下一个前台事件即纠正。
    internal void NotifyForegroundChanged(IntPtr foregroundHandle)
    {
        if (this.IsDisposed ||
            !this.IsHandleCreated ||
            !this.Visible ||
            this.CurrentSettings == null ||
            this.CurrentSettings.CenterClockAlwaysOnTop)
        {
            return;
        }

        bool shell = NativeMethods.IsDesktopShellWindow(foregroundHandle);
        bool raise = ShouldRaiseForShownDesktop(
            shell,
            this.raisedForShownDesktop,
            shell && !this.raisedForShownDesktop &&
                NativeMethods.IsRaisedDesktopShellWindowAbove(foregroundHandle, this.Handle),
            shell && NativeMethods.HasApplicationWindowAboveShell(foregroundHandle, this.Bounds));
        if (raise == this.raisedForShownDesktop)
        {
            return;
        }

        this.raisedForShownDesktop = raise;
        // Rare (a handful per day) and the only record of why the clock changed band.
        Program.LogInfo("Centre clock layer changed. RaisedForShownDesktop=" + raise.ToString());
        ApplyLayer();
    }

    // Pure decision so the rule is testable without real windows.
    internal static bool ShouldRaiseForShownDesktop(
        bool foregroundIsShell,
        bool alreadyRaised,
        bool shellAboveClock,
        bool applicationWindowOverClock)
    {
        return foregroundIsShell &&
            (alreadyRaised || shellAboveClock) &&
            !applicationWindowOverClock;
    }

    private bool ShouldBeVisible()
    {
        return this.CurrentSettings != null &&
            this.CurrentSettings.CenterClockEnabled &&
            !this.hostHidden &&
            !this.displaySuspended &&
            !this.IsDisposed;
    }

    private void UpdatePresence()
    {
        if (!ShouldBeVisible())
        {
            HideClock();
            return;
        }

        if (!this.Visible)
        {
            // ShowWithoutActivation is true in the base class, so this never takes focus. Nothing is
            // painted until the first UpdateLayeredWindow, by which time the window has its final
            // rectangle and ApplyLayer has put it in its band -- the clock never flashes above an
            // application on its way down.
            Show();
        }

        // After Show on purpose: becoming visible is allowed to reposition the window (the
        // self-test harness parks every shown surface off screen), and the rectangle set here is
        // the one that must win.
        ApplyGeometry();
        SubscribeTimeChanged();
        ApplyLayer();
        Tick(true);
    }

    private void HideClock()
    {
        this.clockTimer.Stop();
        this.lastRenderSignature = string.Empty;
        this.raisedForShownDesktop = false;
        if (this.Visible)
        {
            Hide();
        }
    }

    private Rectangle ResolveScreenBounds()
    {
        try
        {
            // Same display the right-tile column is anchored to; the screen's full bounds rather
            // than its work area, because "the middle of the screen" should not move when a
            // taskbar or a Seelen toolbar reserves an edge.
            string wanted = this.CurrentSettings == null
                ? string.Empty
                : WidgetSettings.NormalizeDisplayDeviceName(this.CurrentSettings.MainDisplayDeviceName);
            if (wanted.Length > 0)
            {
                Screen[] screens = Screen.AllScreens;
                for (int i = 0; i < screens.Length; i++)
                {
                    if (string.Equals(screens[i].DeviceName, wanted, StringComparison.OrdinalIgnoreCase))
                    {
                        return screens[i].Bounds;
                    }
                }
            }

            Screen primary = Screen.PrimaryScreen;
            if (primary != null && primary.Bounds.Width > 0 && primary.Bounds.Height > 0)
            {
                return primary.Bounds;
            }
        }
        catch (Exception ex)
        {
            Program.LogException(ex);
        }

        return new Rectangle(0, 0, 1920, 1080);
    }

    // Top-left of a window of `size` centred on `screen`, plus the burn-in orbit.
    internal static Point ResolveOrigin(Rectangle screen, Size size)
    {
        Point centred = new Point(
            screen.Left + (screen.Width - size.Width) / 2,
            screen.Top + (screen.Height - size.Height) / 2);
        // Hours and minutes sit still for a long time in the brightest part of an OLED panel, so
        // the clock takes part in the same slow pixel orbit as every other persistent surface.
        return BurnInProtection.ApplyRuntimeOffset(centred, size, screen, BurnInProtection.CenterClockSalt);
    }

    // Returns true when the window actually moved or resized, so the caller knows a re-present is
    // owed even if the displayed time did not change.
    private bool ApplyGeometry()
    {
        Rectangle screen = ResolveScreenBounds();
        // The large styles are sized for a 1440-wide desktop and the user may scale them up to
        // 200%. Whatever the setting asks for, the window must stay inside the screen it is centred
        // on, so the layer scale is reduced until it does. Recomputed from the setting every time:
        // a later, larger screen gets the full size back.
        ApplyLayerScaleFromSettings(this.CurrentSettings);
        Size size = MeasureWindowSize();
        float fit = Math.Min(
            screen.Width * MaximumScreenShare / Math.Max(1, size.Width),
            screen.Height * MaximumScreenShare / Math.Max(1, size.Height));
        if (fit < 1.0f)
        {
            SetLayerScale(this.LayerScale * fit);
            size = MeasureWindowSize();
        }

        Point origin = ApplySelfTestOffscreenOffset(ResolveOrigin(screen, size));
        Rectangle bounds = new Rectangle(origin, size);
        if (this.Bounds == bounds)
        {
            return false;
        }

        this.Bounds = bounds;
        return true;
    }

    private void ApplyLayer()
    {
        if (!this.IsHandleCreated || !this.Visible || this.CurrentSettings == null)
        {
            return;
        }

        IntPtr insertAfter;
        if (this.CurrentSettings.CenterClockAlwaysOnTop)
        {
            insertAfter = GetLayeredWidgetInsertAfter(true, this.CurrentSettings.CodexPetZOrderProtectionEnabled);
        }
        else if (this.raisedForShownDesktop)
        {
            insertAfter = NativeMethods.HWND_TOPMOST;
        }
        else
        {
            // HWND_BOTTOM also clears WS_EX_TOPMOST, so one call both leaves the topmost band
            // (after always-on-top was switched off, or after "show desktop" ended) and parks the
            // window directly above the desktop.
            insertAfter = NativeMethods.HWND_BOTTOM;
        }

        NativeMethods.SetWindowPos(
            this.Handle,
            insertAfter,
            this.Left,
            this.Top,
            this.Width,
            this.Height,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
    }

    private void OnClockTimerTick(object sender, EventArgs e)
    {
        this.clockTimer.Stop();
        try
        {
            Tick(false);
        }
        catch (Exception ex)
        {
            // A drawing failure must not kill the clock for the rest of the session: log it and
            // keep the schedule alive so the next boundary gets another chance.
            Program.LogException(ex);
            try
            {
                ScheduleNextTick(Now());
            }
            catch (Exception scheduleEx)
            {
                Program.LogException(scheduleEx);
            }
        }
    }

    private void Tick(bool forceRender)
    {
        this.clockTimer.Stop();
        if (!ShouldBeVisible() || !this.Visible)
        {
            return;
        }

        DateTime now = Now();
        bool seconds = this.CurrentSettings.CenterClockShowSeconds;
        DateTime shown = ResolveDisplayedTime(now, seconds);
        Action<DateTime, DateTime> observer = this.TickObserver;
        if (observer != null && !forceRender)
        {
            observer(now, shown);
        }

        bool moved = ShouldRefreshBurnInPosition() && ApplyGeometry();
        string signature = BuildRenderSignature(shown);
        if (forceRender || moved || !string.Equals(signature, this.lastRenderSignature, StringComparison.Ordinal))
        {
            this.shownTime = shown;
            this.lastRenderSignature = signature;
            RenderLayeredWindow();
        }

        ScheduleNextTick(now);
    }

    private string BuildRenderSignature(DateTime shown)
    {
        return shown.Ticks.ToString(CultureInfo.InvariantCulture) + "|" +
            ResolveDimPercent().ToString(CultureInfo.InvariantCulture) + "|" +
            BuildLayoutKey();
    }

    private void ScheduleNextTick(DateTime now)
    {
        if (!ShouldBeVisible() || !this.Visible)
        {
            return;
        }

        this.clockTimer.Interval = ComputeDelayToNextBoundaryMs(now, this.CurrentSettings.CenterClockShowSeconds);
        this.clockTimer.Start();
    }

    // The value on screen: `now` floored to the second (or to the minute when seconds are hidden),
    // after allowing for a tick that arrived up to EarlyFireToleranceMs ahead of its boundary.
    internal static DateTime ResolveDisplayedTime(DateTime now, bool showSeconds)
    {
        DateTime adjusted = now.AddMilliseconds(EarlyFireToleranceMs);
        long unitTicks = showSeconds ? TimeSpan.TicksPerSecond : TimeSpan.TicksPerMinute;
        return new DateTime(adjusted.Ticks - (adjusted.Ticks % unitTicks), adjusted.Kind);
    }

    // Milliseconds from `now` until the displayed value has to change, plus the guard. Recomputed
    // from the wall clock on every tick, so a late tick shortens the next wait instead of pushing
    // every later tick back by the same amount.
    internal static int ComputeDelayToNextBoundaryMs(DateTime now, bool showSeconds)
    {
        long unitTicks = showSeconds ? TimeSpan.TicksPerSecond : TimeSpan.TicksPerMinute;
        DateTime nextBoundary = ResolveDisplayedTime(now, showSeconds).AddTicks(unitTicks);
        double milliseconds = Math.Ceiling((nextBoundary - now).TotalMilliseconds) + TimerGuardMs;
        double maximum = (unitTicks / (double)TimeSpan.TicksPerMillisecond) + EarlyFireToleranceMs + TimerGuardMs;
        return (int)Math.Max(MinimumTimerIntervalMs, Math.Min(maximum, milliseconds));
    }

    private void SubscribeTimeChanged()
    {
        if (this.timeChangedSubscribed)
        {
            return;
        }

        // SystemEvents is a static event source: this handler is removed in Dispose, or the form
        // would be kept alive (and called back) for the rest of the process.
        SystemEvents.TimeChanged += OnSystemTimeChanged;
        this.timeChangedSubscribed = true;
    }

    private void OnSystemTimeChanged(object sender, EventArgs e)
    {
        try
        {
            // .NET Framework caches the local time zone for the life of the process; without this
            // a time-zone change (travel, a DST rule update) would leave DateTime.Now -- and so the
            // clock -- on the old offset until the app restarted.
            TimeZoneInfo.ClearCachedData();
            if (this.IsDisposed || !this.IsHandleCreated)
            {
                return;
            }

            if (this.InvokeRequired)
            {
                BeginInvoke(new Action(Resync));
            }
            else
            {
                Resync();
            }
        }
        catch (Exception ex)
        {
            Program.LogException(ex);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (this.timeChangedSubscribed)
            {
                SystemEvents.TimeChanged -= OnSystemTimeChanged;
                this.timeChangedSubscribed = false;
            }

            this.clockTimer.Stop();
            this.clockTimer.Tick -= OnClockTimerTick;
            this.clockTimer.Dispose();
            DisposeLayoutResources();
        }

        base.Dispose(disposing);
    }
}
