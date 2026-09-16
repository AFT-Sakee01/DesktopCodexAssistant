using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;

// Calendar board rendering, drawn in the same visual family as the other left-dock boards:
// AppBackground wash, DesignTokens.Border hairlines, UiFontCache pixel fonts on the
// S(13)/S(9.6)/S(9)/S(8) ladder, and a 3 logical-pixel rounded accent border.
//
// Both views share one header (segmented view switch, ‹ title ›, 今天) and one footer (刷新 / 关闭
// plus per-source state). Every row height comes from MeasureLineHeight on the real font and every
// region recomputes how much fits from its own rectangle — the root AGENTS.md rule that forbids
// hand-guessed pixel heights, which on this board decides how many chips a month cell can show.
internal sealed partial class CalendarBoardForm
{
    private static readonly Color BoardAccent = DesignTokens.Colors.CalendarAccent;
    private static readonly Color GoogleColor = Color.FromArgb(96, 186, 255);
    private static readonly Color MicrosoftColor = Color.FromArgb(255, 176, 92);

    // Below this logical width the month grid cannot carry event chips and falls back to counts.
    private const int MonthChipMinimumLogicalWidth = 470;
    // Timeline default span when the focused day carries nothing to frame.
    private const int DefaultTimelineStartHour = 8;
    private const int DefaultTimelineEndHour = 22;
    private const int MinimumTimelineSpanHours = 6;

    private bool ShowsMonthChips
    {
        get { return this.CurrentSettings != null && this.CurrentSettings.SpecBoardWidth >= MonthChipMinimumLogicalWidth; }
    }

    private static int MeasureLineHeight(Graphics g, Font font, int padding)
    {
        return Math.Max(1, (int)Math.Ceiling(g.MeasureString("Ag国", font, int.MaxValue, StringFormat.GenericTypographic).Height) + padding);
    }

    private static StringFormat CreateFormat(StringAlignment alignment, StringTrimming trimming)
    {
        StringFormat format = new StringFormat(StringFormat.GenericTypographic);
        format.Alignment = alignment;
        format.LineAlignment = StringAlignment.Center;
        format.Trimming = trimming;
        format.FormatFlags |= StringFormatFlags.NoWrap;
        return format;
    }

    internal static Color ResolveEventColor(CalendarBoardEvent item)
    {
        if (item == null)
        {
            return DesignTokens.Colors.GlyphMuted;
        }

        if (item.Kind == CalendarEventKind.Internal)
        {
            return ResolveInternalColor(item.InternalKind);
        }

        return item.Source == CalendarSourceKind.Microsoft ? MicrosoftColor : GoogleColor;
    }

    internal static Color ResolveInternalColor(CalendarInternalKind kind)
    {
        switch (kind)
        {
            case CalendarInternalKind.Night:
                return Color.FromArgb(118, 126, 168);
            case CalendarInternalKind.GuardDisplay:
            case CalendarInternalKind.GuardPowerMode:
                return DesignTokens.Colors.Warning;
            case CalendarInternalKind.BatteryCarePause:
                return DesignTokens.Colors.WarningDeep;
            case CalendarInternalKind.QuotaFiveHourReset:
                return DesignTokens.Colors.QuotaResetSkyBlue;
            case CalendarInternalKind.QuotaWeeklyReset:
                return DesignTokens.Colors.QuotaGood;
            case CalendarInternalKind.SpeedWindow:
                return DesignTokens.Colors.SpeedWindowCountdown;
            case CalendarInternalKind.ResetCreditExpiry:
                return DesignTokens.Colors.AccentAlt;
            default:
                return DesignTokens.Colors.GlyphMuted;
        }
    }

    private static readonly string[] WeekdayShortNames = { "日", "一", "二", "三", "四", "五", "六" };

    internal static string FormatDayTitle(DateTime day)
    {
        return day.ToString("M月d日", CultureInfo.InvariantCulture) + " 周" + WeekdayShortNames[(int)day.DayOfWeek];
    }

    internal static string FormatMonthTitle(DateTime month)
    {
        return month.Year.ToString(CultureInfo.InvariantCulture) + " 年 " +
            month.Month.ToString(CultureInfo.InvariantCulture) + " 月";
    }

