using System;
using System.Collections.Generic;
using System.Globalization;

// Everything DCA already knows about its own near future, expressed as calendar entries. Pure
// input → output: it reads no settings file, starts no sampling and touches no reader. The caller
// fills the input from snapshots that were already published elsewhere, which is what keeps the
// calendar board inside the "construction and board drawing must not start I/O" invariant.
internal sealed class CalendarInternalAgendaInput
{
    public bool NightEnabled { get; set; }
    public int NightStartMinutes { get; set; }
    public int NightEndMinutes { get; set; }

    public bool GuardDisplayActive { get; set; }
    public DateTime GuardDisplayUntilLocal { get; set; }

    public bool GuardPowerModeActive { get; set; }
    public DateTime GuardPowerModeUntilLocal { get; set; }
    public string GuardPowerModeLabel { get; set; }

    public bool BatteryCarePauseActive { get; set; }
    public DateTime BatteryCarePauseUntilLocal { get; set; }

    public CalendarInternalAgendaInput()
    {
        this.GuardPowerModeLabel = string.Empty;
    }
}

internal static class CalendarInternalAgendaBuilder
{
    // The nightly band is the only daily-repeating internal entry. Emitting it across the whole
    // display window keeps the timeline honest on every page; the month grid deliberately skips
    // this kind in its per-day dots, because a dot on all 30 days carries no information.
    internal static void Append(
        CalendarBoardSnapshot snapshot,
        CalendarInternalAgendaInput input,
        ResetSpeedBoardSnapshot quota,
        DateTime nowLocal)
    {
        if (snapshot == null)
        {
            return;
        }

        List<CalendarBoardEvent> added = new List<CalendarBoardEvent>();
        AppendNightWindows(added, input, snapshot.WindowStartLocal, snapshot.WindowEndLocal);
        AppendGuardWindows(added, input, nowLocal);
        AppendQuotaMoments(added, quota, nowLocal);

        for (int i = 0; i < added.Count; i++)
        {
            CalendarBoardEvent item = added[i];
            if (item.EndLocal < snapshot.WindowStartLocal || item.StartLocal >= snapshot.WindowEndLocal)
            {
                continue;
            }

            snapshot.Events.Add(item);
        }

        snapshot.SortEvents();
    }

    private static void AppendNightWindows(
        List<CalendarBoardEvent> target,
        CalendarInternalAgendaInput input,
        DateTime windowStartLocal,
        DateTime windowEndLocal)
    {
        if (input == null || !input.NightEnabled)
        {
            return;
        }

        int start = Clamp(input.NightStartMinutes, 0, 24 * 60 - 1);
        int end = Clamp(input.NightEndMinutes, 0, 24 * 60 - 1);
        if (start == end)
        {
            return;
        }

        for (DateTime day = windowStartLocal.Date; day < windowEndLocal; day = day.AddDays(1))
        {
            DateTime from = day.AddMinutes(start);
            // A night window that ends "earlier" than it starts crosses midnight into the next day;
            // that is the normal case (22:30 → 07:00) and must not collapse to a negative span.
            DateTime to = end > start ? day.AddMinutes(end) : day.AddDays(1).AddMinutes(end);
            target.Add(CreateInternal(
                CalendarInternalKind.Night,
                from,
                to,
                false,
                FormatRange(from, to)));
        }
    }

