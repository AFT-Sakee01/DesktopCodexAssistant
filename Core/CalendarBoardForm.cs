using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

// Ninth left-dock board: a read-only calendar with two views of the same cache-only snapshot.
// Lifecycle, hover expansion, outside-click dismissal, fullscreen suppression, no-activate z-order
// and burn-in movement are deliberately identical to the other eight boards; only the content and
// the view switch are new.
internal sealed partial class CalendarBoardForm : LayeredWidgetFormBase
{
    private const int MaintenanceIntervalMs = 500;
    private const int SnapshotRefreshIntervalMs = 1000;

    private readonly OperationForm owner;
    private readonly Func<CalendarBoardSnapshot> snapshotProvider;
    private readonly UiFontCache fontCache = new UiFontCache();
    private readonly System.Windows.Forms.Timer maintenanceTimer;
    private Func<Point> cursorPositionProvider;
    private CalendarBoardSnapshot snapshot = CalendarBoardSnapshot.CreateEmpty();
    private EdgeDockTabForm dockTab;
    private DateTime nextSnapshotRefreshUtc = DateTime.MinValue;
    private DateTime dockPointerLeftUtc = DateTime.MinValue;
    private DateTime lastInteractionUtc = DateTime.UtcNow;
    private DateTime outsideClickCollapseUtc = DateTime.MinValue;
    private long outsideClickSequence;
    private bool mouseWasInside;
    private bool displaySuspended;
    private bool hiddenForFullscreen;
    private bool restoreAfterFullscreen;
    private string visibleSignature = string.Empty;

    private CalendarBoardViewMode viewMode = CalendarBoardViewMode.Timeline;
    // Timeline focus is a day; month focus is the first of the displayed month. They are kept
    // separate so switching views back and forth does not silently move the other one.
    private DateTime focusedDayLocal = DateTime.Now.Date;
    private DateTime focusedMonthLocal = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
    private DateTime selectedDayLocal = DateTime.Now.Date;
    private string statusNotice = string.Empty;

    private Rectangle timelineTabBounds = Rectangle.Empty;
    private Rectangle monthTabBounds = Rectangle.Empty;
    private Rectangle previousBounds = Rectangle.Empty;
    private Rectangle nextBounds = Rectangle.Empty;
    private Rectangle todayBounds = Rectangle.Empty;
    private Rectangle refreshBounds = Rectangle.Empty;
    private Rectangle closeBounds = Rectangle.Empty;
    private readonly Rectangle[] dayCellBounds = new Rectangle[42];
    private readonly DateTime[] dayCellDates = new DateTime[42];

    internal Action CollapseOtherLeftDockOverlays;
    internal Action RequestRefresh;
    internal Action<bool> CollectionVisibilityChanged;
    // Set by the owner; the board never writes settings.ini itself in the render-sample path.
    internal Func<Action<WidgetSettings>, bool> SaveSettingsHandler;

    internal CalendarBoardForm(WidgetSettings settings, Func<CalendarBoardSnapshot> provider)
        : this(null, settings, provider)
    {
    }

    internal CalendarBoardForm(
        OperationForm owner,
        WidgetSettings settings,
        Func<CalendarBoardSnapshot> snapshotProvider)
    {
        this.owner = owner;
        this.snapshotProvider = snapshotProvider;
        this.cursorPositionProvider = delegate { return Cursor.Position; };
        this.CurrentSettings = settings.Clone();
        this.CurrentSettings.Normalize();
        this.viewMode = this.CurrentSettings.CalendarBoardViewMode;
        ApplicationIcon.ApplyTo(this);
        this.SetStyle(ControlStyles.StandardClick | ControlStyles.ResizeRedraw, true);
        InitializeLayerScaleFromCurrentDpi();
        ApplyLayerScaleFromSettings(this.CurrentSettings);
        this.FormBorderStyle = FormBorderStyle.None;
        this.Text = "Calendar Board";
        this.AccessibleName = "Calendar Board";
        this.ShowInTaskbar = false;
        this.TopMost = false;
        this.StartPosition = FormStartPosition.Manual;
        this.BackColor = Color.Black;
        this.Cursor = Cursors.Hand;
        this.Size = GetDesiredSize();
        this.maintenanceTimer = new System.Windows.Forms.Timer();
        this.maintenanceTimer.Interval = MaintenanceIntervalMs;
        this.maintenanceTimer.Tick += OnMaintenanceTick;
        RefreshSnapshot(true);
    }

