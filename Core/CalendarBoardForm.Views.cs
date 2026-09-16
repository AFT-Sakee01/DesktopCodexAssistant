using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;

// The two views themselves. Both read the same snapshot and neither mutates it.
internal sealed partial class CalendarBoardForm
{
    private const int MonthRows = 6;
    private const int MonthColumns = 7;

    // ── Timeline ─────────────────────────────────────────────────────────

    private void DrawTimelineView(
        Graphics g,
        Rectangle body,
        Font headFont,
        Font bodyFont,
        Font bodyBold,
        Font smallFont,
        Font monoFont,
        Font monoSmall,
        DateTime nowLocal)
    {
        ClearDayCells();
        DateTime day = this.focusedDayLocal.Date;
        DateTime dayEnd = day.AddDays(1);
        List<CalendarBoardEvent> dayEvents = this.snapshot.EventsForDay(day);

        List<CalendarBoardEvent> allDay = new List<CalendarBoardEvent>();
        List<CalendarBoardEvent> timed = new List<CalendarBoardEvent>();
        List<CalendarBoardEvent> internalSpans = new List<CalendarBoardEvent>();
        List<CalendarBoardEvent> internalPoints = new List<CalendarBoardEvent>();
        for (int i = 0; i < dayEvents.Count; i++)
        {
            CalendarBoardEvent item = dayEvents[i];
            if (item.AllDay)
            {
                allDay.Add(item);
            }
            else if (item.PointInTime)
            {
                internalPoints.Add(item);
            }
            else if (item.Kind == CalendarEventKind.Internal)
            {
                internalSpans.Add(item);
            }
            else
            {
                timed.Add(item);
            }
        }

        int rowHeight = MeasureLineHeight(g, smallFont, S(5));
        Rectangle axisArea = body;
        if (allDay.Count > 0)
        {
            Rectangle band = new Rectangle(body.Left, body.Top, body.Width, rowHeight);
            DrawAllDayBand(g, band, allDay, smallFont);
            axisArea = new Rectangle(body.Left, band.Bottom + S(4), body.Width, Math.Max(1, body.Bottom - band.Bottom - S(4)));
        }

        int rulerWidth = (int)Math.Ceiling(g.MeasureString("00:00", monoSmall).Width) + S(7);
        int laneWidth = internalSpans.Count > 0 ? Math.Max(S(8), S(10)) : 0;
        int laneGap = laneWidth > 0 ? S(4) : 0;
        Rectangle ruler = new Rectangle(axisArea.Left, axisArea.Top, rulerWidth, axisArea.Height);
        Rectangle lane = new Rectangle(ruler.Right + S(2), axisArea.Top, laneWidth, axisArea.Height);
        int eventsLeft = lane.Right + laneGap;
        Rectangle events = new Rectangle(eventsLeft, axisArea.Top, Math.Max(1, axisArea.Right - eventsLeft), axisArea.Height);

        // The nightly band covers 22:30-07:00 on every single day. Letting it drive the axis would
        // pin every timeline to a full 00-24 view and squeeze the actual appointments into a few
        // pixels, so it is drawn as background context but excluded from the framing input.
        List<CalendarBoardEvent> framing = new List<CalendarBoardEvent>(timed);
        for (int i = 0; i < internalSpans.Count; i++)
        {
            if (internalSpans[i].InternalKind != CalendarInternalKind.Night)
            {
                framing.Add(internalSpans[i]);
            }
        }

        framing.AddRange(internalPoints);
        int startHour;
        int endHour;
        bool isToday = day == nowLocal.Date;
        ResolveTimelineRange(framing, day, isToday, nowLocal, out startHour, out endHour);
        double spanHours = Math.Max(1, endHour - startHour);

        DrawHourGrid(g, ruler, events, lane, startHour, endHour, monoSmall);

        for (int i = 0; i < internalSpans.Count; i++)
        {
            DrawInternalSpan(g, lane, internalSpans[i], day, dayEnd, startHour, spanHours);
        }

        List<CalendarBoardEvent> ordered = new List<CalendarBoardEvent>(timed);
        ordered.Sort(CalendarBoardSnapshot.CompareByStart);
        int[] columns;
        int[] counts;
        LayoutOverlapColumns(ordered, day, dayEnd, out columns, out counts);
        for (int i = 0; i < ordered.Count; i++)
        {
            DrawTimedEvent(
                g,
                events,
                ordered[i],
                day,
                dayEnd,
                startHour,
                spanHours,
                columns[i],
                counts[i],
                bodyBold,
                smallFont,
                monoSmall);
        }

        for (int i = 0; i < internalPoints.Count; i++)
        {
            DrawInternalPoint(g, events, internalPoints[i], day, startHour, spanHours, monoSmall, smallFont);
        }

        if (isToday)
        {
            DrawNowLine(g, ruler, events, nowLocal, day, startHour, spanHours, monoSmall);
        }

        if (timed.Count == 0 && allDay.Count == 0 && internalSpans.Count == 0 && internalPoints.Count == 0)
        {
            using (SolidBrush muted = new SolidBrush(DesignTokens.Colors.GlyphMuted))
            using (StringFormat centered = CreateFormat(StringAlignment.Center, StringTrimming.EllipsisCharacter))
            {
                g.DrawString("这一天没有日程", bodyFont, muted, events, centered);
            }
        }
    }