    // Column packing for overlapping blocks: every event gets the leftmost column that is free at
    // its start, and each cluster of transitively overlapping events shares one column count so the
    // blocks divide the width evenly instead of each one guessing.
    internal static void LayoutOverlapColumns(
        List<CalendarBoardEvent> ordered,
        DateTime dayStart,
        DateTime dayEnd,
        out int[] columns,
        out int[] columnCounts)
    {
        int count = ordered == null ? 0 : ordered.Count;
        columns = new int[count];
        columnCounts = new int[count];
        if (count == 0)
        {
            return;
        }

        int clusterStart = 0;
        DateTime clusterEnd = DateTime.MinValue;
        List<DateTime> columnEnds = new List<DateTime>();
        for (int i = 0; i < count; i++)
        {
            DateTime start = Max(ordered[i].StartLocal, dayStart);
            DateTime end = Min(ordered[i].EndLocal, dayEnd);
            if (end <= start)
            {
                end = start;
            }

            if (i > 0 && start >= clusterEnd)
            {
                CloseCluster(columns, columnCounts, clusterStart, i, columnEnds.Count);
                clusterStart = i;
                columnEnds.Clear();
                clusterEnd = DateTime.MinValue;
            }

            int assigned = -1;
            for (int c = 0; c < columnEnds.Count; c++)
            {
                if (columnEnds[c] <= start)
                {
                    assigned = c;
                    columnEnds[c] = end;
                    break;
                }
            }

            if (assigned < 0)
            {
                assigned = columnEnds.Count;
                columnEnds.Add(end);
            }

            columns[i] = assigned;
            if (end > clusterEnd)
            {
                clusterEnd = end;
            }
        }

        CloseCluster(columns, columnCounts, clusterStart, count, columnEnds.Count);
    }

    private static void CloseCluster(int[] columns, int[] columnCounts, int from, int toExclusive, int width)
    {
        int resolved = Math.Max(1, width);
        for (int i = from; i < toExclusive; i++)
        {
            columnCounts[i] = resolved;
        }
    }

    private static DateTime Max(DateTime left, DateTime right)
    {
        return left > right ? left : right;
    }

    private static DateTime Min(DateTime left, DateTime right)
    {
        return left < right ? left : right;
    }

    // Frames the focused day around what it actually contains. An empty day keeps the fixed
    // 08:00-22:00 working band rather than stretching six pixels of nothing over 24 hours.
    internal static void ResolveTimelineRange(
        List<CalendarBoardEvent> dayEvents,
        DateTime dayStart,
        bool includeNow,
        DateTime nowLocal,
        out int startHour,
        out int endHour)
    {
        startHour = DefaultTimelineStartHour;
        endHour = DefaultTimelineEndHour;
        bool any = false;
        double earliest = 24.0;
        double latest = 0.0;
        for (int i = 0; dayEvents != null && i < dayEvents.Count; i++)
        {
            CalendarBoardEvent item = dayEvents[i];
            if (item.AllDay)
            {
                continue;
            }

            double from = (Max(item.StartLocal, dayStart) - dayStart).TotalHours;
            double to = (Min(item.EndLocal, dayStart.AddDays(1)) - dayStart).TotalHours;
            if (to < from)
            {
                to = from;
            }

            earliest = Math.Min(earliest, from);
            latest = Math.Max(latest, to);
            any = true;
        }

        if (includeNow)
        {
            double hour = (nowLocal - dayStart).TotalHours;
            if (hour >= 0.0 && hour <= 24.0)
            {
                earliest = Math.Min(earliest, hour);
                latest = Math.Max(latest, hour);
                any = true;
            }
        }

        if (!any)
        {
            return;
        }

        startHour = (int)Math.Floor(earliest) - 1;
        endHour = (int)Math.Ceiling(latest) + 1;
        if (startHour < 0) startHour = 0;
        if (endHour > 24) endHour = 24;
        if (endHour - startHour < MinimumTimelineSpanHours)
        {
            int deficit = MinimumTimelineSpanHours - (endHour - startHour);
            startHour = Math.Max(0, startHour - deficit / 2);
            endHour = Math.Min(24, startHour + MinimumTimelineSpanHours);
            startHour = Math.Max(0, endHour - MinimumTimelineSpanHours);
        }
    }

    protected override void DrawWindowContent(Graphics g)
    {
        DrawBoard(g);
    }

