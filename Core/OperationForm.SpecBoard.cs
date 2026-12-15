using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed partial class OperationForm
{
    private enum OperationEntryClickTarget
    {
        None,
        StartButton,
        RadialCore
    }

    private SpecBoardForm specBoardForm;
    private OperationEntryClickTarget suppressedOperationEntryMouseUp;

    private readonly System.Windows.Forms.Timer coreCloseTimer = new System.Windows.Forms.Timer();

    private void OnCoreCloseTick(object sender, EventArgs e)
    {
        this.coreCloseTimer.Stop();
        if (this.radialMenuOpen) CloseRadialMenu();
    }

    private void HandleOperationEntryMouseUp(OperationEntryClickTarget target)
    {
        if (this.suppressedOperationEntryMouseUp == target)
        {
            // WinForms reports the second MouseUp after MouseDoubleClick. Consume that release so
            // the resolved double-click cannot enqueue a new single-click action.
            this.suppressedOperationEntryMouseUp = OperationEntryClickTarget.None;
            return;
        }

        this.suppressedOperationEntryMouseUp = OperationEntryClickTarget.None;
        ExecuteOperationEntrySingleClick(target);
    }

    private void HandleOperationEntryDoubleClick(OperationEntryClickTarget target)
    {
        this.coreCloseTimer.Stop();
        this.suppressedOperationEntryMouseUp = target;

        if (this.toggleSideSurfacesAction == null)
        {
            return;
        }

        try
        {
            bool hidden = this.toggleSideSurfacesAction();
            SetSideSurfacesHiddenVisualState(hidden);
            Program.LogInfo("Operation core double-click toggled physical side-surface visibility. Hidden=" + hidden.ToString());
        }
        catch (Exception ex)
        {
            Program.LogException(ex);
            ShowOperationNotification("两侧窗格", "切换两侧窗格显示状态失败。", ToolTipIcon.Warning);
        }
    }

    private void SetSideSurfacesHiddenVisualState(bool hidden)
    {
        if (this.sideSurfacesHiddenByOperationToggle == hidden)
        {
            return;
        }

        this.sideSurfacesHiddenByOperationToggle = hidden;
        if (this.IsHandleCreated && !this.IsDisposed)
        {
            RenderLayeredWindow();
        }
    }

    private static void RunOperationDoubleClickRoutingSelfTest()
    {
        bool sideSurfacesHidden = false;
        using (OperationForm form = CreateRadialDialSelfTestForm(delegate
        {
            sideSurfacesHidden = !sideSurfacesHidden;
            return sideSurfacesHidden;
        }))
        {
            AssertSelfTest(!form.radialMenuOpen, "radial menu starts closed for immediate-click test");
            form.OpenRadialMenu();
            form.AssertCenteredRadialWindow();
            form.radialSelectionPathIds.Add("system");
            form.ApplyRadialSizeAndPosition();
            form.AssertCenteredRadialWindow();
            form.HandleOperationEntryMouseUp(OperationEntryClickTarget.RadialCore);
            AssertSelfTest(form.Visible && form.coreCloseTimer.Enabled, "first click leaves time for a double click");
            form.HandleOperationEntryDoubleClick(OperationEntryClickTarget.RadialCore);
            AssertSelfTest(form.radialMenuOpen && !form.coreCloseTimer.Enabled, "double-click cancels dismissal");
            AssertSelfTest(sideSurfacesHidden, "radial core double click physically hides side surfaces through the host");
            AssertSelfTest(form.sideSurfacesHiddenByOperationToggle, "radial core mirrors the host hide mode for dimmed rendering");
            Color normalCore = ResolveRadialCoreSurfaceColor(Color.FromArgb(37, 55, 80), false);
            Color dimmedCore = ResolveRadialCoreSurfaceColor(Color.FromArgb(37, 55, 80), true);
            AssertSelfTest(
                dimmedCore.R < normalCore.R &&
                dimmedCore.G < normalCore.G &&
                dimmedCore.B < normalCore.B,
                "hidden side-surface mode dims the radial core surface");
            form.HandleOperationEntryMouseUp(OperationEntryClickTarget.RadialCore);
            AssertSelfTest(!form.coreCloseTimer.Enabled, "post-double-click mouse-up remains suppressed");
            form.HandleOperationEntryMouseUp(OperationEntryClickTarget.RadialCore);
            AssertSelfTest(form.radialMenuOpen, "radial expansion remains available while side surfaces are hidden");
            form.HandleOperationEntryDoubleClick(OperationEntryClickTarget.RadialCore);
            AssertSelfTest(!sideSurfacesHidden, "a second radial core double click restores side surfaces through the host");
            AssertSelfTest(!form.sideSurfacesHiddenByOperationToggle, "restoring side surfaces restores the normal radial core surface");
            form.HandleOperationEntryMouseUp(OperationEntryClickTarget.RadialCore);
            form.HandleOperationEntryMouseUp(OperationEntryClickTarget.RadialCore);
            form.OnCoreCloseTick(null, EventArgs.Empty);
            AssertSelfTest(!form.Visible && !form.radialMenuOpen, "single click dismisses the entire window");
            form.AssertRadialEscapeAndTaskbar();
        }
    }

    private void AssertRadialEscapeAndTaskbar()
    {
        AssertSelfTest(CaptureRadialEscape() == null, "hidden dial ignores Escape");
        OpenRadialMenu();
        IntPtr handle = this.Handle;
        int style = NativeMethods.GetWindowLong(handle, NativeMethods.GWL_EXSTYLE);
        AssertSelfTest(this.ShowInTaskbar && this.Text == "DCA" && this.Icon != null &&
            (style & WsExAppWindow) != 0 && (style & NativeMethods.WS_EX_TOOLWINDOW) == 0 &&
            (style & NativeMethods.WS_EX_NOACTIVATE) != 0, "DCA taskbar window keeps non-activating presentation");
        this.radialSelectionPathIds.Add("system");
        ApplyRadialSizeAndPosition();
        this.coreCloseTimer.Start();
        CaptureRadialEscape()(false);
        Application.DoEvents();
        AssertSelfTest(this.Visible && this.radialSelectionPathIds.Count == 0 && !this.coreCloseTimer.Enabled,
            "short Escape backs out one level and cancels delayed core dismissal");
        AssertCenteredRadialWindow();
        CaptureRadialEscape()(false);
        Application.DoEvents();
        AssertSelfTest(!this.Visible && !this.radialMenuOpen, "root Escape hides the taskbar window");
        OpenRadialMenu();
        this.radialSelectionPathIds.Add("system");
        ApplyRadialSizeAndPosition();
        CaptureRadialEscape()(true);
        Application.DoEvents();
        AssertSelfTest(!this.Visible && !this.radialMenuOpen, "held Escape dismisses both rings");
        OpenRadialMenu();
        Action<bool> stale = CaptureRadialEscape();
        Close();
        AssertSelfTest(!this.Visible && !this.IsDisposed, "taskbar close leaves board owner alive");
        OpenRadialMenu();
        stale(true);
        Application.DoEvents();
        AssertSelfTest(this.Visible && this.Handle == handle, "a stale Escape cannot dismiss a reopened dial");
        CloseFromHost();
        AssertSelfTest(this.IsDisposed, "host shutdown still disposes the dial");
    }

    private void AssertCenteredRadialWindow()
    {
        Rectangle screen = this.radialScreenBounds;
        Point expected = ApplySelfTestOffscreenOffset(new Point(screen.Left + (screen.Width - this.Width) / 2,
            screen.Top + (screen.Height - this.Height) / 2));
        // The offscreen harness shifts by 40000px. USER32 can clamp a top-level window to -32768.
        bool nativeClamp = OffscreenPresentationForSelfTest && this.Location == new Point(
            Math.Max(short.MinValue, expected.X), Math.Max(short.MinValue, expected.Y));
        AssertSelfTest(this.Location == expected || nativeClamp, "dial window centers on the target display at every depth");
    }

    private void ExecuteOperationEntrySingleClick(OperationEntryClickTarget target)
    {
        if (target == OperationEntryClickTarget.StartButton && !IsRadialDialActive())
        {
            ExecuteButton(StartButtonIndex, MouseButtons.Left);
        }
        else if (target == OperationEntryClickTarget.RadialCore && IsRadialDialActive())
        {
            // Keep the hit target alive through the system double-click interval.
            if (this.radialMenuOpen) this.coreCloseTimer.Start();
        }
    }

    private void CancelOperationEntryClick()
    {
        this.coreCloseTimer.Stop();
        this.suppressedOperationEntryMouseUp = OperationEntryClickTarget.None;
    }

    private void ToggleSpecBoardWindow()
    {
        SpecBoardForm form = EnsureSpecBoardForm();
        if (form.Visible)
        {
            form.HideBoard();
            return;
        }

        form.ShowBoard();
    }

    // Set by WidgetForm: collapses the network window's docked panel, the third member of the
    // left-dock queue, which lives outside this form's ownership.
    internal Action HideNetworkDockedPanelForOverlay;

    private void HideNetworkDockedPanelIfVisible()
    {
        Action handler = this.HideNetworkDockedPanelForOverlay;
        if (handler != null)
        {
            handler();
        }
    }

    // The ten left-dock boards. Expanded, they overlap heavily — their tabs are close together
    // pixels apart while the boards themselves are 400 tall — so two of them visible at once is not
    // a cosmetic glitch: the top one covers the other, and the covered board's own collapse timer
    // then reads the cursor as still inside its bounds and never fires. Mutual exclusion at show
    // time is the only thing keeping that from happening.
    internal enum LeftDockBoardKind
    {
        None,
        Spec,
        Network,
        Guard,
        CodexIq,
        ResetSpeed,
        SystemDay,
        Captions,
        Errors,
        Calendar,
        WslGit
    }

    // Single place that knows the full membership of the queue. Every expand path routes through
    // here instead of listing its peers by hand: a board once stayed open underneath another for
    // exactly one reason — one of the overlay-show call sites had not been updated when a new board
    // was added.
    private static LeftDockBoardKind[] GetLeftDockBoardMembership()
    {
        return new LeftDockBoardKind[]
        {
            LeftDockBoardKind.Spec,
            LeftDockBoardKind.Network,
            LeftDockBoardKind.Guard,
            LeftDockBoardKind.CodexIq,
            LeftDockBoardKind.ResetSpeed,
            LeftDockBoardKind.SystemDay,
            LeftDockBoardKind.Captions,
            LeftDockBoardKind.Errors,
            LeftDockBoardKind.Calendar,
            LeftDockBoardKind.WslGit
        };
    }

    private void CollapseLeftDockBoardsExcept(LeftDockBoardKind keep)
    {
        LeftDockBoardKind[] members = GetLeftDockBoardMembership();
        for (int i = 0; i < members.Length; i++)
        {
            if (members[i] != keep)
            {
                HideLeftDockBoard(members[i]);
            }
        }
    }

    private void HideLeftDockBoard(LeftDockBoardKind kind)
    {
        switch (kind)
        {
            case LeftDockBoardKind.Spec:
                if (this.specBoardForm != null && !this.specBoardForm.IsDisposed && this.specBoardForm.Visible)
                {
                    this.specBoardForm.HideBoard();
                }

                break;

            case LeftDockBoardKind.Network:
                HideNetworkDockedPanelIfVisible();
                break;

            case LeftDockBoardKind.Guard:
                HideGuardBoardIfVisible();
                break;

            case LeftDockBoardKind.CodexIq:
                HideCodexIqBoardIfVisible();
                break;

            case LeftDockBoardKind.ResetSpeed:
                HideResetSpeedBoardIfVisible();
                break;

            case LeftDockBoardKind.SystemDay:
                HideSystemDayBoardIfVisible();
                break;

            case LeftDockBoardKind.Errors:
                HideErrorsBoardIfVisible();
                break;

            case LeftDockBoardKind.Captions:
                HideCaptionsBoardIfVisible();
                break;

            case LeftDockBoardKind.WslGit:
                HideWslGitBoardIfVisible();
                break;
            case LeftDockBoardKind.Calendar:
                HideCalendarBoardIfVisible();
                break;
        }
    }

    // Proves the collapse membership still covers every declared board. A new board added to the
    // enum without being added to the membership list fails here instead of silently sitting open
    // underneath whichever peer the user expands next.
    internal static void RunLeftDockMutualExclusionSelfTest()
    {
        LeftDockBoardKind[] members = GetLeftDockBoardMembership();
        Array declared = Enum.GetValues(typeof(LeftDockBoardKind));
        int expected = 0;
        foreach (LeftDockBoardKind kind in declared)
        {
            if (kind == LeftDockBoardKind.None)
            {
                continue;
            }

            expected++;
            if (Array.IndexOf(members, kind) < 0)
            {
                throw new InvalidOperationException(
                    "Left-dock collapse membership is missing " + kind.ToString() +
                    "; expanding a peer would leave it open underneath.");
            }
        }

        if (members.Length != expected)
        {
            throw new InvalidOperationException("Left-dock collapse membership must list each board exactly once.");
        }

        Console.WriteLine(
            "Left-dock mutual exclusion: PASS " +
            expected.ToString(System.Globalization.CultureInfo.InvariantCulture) +
            " boards share one collapse membership");
    }

    // Expanding the network docked panel collapses the other boards; the panel's own
    // collapse is handled by the HideNetworkDockedPanelForOverlay callback in the inverse direction.
    internal void HideLeftDockBoardsForPeerOverlay()
    {
        CollapseLeftDockBoardsExcept(LeftDockBoardKind.Network);
    }

    internal void PrepareForSpecBoardOverlayShow()
    {
        if (this.radialMenuOpen)
        {
            CloseRadialMenu();
        }

        CollapseLeftDockBoardsExcept(LeftDockBoardKind.Spec);
    }

    private void PrepareForRadialOverlayShow()
    {
        CollapseLeftDockBoardsExcept(LeftDockBoardKind.None);
    }

    private SpecBoardForm EnsureSpecBoardForm()
    {
        if (this.specBoardForm == null || this.specBoardForm.IsDisposed)
        {
            this.specBoardForm = new SpecBoardForm(this, this.CurrentSettings);
        }

        this.specBoardForm.PreparePresentationState(this.displaySuspended, AreLeftDockSurfacesHidden());
        this.specBoardForm.ApplyRuntimeSettings(this.CurrentSettings);
        return this.specBoardForm;
    }

    private void DisposeSpecBoardForm()
    {
        if (this.specBoardForm == null)
        {
            return;
        }

        try
        {
            this.specBoardForm.Close();
            this.specBoardForm.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            this.specBoardForm = null;
        }
    }
}