    private void DrawAllDayBand(Graphics g, Rectangle bounds, List<CalendarBoardEvent> allDay, Font smallFont)
    {
        int labelWidth = (int)Math.Ceiling(g.MeasureString("全天", smallFont).Width) + S(6);
        using (SolidBrush muted = new SolidBrush(DesignTokens.Colors.GlyphMuted))
        using (StringFormat near = CreateFormat(StringAlignment.Near, StringTrimming.None))
        {
            g.DrawString("全天", smallFont, muted, new Rectangle(bounds.Left, bounds.Top, labelWidth, bounds.Height), near);
        }

        int left = bounds.Left + labelWidth + S(3);
        int available = Math.Max(0, bounds.Right - left);
        if (available <= 0 || allDay.Count == 0)
        {
            return;
        }

        int gap = S(3);
        int chipWidth = Math.Max(S(24), (available - gap * (allDay.Count - 1)) / allDay.Count);
        for (int i = 0; i < allDay.Count && left < bounds.Right; i++)
        {
            int width = Math.Min(chipWidth, Math.Max(0, bounds.Right - left));
            DrawChip(g, new Rectangle(left, bounds.Top, width, bounds.Height), allDay[i], smallFont, true);
            left += width + gap;
        }
    }

    private void DrawHourGrid(
        Graphics g,
        Rectangle ruler,
        Rectangle events,
        Rectangle lane,
        int startHour,
        int endHour,
        Font monoSmall)
    {
        int hours = Math.Max(1, endHour - startHour);
        int labelHeight = MeasureLineHeight(g, monoSmall, S(2));
        // Choose an hour step that guarantees labels cannot collide at this physical height, rather
        // than assuming a fixed pixel spacing that a larger system font would overflow.
        int step = Math.Max(1, (int)Math.Ceiling(hours * (double)labelHeight / Math.Max(1, events.Height)));
        while (24 % step != 0 && step < 12)
        {
            step++;
        }

        using (Pen hairline = new Pen(DesignTokens.WithAlpha(DesignTokens.Colors.Border, 66), Math.Max(1.0f, this.LayerScale)))
        using (SolidBrush muted = new SolidBrush(DesignTokens.Colors.GlyphMuted))
        using (StringFormat far = CreateFormat(StringAlignment.Far, StringTrimming.None))
        {
            for (int hour = startHour; hour <= endHour; hour += step)
            {
                float y = ResolveY(events, hour - startHour, hours);
                g.DrawLine(hairline, lane.Width > 0 ? lane.Left : events.Left, y, events.Right, y);
                Rectangle label = new Rectangle(
                    ruler.Left,
                    (int)Math.Round(y) - labelHeight / 2,
                    Math.Max(0, ruler.Width - S(4)),
                    labelHeight);
                if (label.Top >= ruler.Top - labelHeight && label.Bottom <= ruler.Bottom + labelHeight)
                {
                    g.DrawString(
                        (hour % 24).ToString("00", CultureInfo.InvariantCulture) + ":00",
                        monoSmall,
                        muted,
                        label,
                        far);
                }
            }
        }
    }