    private static void AppendGuardWindows(
        List<CalendarBoardEvent> target,
        CalendarInternalAgendaInput input,
        DateTime nowLocal)
    {
        if (input == null)
        {
            return;
        }

        if (input.GuardDisplayActive && input.GuardDisplayUntilLocal > nowLocal)
        {
            target.Add(CreateInternal(
                CalendarInternalKind.GuardDisplay,
                nowLocal,
                input.GuardDisplayUntilLocal,
                false,
                "至 " + input.GuardDisplayUntilLocal.ToString("HH:mm", CultureInfo.InvariantCulture)));
        }

        if (input.GuardPowerModeActive && input.GuardPowerModeUntilLocal > nowLocal)
        {
            string label = string.IsNullOrEmpty(input.GuardPowerModeLabel)
                ? string.Empty
                : input.GuardPowerModeLabel + " · ";
            target.Add(CreateInternal(
                CalendarInternalKind.GuardPowerMode,
                nowLocal,
                input.GuardPowerModeUntilLocal,
                false,
                label + "至 " + input.GuardPowerModeUntilLocal.ToString("HH:mm", CultureInfo.InvariantCulture)));
        }

        if (input.BatteryCarePauseActive && input.BatteryCarePauseUntilLocal > nowLocal)
        {
            target.Add(CreateInternal(
                CalendarInternalKind.BatteryCarePause,
                nowLocal,
                input.BatteryCarePauseUntilLocal,
                false,
                "至 " + input.BatteryCarePauseUntilLocal.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)));
        }
    }

    private static void AppendQuotaMoments(
        List<CalendarBoardEvent> target,
        ResetSpeedBoardSnapshot quota,
        DateTime nowLocal)
    {
        if (quota == null)
        {
            return;
        }

        if (quota.FiveHourResetKnown && !quota.FiveHourLimitAbsent)
        {
            target.Add(CreateInternal(
                CalendarInternalKind.QuotaFiveHourReset,
                quota.FiveHourResetLocal,
                quota.FiveHourResetLocal,
                true,
                quota.QuotaKnown
                    ? "剩余 " + quota.FiveHourRemainingPercent.ToString(CultureInfo.InvariantCulture) + "%"
                    : string.Empty));
        }

        if (quota.WeeklyResetKnown)
        {
            target.Add(CreateInternal(
                CalendarInternalKind.QuotaWeeklyReset,
                quota.WeeklyResetLocal,
                quota.WeeklyResetLocal,
                true,
                quota.QuotaKnown
                    ? "剩余 " + quota.WeeklyRemainingPercent.ToString(CultureInfo.InvariantCulture) + "%"
                    : string.Empty));
        }

        if (quota.SpeedWindowKnown && quota.SpeedWindowOpen && quota.SpeedWindowOpenedAtKnown)
        {
            DateTime closesAt = quota.SpeedWindowRemainingMinutes > 0
                ? nowLocal.AddMinutes(quota.SpeedWindowRemainingMinutes)
                : (quota.SpeedWindowClosedAtKnown ? quota.SpeedWindowClosedAtLocal : nowLocal);
            if (closesAt > quota.SpeedWindowOpenedAtLocal)
            {
                target.Add(CreateInternal(
                    CalendarInternalKind.SpeedWindow,
                    quota.SpeedWindowOpenedAtLocal,
                    closesAt,
                    false,
                    "剩余 " + Math.Max(0, quota.SpeedWindowRemainingMinutes).ToString(CultureInfo.InvariantCulture) + " 分钟"));
            }
        }

        if (quota.ResetCreditsKnown && quota.ResetCreditExpirationKnown && quota.ResetCreditCount > 0)
        {
            target.Add(CreateInternal(
                CalendarInternalKind.ResetCreditExpiry,
                quota.ResetCreditExpirationLocal,
                quota.ResetCreditExpirationLocal,
                true,
                quota.ResetCreditCount.ToString(CultureInfo.InvariantCulture) + " 张"));
        }
    }

    private static CalendarBoardEvent CreateInternal(
        CalendarInternalKind kind,
        DateTime startLocal,
        DateTime endLocal,
        bool pointInTime,
        string detail)
    {
        return new CalendarBoardEvent
        {
            Key = "Internal|" + kind.ToString() + "|" + startLocal.Ticks.ToString(CultureInfo.InvariantCulture),
            Kind = CalendarEventKind.Internal,
            Source = CalendarSourceKind.Internal,
            InternalKind = kind,
            Title = CalendarBoardSnapshot.DescribeInternalKind(kind),
            Location = detail ?? string.Empty,
            StartLocal = startLocal,
            EndLocal = pointInTime ? startLocal : endLocal,
            AllDay = false,
            PointInTime = pointInTime,
            Cancelled = false
        };
    }

    private static string FormatRange(DateTime from, DateTime to)
    {
        return from.ToString("HH:mm", CultureInfo.InvariantCulture) + "–" +
            to.ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    private static int Clamp(int value, int min, int max)
    {
        return value < min ? min : (value > max ? max : value);
    }

    internal static void RunSelfTest()
    {
        CalendarBoardSnapshot snapshot = CalendarBoardSnapshot.CreateEmpty();
        DateTime now = new DateTime(2026, 9, 17, 14, 0, 0);
        snapshot.WindowStartLocal = now.Date;
        snapshot.WindowEndLocal = now.Date.AddDays(3);

        CalendarInternalAgendaInput input = new CalendarInternalAgendaInput
        {
            NightEnabled = true,
            NightStartMinutes = 22 * 60 + 30,
            NightEndMinutes = 7 * 60,
            GuardDisplayActive = true,
            GuardDisplayUntilLocal = now.AddHours(2),
            GuardPowerModeActive = true,
            GuardPowerModeUntilLocal = now.AddHours(5),
            GuardPowerModeLabel = "性能",
            BatteryCarePauseActive = false
        };

        ResetSpeedBoardSnapshot quota = ResetSpeedBoardSnapshot.CreateEmpty();
        quota.QuotaKnown = true;
        quota.FiveHourRemainingPercent = 62;
        quota.FiveHourResetKnown = true;
        quota.FiveHourResetLocal = now.AddHours(3);
        quota.WeeklyRemainingPercent = 41;
        quota.WeeklyResetKnown = true;
        quota.WeeklyResetLocal = now.AddDays(2);

        Append(snapshot, input, quota, now);

        int night = 0;
        int points = 0;
        for (int i = 0; i < snapshot.Events.Count; i++)
        {
            if (snapshot.Events[i].InternalKind == CalendarInternalKind.Night) night++;
            if (snapshot.Events[i].PointInTime) points++;
            if (snapshot.Events[i].Kind != CalendarEventKind.Internal)
            {
                throw new InvalidOperationException("Internal agenda must only add internal entries.");
            }
        }

        if (night != 3 || points != 2 || snapshot.Events.Count != 7)
        {
            throw new InvalidOperationException(
                "Internal agenda composition self-test failed: night=" + night + " points=" + points +
                " total=" + snapshot.Events.Count);
        }

        CalendarBoardEvent firstNight = snapshot.Events.Find(delegate(CalendarBoardEvent e)
        {
            return e.InternalKind == CalendarInternalKind.Night;
        });
        if (firstNight.StartLocal != now.Date.AddHours(22).AddMinutes(30) ||
            firstNight.EndLocal != now.Date.AddDays(1).AddHours(7))
        {
            throw new InvalidOperationException("Night window must cross midnight instead of collapsing.");
        }

        CalendarBoardSnapshot quiet = CalendarBoardSnapshot.CreateEmpty();
        quiet.WindowStartLocal = now.Date;
        quiet.WindowEndLocal = now.Date.AddDays(3);
        Append(quiet, new CalendarInternalAgendaInput(), ResetSpeedBoardSnapshot.CreateEmpty(), now);
        if (quiet.Events.Count != 0)
        {
            throw new InvalidOperationException("An idle DCA must contribute no internal agenda entries.");
        }

        Console.WriteLine("Calendar internal agenda: PASS midnight-crossing night band, guard spans and quota moments");
    }
}