    protected override string LayeredWindowLogName
    {
        get { return "CalendarBoard"; }
    }

    protected override int WindowTransparencyOverridePercent
    {
        get { return this.CurrentSettings.CalendarBoardTransparencyOverridePercent; }
    }

    protected override int WindowScaleOverridePercent
    {
        get { return this.CurrentSettings.CalendarBoardScaleOverridePercent; }
    }

    protected override bool CanRenderLayeredWindow()
    {
        return !this.displaySuspended;
    }

    private bool IsLeftDocked
    {
        get { return this.owner != null; }
    }

    internal void PreparePresentationState(bool suspended, bool fullscreenHidden)
    {
        this.displaySuspended = suspended;
        this.hiddenForFullscreen = fullscreenHidden;
    }

    private Size GetDesiredSize()
    {
        return new Size(
            Math.Max(1, (int)Math.Round(this.CurrentSettings.SpecBoardWidth * this.LayerScale)),
            Math.Max(1, (int)Math.Round(this.CurrentSettings.SpecBoardHeight * this.LayerScale)));
    }

    internal void ApplyRuntimeSettings(WidgetSettings settings)
    {
        this.CurrentSettings = settings.Clone();
        this.CurrentSettings.Normalize();
        this.viewMode = this.CurrentSettings.CalendarBoardViewMode;
        ApplyLayerScaleFromSettings(this.CurrentSettings);
        Size desired = GetDesiredSize();
        if (this.Size != desired)
        {
            this.Size = desired;
        }

        if (this.Visible)
        {
            PositionForDisplay();
            ResetAutoHideClock();
            RenderLayeredWindow();
        }
        else
        {
            InvalidateLayeredRenderBuffer();
        }

        SyncLeftDockTab();
    }

    internal void SyncLeftDockTab()
    {
        if (this.IsDisposed)
        {
            return;
        }

        if (!this.IsLeftDocked)
        {
            DisposeDockTab();
            return;
        }

        Color accent = EdgeDockTabForm.ResolveQueueAccent(EdgeDockTabRole.Calendar);
        if (this.dockTab == null || this.dockTab.IsDisposed)
        {
            this.dockTab = new EdgeDockTabForm(
                this.CurrentSettings,
                accent,
                BurnInProtection.CalendarBoardDockTabSalt,
                "CalendarBoardDockTab",
                EdgeDockTabRole.Calendar);
            this.dockTab.HoverEntered += OnDockTabHoverEntered;
            this.dockTab.HoverExited += OnDockTabHoverExited;
            this.dockTab.PollTick += OnDockTabPollTick;
        }
        else
        {
            this.dockTab.ApplyRuntimeSettings(this.CurrentSettings, accent);
        }

        this.dockTab.SetDisplaySuspended(this.displaySuspended);
        this.dockTab.SetHiddenForFullscreen(this.hiddenForFullscreen);
        this.dockTab.ShowTab(ResolveDockTabCenterY());
    }

    private int ResolveDockTabCenterY()
    {
        return LeftDockLayout.ResolveTabCenterY(
            this.CurrentSettings,
            EdgeDockTabRole.Calendar,
            this.LayerScale);
    }