    private static float ResolveY(Rectangle area, double hoursFromStart, int spanHours)
    {
        double ratio = hoursFromStart / Math.Max(1, spanHours);
        if (ratio < 0.0) ratio = 0.0;
        if (ratio > 1.0) ratio = 1.0;
        return (float)(area.Top + ratio * area.Height);
    }

    private void DrawInternalSpan(
        Graphics g,
        Rectangle lane,
        CalendarBoardEvent item,
        DateTime dayStart,
        DateTime dayEnd,
        int startHour,
        double spanHours)
    {
        if (lane.Width <= 0)
        {
            return;
        }

        double from = (Max(item.StartLocal, dayStart) - dayStart).TotalHours - startHour;
        double to = (Min(item.EndLocal, dayEnd) - dayStart).TotalHours - startHour;
        if (to <= 0.0 || from >= spanHours)
        {
            // Entirely outside the framed hours. Without this the clamp inside ResolveY would
            // collapse the band onto the axis edge and paint a stub that means nothing.
            return;
        }

        float top = ResolveY(lane, from, (int)spanHours);
        float bottom = ResolveY(lane, to, (int)spanHours);
        if (bottom - top < 2.0f)
        {
            bottom = top + 2.0f;
        }

        RectangleF bar = new RectangleF(lane.Left, top, Math.Max(2.0f, lane.Width - S(2)), bottom - top);
        using (GraphicsPath path = RoundedRectangle(bar, Math.Max(1.0f, bar.Width / 2.0f)))
        using (SolidBrush fill = new SolidBrush(DesignTokens.WithAlpha(ResolveInternalColor(item.InternalKind), 150)))
        {
            g.FillPath(fill, path);
        }
    }

    private void DrawTimedEvent(
        Graphics g,
        Rectangle events,
        CalendarBoardEvent item,
        DateTime dayStart,
        DateTime dayEnd,
        int startHour,
        double spanHours,
        int column,
        int columnCount,
        Font bodyBold,
        Font smallFont,
        Font monoSmall)
    {
        double from = (Max(item.StartLocal, dayStart) - dayStart).TotalHours - startHour;
        double to = (Min(item.EndLocal, dayEnd) - dayStart).TotalHours - startHour;
        float top = ResolveY(events, from, (int)spanHours);
        float bottom = ResolveY(events, to, (int)spanHours);
        int minimumHeight = MeasureLineHeight(g, smallFont, S(2));
        if (bottom - top < minimumHeight)
        {
            bottom = top + minimumHeight;
        }

        int columnWidth = Math.Max(S(20), events.Width / Math.Max(1, columnCount));
        int left = events.Left + column * columnWidth;
        int width = Math.Max(S(16), Math.Min(columnWidth - S(2), events.Right - left));
        RectangleF block = new RectangleF(left, top, width, Math.Max(1.0f, bottom - top));
        Color accent = ResolveEventColor(item);

        using (GraphicsPath path = RoundedRectangle(block, Math.Max(2.0f, S(4))))
        using (SolidBrush fill = new SolidBrush(DesignTokens.WithAlpha(accent, 54)))
        using (Pen border = new Pen(DesignTokens.WithAlpha(accent, 190), Math.Max(1.0f, this.LayerScale)))
        {
            g.FillPath(fill, path);
            g.DrawPath(border, path);
        }

        using (SolidBrush cap = new SolidBrush(DesignTokens.WithAlpha(accent, 232)))
        {
            g.FillRectangle(cap, block.Left + 1.0f, block.Top + 1.0f, Math.Max(2.0f, S(2)), Math.Max(2.0f, block.Height - 2.0f));
        }

        int textLeft = (int)block.Left + Math.Max(3, S(5));
        int textWidth = (int)block.Width - (textLeft - (int)block.Left) - S(3);
        if (textWidth <= S(12))
        {
            return;
        }

        // A one-hour block on a 24-hour axis is barely taller than one line of the bold body font.
        // Measure first and drop to the small font rather than silently printing nothing: a block
        // with no title is unreadable, while a smaller title still answers "what is this".
        Font resolvedTitleFont = bodyBold;
        int titleHeight = MeasureLineHeight(g, bodyBold, S(1));
        if (block.Top + S(1) + titleHeight > block.Bottom)
        {
            resolvedTitleFont = smallFont;
            titleHeight = MeasureLineHeight(g, smallFont, 0);
        }

        int timeHeight = MeasureLineHeight(g, monoSmall, S(1));
        using (SolidBrush titleBrush = new SolidBrush(DesignTokens.Colors.TextStrong))
        using (SolidBrush timeBrush = new SolidBrush(DesignTokens.Colors.TextMuted))
        using (StringFormat near = CreateFormat(StringAlignment.Near, StringTrimming.EllipsisCharacter))
        {
            Rectangle titleRect = new Rectangle(textLeft, (int)block.Top + S(1), textWidth, titleHeight);
            if (titleRect.Bottom <= block.Bottom)
            {
                g.DrawString(item.Title, resolvedTitleFont, titleBrush, titleRect, near);
            }

            Rectangle timeRect = new Rectangle(textLeft, titleRect.Bottom, textWidth, timeHeight);
            if (timeRect.Bottom <= block.Bottom)
            {
                // Pure ASCII in a mono run: mixing CJK and Latin in one DrawString floats the CJK
                // glyphs off the baseline, a defect this app has already been bitten by.
                g.DrawString(
                    item.StartLocal.ToString("HH:mm", CultureInfo.InvariantCulture) + "-" +
                        item.EndLocal.ToString("HH:mm", CultureInfo.InvariantCulture),
                    monoSmall,
                    timeBrush,
                    timeRect,
                    near);
            }

            Rectangle locationRect = new Rectangle(textLeft, timeRect.Bottom, textWidth, titleHeight);
            if (item.Location.Length > 0 && locationRect.Bottom <= block.Bottom)
            {
                g.DrawString(item.Location, smallFont, timeBrush, locationRect, near);
            }
        }
    }