    private void DrawBoard(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.Bilinear;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        using (SolidBrush background = new SolidBrush(DesignTokens.WithAlpha(DesignTokens.Colors.AppBackground, 242)))
        {
            g.FillRectangle(background, 0, 0, this.Width, this.Height);
        }

        using (GraphicsPath shell = RoundedRectangle(new RectangleF(0.5f, 0.5f, this.Width - 1, this.Height - 1), Math.Max(3, S(10))))
        using (Pen border = new Pen(DesignTokens.WithAlpha(DesignTokens.Colors.Border, 104), Math.Max(1.0f, this.LayerScale)))
        {
            g.DrawPath(border, shell);
        }

        Font titleFont = this.fontCache.GetUi(S(13.0f), FontStyle.Bold);
        Font headFont = this.fontCache.GetUi(S(9.6f), FontStyle.Bold);
        Font bodyFont = this.fontCache.GetUi(S(9.0f), FontStyle.Regular);
        Font bodyBold = this.fontCache.GetUi(S(9.0f), FontStyle.Bold);
        Font smallFont = this.fontCache.GetUi(S(8.0f), FontStyle.Regular);
        Font monoFont = this.fontCache.GetMono(S(8.4f), FontStyle.Bold);
        Font monoSmall = this.fontCache.GetMono(S(7.6f), FontStyle.Bold);

        int pad = S(11);
        int headerHeight = MeasureLineHeight(g, titleFont, S(7));
        int footerHeight = MeasureLineHeight(g, smallFont, S(7));
        Rectangle content = new Rectangle(pad, pad, Math.Max(1, this.Width - pad * 2), Math.Max(1, this.Height - pad * 2));
        Rectangle header = new Rectangle(content.Left, content.Top, content.Width, headerHeight);
        Rectangle footer = new Rectangle(content.Left, Math.Max(header.Bottom, content.Bottom - footerHeight), content.Width, footerHeight);
        int bodyTop = header.Bottom + S(6);
        Rectangle body = new Rectangle(content.Left, bodyTop, content.Width, Math.Max(1, footer.Top - S(5) - bodyTop));

        DateTime nowLocal = ResolveNowLocal();
        DrawHeader(g, header, titleFont, headFont, smallFont);
        if (!this.snapshot.AnySourceConfigured && CountInternal(this.snapshot) == 0)
        {
            DrawUnlinkedState(g, body, headFont, bodyFont, smallFont);
        }
        else if (this.viewMode == CalendarBoardViewMode.Month)
        {
            DrawMonthView(g, body, headFont, bodyFont, smallFont, monoSmall, nowLocal);
        }
        else
        {
            DrawTimelineView(g, body, headFont, bodyFont, bodyBold, smallFont, monoFont, monoSmall, nowLocal);
        }

        DrawFooter(g, footer, smallFont);
        DrawAccentBorder(g);
    }

    private static int CountInternal(CalendarBoardSnapshot snapshot)
    {
        int count = 0;
        for (int i = 0; i < snapshot.Events.Count; i++)
        {
            if (snapshot.Events[i].Kind == CalendarEventKind.Internal)
            {
                count++;
            }
        }

        return count;
    }

    // ── Header ───────────────────────────────────────────────────────────