    private void OnDockTabHoverEntered(object sender, EventArgs e)
    {
        if (this.IsDisposed || !this.IsLeftDocked || this.Visible ||
            LeftDockLayout.IsPresentationBlocked(this.CurrentSettings, EdgeDockTabRole.Calendar, this.displaySuspended, this.hiddenForFullscreen) ||
            OutsideClickDismissalMonitor.ShouldSuppressTabReopen(this.outsideClickCollapseUtc, DateTime.UtcNow))
        {
            return;
        }

        this.outsideClickCollapseUtc = DateTime.MinValue;
        this.dockPointerLeftUtc = DateTime.MinValue;
        ShowBoard();
    }

    private void OnDockTabHoverExited(object sender, EventArgs e)
    {
        this.outsideClickCollapseUtc = DateTime.MinValue;
    }

    private void OnDockTabPollTick(object sender, EventArgs e)
    {
        UpdateOutsideClickDismissal(DateTime.UtcNow);
    }

    private void DisposeDockTab()
    {
        if (this.dockTab == null)
        {
            return;
        }

        try
        {
            this.dockTab.HoverEntered -= OnDockTabHoverEntered;
            this.dockTab.HoverExited -= OnDockTabHoverExited;
            this.dockTab.PollTick -= OnDockTabPollTick;
            this.dockTab.Close();
            this.dockTab.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            this.dockTab = null;
        }
    }

    internal void ShowBoard()
    {
        if (LeftDockLayout.IsPresentationBlocked(this.CurrentSettings, EdgeDockTabRole.Calendar, this.displaySuspended, this.hiddenForFullscreen))
        {
            return;
        }

        if (this.owner != null)
        {
            this.owner.PrepareForCalendarBoardOverlayShow();
        }

        Action collapse = this.CollapseOtherLeftDockOverlays;
        if (collapse != null)
        {
            collapse();
        }

        // Every expansion starts on today. A board reopened three days later must not still be
        // parked on whatever day the user was browsing before it collapsed.
        ResetFocusToToday();
        RefreshSnapshot(true);
        this.outsideClickCollapseUtc = DateTime.MinValue;
        this.outsideClickSequence = OutsideClickDismissalMonitor.ArmConsumer();
        PositionForDisplay();
        if (!this.Visible)
        {
            if (this.owner == null)
            {
                Show();
            }
            else
            {
                Show(this.owner);
            }
        }

        NativeMethods.SetWindowPos(
            this.Handle,
            GetLayeredWidgetInsertAfter(true, this.CurrentSettings.CodexPetZOrderProtectionEnabled),
            this.Left,
            this.Top,
            this.Width,
            this.Height,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER |
            NativeMethods.SWP_FRAMECHANGED | NativeMethods.SWP_SHOWWINDOW);
        if (CollectionVisibilityChanged != null) CollectionVisibilityChanged(true);
        this.maintenanceTimer.Start();
        ResetAutoHideClock();
        RenderLayeredWindow();
        Program.LogInfo("Calendar board expanded from left dock.");
    }

    private void ResetFocusToToday()
    {
        DateTime today = DateTime.Now.Date;
        this.focusedDayLocal = today;
        this.focusedMonthLocal = new DateTime(today.Year, today.Month, 1);
        this.selectedDayLocal = today;
        this.statusNotice = string.Empty;
    }

    internal void HideBoard()
    {
        if (CollectionVisibilityChanged != null) CollectionVisibilityChanged(false);
        this.maintenanceTimer.Stop();
        if (this.Visible)
        {
            Hide();
        }
    }

    internal void HideBoardIfVisible()
    {
        if (this.Visible)
        {
            HideBoard();
        }
    }

    internal void SetHiddenForFullscreen(bool hidden)
    {
        if (this.hiddenForFullscreen == hidden)
        {
            return;
        }

        this.hiddenForFullscreen = hidden;
        if (this.dockTab != null && !this.dockTab.IsDisposed)
        {
            this.dockTab.SetHiddenForFullscreen(hidden);
            if (!hidden && !this.displaySuspended && this.IsLeftDocked)
            {
                this.dockTab.ShowTab(ResolveDockTabCenterY());
            }
        }

        if (hidden)
        {
            this.restoreAfterFullscreen = this.Visible;
            HideBoard();
        }
        else if (this.restoreAfterFullscreen && !this.displaySuspended)
        {
            this.restoreAfterFullscreen = false;
            ShowBoard();
        }
    }