    private void DrawInternalPoint(
        Graphics g,
        Rectangle events,
        CalendarBoardEvent item,
        DateTime dayStart,
        int startHour,
        double spanHours,
        Font monoSmall,
        Font smallFont)
    {
        double at = (item.StartLocal - dayStart).TotalHours - startHour;
        if (at < 0.0 || at > spanHours)
        {
            return;
        }

        float y = ResolveY(events, at, (int)spanHours);
        Color accent = ResolveInternalColor(item.InternalKind);
        using (Pen pen = new Pen(DesignTokens.WithAlpha(accent, 200), Math.Max(1.0f, this.LayerScale)))
        {
            pen.DashStyle = DashStyle.Dash;
            g.DrawLine(pen, events.Left, y, events.Right, y);
        }

        string label = item.Title + (item.Location.Length > 0 ? " " + item.Location : string.Empty);
        int labelHeight = MeasureLineHeight(g, smallFont, S(2));
        int labelWidth = Math.Min(events.Width, (int)Math.Ceiling(g.MeasureString(label, smallFont).Width) + S(8));
        Rectangle labelRect = new Rectangle(
            events.Right - labelWidth,
            (int)Math.Round(y) - labelHeight,
            labelWidth,
            labelHeight);
        using (GraphicsPath path = RoundedRectangle(labelRect, Math.Max(2.0f, S(3))))
        using (SolidBrush fill = new SolidBrush(DesignTokens.WithAlpha(DesignTokens.Colors.AppBackground, 226)))
        using (SolidBrush text = new SolidBrush(DesignTokens.WithAlpha(accent, 236)))
        using (StringFormat centered = CreateFormat(StringAlignment.Center, StringTrimming.EllipsisCharacter))
        {
            g.FillPath(fill, path);
            g.DrawString(label, smallFont, text, labelRect, centered);
        }
    }