    private void DrawHeader(Graphics g, Rectangle bounds, Font titleFont, Font headFont, Font smallFont)
    {
        int segmentPad = S(9);
        int timelineWidth = (int)Math.Ceiling(g.MeasureString("时间轴", headFont).Width) + segmentPad * 2;
        int monthWidth = (int)Math.Ceiling(g.MeasureString("日历", headFont).Width) + segmentPad * 2;
        int switchHeight = Math.Min(bounds.Height, MeasureLineHeight(g, headFont, S(6)));
        int switchTop = bounds.Top + (bounds.Height - switchHeight) / 2;
        this.timelineTabBounds = new Rectangle(bounds.Left, switchTop, timelineWidth, switchHeight);
        this.monthTabBounds = new Rectangle(this.timelineTabBounds.Right, switchTop, monthWidth, switchHeight);

        using (GraphicsPath track = RoundedRectangle(
            new Rectangle(bounds.Left, switchTop, timelineWidth + monthWidth, switchHeight), Math.Max(2, S(5))))
        using (SolidBrush trackFill = new SolidBrush(DesignTokens.White(12)))
        using (Pen trackBorder = new Pen(DesignTokens.WithAlpha(DesignTokens.Colors.Border, 92), Math.Max(1.0f, this.LayerScale)))
        {
            g.FillPath(trackFill, track);
            g.DrawPath(trackBorder, track);
        }

        DrawSegment(g, this.timelineTabBounds, "时间轴", headFont, this.viewMode == CalendarBoardViewMode.Timeline);
        DrawSegment(g, this.monthTabBounds, "日历", headFont, this.viewMode == CalendarBoardViewMode.Month);

        int navWidth = Math.Max(S(18), (int)Math.Ceiling(g.MeasureString("‹", titleFont).Width) + S(8));
        int todayWidth = (int)Math.Ceiling(g.MeasureString("今天", smallFont).Width) + S(14);
        this.todayBounds = new Rectangle(bounds.Right - todayWidth, switchTop, todayWidth, switchHeight);
        this.nextBounds = new Rectangle(this.todayBounds.Left - S(5) - navWidth, bounds.Top, navWidth, bounds.Height);

        string title = this.viewMode == CalendarBoardViewMode.Month
            ? FormatMonthTitle(this.focusedMonthLocal)
            : FormatDayTitle(this.focusedDayLocal);
        int titleWidth = (int)Math.Ceiling(g.MeasureString(title, titleFont).Width) + S(6);
        int titleLeft = Math.Max(this.monthTabBounds.Right + S(10) + navWidth, this.nextBounds.Left - S(4) - titleWidth);
        this.previousBounds = new Rectangle(
            Math.Max(this.monthTabBounds.Right + S(6), titleLeft - navWidth - S(4)),
            bounds.Top,
            navWidth,
            bounds.Height);

        DrawNavGlyph(g, this.previousBounds, "‹", titleFont);
        DrawNavGlyph(g, this.nextBounds, "›", titleFont);
        DrawSegment(g, this.todayBounds, "今天", smallFont, false);

        Rectangle titleArea = new Rectangle(
            this.previousBounds.Right + S(3),
            bounds.Top,
            Math.Max(0, this.nextBounds.Left - S(3) - (this.previousBounds.Right + S(3))),
            bounds.Height);
        if (titleArea.Width <= 0)
        {
            return;
        }

        using (SolidBrush text = new SolidBrush(DesignTokens.Colors.TextStrong))
        using (StringFormat centered = CreateFormat(StringAlignment.Center, StringTrimming.EllipsisCharacter))
        {
            g.DrawString(title, titleFont, text, titleArea, centered);
        }
    }

