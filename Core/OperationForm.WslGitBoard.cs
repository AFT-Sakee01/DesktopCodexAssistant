using System;

internal sealed partial class OperationForm
{
    private WslGitBoardForm wslGitBoard;
    internal WslGitCollector WslGitSource;
    internal Action ConfigureWslGit;
    internal Func<int, bool> SelectWslRepository;

    private void EnsureWslGitBoardForm()
    {
        if (wslGitBoard == null || wslGitBoard.IsDisposed)
            wslGitBoard = new WslGitBoardForm(this, CurrentSettings);
        wslGitBoard.ApplySettings(CurrentSettings, displaySuspended, AreLeftDockSurfacesHidden());
    }

    internal void PrepareForWslGitBoardOverlayShow()
    {
        if (radialMenuOpen) CloseRadialMenu();
        CollapseLeftDockBoardsExcept(LeftDockBoardKind.WslGit);
    }

    private void HideWslGitBoardIfVisible() { wslGitBoard?.Collapse(); }
    private void SetWslGitBoardHiddenForFullscreen(bool hidden) { wslGitBoard?.UpdateVisibility(displaySuspended, hidden); }
    private void PrepareWslGitBoardForDisplaySuspend() { wslGitBoard?.UpdateVisibility(true, AreLeftDockSurfacesHidden()); }
    private void RecoverWslGitBoardAfterDisplayResume() { wslGitBoard?.UpdateVisibility(false, AreLeftDockSurfacesHidden()); }

    private void DisposeWslGitBoardForm()
    {
        wslGitBoard?.Dispose();
        wslGitBoard = null;
    }
}