    private void DrawNowLine(
        Graphics g,
        Rectangle ruler,
        Rectangle events,
        DateTime nowLocal,
        DateTime dayStart,
        int startHour,
        double spanHours,
        Font monoSmall)
    {
        double at = (nowLocal - dayStart).TotalHours - startHour;
        if (at < 0.0 || at > spanHours)
        {
            return;
        }

        float y = ResolveY(events, at, (int)spanHours);
        using (Pen pen = new Pen(DesignTokens.WithAlpha(DesignTokens.Colors.Danger, 226), Math.Max(1.0f, this.LayerScale * 1.4f)))
        using (SolidBrush dot = new SolidBrush(DesignTokens.WithAlpha(DesignTokens.Colors.Danger, 240)))
        {
            g.DrawLine(pen, events.Left, y, events.Right, y);
            float size = Math.Max(3.0f, S(4));
            g.FillEllipse(dot, events.Left - size / 2.0f, y - size / 2.0f, size, size);
        }
    }

    // ── Month grid ───────────────────────────────────────────────────────

    private void DrawMonthView(
        Graphics g,
        Rectangle body,
        Font headFont,
        Font bodyFont,
        Font smallFont,
        Font monoSmall,
        DateTime nowLocal)
    {
        DayOfWeek weekStart = this.CurrentSettings.CalendarWeekStartsMonday ? DayOfWeek.Monday : DayOfWeek.Sunday;
        int headerHeight = MeasureLineHeight(g, smallFont, S(4));
        int summaryHeight = MeasureLineHeight(g, smallFont, S(5));
        Rectangle weekdayRow = new Rectangle(body.Left, body.Top, body.Width, headerHeight);
        Rectangle summaryRow = new Rectangle(body.Left, body.Bottom - summaryHeight, body.Width, summaryHeight);
        Rectangle grid = new Rectangle(
            body.Left,
            weekdayRow.Bottom + S(2),
            body.Width,
            Math.Max(1, summaryRow.Top - S(3) - (weekdayRow.Bottom + S(2))));

        DrawWeekdayHeader(g, weekdayRow, weekStart, smallFont);

        DateTime first = RecurrenceExpander.StartOfWeek(this.focusedMonthLocal, weekStart);
        DateTime today = nowLocal.Date;
        int numberHeight = MeasureLineHeight(g, bodyFont, S(2));
        int chipHeight = MeasureLineHeight(g, smallFont, S(2));

        for (int row = 0; row < MonthRows; row++)
        {
            int cellTop = grid.Top + (int)((long)grid.Height * row / MonthRows);
            int cellBottom = grid.Top + (int)((long)grid.Height * (row + 1) / MonthRows);
            for (int col = 0; col < MonthColumns; col++)
            {
                int cellLeft = grid.Left + (int)((long)grid.Width * col / MonthColumns);
                int cellRight = grid.Left + (int)((long)grid.Width * (col + 1) / MonthColumns);
                int index = row * MonthColumns + col;
                DateTime date = first.AddDays(index);
                Rectangle cell = new Rectangle(cellLeft, cellTop, Math.Max(1, cellRight - cellLeft - S(2)), Math.Max(1, cellBottom - cellTop - S(2)));
                this.dayCellBounds[index] = cell;
                this.dayCellDates[index] = date;
                DrawMonthCell(g, cell, date, today, numberHeight, chipHeight, bodyFont, smallFont, monoSmall);
            }
        }

        DrawMonthSummary(g, summaryRow, smallFont, bodyFont);
    }

    private void DrawWeekdayHeader(Graphics g, Rectangle bounds, DayOfWeek weekStart, Font smallFont)
    {
        using (SolidBrush muted = new SolidBrush(DesignTokens.Colors.GlyphMuted))
        using (StringFormat centered = CreateFormat(StringAlignment.Center, StringTrimming.None))
        {
            for (int col = 0; col < MonthColumns; col++)
            {
                int left = bounds.Left + (int)((long)bounds.Width * col / MonthColumns);
                int right = bounds.Left + (int)((long)bounds.Width * (col + 1) / MonthColumns);
                int dayIndex = ((int)weekStart + col) % 7;
                g.DrawString(
                    WeekdayShortNames[dayIndex],
                    smallFont,
                    muted,
                    new Rectangle(left, bounds.Top, Math.Max(1, right - left), bounds.Height),
                    centered);
            }
        }
    }