    internal void PrepareForDisplaySuspend()
    {
        this.displaySuspended = true;
        if (CollectionVisibilityChanged != null) CollectionVisibilityChanged(false);
        this.maintenanceTimer.Stop();
        if (this.dockTab != null && !this.dockTab.IsDisposed)
        {
            this.dockTab.SetDisplaySuspended(true);
        }

        ResetDisplayRenderResources();
    }

    internal void RecoverAfterDisplayResume()
    {
        this.displaySuspended = false;
        ResetDisplayRenderResources();
        if (this.dockTab != null && !this.dockTab.IsDisposed)
        {
            this.dockTab.SetDisplaySuspended(false);
        }

        SyncLeftDockTab();
        if (this.Visible)
        {
            if (CollectionVisibilityChanged != null) CollectionVisibilityChanged(true);
            this.maintenanceTimer.Start();
            PositionForDisplay();
            RenderLayeredWindow();
        }
    }

    private void PositionForDisplay()
    {
        Rectangle workArea = LeftDockLayout.ResolveWorkArea(this.CurrentSettings);
        Point baseLocation = LeftDockLayout.ResolveBoardBaseLocation(
            this.CurrentSettings,
            EdgeDockTabRole.Calendar,
            this.LayerScale,
            this.Size);
        this.Location = ApplySelfTestOffscreenOffset(BurnInProtection.ApplyRuntimeOffsetWithPinnedX(
            baseLocation,
            this.Size,
            workArea,
            BurnInProtection.CalendarBoardSalt));
    }

    private bool RefreshSnapshot(bool force)
    {
        DateTime now = DateTime.UtcNow;
        if (!force && now < this.nextSnapshotRefreshUtc)
        {
            return false;
        }

        this.nextSnapshotRefreshUtc = now.AddMilliseconds(SnapshotRefreshIntervalMs);
        CalendarBoardSnapshot next = null;
        try
        {
            if (this.snapshotProvider != null)
            {
                long projectionStart = TimingStats.StartTimestamp();
                try
                {
                    next = this.snapshotProvider();
                }
                finally
                {
                    TimingStats.RecordElapsed("calendar.snapshot_projection", projectionStart);
                }
            }
        }
        catch (Exception ex)
        {
            Program.LogException(ex);
        }

        if (next == null)
        {
            next = CalendarBoardSnapshot.CreateEmpty();
        }

        string nextSignature = CalendarBoardSnapshot.Signature(next);
        bool changed = !string.Equals(nextSignature, this.visibleSignature, StringComparison.Ordinal);
        this.snapshot = next;
        this.visibleSignature = nextSignature;
        return changed;
    }

    private bool UpdateOutsideClickDismissal(DateTime nowUtc)
    {
        if (!this.Visible || !this.IsLeftDocked || this.CurrentSettings == null ||
            !this.CurrentSettings.LeftDockOutsideClickCollapseEnabled)
        {
            return false;
        }

        Point clickPosition;
        DateTime clickUtc;
        if (!OutsideClickDismissalMonitor.TryGetClickAfter(ref this.outsideClickSequence, out clickPosition, out clickUtc))
        {
            return false;
        }

        Rectangle tabBounds = this.dockTab != null && !this.dockTab.IsDisposed && this.dockTab.Visible
            ? this.dockTab.Bounds
            : Rectangle.Empty;
        if (!OutsideClickDismissalMonitor.ShouldDismissOutsideClick(
            true,
            clickPosition,
            this.Bounds,
            tabBounds,
            Rectangle.Empty))
        {
            return false;
        }

        this.outsideClickCollapseUtc = clickUtc == DateTime.MinValue ? nowUtc : clickUtc;
        Program.LogInfo("Calendar board outside click collapsed transient board.");
        HideBoard();
        return true;
    }

