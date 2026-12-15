using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal sealed partial class WslGitBoardForm : LayeredWidgetFormBase
{
    private const EdgeDockTabRole Role = EdgeDockTabRole.WslGit;
    private readonly OperationForm host;
    private readonly UiFontCache fonts = new UiFontCache();
    private readonly Timer maintenance = new Timer { Interval = 500 };
    private EdgeDockTabForm tab;
    private bool suspended, hidden, restore;
    private long clickSequence;
    private DateTime dismissed, away, lastInside;
    private WslGitSnapshot snapshot = new WslGitSnapshot();
    private int podPage, branchPage;
    private Rectangle refresh, close, configure, distroButton, prevRepo, nextRepo, podNext, branchNext;
    private string notice = "";

    private WslGitCollector Source { get { return host?.WslGitSource; } }
    protected override string LayeredWindowLogName { get { return "WslGitBoard"; } }
    protected override int WindowTransparencyOverridePercent { get { return CurrentSettings.WslGitBoardTransparencyOverridePercent; } }
    protected override int WindowScaleOverridePercent { get { return CurrentSettings.WslGitBoardScaleOverridePercent; } }
    protected override bool CanRenderLayeredWindow() { return !suspended && !hidden; }

    internal WslGitBoardForm(OperationForm owner, WidgetSettings settings)
    {
        host = owner;
        CurrentSettings = settings.Clone();
        ApplicationIcon.ApplyTo(this);
        SetStyle(ControlStyles.StandardClick | ControlStyles.ResizeRedraw, true);
        InitializeLayerScaleFromCurrentDpi();
        FormBorderStyle = FormBorderStyle.None;
        Text = AccessibleName = "WSL & GIT";
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.Black;
        maintenance.Tick += Maintain;
    }

    internal void ApplySettings(WidgetSettings settings, bool sleep, bool blocked)
    {
        bool changed = CurrentSettings.WslGitRepositoryNumber != settings.WslGitRepositoryNumber ||
            CurrentSettings.WslGitRepositories != settings.WslGitRepositories;
        CurrentSettings = settings.Clone();
        CurrentSettings.Normalize();
        ApplyLayerScaleFromSettings(CurrentSettings);
        // Keep both columns independent of Workbench's user-adjustable compact dimensions.
        Size = new Size(S(648), S(400));
        if (tab == null)
        {
            tab = new EdgeDockTabForm(CurrentSettings, Accent, BurnInProtection.WslGitBoardDockTabSalt, "WslGitBoardDockTab", Role);
            tab.HoverEntered += delegate
            {
                if (!OutsideClickDismissalMonitor.ShouldSuppressTabReopen(dismissed, DateTime.UtcNow)) Expand();
            };
            tab.HoverExited += delegate { dismissed = DateTime.MinValue; };
            tab.PollTick += delegate { CheckOutside(); };
        }
        else tab.ApplyRuntimeSettings(CurrentSettings, Accent);
        if (changed)
        {
            branchPage = 0;
            snapshot = new WslGitSnapshot();
            notice = "";
        }
        UpdateVisibility(sleep, blocked);
        if (Visible) { PositionBoard(); RenderLayeredWindow(); }
    }

    internal void UpdateVisibility(bool sleep, bool blocked)
    {
        bool reset = suspended != sleep;
        suspended = sleep;
        hidden = blocked;
        if (reset) ResetDisplayRenderResources();
        tab.SetDisplaySuspended(sleep);
        tab.SetHiddenForFullscreen(blocked);
        tab.ShowTab(LeftDockLayout.ResolveTabCenterY(CurrentSettings, Role, LayerScale));
        if (!LeftDockLayout.IsRoleEnabled(CurrentSettings, Role)) { Collapse(); return; }
        if (sleep || blocked)
        {
            // Revoke sampling while hidden. Preserve the request across overlapping suppression reasons.
            if (Visible) { Collapse(); restore = true; }
        }
        else if (restore) Expand();
    }

    private void Expand()
    {
        if (Visible || IsDisposed || host == null || LeftDockLayout.IsPresentationBlocked(CurrentSettings, Role, suspended, hidden)) return;
        restore = false;
        host.PrepareForWslGitBoardOverlayShow();
        clickSequence = OutsideClickDismissalMonitor.ArmConsumer();
        lastInside = DateTime.UtcNow;
        away = DateTime.MinValue;
        notice = "";
        Source?.SetVisible(true);
        snapshot = Source?.GetSnapshot() ?? new WslGitSnapshot();
        PositionBoard();
        Show(host);
        NativeMethods.SetWindowPos(Handle, GetLayeredWidgetInsertAfter(true, CurrentSettings.CodexPetZOrderProtectionEnabled),
            Left, Top, Width, Height, NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER |
            NativeMethods.SWP_FRAMECHANGED | NativeMethods.SWP_SHOWWINDOW);
        maintenance.Start();
        RenderLayeredWindow();
    }

    internal void Collapse()
    {
        restore = false;
        maintenance.Stop();
        Source?.SetVisible(false);
        if (Visible) Hide();
    }

    private void PositionBoard()
    {
        Point anchor = LeftDockLayout.ResolveBoardBaseLocation(CurrentSettings, Role, LayerScale, Size);
        Location = ApplySelfTestOffscreenOffset(BurnInProtection.ApplyRuntimeOffsetWithPinnedX(anchor, Size,
            LeftDockLayout.ResolveWorkArea(CurrentSettings), BurnInProtection.WslGitBoardSalt));
    }

    private void CheckOutside()
    {
        if (!Visible || !CurrentSettings.LeftDockOutsideClickCollapseEnabled) return;
        Point point;
        DateTime utc;
        if (OutsideClickDismissalMonitor.TryGetClickAfter(ref clickSequence, out point, out utc) &&
            OutsideClickDismissalMonitor.ShouldDismissOutsideClick(true, point, Bounds, tab.Bounds, Rectangle.Empty))
        {
            dismissed = utc;
            Collapse();
        }
    }

    private void Maintain(object sender, EventArgs e)
    {
        RefreshNightScheduleAtExistingTick();
        CheckOutside();
        if (!Visible) return;
        var now = DateTime.UtcNow;
        Point cursor = System.Windows.Forms.Cursor.Position;
        if (Bounds.Contains(cursor) || tab.Bounds.Contains(cursor))
        {
            lastInside = now;
            away = DateTime.MinValue;
        }
        else
        {
            if (away == DateTime.MinValue) away = now;
            int auto = CurrentSettings.WslGitBoardAutoHideSeconds;
            if (now >= away.AddSeconds(CurrentSettings.LeftDockCollapseSeconds) ||
                (auto > 0 && now >= lastInside.AddSeconds(auto))) { Collapse(); return; }
        }
        if (ShouldRefreshBurnInPosition()) PositionBoard();
        var next = Source?.GetSnapshot();
        if (next != null && next.Updated != snapshot.Updated &&
            (next.Repository == "" || next.Repository == WslGitCollector.SelectedPath(CurrentSettings)))
        {
            snapshot = next;
            notice = "";
            RenderLayeredWindow();
        }
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        fonts.Dispose();
        ResetDisplayRenderResources();
        using (GraphicsPath path = RoundedRectangle(new RectangleF(0, 0, Width, Height), Math.Max(3, S(10))))
        {
            Region old = Region;
            Region = new Region(path);
            old?.Dispose();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Cursor = Array.Exists(new[] { refresh, close, configure, distroButton, prevRepo, nextRepo, podNext, branchNext },
            r => r.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        Point p = e.Location;
        if (close.Contains(p)) { Collapse(); return; }
        if (configure.Contains(p)) { Collapse(); host?.ConfigureWslGit?.Invoke(); return; }
        if (refresh.Contains(p)) { Source?.RequestRefresh(); notice = "刷新中…"; }
        else if (distroButton.Contains(p) && snapshot.Running.Length > 1)
        {
            int next = (Array.IndexOf(snapshot.Running, snapshot.Distro) + 1) % snapshot.Running.Length;
            Source?.SelectDistro(snapshot.Running[next]);
            snapshot = new WslGitSnapshot();
            podPage = branchPage = 0;
        }
        else if (prevRepo.Contains(p) || nextRepo.Contains(p))
        {
            int count = CurrentSettings.WslGitRepositories.Split('|').Length;
            int number = (CurrentSettings.WslGitRepositoryNumber - 1 + count + (prevRepo.Contains(p) ? -1 : 1)) % count + 1;
            if (host?.SelectWslRepository?.Invoke(number) != true) notice = "请先保存仓库设置";
        }
        else if (podNext.Contains(p)) podPage++;
        else if (branchNext.Contains(p)) branchPage++;
        else return;
        RenderLayeredWindow();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Source?.SetVisible(false);
            maintenance.Dispose();
            tab?.Dispose();
            fonts.Dispose();
        }
        base.Dispose(disposing);
    }
}
