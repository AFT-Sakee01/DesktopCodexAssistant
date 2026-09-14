using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;

// ERRORS board rendering, drawn in the same visual family as the other left-dock boards:
// AppBackground wash, DesignTokens.Border hairlines, UiFontCache pixel fonts on the
// S(13)/S(9.6)/S(9)/S(8) readability ladder, and a 3 logical-pixel rounded accent border.
//
// Structure: one header (worst-state glyph, title, plain-language summary, severity tally), three
// stacked section cards (本程序状态 / 程序报错 / 系统报错) and one footer. Every row height comes
// from MeasureLineHeight on the real font and every card recomputes how many rows physically fit
// from its own rectangle, so a taller-than-expected font on the user's machine drops a row instead
// of overlapping the next card — the root AGENTS.md rule that forbids hand-guessed pixel heights.
internal sealed partial class ErrorsBoardForm
{
    // Below this logical width the source column and the code chip cannot both stay readable.
    private const int CompactMinimumLogicalWidth = 470;
    // The code chip is the first thing to go: it is the least important field on a narrow board.
    private const int CodeColumnMinimumLogicalWidth = 545;
    // Match the eighth dock role's danger accent without changing severity colors inside cards.
    private static readonly Color BoardAccent = DesignTokens.Colors.Danger;

    private bool IsCompactLayout
    {
        get { return this.CurrentSettings != null && this.CurrentSettings.SpecBoardWidth < CompactMinimumLogicalWidth; }
    }