    private bool UpdateDockCollapse(DateTime nowUtc)
    {
        if (!this.IsLeftDocked || !this.Visible)
        {
            this.dockPointerLeftUtc = DateTime.MinValue;
            return false;
        }

        Point cursor = this.cursorPositionProvider();
        bool overBoard = this.Bounds.Contains(cursor);
        bool overTab = this.dockTab != null && !this.dockTab.IsDisposed && this.dockTab.Visible && this.dockTab.Bounds.Contains(cursor);
        if (overBoard || overTab)
        {
            this.dockPointerLeftUtc = DateTime.MinValue;
            return false;
        }

        if (this.dockPointerLeftUtc == DateTime.MinValue)
        {
            this.dockPointerLeftUtc = nowUtc;
            return false;
        }

        if (nowUtc < this.dockPointerLeftUtc.AddSeconds(this.CurrentSettings.LeftDockCollapseSeconds))
        {
            return false;
        }

        this.dockPointerLeftUtc = DateTime.MinValue;
        HideBoard();
        return true;
    }

    private void OnMaintenanceTick(object sender, EventArgs e)
    {
        RefreshNightScheduleAtExistingTick();
        DateTime now = DateTime.UtcNow;
        if (this.dockTab != null && !this.dockTab.IsDisposed && this.dockTab.Visible)
        {
            this.dockTab.RefreshBurnInPosition();
        }

        if (UpdateOutsideClickDismissal(now) || UpdateDockCollapse(now) || !this.Visible)
        {
            return;
        }

        // The "now" marker moves even when nothing else changes, so a minute boundary is a render
        // reason of its own on the timeline.
        bool minuteRolled = DateTime.Now.Minute != this.lastRenderedMinute;
        if (RefreshSnapshot(false) || minuteRolled)
        {
            this.lastRenderedMinute = DateTime.Now.Minute;
            RenderLayeredWindow();
        }

        bool inside = this.Bounds.Contains(this.cursorPositionProvider());
        if (inside)
        {
            this.mouseWasInside = true;
        }
        else if (this.mouseWasInside)
        {
            this.mouseWasInside = false;
            ResetAutoHideClock();
        }

        int autoHideSeconds = this.CurrentSettings.CalendarBoardAutoHideSeconds;
        if (autoHideSeconds > 0 && !inside && now >= this.lastInteractionUtc.AddSeconds(autoHideSeconds))
        {
            HideBoard();
            return;
        }

        if (ShouldRefreshBurnInPosition())
        {
            PositionForDisplay();
        }
    }

    private int lastRenderedMinute = -1;
    // Render-sample only: pins the wall clock so the "now" marker and the axis framing of the
    // generated PNGs do not depend on the hour the samples were regenerated.
    private DateTime nowOverrideLocal = DateTime.MinValue;

    private DateTime ResolveNowLocal()
    {
        return this.nowOverrideLocal == DateTime.MinValue ? DateTime.Now : this.nowOverrideLocal;
    }

