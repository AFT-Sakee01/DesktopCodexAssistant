using System;

// Ownership and cross-window routing for the eighth left-dock member. WidgetForm owns collection;
// this partial only exposes a cache-only provider to the presentation surface and
// participates in the same mutual-exclusion/lifecycle contract as the other dock boards.
internal sealed partial class OperationForm
{
    private ErrorsBoardForm errorsBoardForm;

    internal Func<ErrorsBoardSnapshot> ErrorsSnapshotProvider;
    internal Action ErrorsScanRequested;
    internal Action<bool> ErrorsCollectionVisibilityChanged;

    internal ErrorsBoardForm EnsureErrorsBoardForm()
    {
        if (this.errorsBoardForm == null || this.errorsBoardForm.IsDisposed)
        {
            this.errorsBoardForm = new ErrorsBoardForm(
                this,
                this.CurrentSettings,
                delegate { return ResolveErrorsSnapshot(); });
            this.errorsBoardForm.RequestScan = delegate { if (ErrorsScanRequested != null) ErrorsScanRequested(); };
            this.errorsBoardForm.CollectionVisibilityChanged = delegate(bool visible) { if (ErrorsCollectionVisibilityChanged != null) ErrorsCollectionVisibilityChanged(visible); };
            this.errorsBoardForm.CollapseOtherLeftDockOverlays = delegate
            {
                HideNetworkDockedPanelIfVisible();
            };
        }

        this.errorsBoardForm.PreparePresentationState(this.displaySuspended, AreLeftDockSurfacesHidden());
        this.errorsBoardForm.ApplyRuntimeSettings(this.CurrentSettings);
        return this.errorsBoardForm;
    }

    private ErrorsBoardSnapshot ResolveErrorsSnapshot()
    {
        Func<ErrorsBoardSnapshot> provider = this.ErrorsSnapshotProvider;
        if (provider == null)
        {
            return ErrorsBoardSnapshot.CreateEmpty();
        }

        try
        {
            return provider() ?? ErrorsBoardSnapshot.CreateEmpty();
        }
        catch (Exception ex)
        {
            Program.LogException(ex);
            return ErrorsBoardSnapshot.CreateEmpty();
        }
    }

    internal void HideErrorsBoardIfVisible()
    {
        if (this.errorsBoardForm != null && !this.errorsBoardForm.IsDisposed)
        {
            this.errorsBoardForm.HideBoardIfVisible();
        }
    }

    internal void SetErrorsBoardHiddenForFullscreen(bool hidden)
    {
        if (this.errorsBoardForm != null && !this.errorsBoardForm.IsDisposed)
        {
            this.errorsBoardForm.SetHiddenForFullscreen(hidden);
        }
    }

    internal void PrepareErrorsBoardForDisplaySuspend()
    {
        if (this.errorsBoardForm != null && !this.errorsBoardForm.IsDisposed)
        {
            this.errorsBoardForm.PrepareForDisplaySuspend();
        }
    }

    internal void RecoverErrorsBoardAfterDisplayResume()
    {
        if (this.errorsBoardForm != null && !this.errorsBoardForm.IsDisposed)
        {
            this.errorsBoardForm.RecoverAfterDisplayResume();
        }
    }

    internal void PrepareForErrorsBoardOverlayShow()
    {
        if (this.radialMenuOpen)
        {
            CloseRadialMenu();
        }

        CollapseLeftDockBoardsExcept(LeftDockBoardKind.Errors);
    }

    private void DisposeErrorsBoardForm()
    {
        if (this.errorsBoardForm == null)
        {
            return;
        }

        try
        {
            this.errorsBoardForm.Close();
            this.errorsBoardForm.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            this.errorsBoardForm = null;
        }
    }
}