    private void DrawSegment(Graphics g, Rectangle bounds, string text, Font font, bool active)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        using (GraphicsPath path = RoundedRectangle(RectangleF.Inflate(bounds, -1.0f, -1.0f), Math.Max(2, S(4))))
        using (SolidBrush fill = new SolidBrush(active
            ? DesignTokens.WithAlpha(BoardAccent, 62)
            : DesignTokens.WithAlpha(DesignTokens.Colors.Control, 150)))
        using (Pen border = new Pen(
            DesignTokens.WithAlpha(active ? BoardAccent : DesignTokens.Colors.Border, active ? 224 : 96),
            Math.Max(1.0f, this.LayerScale)))
        using (SolidBrush textBrush = new SolidBrush(active ? DesignTokens.Colors.TextStrong : DesignTokens.Colors.TextMuted))
        using (StringFormat centered = CreateFormat(StringAlignment.Center, StringTrimming.None))
        {
            g.FillPath(fill, path);
            g.DrawPath(border, path);
            g.DrawString(text, font, textBrush, bounds, centered);
        }
    }

    private void DrawNavGlyph(Graphics g, Rectangle bounds, string glyph, Font font)
    {
        using (SolidBrush brush = new SolidBrush(DesignTokens.Colors.TextMuted))
        using (StringFormat centered = CreateFormat(StringAlignment.Center, StringTrimming.None))
        {
            g.DrawString(glyph, font, brush, bounds, centered);
        }
    }

    // ── Unlinked state ───────────────────────────────────────────────────

    private void DrawUnlinkedState(Graphics g, Rectangle body, Font headFont, Font bodyFont, Font smallFont)
    {
        ClearDayCells();
        int line = MeasureLineHeight(g, bodyFont, S(6));
        int titleLine = MeasureLineHeight(g, headFont, S(6));
        int total = titleLine + line * 3 + S(8);
        int top = body.Top + Math.Max(0, (body.Height - total) / 2);

        using (SolidBrush strong = new SolidBrush(DesignTokens.Colors.TextStrong))
        using (SolidBrush muted = new SolidBrush(DesignTokens.Colors.GlyphMuted))
        using (StringFormat centered = CreateFormat(StringAlignment.Center, StringTrimming.EllipsisCharacter))
        {
            g.DrawString("尚未链接日历", headFont, strong, new Rectangle(body.Left, top, body.Width, titleLine), centered);
            top += titleLine + S(4);
            g.DrawString(
                "在设置 → 操作面板 → 日历看板中粘贴订阅链接",
                bodyFont,
                muted,
                new Rectangle(body.Left, top, body.Width, line),
                centered);
            top += line;
            g.DrawString(
                "Google 日历：设置 → 日历设置 → iCal 格式的私密地址",
                smallFont,
                muted,
                new Rectangle(body.Left, top, body.Width, line),
                centered);
            top += line;
            g.DrawString(
                "Outlook：日历 → 共享 → 发布日历 → ICS 链接",
                smallFont,
                muted,
                new Rectangle(body.Left, top, body.Width, line),
                centered);
        }
    }

    private void ClearDayCells()
    {
        for (int i = 0; i < this.dayCellBounds.Length; i++)
        {
            this.dayCellBounds[i] = Rectangle.Empty;
        }
    }

    // ── Footer ───────────────────────────────────────────────────────────

    private void DrawFooter(Graphics g, Rectangle bounds, Font smallFont)
    {
        int refreshWidth = (int)Math.Ceiling(g.MeasureString("刷新", smallFont).Width) + S(14);
        int closeWidth = (int)Math.Ceiling(g.MeasureString("关闭", smallFont).Width) + S(14);
        this.refreshBounds = new Rectangle(bounds.Left, bounds.Top, refreshWidth, bounds.Height);
        this.closeBounds = new Rectangle(this.refreshBounds.Right + S(4), bounds.Top, closeWidth, bounds.Height);
        DrawFooterAction(g, this.refreshBounds, "刷新", BoardAccent, smallFont);
        DrawFooterAction(g, this.closeBounds, "关闭", DesignTokens.Colors.Danger, smallFont);

        int detailLeft = this.closeBounds.Right + S(6);
        Rectangle details = new Rectangle(detailLeft, bounds.Top, Math.Max(0, bounds.Right - detailLeft), bounds.Height);
        if (details.Width <= S(40))
        {
            return;
        }

        using (SolidBrush muted = new SolidBrush(DesignTokens.Colors.GlyphMuted))
        using (StringFormat far = CreateFormat(StringAlignment.Far, StringTrimming.EllipsisCharacter))
        {
            g.DrawString(BuildFooterText(), smallFont, muted, details, far);
        }
    }

    private string BuildFooterText()
    {
        if (!string.IsNullOrEmpty(this.statusNotice))
        {
            return this.statusNotice;
        }

        List<string> parts = new List<string>();
        for (int i = 0; i < this.snapshot.Sources.Count; i++)
        {
            CalendarBoardSourceState source = this.snapshot.Sources[i];
            if (!source.Enabled)
            {
                continue;
            }

            if (!source.Configured)
            {
                parts.Add(source.DisplayName + " 未链接");
            }
            else if (!source.Available)
            {
                parts.Add(source.DisplayName + " " + source.UnavailableReason);
            }
            else
            {
                parts.Add(source.DisplayName + " " + source.EventCount.ToString(CultureInfo.InvariantCulture) +
                    (source.Degraded ? " · 部分重复规则降级" : string.Empty));
            }
        }

        if (parts.Count == 0)
        {
            parts.Add("未启用日历账户");
        }

        string text = string.Join(" · ", parts.ToArray());
        if (this.snapshot.UpdatedKnown)
        {
            text += " · " + this.snapshot.UpdatedLocal.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        return text;
    }

    private void DrawFooterAction(Graphics g, Rectangle bounds, string text, Color semanticColor, Font font)
    {
        using (GraphicsPath action = RoundedRectangle(RectangleF.Inflate(bounds, -1.0f, -1.0f), S(4)))
        using (SolidBrush fill = new SolidBrush(DesignTokens.WithAlpha(DesignTokens.Colors.Control, 220)))
        using (Pen border = new Pen(DesignTokens.WithAlpha(semanticColor, 170), Math.Max(1.0f, this.LayerScale)))
        using (SolidBrush textBrush = new SolidBrush(DesignTokens.Colors.Text))
        using (StringFormat centered = CreateFormat(StringAlignment.Center, StringTrimming.None))
        {
            g.FillPath(fill, action);
            g.DrawPath(border, action);
            g.DrawString(text, font, textBrush, bounds, centered);
        }
    }

    // Same 3 logical-pixel rounded inner stroke every other board carries.
    private void DrawAccentBorder(Graphics g)
    {
        float stroke = Math.Max(1.0f, EdgeDockTabForm.BoardAccentBorderLogicalThickness * Math.Max(0.1f, this.LayerScale));
        float inset = stroke / 2.0f;
        RectangleF bounds = new RectangleF(
            inset,
            inset,
            Math.Max(1.0f, this.Width - stroke - 1.0f),
            Math.Max(1.0f, this.Height - stroke - 1.0f));
        float radius = Math.Max(1.0f, DesignTokens.Radius.Panel * Math.Max(0.1f, this.LayerScale) - inset);
        using (GraphicsPath path = RoundedRectangle(bounds, radius))
        using (Pen pen = new Pen(DesignTokens.WithAlpha(BoardAccent, 238), stroke))
        {
            pen.LineJoin = LineJoin.Round;
            g.DrawPath(pen, path);
        }
    }

    internal static void RunSelfTest()
    {
        DateTime day = new DateTime(2026, 9, 17);
        List<CalendarBoardEvent> overlapping = new List<CalendarBoardEvent>
        {
            NewTimed(day.AddHours(9), day.AddHours(11)),
            NewTimed(day.AddHours(10), day.AddHours(12)),
            NewTimed(day.AddHours(10).AddMinutes(30), day.AddHours(11)),
            NewTimed(day.AddHours(14), day.AddHours(15))
        };
        int[] columns;
        int[] counts;
        LayoutOverlapColumns(overlapping, day, day.AddDays(1), out columns, out counts);
        if (columns[0] != 0 || columns[1] != 1 || columns[2] != 2 ||
            counts[0] != 3 || counts[1] != 3 || counts[2] != 3 ||
            columns[3] != 0 || counts[3] != 1)
        {
            throw new InvalidOperationException(
                "Calendar overlap packing self-test failed: columns " + string.Join(",", Array.ConvertAll(columns, delegate(int v) { return v.ToString(CultureInfo.InvariantCulture); })));
        }

        int startHour;
        int endHour;
        ResolveTimelineRange(new List<CalendarBoardEvent>(), day, false, day, out startHour, out endHour);
        if (startHour != DefaultTimelineStartHour || endHour != DefaultTimelineEndHour)
        {
            throw new InvalidOperationException("An empty day must keep the default working band.");
        }

        ResolveTimelineRange(
            new List<CalendarBoardEvent> { NewTimed(day.AddHours(13), day.AddHours(14)) },
            day,
            false,
            day,
            out startHour,
            out endHour);
        if (endHour - startHour < MinimumTimelineSpanHours || startHour > 12 || endHour < 15)
        {
            throw new InvalidOperationException(
                "A single short event must still be framed by a readable span: " + startHour + "-" + endHour);
        }

        ResolveTimelineRange(
            new List<CalendarBoardEvent> { NewTimed(day, day.AddHours(24)) },
            day,
            false,
            day,
            out startHour,
            out endHour);
        if (startHour != 0 || endHour != 24)
        {
            throw new InvalidOperationException("A full-day block must clamp the axis to 0-24.");
        }

        if (!string.Equals(FormatDayTitle(new DateTime(2026, 9, 17)), "9月17日 周四", StringComparison.Ordinal) ||
            !string.Equals(FormatMonthTitle(new DateTime(2026, 9, 1)), "2026 年 9 月", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Calendar header titles are malformed.");
        }

        if (ResolveInternalColor(CalendarInternalKind.Night) == ResolveInternalColor(CalendarInternalKind.SpeedWindow) ||
            ResolveEventColor(NewTimed(day, day.AddHours(1))) == MicrosoftColor)
        {
            throw new InvalidOperationException("Calendar entry colours must stay distinguishable per source.");
        }

        Console.WriteLine("Calendar layout: PASS overlap packing, axis framing, titles and source colours");
    }

    private static CalendarBoardEvent NewTimed(DateTime start, DateTime end)
    {
        return new CalendarBoardEvent
        {
            Key = start.Ticks.ToString(CultureInfo.InvariantCulture),
            Kind = CalendarEventKind.External,
            Source = CalendarSourceKind.Google,
            Title = "事件",
            StartLocal = start,
            EndLocal = end
        };
    }
}