    private bool ShowsCodeColumn
    {
        get { return this.CurrentSettings != null && this.CurrentSettings.SpecBoardWidth >= CodeColumnMinimumLogicalWidth; }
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

    private static Color ResolveSeverityColor(ErrorsBoardSeverity severity)
    {
        switch (severity)
        {
            case ErrorsBoardSeverity.Critical:
                return DesignTokens.Colors.Danger;
            case ErrorsBoardSeverity.Warning:
                return DesignTokens.Colors.Warning;
            case ErrorsBoardSeverity.Info:
                return DesignTokens.Colors.Badge;
            default:
                return DesignTokens.Colors.Success;
        }
    }

    private static Color ResolveMessageColor(ErrorsBoardEntry entry)
    {
        if (entry == null || entry.Acknowledged)
        {
            return DesignTokens.Colors.GlyphMuted;
        }

        switch (entry.Severity)
        {
            case ErrorsBoardSeverity.Critical:
                return DesignTokens.Colors.TextStrong;
            case ErrorsBoardSeverity.Warning:
                return DesignTokens.Colors.Text;
            default:
                return DesignTokens.Colors.TextMuted;
        }
    }

    // Pure ASCII in a mono column: "17:41" today, "09.13" for anything older. Keeping the column
    // single-script avoids the mixed CJK+Latin baseline float this app has already been bitten by.
    private static string FormatEntryTime(ErrorsBoardEntry entry, DateTime nowLocal)
    {
        if (entry == null || !entry.TimeKnown)
        {
            return "--:--";
        }

        if (entry.TimeLocal.Date == nowLocal.Date)
        {
            return entry.TimeLocal.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        return entry.TimeLocal.ToString("MM.dd", CultureInfo.InvariantCulture);
    }

    // Row budget split across the three cards: everyone is guaranteed one line (a fault row, the
    // all-clear line or the collector-unavailable line), then the remaining lines go round-robin to
    // whoever still has unshown entries. A section with six faults therefore grows at the expense of
    // a quiet one instead of every card being a fixed third.
    internal static int[] AllocateRowSlots(int budget, int[] demand)
    {
        if (demand == null || demand.Length == 0)
        {
            return new int[0];
        }

        int[] slots = new int[demand.Length];
        int remaining = Math.Max(0, budget);
        for (int i = 0; i < slots.Length && remaining > 0; i++)
        {
            slots[i] = 1;
            remaining--;
        }

        bool progressed = true;
        while (remaining > 0 && progressed)
        {
            progressed = false;
            for (int i = 0; i < slots.Length && remaining > 0; i++)
            {
                if (slots[i] < demand[i])
                {
                    slots[i]++;
                    remaining--;
                    progressed = true;
                }
            }
        }

        return slots;
    }

    // Card heights from the allocated slots, with the pixels integer division left over spread
    // across the cards instead of piling up as dead space under the last one.
    internal static int[] ResolveSectionHeights(int bodyHeight, int gap, int fixedPerSection, int rowHeight, int[] slots)
    {
        if (slots == null || slots.Length == 0)
        {
            return new int[0];
        }

        int[] heights = new int[slots.Length];
        int used = gap * (slots.Length - 1);
        for (int i = 0; i < slots.Length; i++)
        {
            heights[i] = fixedPerSection + Math.Max(0, slots[i]) * rowHeight;
            used += heights[i];
        }

        int leftover = bodyHeight - used;
        if (leftover > 0)
        {
            int share = leftover / slots.Length;
            for (int i = 0; i < slots.Length; i++)
            {
                heights[i] += share;
            }

            heights[0] += leftover - share * slots.Length;
        }

        return heights;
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
        Font sectionFont = this.fontCache.GetUi(S(9.6f), FontStyle.Bold);
        Font bodyFont = this.fontCache.GetUi(S(9.0f), FontStyle.Regular);
        Font bodyBold = this.fontCache.GetUi(S(9.0f), FontStyle.Bold);
        Font smallFont = this.fontCache.GetUi(S(8.0f), FontStyle.Regular);
        Font monoFont = this.fontCache.GetMono(S(8.8f), FontStyle.Bold);
        Font monoSmall = this.fontCache.GetMono(S(7.8f), FontStyle.Bold);

        int pad = S(11);
        int headerHeight = MeasureLineHeight(g, titleFont, S(7));
        int footerHeight = MeasureLineHeight(g, smallFont, S(7));
        Rectangle content = new Rectangle(pad, pad, Math.Max(1, this.Width - pad * 2), Math.Max(1, this.Height - pad * 2));
        Rectangle header = new Rectangle(content.Left, content.Top, content.Width, headerHeight);
        Rectangle footer = new Rectangle(content.Left, Math.Max(header.Bottom, content.Bottom - footerHeight), content.Width, footerHeight);
        int bodyTop = header.Bottom + S(6);
        Rectangle body = new Rectangle(content.Left, bodyTop, content.Width, Math.Max(1, footer.Top - S(5) - bodyTop));

        DateTime nowLocal = this.snapshot.UpdatedKnown ? this.snapshot.UpdatedLocal : DateTime.Now;
        DrawHeader(g, header, titleFont, smallFont, monoFont);
        DrawSections(g, body, sectionFont, bodyFont, bodyBold, smallFont, monoFont, monoSmall, nowLocal);
        DrawFooter(g, footer, smallFont);
        DrawAccentBorder(g);
    }

    private void DrawHeader(Graphics g, Rectangle bounds, Font titleFont, Font smallFont, Font monoFont)
    {
        ErrorsBoardSeverity worst = this.snapshot.WorstSeverity;
        Color markColor = ResolveSeverityColor(worst);
        int critical = this.snapshot.CountOf(ErrorsBoardSeverity.Critical);
        int warning = this.snapshot.CountOf(ErrorsBoardSeverity.Warning);
        int info = this.snapshot.CountOf(ErrorsBoardSeverity.Info);

        using (SolidBrush mark = new SolidBrush(markColor))
        using (SolidBrush text = new SolidBrush(DesignTokens.Colors.TextStrong))
        using (SolidBrush muted = new SolidBrush(DesignTokens.Colors.GlyphMuted))
        using (StringFormat near = CreateFormat(StringAlignment.Near, StringTrimming.EllipsisCharacter))
        {
            string glyph = worst >= ErrorsBoardSeverity.Warning ? "▲" : "●";
            float glyphWidth = g.MeasureString(glyph, titleFont).Width;
            g.DrawString(glyph, titleFont, mark, new RectangleF(bounds.Left, bounds.Top, glyphWidth + S(4), bounds.Height), near);

            float titleLeft = bounds.Left + glyphWidth + S(3);
            float titleWidth = g.MeasureString("ERRORS", titleFont).Width + S(8);
            g.DrawString("ERRORS", titleFont, text, new RectangleF(titleLeft, bounds.Top, titleWidth, bounds.Height), near);

            float pillRight = bounds.Right;
            pillRight = DrawCountPill(g, pillRight, bounds, DesignTokens.Colors.Badge, info, monoFont);
            pillRight = DrawCountPill(g, pillRight, bounds, DesignTokens.Colors.Warning, warning, monoFont);
            pillRight = DrawCountPill(g, pillRight, bounds, DesignTokens.Colors.Danger, critical, monoFont);

            float summaryLeft = titleLeft + titleWidth;
            RectangleF summary = new RectangleF(
                summaryLeft,
                bounds.Top,
                Math.Max(0.0f, pillRight - S(6) - summaryLeft),
                bounds.Height);
            if (summary.Width > S(40))
            {
                g.DrawString(BuildHeaderSummary(critical, warning), smallFont, muted, summary, near);
            }
        }
    }

    private string BuildHeaderSummary(int critical, int warning)
    {
        int unavailable = 0;
        foreach (var section in this.snapshot.Sections) if (!section.CollectorAvailable) unavailable++;
        if (unavailable > 0 && critical == 0 && warning == 0) return unavailable + " 个分区采集不完整";
        if (critical > 0)
        {
            return "需要处理 " + critical.ToString(CultureInfo.InvariantCulture) + " 项 · 观察 " +
                warning.ToString(CultureInfo.InvariantCulture) + " 项";
        }

        if (warning > 0)
        {
            return "无严重故障 · 观察 " + warning.ToString(CultureInfo.InvariantCulture) + " 项";
        }

        int info = this.snapshot.CountOf(ErrorsBoardSeverity.Info);
        if (info > 0) return "无严重故障 · 提示 " + info.ToString(CultureInfo.InvariantCulture) + " 项";

        return "最近 " + Math.Max(1, this.snapshot.WindowHours).ToString(CultureInfo.InvariantCulture) + " 小时未发现异常";
    }

    private float DrawCountPill(Graphics g, float right, Rectangle bounds, Color color, int count, Font monoFont)
    {
        string text = count.ToString(CultureInfo.InvariantCulture);
        float textWidth = g.MeasureString(text, monoFont).Width;
        float dot = Math.Max(3.0f, S(5));
        float width = dot + S(4) + textWidth + S(6);
        float left = right - width;
        using (SolidBrush dotBrush = new SolidBrush(count > 0 ? color : DesignTokens.WithAlpha(color, 76)))
        using (SolidBrush textBrush = new SolidBrush(count > 0 ? DesignTokens.Colors.Text : DesignTokens.Colors.GlyphMuted))
        using (StringFormat near = CreateFormat(StringAlignment.Near, StringTrimming.None))
        {
            g.FillEllipse(dotBrush, left, bounds.Top + bounds.Height / 2.0f - dot / 2.0f, dot, dot);
            g.DrawString(
                text,
                monoFont,
                textBrush,
                new RectangleF(left + dot + S(3), bounds.Top, textWidth + S(4), bounds.Height),
                near);
        }

        return left - S(3);
    }

    private void DrawSections(
        Graphics g,
        Rectangle body,
        Font sectionFont,
        Font bodyFont,
        Font bodyBold,
        Font smallFont,
        Font monoFont,
        Font monoSmall,
        DateTime nowLocal)
    {
        int count = this.snapshot.Sections.Count;
        if (count <= 0 || body.Height <= 0)
        {
            return;
        }

        int gap = S(7);
        int sectionHeaderHeight = MeasureLineHeight(g, sectionFont, S(6));
        int rowHeight = MeasureLineHeight(g, bodyFont, S(6));
        // Header band plus the card's own top/bottom padding; the rows themselves are measured again
        // from the finished card rectangle inside DrawSection.
        int fixedPerSection = sectionHeaderHeight + S(12);
        int fixedTotal = fixedPerSection * count + gap * (count - 1);
        int rowBudget = Math.Max(count, (body.Height - fixedTotal) / Math.Max(1, rowHeight));

        int[] demand = new int[count];
        for (int i = 0; i < count; i++)
        {
            ErrorsBoardSectionState section = this.snapshot.Sections[i];
            demand[i] = section == null ? 1 : Math.Max(1, section.Entries.Count);
        }

        int[] slots = AllocateRowSlots(rowBudget, demand);
        int[] heights = ResolveSectionHeights(body.Height, gap, fixedPerSection, rowHeight, slots);

        int y = body.Top;
        for (int i = 0; i < count; i++)
        {
            Rectangle card = new Rectangle(body.Left, y, body.Width, Math.Max(1, heights[i]));
            DrawSection(
                g,
                card,
                this.snapshot.Sections[i],
                sectionHeaderHeight,
                rowHeight,
                sectionFont,
                bodyFont,
                bodyBold,
                smallFont,
                monoFont,
                monoSmall,
                nowLocal);
            y = card.Bottom + gap;
        }
    }

    private void DrawSection(
        Graphics g,
        Rectangle bounds,
        ErrorsBoardSectionState section,
        int sectionHeaderHeight,
        int rowHeight,
        Font sectionFont,
        Font bodyFont,
        Font bodyBold,
        Font smallFont,
        Font monoFont,
        Font monoSmall,
        DateTime nowLocal)
    {
        if (section == null)
        {
            return;
        }

        ErrorsBoardSeverity worst = section.WorstSeverity;
        Color cap = ResolveSeverityColor(worst);

        using (GraphicsPath card = RoundedRectangle(bounds, Math.Max(2, S(6))))
        using (SolidBrush fill = new SolidBrush(DesignTokens.White(10)))
        using (Pen border = new Pen(DesignTokens.WithAlpha(DesignTokens.Colors.Border, 92), Math.Max(1.0f, this.LayerScale)))
        {
            g.FillPath(fill, card);
            g.DrawPath(border, card);
        }

        // Left severity cap: the card's state is readable from the edge of the eye before any text.
        RectangleF capRect = new RectangleF(
            bounds.Left + Math.Max(1.0f, this.LayerScale),
            bounds.Top + S(6),
            Math.Max(2.0f, S(3)),
            Math.Max(4.0f, bounds.Height - S(12)));
        using (GraphicsPath capPath = RoundedRectangle(capRect, capRect.Width / 2.0f))
        using (SolidBrush capBrush = new SolidBrush(DesignTokens.WithAlpha(cap, 232)))
        {
            g.FillPath(capBrush, capPath);
        }

        int padX = S(11);
        Rectangle header = new Rectangle(
            bounds.Left + padX,
            bounds.Top + S(2),
            Math.Max(1, bounds.Width - padX - S(9)),
            sectionHeaderHeight);
        int maxRows = Math.Max(0, (bounds.Bottom - S(4) - header.Bottom - S(4)) / Math.Max(1, rowHeight));
        int sectionIndex = (int)section.Kind;
        this.previousPageBounds[sectionIndex] = Rectangle.Empty;
        this.nextPageBounds[sectionIndex] = Rectangle.Empty;
        this.sectionPages[sectionIndex] = ClampPage(this.sectionPages[sectionIndex], section.Entries.Count, maxRows);
        DrawSectionHeader(g, header, section, sectionFont, smallFont, monoSmall, maxRows);

        using (Pen hairline = new Pen(DesignTokens.WithAlpha(DesignTokens.Colors.Border, 76), Math.Max(1.0f, this.LayerScale)))
        {
            g.DrawLine(hairline, header.Left, header.Bottom + S(1), header.Right, header.Bottom + S(1));
        }

        int rowsTop = header.Bottom + S(4);
        int rowsBottom = bounds.Bottom - S(4);
        if (maxRows <= 0)
        {
            return;
        }

        // A quiet section is one line inside a full-height card. Centring the drawn block keeps that
        // card from reading as "content stuck to the top of an empty box" while leaving a busy
        // section visually unchanged, since its slack is at most one row.
        int lines = ResolveDrawnLineCount(section, maxRows);
        rowsTop += Math.Max(0, ((rowsBottom - rowsTop) - lines * rowHeight) / 2);

        Rectangle rowArea = new Rectangle(header.Left, rowsTop, header.Width, rowHeight);
        if (!section.CollectorAvailable && section.Entries.Count == 0)
        {
            DrawStateRow(
                g,
                rowArea,
                DesignTokens.Colors.Warning,
                "采集未启用",
                string.IsNullOrEmpty(section.UnavailableReason) ? "未获得所需权限" : section.UnavailableReason,
                bodyBold,
                bodyFont);
            return;
        }

        if (section.Entries.Count == 0)
        {
            DrawStateRow(
                g,
                rowArea,
                DesignTokens.Colors.Success,
                "未检测到异常",
                "本轮检查 " + Math.Max(0, section.ChecksRun).ToString(CultureInfo.InvariantCulture) + " 项",
                bodyBold,
                bodyFont);
            return;
        }

        // Reserve pagination in the header, so even a card with only one row can expose every entry.
        int first = this.sectionPages[sectionIndex] * maxRows;
        int shown = Math.Min(maxRows, section.Entries.Count - first);
        for (int i = 0; i < shown; i++)
        {
            Rectangle row = new Rectangle(header.Left, rowsTop + i * rowHeight, header.Width, rowHeight);
            DrawEntryRow(g, row, section.Entries[first + i], i, bodyFont, bodyBold, monoFont, monoSmall, nowLocal);
        }
    }

    // How many lines the section will actually paint: the single state line for a clean or blocked
    // collector, otherwise the visible page of fault rows.
    internal static int ResolveDrawnLineCount(ErrorsBoardSectionState section, int maxRows)
    {
        if (section == null || maxRows <= 0)
        {
            return 0;
        }

        if (section.Entries.Count == 0)
        {
            return 1;
        }

        return Math.Min(maxRows, section.Entries.Count);
    }

    private void DrawSectionHeader(
        Graphics g,
        Rectangle bounds,
        ErrorsBoardSectionState section,
        Font sectionFont,
        Font smallFont,
        Font monoSmall,
        int pageSize)
    {
        using (SolidBrush text = new SolidBrush(DesignTokens.Colors.TextStrong))
        using (SolidBrush muted = new SolidBrush(DesignTokens.Colors.GlyphMuted))
        using (StringFormat near = CreateFormat(StringAlignment.Near, StringTrimming.EllipsisCharacter))
        using (StringFormat far = CreateFormat(StringAlignment.Far, StringTrimming.EllipsisCharacter))
        {
            string title = section.Title ?? string.Empty;
            float titleWidth = g.MeasureString(title, sectionFont).Width + S(7);
            g.DrawString(title, sectionFont, text, new RectangleF(bounds.Left, bounds.Top, titleWidth, bounds.Height), near);

            float pillRight = bounds.Left + titleWidth + S(2);
            int critical = section.CountOf(ErrorsBoardSeverity.Critical);
            int warning = section.CountOf(ErrorsBoardSeverity.Warning);
            if (critical > 0)
            {
                pillRight = DrawInlineCount(g, pillRight, bounds, DesignTokens.Colors.Danger, critical, monoSmall);
            }

            if (warning > 0)
            {
                pillRight = DrawInlineCount(g, pillRight, bounds, DesignTokens.Colors.Warning, warning, monoSmall);
            }

            int index = (int)section.Kind;
            if (pageSize > 0 && section.Entries.Count > pageSize)
            {
                int pageCount = (section.Entries.Count - 1) / pageSize + 1;
                string label = (this.sectionPages[index] + 1) + "/" + pageCount;
                int arrowWidth = (int)Math.Ceiling(g.MeasureString("›", smallFont).Width) + S(16);
                int labelWidth = (int)Math.Ceiling(g.MeasureString(label, smallFont).Width) + S(8);
                Rectangle next = new Rectangle(bounds.Right - arrowWidth, bounds.Top, arrowWidth, bounds.Height);
                Rectangle page = new Rectangle(next.Left - labelWidth, bounds.Top, labelWidth, bounds.Height);
                Rectangle previous = new Rectangle(page.Left - arrowWidth, bounds.Top, arrowWidth, bounds.Height);
                bool canPrevious = this.sectionPages[index] > 0;
                bool canNext = this.sectionPages[index] + 1 < pageCount;
                this.previousPageBounds[index] = previous;
                this.nextPageBounds[index] = next;
                DrawFooterAction(g, previous, "‹", canPrevious ? BoardAccent : DesignTokens.Colors.GlyphMuted, smallFont);
                DrawFooterAction(g, next, "›", canNext ? BoardAccent : DesignTokens.Colors.GlyphMuted, smallFont);
                using (StringFormat center = CreateFormat(StringAlignment.Center, StringTrimming.None))
                    g.DrawString(label, smallFont, muted, page, center);
                bounds.Width = Math.Max(0, previous.Left - S(4) - bounds.Left);
            }

            string source = section.SourceLabel ?? string.Empty;
            if (!section.CollectorAvailable && section.Entries.Count > 0)
                source = "采集不完整 · " + section.UnavailableReason;
            if (section.ScanKnown)
            {
                source += " · " + section.ScanLocal.ToString("HH:mm", CultureInfo.InvariantCulture);
            }

            RectangleF sourceRect = new RectangleF(
                pillRight + S(4),
                bounds.Top,
                Math.Max(0.0f, bounds.Right - pillRight - S(4)),
                bounds.Height);
            if (sourceRect.Width > S(30))
            {
                g.DrawString(source, smallFont, muted, sourceRect, far);
            }
        }
    }

    // Left-to-right counterpart of the header pills, used inside a section header where the count
    // must sit immediately after the title rather than against the right edge.
    private float DrawInlineCount(Graphics g, float left, Rectangle bounds, Color color, int count, Font monoSmall)
    {
        string text = count.ToString(CultureInfo.InvariantCulture);
        float textWidth = g.MeasureString(text, monoSmall).Width;
        float dot = Math.Max(3.0f, S(4.6f));
        using (SolidBrush dotBrush = new SolidBrush(color))
        using (SolidBrush textBrush = new SolidBrush(DesignTokens.Colors.TextMuted))
        using (StringFormat near = CreateFormat(StringAlignment.Near, StringTrimming.None))
        {
            g.FillEllipse(dotBrush, left, bounds.Top + bounds.Height / 2.0f - dot / 2.0f, dot, dot);
            g.DrawString(
                text,
                monoSmall,
                textBrush,
                new RectangleF(left + dot + S(2), bounds.Top, textWidth + S(4), bounds.Height),
                near);
        }

        return left + dot + S(2) + textWidth + S(6);
    }

    // One fault line: severity dot, mono time column, source, message, optional repeat badge and
    // code chip. Columns are measured, never assumed, and the message takes whatever is left.
    private void DrawEntryRow(
        Graphics g,
        Rectangle bounds,
        ErrorsBoardEntry entry,
        int index,
        Font bodyFont,
        Font bodyBold,
        Font monoFont,
        Font monoSmall,
        DateTime nowLocal)
    {
        if (entry == null)
        {
            return;
        }

        if ((index & 1) == 1)
        {
            using (GraphicsPath zebra = RoundedRectangle(
                new RectangleF(bounds.Left, bounds.Top, bounds.Width, bounds.Height), Math.Max(1.5f, S(3))))
            using (SolidBrush zebraBrush = new SolidBrush(DesignTokens.White(8)))
            {
                g.FillPath(zebraBrush, zebra);
            }
        }

        Color severity = ResolveSeverityColor(entry.Severity);
        float dot = Math.Max(3.0f, S(5));
        float centerY = bounds.Top + bounds.Height / 2.0f;
        float dotLeft = bounds.Left + S(4);
        if (entry.Severity == ErrorsBoardSeverity.Critical && !entry.Acknowledged)
        {
            // Unacknowledged critical rows get a halo so they stay findable when the list is long.
            using (SolidBrush halo = new SolidBrush(DesignTokens.WithAlpha(severity, 58)))
            {
                float haloSize = dot * 2.1f;
                g.FillEllipse(halo, dotLeft - (haloSize - dot) / 2.0f, centerY - haloSize / 2.0f, haloSize, haloSize);
            }
        }

        using (SolidBrush dotBrush = new SolidBrush(entry.Acknowledged ? DesignTokens.WithAlpha(severity, 120) : severity))
        {
            g.FillEllipse(dotBrush, dotLeft, centerY - dot / 2.0f, dot, dot);
        }

        int left = (int)Math.Round(dotLeft + dot + S(6));
        int right = bounds.Right - S(3);

        using (SolidBrush muted = new SolidBrush(DesignTokens.Colors.GlyphMuted))
        using (SolidBrush source = new SolidBrush(entry.Acknowledged ? DesignTokens.Colors.GlyphMuted : DesignTokens.Colors.TextMuted))
        using (SolidBrush message = new SolidBrush(ResolveMessageColor(entry)))
        using (StringFormat near = CreateFormat(StringAlignment.Near, StringTrimming.EllipsisCharacter))
        using (StringFormat far = CreateFormat(StringAlignment.Far, StringTrimming.None))
        {
            int timeWidth = (int)Math.Ceiling(g.MeasureString("88.88", monoFont).Width) + S(5);
            g.DrawString(
                FormatEntryTime(entry, nowLocal),
                monoFont,
                muted,
                new Rectangle(left, bounds.Top, timeWidth, bounds.Height),
                near);
            left += timeWidth + S(4);

            if (this.ShowsCodeColumn && !string.IsNullOrEmpty(entry.Code))
            {
                int chipWidth = (int)Math.Ceiling(g.MeasureString(entry.Code, monoSmall).Width) + S(11);
                Rectangle chip = new Rectangle(
                    right - chipWidth,
                    bounds.Top + S(3),
                    chipWidth,
                    Math.Max(4, bounds.Height - S(6)));
                DrawCodeChip(g, chip, entry.Code, monoSmall, severity, entry.Acknowledged);
                right = chip.Left - S(6);
            }

            if (entry.Repeats > 1)
            {
                string repeats = "×" + entry.Repeats.ToString(CultureInfo.InvariantCulture);
                int repeatWidth = (int)Math.Ceiling(g.MeasureString(repeats, monoSmall).Width) + S(4);
                g.DrawString(
                    repeats,
                    monoSmall,
                    muted,
                    new Rectangle(right - repeatWidth, bounds.Top, repeatWidth, bounds.Height),
                    far);
                right -= repeatWidth + S(4);
            }

            int available = Math.Max(S(40), right - left);
            int sourceWidth = this.IsCompactLayout
                ? Math.Min(S(68), available / 2)
                : Math.Min(S(104), Math.Max(S(56), (int)(available * 0.30)));
            g.DrawString(
                entry.Source ?? string.Empty,
                bodyBold,
                source,
                new Rectangle(left, bounds.Top, sourceWidth, bounds.Height),
                near);
            left += sourceWidth + S(7);

            g.DrawString(
                entry.Message ?? string.Empty,
                bodyFont,
                message,
                new Rectangle(left, bounds.Top, Math.Max(1, right - left), bounds.Height),
                near);
        }
    }

    private void DrawCodeChip(Graphics g, Rectangle bounds, string code, Font monoSmall, Color severity, bool acknowledged)
    {
        int fillAlpha = acknowledged ? 22 : 40;
        int borderAlpha = acknowledged ? 80 : 140;
        using (GraphicsPath chip = RoundedRectangle(bounds, Math.Max(2.0f, bounds.Height * 0.30f)))
        using (SolidBrush fill = new SolidBrush(DesignTokens.WithAlpha(severity, fillAlpha)))
        using (Pen border = new Pen(DesignTokens.WithAlpha(severity, borderAlpha), Math.Max(1.0f, this.LayerScale)))
        using (SolidBrush text = new SolidBrush(acknowledged ? DesignTokens.Colors.GlyphMuted : DesignTokens.Colors.TextMuted))
        using (StringFormat centered = CreateFormat(StringAlignment.Center, StringTrimming.EllipsisCharacter))
        {
            g.FillPath(fill, chip);
            g.DrawPath(border, chip);
            g.DrawString(code, monoSmall, text, bounds, centered);
        }
    }

    // The all-clear and collector-unavailable lines share one renderer: both are a dot, a state
    // phrase and a muted qualifier, and both must read differently from a fault row.
    private void DrawStateRow(Graphics g, Rectangle bounds, Color color, string state, string detail, Font bodyBold, Font bodyFont)
    {
        float dot = Math.Max(3.0f, S(5));
        float centerY = bounds.Top + bounds.Height / 2.0f;
        using (SolidBrush dotBrush = new SolidBrush(DesignTokens.WithAlpha(color, 216)))
        using (SolidBrush stateBrush = new SolidBrush(DesignTokens.Colors.TextMuted))
        using (SolidBrush detailBrush = new SolidBrush(DesignTokens.Colors.GlyphMuted))
        using (StringFormat near = CreateFormat(StringAlignment.Near, StringTrimming.EllipsisCharacter))
        using (StringFormat far = CreateFormat(StringAlignment.Far, StringTrimming.EllipsisCharacter))
        {
            g.FillEllipse(dotBrush, bounds.Left + S(4), centerY - dot / 2.0f, dot, dot);
            float stateLeft = bounds.Left + S(4) + dot + S(6);
            float stateWidth = g.MeasureString(state, bodyBold).Width + S(6);
            g.DrawString(state, bodyBold, stateBrush, new RectangleF(stateLeft, bounds.Top, stateWidth, bounds.Height), near);
            RectangleF detailRect = new RectangleF(
                stateLeft + stateWidth,
                bounds.Top,
                Math.Max(0.0f, bounds.Right - stateLeft - stateWidth),
                bounds.Height);
            if (detailRect.Width > S(30))
            {
                g.DrawString(detail, bodyFont, detailBrush, detailRect, far);
            }
        }
    }

    private void DrawFooter(Graphics g, Rectangle bounds, Font smallFont)
    {
        int refreshWidth = Math.Min(
            bounds.Width,
            Math.Max(S(44), (int)Math.Ceiling(g.MeasureString("重新扫描", smallFont).Width) + S(14)));
        Rectangle refreshBounds = new Rectangle(bounds.Left, bounds.Top, refreshWidth, bounds.Height);
        int closeLeft = Math.Min(bounds.Right, refreshBounds.Right + S(4));
        int closeWidth = Math.Min(
            Math.Max(0, bounds.Right - closeLeft),
            Math.Max(S(42), (int)Math.Ceiling(g.MeasureString("关闭", smallFont).Width) + S(14)));
        Rectangle closeBounds = new Rectangle(closeLeft, bounds.Top, closeWidth, bounds.Height);
        this.refreshHitBounds = refreshBounds;
        this.closeHitBounds = closeBounds;
        DrawFooterAction(g, refreshBounds, "重新扫描", DesignTokens.Colors.Success, smallFont);
        DrawFooterAction(g, closeBounds, "关闭", DesignTokens.Colors.Danger, smallFont);

        int copyLeft = closeBounds.Right + S(4);
        string copyLabel = string.IsNullOrEmpty(this.copyNotice) ? "复制异常" : this.copyNotice;
        int copyWidth = (int)Math.Ceiling(g.MeasureString("复制异常", smallFont).Width) + S(14);
        this.copyHitBounds = new Rectangle(copyLeft, bounds.Top, Math.Min(copyWidth, Math.Max(0, bounds.Right - copyLeft)), bounds.Height);
        DrawFooterAction(g, this.copyHitBounds, copyLabel, DesignTokens.Colors.Success, smallFont);
        int detailLeft = Math.Min(bounds.Right, this.copyHitBounds.Right + S(6));
        Rectangle details = new Rectangle(detailLeft, bounds.Top, Math.Max(0, bounds.Right - detailLeft), bounds.Height);
        if (details.Width <= S(40))
        {
            return;
        }

        using (SolidBrush muted = new SolidBrush(DesignTokens.Colors.GlyphMuted))
        using (StringFormat far = CreateFormat(StringAlignment.Far, StringTrimming.EllipsisCharacter))
        {
            string scan = "自动扫描 " + Math.Max(1, this.snapshot.ScanIntervalSeconds).ToString(CultureInfo.InvariantCulture) +
                "s · 窗口 " + Math.Max(1, this.snapshot.WindowHours).ToString(CultureInfo.InvariantCulture) + " 小时";
            if (this.snapshot.UpdatedKnown)
            {
                scan += " · " + this.snapshot.UpdatedLocal.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            }
            else
            {
                scan += " · 等待首次扫描";
            }

            g.DrawString(scan, smallFont, muted, details, far);
        }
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

    // Same 3 logical-pixel rounded inner stroke every other board carries; the wiring phase replaces
    // this with EdgeDockTabForm.DrawBoardAccentBorder once the role exists.
    private void DrawAccentBorder(Graphics g)
    {
        float stroke = Math.Max(1.0f, 3 * Math.Max(0.1f, this.LayerScale));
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
        if (ClampPage(8, 5, 2) != 2 || ClampPage(-1, 5, 2) != 0 || ClampPage(2, 0, 1) != 0 ||
            ClampPage(1, 4, 4) != 0 || ClampPage(4, 5, 1) != 4)
            throw new InvalidOperationException("Errors pagination boundaries failed.");
        ErrorsBoardSnapshot copyFixture = CreateLoadedFixture();
        string copied = BuildExceptionCopyText(copyFixture);
        foreach (ErrorsBoardSectionState section in copyFixture.Sections)
            foreach (ErrorsBoardEntry entry in section.Entries)
                if (!copied.Contains(entry.Message) || (!string.IsNullOrEmpty(entry.Code) && !copied.Contains(entry.Code)))
                    throw new InvalidOperationException("Errors copy omitted an off-page entry.");
        int[] slots = AllocateRowSlots(9, new int[] { 4, 2, 6 });
        if (slots.Length != 3 || slots[0] + slots[1] + slots[2] != 9 ||
            slots[0] < 1 || slots[1] < 1 || slots[2] < 1 ||
            slots[1] > 2 || slots[2] <= slots[1])
        {
            throw new InvalidOperationException("Errors board row allocation must fill the budget by demand.");
        }

        int[] starved = AllocateRowSlots(2, new int[] { 3, 3, 3 });
        if (starved[0] + starved[1] + starved[2] != 2)
        {
            throw new InvalidOperationException("Errors board row allocation must never exceed the budget.");
        }

        int[] surplus = AllocateRowSlots(30, new int[] { 1, 1, 1 });
        if (surplus[0] != 1 || surplus[1] != 1 || surplus[2] != 1)
        {
            throw new InvalidOperationException("Errors board row allocation must not invent rows beyond demand.");
        }

        int[] heights = ResolveSectionHeights(301, 7, 26, 19, new int[] { 3, 2, 4 });
        if (heights.Length != 3 || heights[0] + heights[1] + heights[2] + 14 != 301)
        {
            throw new InvalidOperationException("Errors board section heights must consume the body exactly.");
        }

        ErrorsBoardSnapshot snapshot = ErrorsBoardSnapshot.CreateEmpty();
        if (snapshot.Sections.Count != 3 || snapshot.WorstSeverity != ErrorsBoardSeverity.Ok)
        {
            throw new InvalidOperationException("An empty errors snapshot must report three clean sections.");
        }

        ErrorsBoardSectionState system = snapshot.GetSection(ErrorsBoardSectionKind.System);
        system.Entries.Add(new ErrorsBoardEntry
        {
            Severity = ErrorsBoardSeverity.Critical,
            Section = ErrorsBoardSectionKind.System,
            Source = "Kernel-Power",
            Message = "系统未正常关机",
            Code = "41"
        });
        if (snapshot.WorstSeverity != ErrorsBoardSeverity.Critical ||
            snapshot.CountOf(ErrorsBoardSeverity.Critical) != 1 ||
            snapshot.Clone().GetSection(ErrorsBoardSectionKind.System).Entries.Count != 1)
        {
            throw new InvalidOperationException("Errors snapshot severity roll-up or clone is broken.");
        }

        ErrorsBoardSnapshot detached = snapshot.Clone();
        detached.GetSection(ErrorsBoardSectionKind.System).Entries.Clear();
        if (snapshot.GetSection(ErrorsBoardSectionKind.System).Entries.Count != 1)
        {
            throw new InvalidOperationException("Errors snapshot clone must not share entry lists.");
        }

        ErrorsBoardSectionState blocked = new ErrorsBoardSectionState { CollectorAvailable = false };
        if (blocked.WorstSeverity != ErrorsBoardSeverity.Warning)
        {
            throw new InvalidOperationException("An unavailable collector must never read as a clean section.");
        }

        ErrorsBoardSectionState clean = new ErrorsBoardSectionState { CollectorAvailable = true };
        if (ResolveDrawnLineCount(clean, 5) != 1 ||
            ResolveDrawnLineCount(blocked, 5) != 1 ||
            ResolveDrawnLineCount(system, 5) != 1 ||
            ResolveDrawnLineCount(system, 0) != 0)
        {
            throw new InvalidOperationException("Errors board drawn-line count must match what the section paints.");
        }

        DateTime now = new DateTime(2026, 9, 14, 12, 41, 0);
        ErrorsBoardEntry today = new ErrorsBoardEntry { TimeKnown = true, TimeLocal = now.AddHours(-3) };
        ErrorsBoardEntry older = new ErrorsBoardEntry { TimeKnown = true, TimeLocal = now.AddDays(-2) };
        ErrorsBoardEntry unknown = new ErrorsBoardEntry { TimeKnown = false };
        if (!string.Equals(FormatEntryTime(today, now), "09:41", StringComparison.Ordinal) ||
            !string.Equals(FormatEntryTime(older, now), "09.12", StringComparison.Ordinal) ||
            !string.Equals(FormatEntryTime(unknown, now), "--:--", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Errors board time column formatting is broken.");
        }

        if (ResolveSeverityColor(ErrorsBoardSeverity.Critical) == ResolveSeverityColor(ErrorsBoardSeverity.Warning) ||
            ResolveSeverityColor(ErrorsBoardSeverity.Warning) == ResolveSeverityColor(ErrorsBoardSeverity.Ok) ||
            ResolveSeverityColor(ErrorsBoardSeverity.Info) == ResolveSeverityColor(ErrorsBoardSeverity.Ok))
        {
            throw new InvalidOperationException("Errors board severity colours must stay distinguishable.");
        }
    }
}
