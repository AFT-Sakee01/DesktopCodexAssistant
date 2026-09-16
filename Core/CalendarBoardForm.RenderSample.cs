using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

// Test-only render harness for --render-calendarboard. The board's subject is time, so the sample
// pins a fixed "today" and paints the four states that actually differ: the timeline with a busy
// day, the month grid, the not-yet-linked empty state, and the compact width where month cells fall
// back from chips to counts.
internal sealed partial class CalendarBoardForm
{
    internal static void RenderSamples(string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        RenderState(outputDir, "calendar-board-timeline.png", 648, 400, CreateLoadedFixture(), CalendarBoardViewMode.Timeline);
        RenderState(outputDir, "calendar-board-month.png", 648, 400, CreateLoadedFixture(), CalendarBoardViewMode.Month);
        RenderState(outputDir, "calendar-board-unlinked.png", 648, 400, CalendarBoardSnapshot.CreateEmpty(), CalendarBoardViewMode.Timeline);
        RenderState(outputDir, "calendar-board-compact.png", 360, 400, CreateLoadedFixture(), CalendarBoardViewMode.Month);
    }

    private static void RenderState(
        string outputDir,
        string fileName,
        int logicalWidth,
        int logicalHeight,
        CalendarBoardSnapshot fixture,
        CalendarBoardViewMode mode)
    {
        WidgetSettings settings = WidgetSettings.CreateDefaults();
        settings.SpecBoardWidth = logicalWidth;
        settings.SpecBoardHeight = logicalHeight;
        settings.CalendarBoardViewMode = mode;
        settings.Normalize();
        using (CalendarBoardForm form = new CalendarBoardForm(settings, delegate { return fixture; }))
        {
            form.SetLayerScale(2.0f);
            form.Size = new Size(settings.SpecBoardWidth * 2, settings.SpecBoardHeight * 2);
            form.snapshot = fixture.Clone();
            form.viewMode = mode;
            form.focusedDayLocal = FixtureToday;
            form.focusedMonthLocal = new DateTime(FixtureToday.Year, FixtureToday.Month, 1);
            form.selectedDayLocal = FixtureToday;
            // Pin the clock: the now-marker position and the auto-framed hour range would otherwise
            // differ every time the samples are regenerated.
            form.nowOverrideLocal = FixtureToday.AddHours(11).AddMinutes(20);
            using (Bitmap bitmap = new Bitmap(form.Width, form.Height, PixelFormat.Format32bppPArgb))
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                g.Clear(DesignTokens.Colors.AppBackground);
                form.DrawBoard(g);
                // Copy the hit rectangles into locals before touching their members: they are
                // fields of a Form (a marshal-by-ref class), and reading a member through the
                // instance is what CS1690 warns about.
                Rectangle refreshHit = form.refreshBounds;
                Rectangle closeHit = form.closeBounds;
                if (refreshHit.IsEmpty || closeHit.IsEmpty ||
                    refreshHit.IntersectsWith(closeHit) || closeHit.Right > form.Width)
                {
                    throw new InvalidOperationException("Calendar footer action bounds overlap or escape the board.");
                }

                Rectangle timelineTab = form.timelineTabBounds;
                Rectangle monthTab = form.monthTabBounds;
                Rectangle previous = form.previousBounds;
                Rectangle next = form.nextBounds;
                Rectangle todayHit = form.todayBounds;
                if (timelineTab.IsEmpty || monthTab.IsEmpty ||
                    timelineTab.IntersectsWith(monthTab) ||
                    monthTab.Right > previous.Left ||
                    previous.Right > next.Left ||
                    next.Right > todayHit.Left)
                {
                    throw new InvalidOperationException("Calendar header controls overlap or run out of order.");
                }

                Rectangle firstCell = form.dayCellBounds[0];
                Rectangle lastCell = form.dayCellBounds[41];
                if (mode == CalendarBoardViewMode.Month && fixture.AnySourceConfigured &&
                    (firstCell.IsEmpty || lastCell.IsEmpty || lastCell.Bottom > form.Height))
                {
                    throw new InvalidOperationException("Month grid must map all 42 day cells inside the board.");
                }

                string path = Path.Combine(outputDir, fileName);
                bitmap.Save(path, ImageFormat.Png);
                Console.WriteLine("Calendar board -> " + path + " (" + form.Width + "x" + form.Height + ")");
            }
        }
    }

    // A fixed Thursday so the month grid, the weekday header and the "今天" ring never depend on
    // the wall clock of whoever regenerates the samples.
    private static readonly DateTime FixtureToday = new DateTime(2026, 9, 17);

    private static CalendarBoardSnapshot CreateLoadedFixture()
    {
        CalendarBoardSnapshot snapshot = CalendarBoardSnapshot.CreateEmpty();
        snapshot.WindowStartLocal = FixtureToday.AddDays(-CalendarBoardSnapshot.WindowPastDays);
        snapshot.WindowEndLocal = FixtureToday.AddDays(CalendarBoardSnapshot.WindowFutureDays);
        snapshot.UpdatedKnown = true;
        snapshot.UpdatedLocal = FixtureToday.AddHours(9).AddMinutes(41);

        CalendarBoardSourceState google = snapshot.GetSource(CalendarSourceKind.Google);
        google.Enabled = true;
        google.Configured = true;
        google.Available = true;
        google.EventCount = 6;
        google.FetchedKnown = true;
        google.FetchedLocal = snapshot.UpdatedLocal;

        CalendarBoardSourceState microsoft = snapshot.GetSource(CalendarSourceKind.Microsoft);
        microsoft.Enabled = true;
        microsoft.Configured = true;
        microsoft.Available = true;
        microsoft.EventCount = 3;
        microsoft.FetchedKnown = true;
        microsoft.FetchedLocal = snapshot.UpdatedLocal;

        AddExternal(snapshot, CalendarSourceKind.Google, "季度评审", "会议室 A", FixtureToday.AddHours(9), FixtureToday.AddHours(10).AddMinutes(30), false);
        AddExternal(snapshot, CalendarSourceKind.Microsoft, "架构同步", "Teams", FixtureToday.AddHours(10), FixtureToday.AddHours(11), false);
        AddExternal(snapshot, CalendarSourceKind.Google, "1:1", string.Empty, FixtureToday.AddHours(10).AddMinutes(30), FixtureToday.AddHours(11), false);
        AddExternal(snapshot, CalendarSourceKind.Google, "午餐", string.Empty, FixtureToday.AddHours(12), FixtureToday.AddHours(13), false);
        AddExternal(snapshot, CalendarSourceKind.Microsoft, "客户演示", "线上", FixtureToday.AddHours(15), FixtureToday.AddHours(16).AddMinutes(30), false);
        AddExternal(snapshot, CalendarSourceKind.Google, "健身", string.Empty, FixtureToday.AddHours(19), FixtureToday.AddHours(20), false);
        AddExternal(snapshot, CalendarSourceKind.Google, "团队建设日", string.Empty, FixtureToday, FixtureToday.AddDays(1), true);
        AddExternal(snapshot, CalendarSourceKind.Microsoft, "出差", string.Empty, FixtureToday.AddDays(3), FixtureToday.AddDays(5), true);
        AddExternal(snapshot, CalendarSourceKind.Google, "读书会", string.Empty, FixtureToday.AddDays(-2).AddHours(20), FixtureToday.AddDays(-2).AddHours(21), false);

        CalendarInternalAgendaInput input = new CalendarInternalAgendaInput
        {
            NightEnabled = true,
            NightStartMinutes = 22 * 60 + 30,
            NightEndMinutes = 7 * 60,
            GuardDisplayActive = true,
            GuardDisplayUntilLocal = FixtureToday.AddHours(14),
            GuardPowerModeActive = false,
            BatteryCarePauseActive = false
        };

        ResetSpeedBoardSnapshot quota = ResetSpeedBoardSnapshot.CreateEmpty();
        quota.QuotaKnown = true;
        quota.FiveHourRemainingPercent = 62;
        quota.FiveHourResetKnown = true;
        quota.FiveHourResetLocal = FixtureToday.AddHours(13).AddMinutes(20);
        quota.WeeklyRemainingPercent = 41;
        quota.WeeklyResetKnown = true;
        quota.WeeklyResetLocal = FixtureToday.AddDays(2).AddHours(4);

        CalendarInternalAgendaBuilder.Append(snapshot, input, quota, FixtureToday.AddHours(11).AddMinutes(20));
        return snapshot;
    }

    private static void AddExternal(
        CalendarBoardSnapshot snapshot,
        CalendarSourceKind source,
        string title,
        string location,
        DateTime start,
        DateTime end,
        bool allDay)
    {
        snapshot.Events.Add(new CalendarBoardEvent
        {
            Key = source.ToString() + "|" + title + "|" + start.Ticks,
            Kind = CalendarEventKind.External,
            Source = source,
            InternalKind = CalendarInternalKind.None,
            Title = title,
            Location = location,
            StartLocal = start,
            EndLocal = end,
            AllDay = allDay
        });
        snapshot.SortEvents();
    }
}