    private void ResetAutoHideClock()
    {
        this.lastInteractionUtc = DateTime.UtcNow;
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        this.fontCache.Dispose();
        ResetDisplayRenderResources();
        using (GraphicsPath path = RoundedRectangle(new RectangleF(0, 0, this.Width, this.Height), Math.Max(3, S(10))))
        {
            Region old = this.Region;
            this.Region = new Region(path);
            if (old != null)
            {
                old.Dispose();
            }
        }

        RenderLayeredWindow();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        this.mouseWasInside = true;
        ResetAutoHideClock();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        this.mouseWasInside = false;
        ResetAutoHideClock();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        ResetAutoHideClock();
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        if (!this.closeBounds.IsEmpty && this.closeBounds.Contains(e.Location))
        {
            HideBoard();
            return;
        }

        if (!this.refreshBounds.IsEmpty && this.refreshBounds.Contains(e.Location))
        {
            // A request only nudges the owner's collector; the fetch itself stays off this thread.
            if (RequestRefresh != null) RequestRefresh();
            this.statusNotice = "已请求刷新";
            RefreshSnapshot(true);
            RenderLayeredWindow();
            return;
        }

        if (!this.timelineTabBounds.IsEmpty && this.timelineTabBounds.Contains(e.Location))
        {
            SetViewMode(CalendarBoardViewMode.Timeline);
            return;
        }

        if (!this.monthTabBounds.IsEmpty && this.monthTabBounds.Contains(e.Location))
        {
            SetViewMode(CalendarBoardViewMode.Month);
            return;
        }

        if (!this.previousBounds.IsEmpty && this.previousBounds.Contains(e.Location))
        {
            StepFocus(-1);
            return;
        }

        if (!this.nextBounds.IsEmpty && this.nextBounds.Contains(e.Location))
        {
            StepFocus(1);
            return;
        }

        if (!this.todayBounds.IsEmpty && this.todayBounds.Contains(e.Location))
        {
            ResetFocusToToday();
            RenderLayeredWindow();
            return;
        }

        if (this.viewMode == CalendarBoardViewMode.Month)
        {
            for (int i = 0; i < this.dayCellBounds.Length; i++)
            {
                if (!this.dayCellBounds[i].IsEmpty && this.dayCellBounds[i].Contains(e.Location))
                {
                    this.selectedDayLocal = this.dayCellDates[i];
                    this.focusedDayLocal = this.dayCellDates[i];
                    this.statusNotice = string.Empty;
                    RenderLayeredWindow();
                    return;
                }
            }
        }

        // Rows are read-only; a click on empty board area keeps the shared blank-click dismissal.
        HideBoard();
    }

    internal void SetViewMode(CalendarBoardViewMode mode)
    {
        if (this.viewMode == mode)
        {
            return;
        }

        this.viewMode = mode;
        this.statusNotice = string.Empty;
        PersistViewMode(mode);
        RenderLayeredWindow();
    }

    private void PersistViewMode(CalendarBoardViewMode mode)
    {
        Func<Action<WidgetSettings>, bool> handler = this.SaveSettingsHandler;
        this.CurrentSettings.CalendarBoardViewMode = mode;
        if (handler == null)
        {
            return;
        }

        try
        {
            handler(delegate(WidgetSettings settings) { settings.CalendarBoardViewMode = mode; });
        }
        catch (Exception ex)
        {
            Program.LogException(ex);
            this.statusNotice = "视图偏好未能保存";
        }
    }

    private void StepFocus(int direction)
    {
        if (this.viewMode == CalendarBoardViewMode.Timeline)
        {
            DateTime candidate = this.focusedDayLocal.AddDays(direction);
            if (candidate < this.snapshot.WindowStartLocal.Date || candidate >= this.snapshot.WindowEndLocal.Date)
            {
                this.statusNotice = "已到可显示范围边界";
            }
            else
            {
                this.focusedDayLocal = candidate;
                this.selectedDayLocal = candidate;
                this.statusNotice = string.Empty;
            }
        }
        else
        {
            DateTime candidate = this.focusedMonthLocal.AddMonths(direction);
            if (candidate.AddMonths(1) <= this.snapshot.WindowStartLocal.Date ||
                candidate > this.snapshot.WindowEndLocal.Date)
            {
                this.statusNotice = "已到可显示范围边界";
            }
            else
            {
                this.focusedMonthLocal = candidate;
                this.statusNotice = string.Empty;
            }
        }

        RenderLayeredWindow();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeDockTab();
            this.maintenanceTimer.Stop();
            this.maintenanceTimer.Tick -= OnMaintenanceTick;
            this.maintenanceTimer.Dispose();
            this.fontCache.Dispose();
        }

        base.Dispose(disposing);
    }
}