    private void DrawMonthCell(
        Graphics g,
        Rectangle cell,
        DateTime date,
        DateTime today,
        int numberHeight,
        int chipHeight,
        Font bodyFont,
        Font smallFont,
        Font monoSmall)
    {
        bool inMonth = date.Month == this.focusedMonthLocal.Month && date.Year == this.focusedMonthLocal.Year;
        bool isToday = date == today;
        bool selected = date == this.selectedDayLocal.Date;

        using (GraphicsPath path = RoundedRectangle(cell, Math.Max(2, S(4))))
        using (SolidBrush fill = new SolidBrush(selected
            ? DesignTokens.WithAlpha(BoardAccent, 46)
            : DesignTokens.White(inMonth ? 10 : 4)))
        {
            g.FillPath(fill, path);
            if (isToday || selected)
            {
                using (Pen border = new Pen(
                    DesignTokens.WithAlpha(isToday ? DesignTokens.Colors.Danger : BoardAccent, 214),
                    Math.Max(1.0f, this.LayerScale)))
                {
                    g.DrawPath(border, path);
                }
            }
        }

        int padX = Math.Max(2, S(4));
        Rectangle numberRect = new Rectangle(cell.Left + padX, cell.Top + S(1), Math.Max(1, cell.Width - padX * 2), numberHeight);
        using (SolidBrush numberBrush = new SolidBrush(inMonth
            ? (isToday ? DesignTokens.Colors.Danger : DesignTokens.Colors.Text)
            : DesignTokens.WithAlpha(DesignTokens.Colors.GlyphMuted, 150)))
        using (StringFormat near = CreateFormat(StringAlignment.Near, StringTrimming.None))
        {
            g.DrawString(date.Day.ToString(CultureInfo.InvariantCulture), bodyFont, numberBrush, numberRect, near);
        }

        List<CalendarBoardEvent> dayEvents = this.snapshot.EventsForDay(date);
        List<CalendarBoardEvent> external = new List<CalendarBoardEvent>();
        List<CalendarBoardEvent> internals = new List<CalendarBoardEvent>();
        for (int i = 0; i < dayEvents.Count; i++)
        {
            if (dayEvents[i].Kind == CalendarEventKind.External)
            {
                external.Add(dayEvents[i]);
            }
            // The nightly band repeats on every single day; a dot on all of them carries no
            // information, so the month grid deliberately drops that one internal kind.
            else if (dayEvents[i].InternalKind != CalendarInternalKind.Night)
            {
                internals.Add(dayEvents[i]);
            }
        }

        int dotsHeight = internals.Count > 0 ? Math.Max(3, S(5)) : 0;
        int chipsTop = numberRect.Bottom + S(1);
        int chipsBottom = cell.Bottom - S(2) - dotsHeight;
        int maxChips = Math.Max(0, (chipsBottom - chipsTop) / Math.Max(1, chipHeight));

        // A cell with room for exactly one row and more than one event would spend that row on the
        // "+N" marker and show no event at all, so it falls through to the count instead.
        bool chipsFit = this.ShowsMonthChips && maxChips > 0 && external.Count > 0 &&
            (maxChips > 1 || external.Count == 1);
        if (chipsFit)
        {
            int shown = Math.Min(maxChips, external.Count);
            // Reserve the last visible row for a "+N" marker instead of silently truncating.
            if (external.Count > maxChips)
            {
                shown = maxChips - 1;
            }

            int y = chipsTop;
            for (int i = 0; i < shown; i++)
            {
                DrawChip(
                    g,
                    new Rectangle(cell.Left + padX, y, Math.Max(1, cell.Width - padX * 2), chipHeight),
                    external[i],
                    smallFont,
                    false);
                y += chipHeight;
            }

            if (external.Count > shown)
            {
                using (SolidBrush muted = new SolidBrush(DesignTokens.Colors.GlyphMuted))
                using (StringFormat near = CreateFormat(StringAlignment.Near, StringTrimming.None))
                {
                    g.DrawString(
                        "+" + (external.Count - shown).ToString(CultureInfo.InvariantCulture),
                        smallFont,
                        muted,
                        new Rectangle(cell.Left + padX, y, Math.Max(1, cell.Width - padX * 2), chipHeight),
                        near);
                }
            }
        }
        else if (external.Count > 0)
        {
            using (SolidBrush muted = new SolidBrush(DesignTokens.Colors.TextMuted))
            using (StringFormat centered = CreateFormat(StringAlignment.Center, StringTrimming.None))
            {
                g.DrawString(
                    external.Count.ToString(CultureInfo.InvariantCulture),
                    monoSmall,
                    muted,
                    new Rectangle(cell.Left, chipsTop, cell.Width, Math.Max(1, chipsBottom - chipsTop)),
                    centered);
            }
        }

        if (internals.Count == 0)
        {
            return;
        }

        float dot = Math.Max(2.5f, S(3));
        float dotX = cell.Left + padX;
        float dotY = cell.Bottom - S(2) - dot;
        for (int i = 0; i < internals.Count && dotX + dot < cell.Right - padX; i++)
        {
            using (SolidBrush brush = new SolidBrush(DesignTokens.WithAlpha(ResolveInternalColor(internals[i].InternalKind), 226)))
            {
                g.FillEllipse(brush, dotX, dotY, dot, dot);
            }

            dotX += dot + Math.Max(1.5f, S(2));
        }
    }

