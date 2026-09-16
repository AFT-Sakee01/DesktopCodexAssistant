using System;

// Ownership and cross-window routing for the ninth left-dock member. WidgetForm owns the feed
// collector; this partial exposes a cache-only projection to the presentation surface, merges DCA's
// own scheduled time into it, and participates in the same mutual-exclusion/lifecycle contract as
// the other dock boards.
internal sealed partial class OperationForm
{
    private CalendarBoardForm calendarBoardForm;

    internal Func<CalendarBoardSnapshot> CalendarSnapshotProvider;
    internal Action CalendarRefreshRequested;
    internal Action<bool> CalendarCollectionVisibilityChanged;
    // Load-mutate-save against the settings file, supplied by the owner so the board itself never
    // becomes a second writer of settings.ini.
    internal Func<Action<WidgetSettings>, bool> CalendarSettingsWriter;

    internal CalendarBoardForm EnsureCalendarBoardForm()
    {
        if (this.calendarBoardForm == null || this.calendarBoardForm.IsDisposed)
        {
            this.calendarBoardForm = new CalendarBoardForm(
                this,
                this.CurrentSettings,
                delegate { return ResolveCalendarSnapshot(); });
            this.calendarBoardForm.RequestRefresh = delegate { if (CalendarRefreshRequested != null) CalendarRefreshRequested(); };
            this.calendarBoardForm.CollectionVisibilityChanged = delegate(bool visible)
            {
                if (CalendarCollectionVisibilityChanged != null) CalendarCollectionVisibilityChanged(visible);
            };
            this.calendarBoardForm.SaveSettingsHandler = delegate(Action<WidgetSettings> mutate)
            {
                Func<Action<WidgetSettings>, bool> writer = this.CalendarSettingsWriter;
                return writer != null && writer(mutate);
            };
            this.calendarBoardForm.CollapseOtherLeftDockOverlays = delegate
            {
                HideNetworkDockedPanelIfVisible();
            };
        }

        this.calendarBoardForm.PreparePresentationState(this.displaySuspended, AreLeftDockSurfacesHidden());
        this.calendarBoardForm.ApplyRuntimeSettings(this.CurrentSettings);
        return this.calendarBoardForm;
    }

    // Reads two already-published caches and one read-only guard peek, then runs a pure builder.
    // Nothing here starts sampling, network work or file I/O.
    private CalendarBoardSnapshot ResolveCalendarSnapshot()
    {
        CalendarBoardSnapshot snapshot;
        Func<CalendarBoardSnapshot> provider = this.CalendarSnapshotProvider;
        try
        {
            snapshot = provider == null ? CalendarBoardSnapshot.CreateEmpty() : provider();
        }
        catch (Exception ex)
        {
            Program.LogException(ex);
            snapshot = CalendarBoardSnapshot.CreateEmpty();
        }

        if (snapshot == null)
        {
            snapshot = CalendarBoardSnapshot.CreateEmpty();
        }

        if (this.CurrentSettings == null || !this.CurrentSettings.CalendarInternalAgendaEnabled)
        {
            return snapshot;
        }

        try
        {
            CalendarInternalAgendaBuilder.Append(
                snapshot,
                BuildCalendarInternalAgendaInput(),
                ResolveResetSpeedSnapshot(),
                DateTime.Now);
        }
        catch (Exception ex)
        {
            Program.LogException(ex);
        }

        return snapshot;
    }

    private CalendarInternalAgendaInput BuildCalendarInternalAgendaInput()
    {
        CalendarInternalAgendaInput input = new CalendarInternalAgendaInput
        {
            NightEnabled = this.CurrentSettings.NightScheduleEnabled,
            NightStartMinutes = this.CurrentSettings.NightScheduleStartMinutes,
            NightEndMinutes = this.CurrentSettings.NightScheduleEndMinutes
        };

        GuardRuntime guard = PeekGuardRuntime();
        if (guard == null)
        {
            return input;
        }

        input.GuardDisplayActive = guard.DisplayGuardActive;
        input.GuardDisplayUntilLocal = guard.DisplayGuardUntilUtc == DateTime.MinValue
            ? DateTime.MinValue
            : guard.DisplayGuardUntilUtc.ToLocalTime();
        input.GuardPowerModeActive = guard.PowerModeOverrideActive;
        input.GuardPowerModeUntilLocal = guard.PowerModeOverrideUntilUtc == DateTime.MinValue
            ? DateTime.MinValue
            : guard.PowerModeOverrideUntilUtc.ToLocalTime();
        input.GuardPowerModeLabel = GuardRuntime.DescribeTier(GuardRuntime.GetLivePowerModeTier());
        input.BatteryCarePauseActive = guard.BatteryCarePauseActive;
        input.BatteryCarePauseUntilLocal = guard.BatteryCarePauseUntilUtc == DateTime.MinValue
            ? DateTime.MinValue
            : guard.BatteryCarePauseUntilUtc.ToLocalTime();
        return input;
    }

    internal void HideCalendarBoardIfVisible()
    {
        if (this.calendarBoardForm != null && !this.calendarBoardForm.IsDisposed)
        {
            this.calendarBoardForm.HideBoardIfVisible();
        }
    }

    internal void SetCalendarBoardHiddenForFullscreen(bool hidden)
    {
        if (this.calendarBoardForm != null && !this.calendarBoardForm.IsDisposed)
        {
            this.calendarBoardForm.SetHiddenForFullscreen(hidden);
        }
    }

    internal void PrepareCalendarBoardForDisplaySuspend()
    {
        if (this.calendarBoardForm != null && !this.calendarBoardForm.IsDisposed)
        {
            this.calendarBoardForm.PrepareForDisplaySuspend();
        }
    }

    internal void RecoverCalendarBoardAfterDisplayResume()
    {
        if (this.calendarBoardForm != null && !this.calendarBoardForm.IsDisposed)
        {
            this.calendarBoardForm.RecoverAfterDisplayResume();
        }
    }

    internal void PrepareForCalendarBoardOverlayShow()
    {
        if (this.radialMenuOpen)
        {
            CloseRadialMenu();
        }

        CollapseLeftDockBoardsExcept(LeftDockBoardKind.Calendar);
    }

    private void DisposeCalendarBoardForm()
    {
        if (this.calendarBoardForm == null)
        {
            return;
        }

        try
        {
            this.calendarBoardForm.Close();
            this.calendarBoardForm.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            this.calendarBoardForm = null;
        }
    }
}