    private void DrawMonthSummary(Graphics g, Rectangle bounds, Font smallFont, Font bodyFont)
    {
        List<CalendarBoardEvent> selected = this.snapshot.EventsForDay(this.selectedDayLocal.Date);
        System.Text.StringBuilder text = new System.Text.StringBuilder();
        text.Append(FormatDayTitle(this.selectedDayLocal.Date));
        if (selected.Count == 0)
        {
            text.Append(" · 无日程");
        }
        else
        {
            int external = 0;
            for (int i = 0; i < selected.Count; i++)
            {
                if (selected[i].Kind == CalendarEventKind.External) external++;
            }

            text.Append(" · ").Append(external.ToString(CultureInfo.InvariantCulture)).Append(" 项日程");
            for (int i = 0; i < selected.Count; i++)
            {
                if (selected[i].Kind != CalendarEventKind.External)
                {
                    continue;
                }

                text.Append("   ")
                    .Append(selected[i].AllDay
                        ? "全天"
                        : selected[i].StartLocal.ToString("HH:mm", CultureInfo.InvariantCulture))
                    .Append(' ')
                    .Append(selected[i].Title);
                if (i >= 2)
                {
                    break;
                }
            }
        }

        using (SolidBrush brush = new SolidBrush(DesignTokens.Colors.TextMuted))
        using (StringFormat near = CreateFormat(StringAlignment.Near, StringTrimming.EllipsisCharacter))
        {
            g.DrawString(text.ToString(), smallFont, brush, bounds, near);
        }
    }

    private void DrawChip(Graphics g, Rectangle bounds, CalendarBoardEvent item, Font smallFont, bool showTime)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        Color accent = ResolveEventColor(item);
        using (GraphicsPath path = RoundedRectangle(RectangleF.Inflate(bounds, -0.5f, -0.5f), Math.Max(1.5f, S(3))))
        using (SolidBrush fill = new SolidBrush(DesignTokens.WithAlpha(accent, 56)))
        {
            g.FillPath(fill, path);
        }

        using (SolidBrush cap = new SolidBrush(DesignTokens.WithAlpha(accent, 230)))
        {
            g.FillRectangle(cap, bounds.Left, bounds.Top + 1, Math.Max(1.5f, S(2)), Math.Max(1.0f, bounds.Height - 2));
        }

        int textLeft = bounds.Left + Math.Max(3, S(4));
        int textWidth = bounds.Right - textLeft - S(2);
        if (textWidth <= S(8))
        {
            return;
        }

        string label = showTime && !item.AllDay
            ? item.StartLocal.ToString("HH:mm", CultureInfo.InvariantCulture) + " " + item.Title
            : item.Title;
        using (SolidBrush brush = new SolidBrush(DesignTokens.Colors.Text))
        using (StringFormat near = CreateFormat(StringAlignment.Near, StringTrimming.EllipsisCharacter))
        {
            g.DrawString(label, smallFont, brush, new Rectangle(textLeft, bounds.Top, textWidth, bounds.Height), near);
        }
    }
}
