using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;

// Drawing for the centre clock.
//
//            14:27                 hours and minutes: large, light, the only thing read at a glance
//      ━━━━━━━━━━━──────────       a hairline as wide as the time, filling across the minute
//      11月26日 星期四        08    date under the line's left end, seconds under its right end
//
// No panel and no border: the clock sits over the wallpaper as typography. What keeps it legible on
// a bright picture is a soft dark glow that follows the glyph shapes themselves -- on a dark
// wallpaper it is simply invisible.
//
// Two properties the layout exists to guarantee:
//
//   nothing moves   Every digit is drawn centred in a cell as wide as the widest digit, so the time
//                   block has one fixed width and the colon never shifts when 11:11 becomes 12:00.
//                   The window size depends on the settings and the scale, never on the time shown.
//   a tick is cheap Everything that changes at most once a minute (glow, hours, minutes, date, the
//                   hairline track) is drawn into a cached bitmap. A one-second tick copies that
//                   bitmap and draws two small digits and one rectangle on top of it.
//
// Sizes come from measured font metrics, never from hand-typed pixel counts (AGENTS.md).
internal sealed partial class CenterClockWidgetForm
{
    private const float TimeEmLogical = 112.0f;
    private const float DateEmLogical = 17.0f;
    private const float SecondsEmLogical = 20.0f;
    // Room for the glow to fade to nothing before the window edge; there is no other chrome.
    private const int PadXLogical = 34;
    private const int PadYLogical = 26;
    private const int TimeToLineGapLogical = 18;
    private const int LineToRowGapLogical = 9;
    private const int TimeToRowGapLogical = 16;
    private const int HairlineLogical = 2;
    private const int ShadowOffsetLogical = 2;
    private const int RowMinimumGapLogical = 14;

    // The glow is a stack of round-joined strokes around the glyph outlines, widest and faintest
    // first: a blur in everything but name, for the price of a few path strokes once a minute.
    // Width is logical pixels of the widest stroke (the glow reaches half of that beyond the
    // outline); peak is the summed alpha right at the outline. Enough passes that the steps between
    // them cannot be seen as rings on a bright wallpaper.
    private const float TimeGlowWidthLogical = 30.0f;
    private const int TimeGlowPasses = 10;
    private const int TimeGlowPeakAlpha = 78;
    private const float RowGlowWidthLogical = 14.0f;
    private const int RowGlowPasses = 7;
    private const int RowGlowPeakAlpha = 84;

    // Light weights first: at this size a regular weight reads as heavy. Every name here ships with
    // Windows 10/11; the last entry is the app's own UI family, so the chain cannot come up empty.
    private static readonly string[] TimeFamilyCandidates = new string[]
    {
        "Segoe UI Semilight", "Segoe UI Light", "Segoe UI", DesignTokens.UiFontFamily
    };

    private static readonly string[] SecondsFamilyCandidates = new string[]
    {
        "Segoe UI Semibold", "Segoe UI", DesignTokens.UiFontFamily
    };

    // Fixed rather than taken from the current culture: the rest of this app's surfaces are written
    // in Chinese regardless of the Windows display language, and a culture lookup would let the
    // date row change width (and language) under a setting this app does not own.
    private static readonly string[] WeekdayNames = new string[]
    {
        "星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六"
    };

    private sealed class ClockLayout
    {
        public Size WindowSize;
        public float TimeEm;
        public float DigitCell;
        public float ColonCell;
        public float[] DigitAdvance = new float[10];
        public float ColonAdvance;
        public float ColonLiftY;
        public float TimeLeft;
        public float TimeWidth;
        public float TimeOriginY;
        public RectangleF Hairline;
        public bool HasRow;
        public float RowBaseline;
        public float DateAscent;
        public float SecondsAscent;
        public float SecondsCell;
        public float[] SecondsDigitAdvance = new float[10];
    }

    private ClockLayout layout;
    private string layoutKey = string.Empty;
    private FontFamily timeFamily;
    private FontFamily secondsFamily;
    private Font dateFont;
    private Font secondsFont;
    private Bitmap minuteLayer;
    private string minuteLayerKey = string.Empty;
    private int minuteLayerBuildCount;
    // Render harness / self-test only: pins the burn-in dim level instead of reading the live one.
    private int dimPercentOverride = -1;

    private string BuildLayoutKey()
    {
        bool seconds = this.CurrentSettings == null || this.CurrentSettings.CenterClockShowSeconds;
        bool date = this.CurrentSettings == null || this.CurrentSettings.CenterClockShowDate;
        return this.LayerScale.ToString("0.###", CultureInfo.InvariantCulture) +
            (seconds ? "|s" : "|-") +
            (date ? "|d" : "|-") +
            "|" + ((int)Style).ToString(CultureInfo.InvariantCulture);
    }

    private bool ShowSeconds
    {
        get { return this.CurrentSettings == null || this.CurrentSettings.CenterClockShowSeconds; }
    }

    private bool ShowDate
    {
        get { return this.CurrentSettings == null || this.CurrentSettings.CenterClockShowDate; }
    }

    // 45% while the shared burn-in level is raised, 100% otherwise. Applied to the colours the clock
    // draws with -- the same result as the base class's bitmap pass, without touching every pixel
    // again on each tick.
    private int ResolveDimPercent()
    {
        if (this.dimPercentOverride >= 0)
        {
            return this.dimPercentOverride;
        }

        return BurnInProtection.CurrentVisualLevel == BurnInVisualLevel.Normal
            ? 100
            : BurnInProtection.LevelOneLuminancePercent;
    }

    private Size MeasureWindowSize()
    {
        return Style == CenterClockStyle.Classic ? EnsureLayout().WindowSize : EnsureRenderer().WindowSize;
    }

    private ClockLayout EnsureLayout()
    {
        string key = BuildLayoutKey();
        if (this.layout != null && string.Equals(key, this.layoutKey, StringComparison.Ordinal))
        {
            return this.layout;
        }

        DisposeLayoutResources();
        this.timeFamily = ResolveFamily(TimeFamilyCandidates);
        this.secondsFamily = ResolveFamily(SecondsFamilyCandidates);
        this.dateFont = new Font(
            DesignTokens.UiFontFamily,
            Math.Max(6.0f, this.LayerScale * DateEmLogical),
            FontStyle.Regular,
            GraphicsUnit.Pixel);
        this.secondsFont = new Font(
            this.secondsFamily,
            Math.Max(6.0f, this.LayerScale * SecondsEmLogical),
            FontStyle.Regular,
            GraphicsUnit.Pixel);
        using (Bitmap probe = new Bitmap(1, 1, PixelFormat.Format32bppPArgb))
        using (Graphics g = Graphics.FromImage(probe))
        {
            this.layout = MeasureLayout(g);
        }

        this.layoutKey = key;
        return this.layout;
    }

    private static FontFamily ResolveFamily(string[] candidates)
    {
        for (int i = 0; i < candidates.Length; i++)
        {
            FontFamily family = null;
            try
            {
                family = new FontFamily(candidates[i]);
                if (family.IsStyleAvailable(FontStyle.Regular))
                {
                    return family;
                }
            }
            catch (ArgumentException)
            {
                // Not installed on this machine: try the next, heavier candidate.
            }

            if (family != null)
            {
                family.Dispose();
            }
        }

        return new FontFamily(GenericFontFamilies.SansSerif);
    }

    private static StringFormat CreateTypographicFormat()
    {
        // GenericTypographic drops the padding GDI+ otherwise adds on both sides of a string, so a
        // measured width is the glyph advance and a draw origin is the true left edge.
        StringFormat format = new StringFormat(StringFormat.GenericTypographic);
        format.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces;
        return format;
    }

    private static float CellAscent(Font font)
    {
        FontFamily family = font.FontFamily;
        return font.Size * family.GetCellAscent(font.Style) / family.GetEmHeight(font.Style);
    }

    private static float CellDescent(Font font)
    {
        FontFamily family = font.FontFamily;
        return font.Size * family.GetCellDescent(font.Style) / family.GetEmHeight(font.Style);
    }

    private ClockLayout MeasureLayout(Graphics g)
    {
        ClockLayout result = new ClockLayout();
        result.TimeEm = Math.Max(12.0f, this.LayerScale * TimeEmLogical);
        int padX = S(PadXLogical);
        int padY = S(PadYLogical);

        using (StringFormat format = CreateTypographicFormat())
        using (Font timeFont = new Font(this.timeFamily, result.TimeEm, FontStyle.Regular, GraphicsUnit.Pixel))
        {
            // Unhinted measurement for the large digits: they are filled as outlines, which are not
            // grid-fitted either, so the two agree.
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            for (int digit = 0; digit < 10; digit++)
            {
                string text = digit.ToString(CultureInfo.InvariantCulture);
                result.DigitAdvance[digit] = g.MeasureString(text, timeFont, PointF.Empty, format).Width;
                result.DigitCell = Math.Max(result.DigitCell, result.DigitAdvance[digit]);
            }

            result.ColonAdvance = g.MeasureString(":", timeFont, PointF.Empty, format).Width;
            result.ColonCell = result.ColonAdvance;

            RectangleF digitInk;
            RectangleF colonInk;
            using (GraphicsPath digits = new GraphicsPath())
            using (GraphicsPath colon = new GraphicsPath())
            {
                digits.AddString("0123456789", this.timeFamily, (int)FontStyle.Regular, result.TimeEm, PointF.Empty, format);
                colon.AddString(":", this.timeFamily, (int)FontStyle.Regular, result.TimeEm, PointF.Empty, format);
                digitInk = digits.GetBounds();
                colonInk = colon.GetBounds();
            }

            // A text face sets its colon for lowercase letters, which leaves it visibly low between
            // lining digits. Lifting it to the digits' own vertical centre is the difference between
            // a clock and a line of text that happens to contain a time.
            result.ColonLiftY =
                (digitInk.Top + digitInk.Height / 2.0f) - (colonInk.Top + colonInk.Height / 2.0f);

            result.TimeWidth = result.DigitCell * 4.0f + result.ColonCell;
            float y = padY;
            // The path origin is the top of the em box; the ink starts digitInk.Top below it. Rows
            // are stacked from the ink, not the em box, so the padding above the digits is real.
            result.TimeOriginY = y - digitInk.Top;
            y += digitInk.Height;

            bool seconds = ShowSeconds;
            bool date = ShowDate;
            float rowWidth = 0.0f;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            if (seconds)
            {
                for (int digit = 0; digit < 10; digit++)
                {
                    string text = digit.ToString(CultureInfo.InvariantCulture);
                    result.SecondsDigitAdvance[digit] = g.MeasureString(text, this.secondsFont, PointF.Empty, format).Width;
                    result.SecondsCell = Math.Max(result.SecondsCell, result.SecondsDigitAdvance[digit]);
                }

                rowWidth += result.SecondsCell * 2.0f;
            }

            if (date)
            {
                // Widest date this row can ever hold, so a long month never pushes into the seconds.
                float widestDate = g.MeasureString("88月88日 星期日", this.dateFont, PointF.Empty, format).Width;
                rowWidth += widestDate + (seconds ? S(RowMinimumGapLogical) : 0);
            }

            float contentWidth = Math.Max(result.TimeWidth, rowWidth);
            int windowWidth = (int)Math.Ceiling(contentWidth) + padX * 2;
            result.TimeLeft = (windowWidth - result.TimeWidth) / 2.0f;

            if (seconds)
            {
                int thickness = Math.Max(1, S(HairlineLogical));
                y += S(TimeToLineGapLogical);
                result.Hairline = new RectangleF(result.TimeLeft, (float)Math.Round(y), result.TimeWidth, thickness);
                y = result.Hairline.Bottom;
            }

            if (seconds || date)
            {
                result.HasRow = true;
                result.DateAscent = CellAscent(this.dateFont);
                result.SecondsAscent = CellAscent(this.secondsFont);
                float ascent = Math.Max(date ? result.DateAscent : 0.0f, seconds ? result.SecondsAscent : 0.0f);
                float descent = Math.Max(
                    date ? CellDescent(this.dateFont) : 0.0f,
                    seconds ? CellDescent(this.secondsFont) : 0.0f);
                y += seconds ? S(LineToRowGapLogical) : S(TimeToRowGapLogical);
                // Two faces of two sizes share one baseline; each is then drawn at baseline - its
                // own ascent, which is what keeps the date and the seconds on the same line.
                result.RowBaseline = (float)Math.Round(y + ascent);
                y = result.RowBaseline + descent;
            }

            int windowHeight = (int)Math.Ceiling(y) + padY;
            result.WindowSize = new Size(Math.Max(1, windowWidth), Math.Max(1, windowHeight));
        }

        return result;
    }

    internal static string FormatDate(DateTime value)
    {
        return value.Month.ToString(CultureInfo.InvariantCulture) + "月" +
            value.Day.ToString(CultureInfo.InvariantCulture) + "日 " +
            WeekdayNames[(int)value.DayOfWeek];
    }

    private static Color Dim(Color color, int percent)
    {
        if (percent >= 100)
        {
            return color;
        }

        int clamped = Math.Max(0, percent);
        return Color.FromArgb(color.A, color.R * clamped / 100, color.G * clamped / 100, color.B * clamped / 100);
    }

    protected override void DrawWindowContent(Graphics g)
    {
        DateTime shown = this.shownTime == DateTime.MinValue
            ? ResolveDisplayedTime(Now(), ShowSeconds)
            : this.shownTime;
        int dim = ResolveDimPercent();
        bool classic = Style == CenterClockStyle.Classic;
        ClockLayout current = classic ? EnsureLayout() : null;
        StyleRenderer styled = classic ? null : EnsureRenderer();
        // Same cache for every style: whatever a style declares as per-minute content is drawn
        // once into this layer and copied on each tick.
        if (classic)
        {
            EnsureMinuteLayer(this.layoutKey, current.WindowSize, shown, dim, delegate(Graphics layer) { DrawMinuteLayer(layer, current, shown, dim); });
        }
        else
        {
            EnsureMinuteLayer(this.rendererKey, styled.WindowSize, shown, dim, delegate(Graphics layer) { styled.DrawMinute(layer, shown, dim); });
        }

        // A straight copy of the cached layer: same pixel format, same size, no blending and no
        // resampling. The base class has already cleared the target to transparent.
        CompositingMode previousCompositing = g.CompositingMode;
        g.CompositingMode = CompositingMode.SourceCopy;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(
            this.minuteLayer,
            new Rectangle(0, 0, this.minuteLayer.Width, this.minuteLayer.Height),
            0,
            0,
            this.minuteLayer.Width,
            this.minuteLayer.Height,
            GraphicsUnit.Pixel);
        g.CompositingMode = previousCompositing;

        if (ShowSeconds)
        {
            if (classic)
            {
                DrawSecondsLayer(g, current, shown.Second, dim);
            }
            else
            {
                styled.DrawSeconds(g, shown, dim);
            }
        }
    }

    private void EnsureMinuteLayer(string baseKey, Size size, DateTime shown, int dim, Action<Graphics> draw)
    {
        long minuteTicks = shown.Ticks - (shown.Ticks % TimeSpan.TicksPerMinute);
        string key = baseKey + "|" +
            minuteTicks.ToString(CultureInfo.InvariantCulture) + "|" +
            dim.ToString(CultureInfo.InvariantCulture);
        if (this.minuteLayer != null &&
            string.Equals(key, this.minuteLayerKey, StringComparison.Ordinal) &&
            this.minuteLayer.Size == size)
        {
            return;
        }

        if (this.minuteLayer != null && this.minuteLayer.Size != size)
        {
            this.minuteLayer.Dispose();
            this.minuteLayer = null;
        }

        if (this.minuteLayer == null)
        {
            this.minuteLayer = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        }

        using (Graphics layerGraphics = Graphics.FromImage(this.minuteLayer))
        {
            layerGraphics.Clear(Color.Transparent);
            draw(layerGraphics);
        }

        this.minuteLayerKey = key;
        this.minuteLayerBuildCount++;
    }

    private void DrawMinuteLayer(Graphics g, ClockLayout current, DateTime shown, int dim)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        string digits = shown.ToString("HHmm", CultureInfo.InvariantCulture);
        string date = ShowDate && current.HasRow ? FormatDate(shown) : string.Empty;
        float dateX = current.TimeLeft;
        int shadowOffset = Math.Max(1, S(ShadowOffsetLogical));
        using (StringFormat format = CreateTypographicFormat())
        using (GraphicsPath digitPath = new GraphicsPath())
        using (GraphicsPath colonPath = new GraphicsPath())
        {
            float x = current.TimeLeft;
            for (int i = 0; i < 4; i++)
            {
                if (i == 2)
                {
                    colonPath.AddString(
                        ":",
                        this.timeFamily,
                        (int)FontStyle.Regular,
                        current.TimeEm,
                        new PointF(x + (current.ColonCell - current.ColonAdvance) / 2.0f, current.TimeOriginY + current.ColonLiftY),
                        format);
                    x += current.ColonCell;
                }

                int digit = digits[i] - '0';
                // Centred in a cell as wide as the widest digit: this is what holds every other
                // glyph still when one digit changes.
                digitPath.AddString(
                    digits.Substring(i, 1),
                    this.timeFamily,
                    (int)FontStyle.Regular,
                    current.TimeEm,
                    new PointF(x + (current.DigitCell - current.DigitAdvance[digit]) / 2.0f, current.TimeOriginY),
                    format);
                x += current.DigitCell;
            }

            if (date.Length > 0)
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                float dateWidth = g.MeasureString(date, this.dateFont, PointF.Empty, format).Width;
                // Under the line's left end when the seconds hold its right end; centred under the
                // time when the date has the row to itself.
                dateX = ShowSeconds
                    ? current.TimeLeft
                    : current.TimeLeft + (current.TimeWidth - dateWidth) / 2.0f;
            }

            // Legibility over an arbitrary wallpaper: the glow under everything, then a soft offset
            // shadow under the large glyphs. Both are black, so burn-in dimming leaves them alone.
            DrawGlow(g, current, digitPath, colonPath, date, dateX, format);
            using (SolidBrush shadow = new SolidBrush(Color.FromArgb(84, 0, 0, 0)))
            {
                GraphicsState state = g.Save();
                g.TranslateTransform(shadowOffset, shadowOffset);
                g.FillPath(shadow, digitPath);
                g.FillPath(shadow, colonPath);
                g.Restore(state);
            }

            using (SolidBrush digitBrush = new SolidBrush(Dim(DesignTokens.Colors.TextStrong, dim)))
            using (SolidBrush colonBrush = new SolidBrush(Dim(DesignTokens.WithAlpha(DesignTokens.Colors.TextStrong, 176), dim)))
            {
                g.FillPath(digitBrush, digitPath);
                g.FillPath(colonBrush, colonPath);
            }

            if (ShowSeconds)
            {
                using (SolidBrush trackShadow = new SolidBrush(Color.FromArgb(70, 0, 0, 0)))
                using (SolidBrush track = new SolidBrush(Dim(DesignTokens.White(52), dim)))
                {
                    RectangleF line = current.Hairline;
                    g.FillRectangle(trackShadow, line.Left, line.Top + Math.Max(1, shadowOffset / 2), line.Width, line.Height);
                    g.FillRectangle(track, line);
                }
            }

            if (date.Length > 0)
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                DrawRowText(
                    g,
                    date,
                    this.dateFont,
                    new PointF(dateX, current.RowBaseline - current.DateAscent),
                    Dim(DesignTokens.WithAlpha(DesignTokens.Colors.TextMuted, 232), dim),
                    format);
            }
        }
    }

    // One glow for the large glyphs and a tighter one for the bottom row and the hairline. The
    // seconds change every tick but their glow must not, or it would have to be redrawn every
    // tick: it is drawn once for the shape "88", which covers any two digits in those cells.
    private void DrawGlow(
        Graphics g,
        ClockLayout current,
        GraphicsPath digitPath,
        GraphicsPath colonPath,
        string date,
        float dateX,
        StringFormat format)
    {
        using (GraphicsPath large = new GraphicsPath(FillMode.Winding))
        {
            large.AddPath(digitPath, false);
            large.AddPath(colonPath, false);
            StrokeGlow(g, large, TimeGlowWidthLogical, TimeGlowPasses, TimeGlowPeakAlpha);
        }

        using (GraphicsPath small = new GraphicsPath(FillMode.Winding))
        {
            if (ShowSeconds)
            {
                small.AddRectangle(current.Hairline);
                float x = current.TimeLeft + current.TimeWidth - current.SecondsCell * 2.0f;
                float y = current.RowBaseline - current.SecondsAscent;
                for (int cell = 0; cell < 2; cell++)
                {
                    small.AddString(
                        "8",
                        this.secondsFamily,
                        (int)FontStyle.Regular,
                        this.secondsFont.Size,
                        new PointF(x + cell * current.SecondsCell + (current.SecondsCell - current.SecondsDigitAdvance[8]) / 2.0f, y),
                        format);
                }
            }

            if (date.Length > 0)
            {
                small.AddString(
                    date,
                    this.dateFont.FontFamily,
                    (int)this.dateFont.Style,
                    this.dateFont.Size,
                    new PointF(dateX, current.RowBaseline - current.DateAscent),
                    format);
            }

            if (small.PointCount > 0)
            {
                StrokeGlow(g, small, RowGlowWidthLogical, RowGlowPasses, RowGlowPeakAlpha);
            }
        }
    }

    private void StrokeGlow(Graphics g, GraphicsPath path, float widthLogical, int passes, int peakAlpha)
    {
        // Pass i is narrower and stronger than pass i-1; the weights 1..passes make the summed
        // alpha fall away from the outline along a curve rather than a straight ramp, which is
        // what makes it read as a shadow instead of a grey outline.
        int weightTotal = passes * (passes + 1) / 2;
        for (int i = 0; i < passes; i++)
        {
            float width = this.LayerScale * widthLogical * (passes - i) / passes;
            int alpha = Math.Max(1, (int)Math.Round(peakAlpha * (i + 1) / (double)weightTotal));
            using (Pen pen = new Pen(Color.FromArgb(alpha, 0, 0, 0), Math.Max(1.0f, width)))
            {
                pen.LineJoin = LineJoin.Round;
                g.DrawPath(pen, path);
            }
        }
    }

    private void DrawSecondsLayer(Graphics g, ClockLayout current, int second, int dim)
    {
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.Default;
        RectangleF line = current.Hairline;
        // Empty at :00, one sixtieth short of full at :59 -- the line is the minute, the fill is
        // how much of it has been spent.
        float fill = line.Width * Math.Max(0, Math.Min(59, second)) / 60.0f;
        if (fill >= 0.5f)
        {
            using (SolidBrush progress = new SolidBrush(Dim(DesignTokens.Colors.Accent, dim)))
            {
                g.FillRectangle(progress, line.Left, line.Top, fill, line.Height);
            }
        }

        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using (StringFormat format = CreateTypographicFormat())
        {
            Color color = Dim(DesignTokens.Colors.Accent, dim);
            float right = current.TimeLeft + current.TimeWidth;
            float x = right - current.SecondsCell * 2.0f;
            float y = current.RowBaseline - current.SecondsAscent;
            int tens = second / 10;
            int ones = second % 10;
            DrawRowText(
                g,
                tens.ToString(CultureInfo.InvariantCulture),
                this.secondsFont,
                new PointF(x + (current.SecondsCell - current.SecondsDigitAdvance[tens]) / 2.0f, y),
                color,
                format);
            DrawRowText(
                g,
                ones.ToString(CultureInfo.InvariantCulture),
                this.secondsFont,
                new PointF(x + current.SecondsCell + (current.SecondsCell - current.SecondsDigitAdvance[ones]) / 2.0f, y),
                color,
                format);
        }
    }

    private void DrawRowText(Graphics g, string text, Font font, PointF origin, Color color, StringFormat format)
    {
        int offset = Math.Max(1, S(ShadowOffsetLogical) / 2);
        using (SolidBrush shadow = new SolidBrush(Color.FromArgb(150, 0, 0, 0)))
        using (SolidBrush brush = new SolidBrush(color))
        {
            g.DrawString(text, font, shadow, new PointF(origin.X + offset, origin.Y + offset), format);
            g.DrawString(text, font, brush, origin, format);
        }
    }

    // Called by the base class whenever the render buffer is dropped (display suspend/resume, a
    // size change): the cached layer belongs to the same generation of resources.
    protected override void DisposeAdditionalRenderBuffers()
    {
        DisposeMinuteLayer();
    }

    private void DisposeMinuteLayer()
    {
        if (this.minuteLayer != null)
        {
            this.minuteLayer.Dispose();
            this.minuteLayer = null;
        }

        this.minuteLayerKey = string.Empty;
    }

    private void DisposeLayoutResources()
    {
        DisposeMinuteLayer();
        if (this.renderer != null)
        {
            this.renderer.Dispose();
            this.renderer = null;
            this.rendererKey = string.Empty;
        }

        if (this.dateFont != null)
        {
            this.dateFont.Dispose();
            this.dateFont = null;
        }

        if (this.secondsFont != null)
        {
            this.secondsFont.Dispose();
            this.secondsFont = null;
        }

        if (this.timeFamily != null)
        {
            this.timeFamily.Dispose();
            this.timeFamily = null;
        }

        if (this.secondsFamily != null)
        {
            this.secondsFamily.Dispose();
            this.secondsFamily = null;
        }

        this.layout = null;
        this.layoutKey = string.Empty;
    }

    // ── Self-test ────────────────────────────────────────────────────────────────────────────────

    internal static void RunSelfTest()
    {
        VerifyBoundaryAlignment();
        VerifyLayoutStability();
        VerifyMinuteLayerCache();
        VerifyEveryStyle();
        VerifyPresenceAndLayer();
        Console.WriteLine(
            "Center clock: PASS boundary-aligned schedule (second/minute, early-fire tolerance), fixed-cell layout, " +
            "per-minute layer cache, seven styles (time-independent size, one layer build per minute, burn-in dimming, " +
            "switch combinations, scale, screen fit), presence gates, desktop/topmost layer, centred geometry");
    }

    private static void VerifyBoundaryAlignment()
    {
        DateTime baseTime = new DateTime(2026, 11, 26, 14, 27, 8, DateTimeKind.Local);

        AssertSelfTest(
            ResolveDisplayedTime(baseTime, true) == baseTime,
            "a tick exactly on the boundary must show that second");
        AssertSelfTest(
            ResolveDisplayedTime(baseTime.AddMilliseconds(970), true) == baseTime,
            "a tick 30 ms before the boundary is not early enough to round up");
        AssertSelfTest(
            ResolveDisplayedTime(baseTime.AddMilliseconds(985), true) == baseTime.AddSeconds(1),
            "a tick inside the early-fire tolerance must show the upcoming second, not the stale one");
        AssertSelfTest(
            ResolveDisplayedTime(baseTime.AddMilliseconds(51990), false) == new DateTime(2026, 11, 26, 14, 28, 0, DateTimeKind.Local),
            "minutes-only mode must round an early tick up to the upcoming minute");
        AssertSelfTest(
            ResolveDisplayedTime(baseTime, false) == new DateTime(2026, 11, 26, 14, 27, 0, DateTimeKind.Local),
            "minutes-only mode must floor to the minute");

        // Whatever instant a tick lands on, the next one must be aimed at -- not before, and no more
        // than the guard past -- the moment the displayed value has to change. This is the property
        // that makes the error non-accumulating.
        Random random = new Random(20261126);
        for (int i = 0; i < 4000; i++)
        {
            bool seconds = (i & 1) == 0;
            DateTime now = baseTime.AddTicks((long)(random.NextDouble() * TimeSpan.TicksPerHour));
            long unitTicks = seconds ? TimeSpan.TicksPerSecond : TimeSpan.TicksPerMinute;
            DateTime boundary = ResolveDisplayedTime(now, seconds).AddTicks(unitTicks);
            int delay = ComputeDelayToNextBoundaryMs(now, seconds);
            double overshoot = (now.AddMilliseconds(delay) - boundary).TotalMilliseconds;
            AssertSelfTest(
                overshoot >= 0.0 && overshoot <= TimerGuardMs + 1.0,
                "the next tick must land within the guard after the boundary, got " +
                overshoot.ToString("0.###", CultureInfo.InvariantCulture) + " ms at " +
                now.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture));
            AssertSelfTest(
                delay >= MinimumTimerIntervalMs,
                "the schedule must never spin on a near-zero interval");
            // The tick aimed at that boundary must then display the new value.
            AssertSelfTest(
                ResolveDisplayedTime(now.AddMilliseconds(delay), seconds) == boundary,
                "the tick scheduled for a boundary must show the value that starts at that boundary");
        }

        AssertSelfTest(
            ComputeDelayToNextBoundaryMs(baseTime, true) == 1000 + TimerGuardMs,
            "on the boundary the next second is one second plus the guard away");
        AssertSelfTest(
            ComputeDelayToNextBoundaryMs(baseTime, false) == 52000 + TimerGuardMs,
            "minutes-only mode must sleep to the next minute, not wake every second");
        AssertSelfTest(
            FormatDate(baseTime) == "11月26日 星期四",
            "date row text changed: " + FormatDate(baseTime));
    }

    private static void VerifyLayoutStability()
    {
        WidgetSettings settings = WidgetSettings.CreateDefaults();
        // This check reads the compact layout's own measurements.
        settings.CenterClockStyle = CenterClockStyle.Classic;
        settings.Normalize();
        using (CenterClockWidgetForm form = new CenterClockWidgetForm(settings))
        {
            form.SetLayerScale(2.0f);
            ClockLayout full = form.EnsureLayout();
            for (int digit = 0; digit < 10; digit++)
            {
                AssertSelfTest(
                    full.DigitAdvance[digit] <= full.DigitCell + 0.01f && full.DigitAdvance[digit] > 0.0f,
                    "digit " + digit + " must fit its cell");
            }

            AssertSelfTest(
                Math.Abs(full.TimeWidth - (full.DigitCell * 4.0f + full.ColonCell)) < 0.01f,
                "the time block must be exactly four digit cells and one colon cell wide");
            AssertSelfTest(
                Math.Abs((full.TimeLeft + full.TimeWidth / 2.0f) - full.WindowSize.Width / 2.0f) < 0.6f,
                "the time block must be centred in the window");
            AssertSelfTest(
                full.Hairline.Width == full.TimeWidth && full.Hairline.Left == full.TimeLeft,
                "the hairline must span exactly the time block");
            AssertSelfTest(
                full.Hairline.Bottom < full.RowBaseline - full.SecondsAscent + 0.5f,
                "the bottom row must start below the hairline");
            Size fullSize = full.WindowSize;

            // The size is a function of settings and scale only. Rendering two very different times
            // must not move it -- this is the property that keeps the window from twitching.
            using (Bitmap bitmap = new Bitmap(fullSize.Width, fullSize.Height, PixelFormat.Format32bppPArgb))
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                form.shownTime = new DateTime(2026, 1, 1, 11, 11, 11);
                form.DrawWindowContent(g);
                Size narrow = form.MeasureWindowSize();
                form.shownTime = new DateTime(2026, 12, 28, 20, 48, 58);
                form.DrawWindowContent(g);
                AssertSelfTest(
                    narrow == fullSize && form.MeasureWindowSize() == fullSize,
                    "the window size must not depend on the time shown");
            }

            WidgetSettings noSeconds = settings.Clone();
            noSeconds.CenterClockShowSeconds = false;
            form.ApplySettingsForLayoutTest(noSeconds, 2.0f);
            Size dateOnly = form.MeasureWindowSize();
            AssertSelfTest(
                dateOnly.Height < fullSize.Height && dateOnly.Width == fullSize.Width,
                "hiding seconds must remove the hairline height and keep the width: " + dateOnly + " vs " + fullSize);

            WidgetSettings timeOnly = noSeconds.Clone();
            timeOnly.CenterClockShowDate = false;
            form.ApplySettingsForLayoutTest(timeOnly, 2.0f);
            Size bare = form.MeasureWindowSize();
            AssertSelfTest(
                bare.Height < dateOnly.Height,
                "hiding the date as well must leave only the time: " + bare + " vs " + dateOnly);

            form.ApplySettingsForLayoutTest(settings, 4.0f);
            Size doubled = form.MeasureWindowSize();
            AssertSelfTest(
                Math.Abs(doubled.Width - fullSize.Width * 2) <= 6 && Math.Abs(doubled.Height - fullSize.Height * 2) <= 6,
                "doubling the scale must double the window: " + doubled + " vs " + fullSize);
        }
    }

    private void ApplySettingsForLayoutTest(WidgetSettings settings, float layerScale)
    {
        this.CurrentSettings = settings.Clone();
        this.CurrentSettings.Normalize();
        SetLayerScale(layerScale);
    }

    // The guarantees every style has to keep, checked for each one rather than trusted: the window
    // does not change size with the time, a minute costs one static-layer build however many
    // seconds are drawn, burn-in dimming really darkens what is drawn, every switch combination
    // renders, the size follows the scale, and no setting can push the window off the screen.
    private static void VerifyEveryStyle()
    {
        Array styles = Enum.GetValues(typeof(CenterClockStyle));
        for (int index = 0; index < styles.Length; index++)
        {
            CenterClockStyle style = (CenterClockStyle)styles.GetValue(index);
            WidgetSettings settings = WidgetSettings.CreateDefaults();
            settings.CenterClockStyle = style;
            settings.Normalize();
            using (CenterClockWidgetForm form = new CenterClockWidgetForm(settings))
            {
                form.SetLayerScale(2.0f);
                form.dimPercentOverride = 100;
                Size size = form.MeasureWindowSize();
                AssertSelfTest(size.Width > 32 && size.Height > 32, style + ": implausible window size " + size);
                using (Bitmap bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb))
                using (Graphics g = Graphics.FromImage(bitmap))
                {
                    DateTime start = new DateTime(2026, 1, 1, 11, 11, 0);
                    int builds = form.minuteLayerBuildCount;
                    for (int second = 0; second < 60; second++)
                    {
                        form.shownTime = start.AddSeconds(second);
                        g.Clear(Color.Transparent);
                        form.DrawWindowContent(g);
                    }

                    AssertSelfTest(
                        form.minuteLayerBuildCount == builds + 1,
                        style + ": sixty ticks in one minute must build the static layer once, built " + (form.minuteLayerBuildCount - builds));
                    int normalPeak = PeakChannel(bitmap);

                    // The widest digits, a late date and the last second of the minute.
                    form.shownTime = new DateTime(2026, 12, 28, 20, 48, 59);
                    g.Clear(Color.Transparent);
                    form.DrawWindowContent(g);
                    AssertSelfTest(form.MeasureWindowSize() == size, style + ": the window size must not depend on the time shown");

                    form.dimPercentOverride = BurnInProtection.LevelOneLuminancePercent;
                    g.Clear(Color.Transparent);
                    form.DrawWindowContent(g);
                    int dimmedPeak = PeakChannel(bitmap);
                    AssertSelfTest(
                        normalPeak > 200 && dimmedPeak < normalPeak * 60 / 100,
                        style + ": burn-in dimming must lower the drawn luminance: " + dimmedPeak + " vs " + normalPeak);
                    form.dimPercentOverride = 100;
                }

                for (int combination = 0; combination < 3; combination++)
                {
                    WidgetSettings variant = settings.Clone();
                    variant.CenterClockShowSeconds = combination == 1;
                    variant.CenterClockShowDate = combination == 0;
                    form.ApplySettingsForLayoutTest(variant, 2.0f);
                    Size variantSize = form.MeasureWindowSize();
                    using (Bitmap bitmap = new Bitmap(variantSize.Width, variantSize.Height, PixelFormat.Format32bppPArgb))
                    using (Graphics g = Graphics.FromImage(bitmap))
                    {
                        form.shownTime = new DateTime(2026, 11, 26, 14, 27, 38);
                        form.DrawWindowContent(g);
                        AssertSelfTest(PeakChannel(bitmap, 150) > 180, style + ": switch combination " + combination + " drew nothing");
                    }
                }

                form.ApplySettingsForLayoutTest(settings, 4.0f);
                Size doubled = form.MeasureWindowSize();
                AssertSelfTest(
                    Math.Abs(doubled.Width - size.Width * 2) <= 8 && Math.Abs(doubled.Height - size.Height * 2) <= 8,
                    style + ": doubling the scale must double the window: " + doubled + " vs " + size);

                // 200% of a style laid out for most of the screen's width cannot fit; the form has
                // to shrink it rather than hang off both edges.
                WidgetSettings huge = settings.Clone();
                huge.CenterClockScalePercent = WidgetSettings.MaxCenterClockScalePercent;
                form.ApplySettings(huge);
                Rectangle screen = form.ResolveScreenBounds();
                AssertSelfTest(
                    form.Width <= screen.Width && form.Height <= screen.Height,
                    style + ": the window must fit the screen at the largest scale: " + form.Size + " on " + screen.Size);
                form.SetHostHidden(true);
            }
        }
    }

    private static void VerifyMinuteLayerCache()
    {
        WidgetSettings settings = WidgetSettings.CreateDefaults();
        settings.CenterClockStyle = CenterClockStyle.Classic;
        settings.Normalize();
        using (CenterClockWidgetForm form = new CenterClockWidgetForm(settings))
        {
            form.SetLayerScale(2.0f);
            form.dimPercentOverride = 100;
            Size size = form.MeasureWindowSize();
            using (Bitmap bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb))
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                DateTime start = new DateTime(2026, 11, 26, 14, 27, 0);
                for (int second = 0; second < 60; second++)
                {
                    form.shownTime = start.AddSeconds(second);
                    g.Clear(Color.Transparent);
                    form.DrawWindowContent(g);
                }

                AssertSelfTest(
                    form.minuteLayerBuildCount == 1,
                    "sixty ticks inside one minute must build the static layer once, built " + form.minuteLayerBuildCount);

                form.shownTime = start.AddSeconds(60);
                g.Clear(Color.Transparent);
                form.DrawWindowContent(g);
                AssertSelfTest(form.minuteLayerBuildCount == 2, "a new minute must rebuild the static layer");

                form.dimPercentOverride = BurnInProtection.LevelOneLuminancePercent;
                g.Clear(Color.Transparent);
                form.DrawWindowContent(g);
                AssertSelfTest(form.minuteLayerBuildCount == 3, "a burn-in level change must rebuild the static layer");

                // Dimming is done in the colours, so it must actually darken what is drawn: compare
                // the brightest pixel of the two renders.
                int dimmedPeak = PeakChannel(bitmap);
                form.dimPercentOverride = 100;
                g.Clear(Color.Transparent);
                form.DrawWindowContent(g);
                int normalPeak = PeakChannel(bitmap);
                AssertSelfTest(
                    normalPeak > 200 && dimmedPeak < normalPeak * 60 / 100,
                    "burn-in dimming must lower the drawn luminance: " + dimmedPeak + " vs " + normalPeak);
            }
        }
    }

    private static int PeakChannel(Bitmap bitmap)
    {
        return PeakChannel(bitmap, 250);
    }

    // `minimumAlpha` 250 looks only at fully opaque ink (the large digits); a lower value also
    // counts the deliberately translucent parts, such as the hollow style's outline.
    private static int PeakChannel(Bitmap bitmap, int minimumAlpha)
    {
        int peak = 0;
        // A sparse grid is enough: the digits are tens of pixels thick at this scale.
        for (int y = 0; y < bitmap.Height; y += 3)
        {
            for (int x = 0; x < bitmap.Width; x += 3)
            {
                Color pixel = bitmap.GetPixel(x, y);
                if (pixel.A < minimumAlpha)
                {
                    continue;
                }

                peak = Math.Max(peak, Math.Max(pixel.R, Math.Max(pixel.G, pixel.B)));
            }
        }

        return peak;
    }

    private static void VerifyPresenceAndLayer()
    {
        WidgetSettings settings = WidgetSettings.CreateDefaults();
        settings.Normalize();
        using (CenterClockWidgetForm form = new CenterClockWidgetForm(settings))
        {
            form.ApplySettings(settings);
            AssertSelfTest(form.Visible, "an enabled clock must be on screen");
            AssertSelfTest(form.IsClockTimerRunning, "a visible clock must have its next tick scheduled");
            AssertSelfTest(
                !NativeMethods.IsWindowTopMost(form.Handle),
                "the default clock must live on the desktop layer, not in the topmost band");
            AssertSelfTest(
                (NativeMethods.GetWindowLong(form.Handle, NativeMethods.GWL_EXSTYLE) & NativeMethods.WS_EX_TRANSPARENT) != 0,
                "the clock must be click-through");

            // Checked on the computed origin rather than on the live window: during self-tests every
            // shown surface is parked far off screen, and Windows clamps window coordinates to the
            // 16-bit range on the way there, so the live rectangle says nothing about centring.
            // A second, offset monitor proves the screen's own origin is honoured.
            Rectangle[] screens = new Rectangle[]
            {
                form.ResolveScreenBounds(),
                new Rectangle(2880, -300, 2560, 1440),
            };
            for (int i = 0; i < screens.Length; i++)
            {
                Rectangle screen = screens[i];
                Point origin = ResolveOrigin(screen, form.Size);
                Point centre = new Point(origin.X + form.Width / 2, origin.Y + form.Height / 2);
                Point expectedCentre = new Point(screen.Left + screen.Width / 2, screen.Top + screen.Height / 2);
                // The burn-in orbit moves the window by at most three pixels on either axis.
                AssertSelfTest(
                    Math.Abs(centre.X - expectedCentre.X) <= 4 && Math.Abs(centre.Y - expectedCentre.Y) <= 4,
                    "the clock must sit on the screen centre: " + centre + " vs " + expectedCentre);
            }

            AssertSelfTest(form.Size == form.MeasureWindowSize(), "the window must be exactly the measured layout size");

            form.SetHostHidden(true);
            AssertSelfTest(!form.Visible && !form.IsClockTimerRunning, "a host-hidden clock must leave the screen and stop its timer");
            form.SetHostHidden(false);
            AssertSelfTest(form.Visible && form.IsClockTimerRunning, "un-hiding must bring the clock and its timer back");

            form.SetDisplaySuspended(true);
            AssertSelfTest(!form.Visible && !form.IsClockTimerRunning, "display suspend must stop the clock entirely");
            form.SetDisplaySuspended(false);
            AssertSelfTest(form.Visible && form.IsClockTimerRunning, "display resume must restart the clock");

            WidgetSettings onTop = settings.Clone();
            onTop.CenterClockAlwaysOnTop = true;
            form.ApplySettings(onTop);
            AssertSelfTest(NativeMethods.IsWindowTopMost(form.Handle), "always-on-top must put the clock in the topmost band");
            form.ApplySettings(settings);
            AssertSelfTest(!NativeMethods.IsWindowTopMost(form.Handle), "switching always-on-top off must return the clock to the desktop layer");

            // A foreground window that is not the desktop shell never lifts the clock.
            form.NotifyForegroundChanged(form.Handle);
            AssertSelfTest(!NativeMethods.IsWindowTopMost(form.Handle), "an ordinary foreground window must not lift the clock");

            // The show-desktop placement, against a stand-in for the raised shell window: the
            // clock must land immediately above it and stay out of the topmost band.
            using (System.Windows.Forms.Form shellStandIn = new System.Windows.Forms.Form())
            {
                shellStandIn.ShowInTaskbar = false;
                shellStandIn.FormBorderStyle = System.Windows.Forms.FormBorderStyle.None;
                shellStandIn.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
                shellStandIn.Bounds = new Rectangle(-32000, -32000, 64, 64);
                // Shown through SetWindowPos so the stand-in never takes activation.
                NativeMethods.SetWindowPos(
                    shellStandIn.Handle,
                    NativeMethods.HWND_TOP,
                    -32000,
                    -32000,
                    64,
                    64,
                    NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
                NativeMethods.SetWindowPos(
                    form.Handle,
                    NativeMethods.GetInsertAfterDirectlyAbove(shellStandIn.Handle),
                    form.Left,
                    form.Top,
                    form.Width,
                    form.Height,
                    NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
                AssertSelfTest(
                    NativeMethods.IsDirectlyAbove(form.Handle, shellStandIn.Handle),
                    "the show-desktop placement must put the clock immediately above the shell window");
                AssertSelfTest(
                    !NativeMethods.IsWindowTopMost(form.Handle),
                    "the show-desktop placement must not put the clock in the topmost band");
            }

            AssertSelfTest(
                NativeMethods.GetInsertAfterDirectlyAbove(IntPtr.Zero) == NativeMethods.HWND_BOTTOM,
                "an invalid shell handle must fall back to the bottom, never upwards");

            WidgetSettings minutesOnly = settings.Clone();
            minutesOnly.CenterClockShowSeconds = false;
            DateTime pinned = new DateTime(2026, 11, 26, 14, 27, 8, DateTimeKind.Local);
            form.NowProvider = delegate { return pinned; };
            form.ApplySettings(minutesOnly);
            AssertSelfTest(
                form.clockTimer.Interval == 52000 + TimerGuardMs,
                "minutes-only mode must schedule one wake-up at the next minute, got " + form.clockTimer.Interval);
            form.NowProvider = null;

            WidgetSettings disabled = settings.Clone();
            disabled.CenterClockEnabled = false;
            form.ApplySettings(disabled);
            AssertSelfTest(!form.Visible && !form.IsClockTimerRunning, "a disabled clock must be hidden with no timer running");
        }
    }

    private static void AssertSelfTest(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Center clock self-test failed: " + message);
        }
    }

    // ── Render harness ───────────────────────────────────────────────────────────────────────────

    internal static void RenderSamples(string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        DateTime sample = new DateTime(2026, 11, 26, 14, 27, 38, DateTimeKind.Local);
        Color dark = Color.FromArgb(255, 14, 16, 20);
        Color mid = Color.FromArgb(255, 96, 104, 112);
        Color bright = Color.FromArgb(255, 214, 222, 232);

        // One set per style: on a dark, a mid and a bright backdrop, dimmed by burn-in protection,
        // and at true size on a 2880x1800 desktop.
        Array styles = Enum.GetValues(typeof(CenterClockStyle));
        for (int index = 0; index < styles.Length; index++)
        {
            CenterClockStyle style = (CenterClockStyle)styles.GetValue(index);
            if (style == CenterClockStyle.Classic)
            {
                continue;
            }

            WidgetSettings styled = WidgetSettings.CreateDefaults();
            styled.CenterClockStyle = style;
            styled.Normalize();
            string name = "center-clock-" + style.ToString().ToLowerInvariant();
            RenderClock(outputDir, name + "-dark.png", styled, sample, 100, dark);
            RenderClock(outputDir, name + "-mid.png", styled, sample, 100, mid);
            RenderClock(outputDir, name + "-bright.png", styled, sample, 100, bright);
            RenderClock(outputDir, name + "-dimmed.png", styled, sample, BurnInProtection.LevelOneLuminancePercent, dark);
            RenderDesktopPreview(outputDir, name + "-desktop-dark.png", styled, sample, false);
            RenderDesktopPreview(outputDir, name + "-desktop-bright.png", styled, sample, true);
            WidgetSettings bare = styled.Clone();
            bare.CenterClockShowSeconds = false;
            bare.CenterClockShowDate = false;
            RenderClock(outputDir, name + "-time-only.png", bare, sample, 100, dark);
            MeasureRenderCost(styled);
        }

        WidgetSettings defaults = WidgetSettings.CreateDefaults();
        defaults.CenterClockStyle = CenterClockStyle.Classic;
        defaults.Normalize();
        RenderClock(outputDir, "center-clock-default-dark.png", defaults, sample, 100, dark);
        RenderClock(outputDir, "center-clock-default-mid.png", defaults, sample, 100, mid);
        RenderClock(outputDir, "center-clock-default-bright.png", defaults, sample, 100, bright);
        RenderClock(outputDir, "center-clock-dimmed.png", defaults, sample, BurnInProtection.LevelOneLuminancePercent, dark);
        // The widest and the narrowest digits, and an empty progress line: nothing may shift.
        RenderClock(outputDir, "center-clock-0000.png", defaults, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Local), 100, dark);
        RenderClock(outputDir, "center-clock-1111.png", defaults, new DateTime(2026, 12, 28, 11, 11, 59, DateTimeKind.Local), 100, dark);

        WidgetSettings noSeconds = defaults.Clone();
        noSeconds.CenterClockShowSeconds = false;
        RenderClock(outputDir, "center-clock-no-seconds.png", noSeconds, sample, 100, dark);

        WidgetSettings noDate = defaults.Clone();
        noDate.CenterClockShowDate = false;
        RenderClock(outputDir, "center-clock-no-date.png", noDate, sample, 100, dark);

        WidgetSettings timeOnly = noSeconds.Clone();
        timeOnly.CenterClockShowDate = false;
        RenderClock(outputDir, "center-clock-time-only.png", timeOnly, sample, 100, dark);

        RenderDesktopPreview(outputDir, "center-clock-desktop-dark.png", defaults, sample, false);
        RenderDesktopPreview(outputDir, "center-clock-desktop-bright.png", defaults, sample, true);
        MeasureRenderCost(defaults);
        WidgetSettings shipped = WidgetSettings.CreateDefaults();
        shipped.Normalize();
        MeasureLiveTickAlignment(shipped);
    }

    // The real thing, not a model of it: a shown window, the real WinForms timer and the real
    // message loop, for a few seconds. Reports how far after its second boundary each tick actually
    // ran -- the number "precise" has to mean. Measured and printed, not asserted: message-loop
    // latency on a busy machine is not something a test may fail on.
    private static void MeasureLiveTickAlignment(WidgetSettings settings)
    {
        const double WatchSeconds = 5.4;
        bool previousOffscreen = OffscreenPresentationForSelfTest;
        // Off screen: this is a measurement, not something to flash in the middle of the desktop.
        OffscreenPresentationForSelfTest = true;
        try
        {
            using (CenterClockWidgetForm form = new CenterClockWidgetForm(settings))
            {
                System.Collections.Generic.List<double> lateness = new System.Collections.Generic.List<double>();
                int stale = 0;
                form.TickObserver = delegate(DateTime now, DateTime shown)
                {
                    // Positive: the tick ran this long after the boundary whose value it shows.
                    // Negative: it ran early, inside the tolerance, and showed the upcoming value.
                    lateness.Add((now - shown).TotalMilliseconds);
                    if ((now - shown).TotalMilliseconds >= 1000.0)
                    {
                        stale++;
                    }
                };
                form.ApplySettings(settings);
                Stopwatch watch = Stopwatch.StartNew();
                while (watch.Elapsed.TotalSeconds < WatchSeconds)
                {
                    System.Windows.Forms.Application.DoEvents();
                    System.Threading.Thread.Sleep(1);
                }

                if (lateness.Count == 0)
                {
                    Console.WriteLine("live tick alignment: no timer tick observed in " + WatchSeconds + " s");
                    return;
                }

                double worst = double.MinValue;
                double best = double.MaxValue;
                double sum = 0.0;
                for (int i = 0; i < lateness.Count; i++)
                {
                    worst = Math.Max(worst, lateness[i]);
                    best = Math.Min(best, lateness[i]);
                    sum += lateness[i];
                }

                Console.WriteLine(
                    "live tick alignment over " + lateness.Count + " ticks: offset from the second boundary min " +
                    best.ToString("0.0", CultureInfo.InvariantCulture) + " ms, mean " +
                    (sum / lateness.Count).ToString("0.0", CultureInfo.InvariantCulture) + " ms, max " +
                    worst.ToString("0.0", CultureInfo.InvariantCulture) + " ms; stale ticks " + stale);
            }
        }
        finally
        {
            OffscreenPresentationForSelfTest = previousOffscreen;
        }
    }

    private static void RenderClock(
        string outputDir,
        string fileName,
        WidgetSettings settings,
        DateTime shown,
        int dimPercent,
        Color background)
    {
        using (CenterClockWidgetForm form = new CenterClockWidgetForm(settings))
        {
            form.SetLayerScale(2.0f * settings.CenterClockScalePercent / 100.0f);
            form.dimPercentOverride = dimPercent;
            form.shownTime = shown;
            Size size = form.MeasureWindowSize();
            using (Bitmap clock = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb))
            using (Bitmap canvas = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb))
            {
                using (Graphics g = Graphics.FromImage(clock))
                {
                    g.Clear(Color.Transparent);
                    form.DrawWindowContent(g);
                }

                // Composited the way the desktop does it: the clock's own bitmap, alpha-blended
                // over whatever is behind the window.
                using (Graphics g = Graphics.FromImage(canvas))
                {
                    g.Clear(background);
                    g.DrawImage(clock, new Rectangle(0, 0, size.Width, size.Height), 0, 0, size.Width, size.Height, GraphicsUnit.Pixel);
                }

                string path = Path.Combine(outputDir, fileName);
                canvas.Save(path, ImageFormat.Png);
                Console.WriteLine(fileName + " -> " + path + " (" + size.Width + "x" + size.Height + ")");
            }
        }
    }

    // The clock at its real size on a 2880x1800 panel (the UX3407N at 200%), saved at half
    // resolution: this is the sample that shows whether the size and the scrim are right, which a
    // tight crop cannot.
    private static void RenderDesktopPreview(
        string outputDir,
        string fileName,
        WidgetSettings settings,
        DateTime shown,
        bool brightWallpaper)
    {
        const int ScreenWidth = 2880;
        const int ScreenHeight = 1800;
        using (CenterClockWidgetForm form = new CenterClockWidgetForm(settings))
        {
            form.SetLayerScale(2.0f * settings.CenterClockScalePercent / 100.0f);
            form.dimPercentOverride = 100;
            form.shownTime = shown;
            Size size = form.MeasureWindowSize();
            using (Bitmap clock = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb))
            using (Bitmap screen = new Bitmap(ScreenWidth, ScreenHeight, PixelFormat.Format32bppPArgb))
            using (Bitmap half = new Bitmap(ScreenWidth / 2, ScreenHeight / 2, PixelFormat.Format32bppPArgb))
            {
                using (Graphics g = Graphics.FromImage(clock))
                {
                    g.Clear(Color.Transparent);
                    form.DrawWindowContent(g);
                }

                using (Graphics g = Graphics.FromImage(screen))
                {
                    Rectangle all = new Rectangle(0, 0, ScreenWidth, ScreenHeight);
                    using (LinearGradientBrush wallpaper = brightWallpaper
                        ? new LinearGradientBrush(all, Color.FromArgb(255, 236, 196, 150), Color.FromArgb(255, 120, 170, 226), 55.0f)
                        : new LinearGradientBrush(all, Color.FromArgb(255, 10, 12, 18), Color.FromArgb(255, 34, 30, 52), 55.0f))
                    {
                        g.FillRectangle(wallpaper, all);
                    }

                    g.DrawImage(
                        clock,
                        new Rectangle((ScreenWidth - size.Width) / 2, (ScreenHeight - size.Height) / 2, size.Width, size.Height),
                        0,
                        0,
                        size.Width,
                        size.Height,
                        GraphicsUnit.Pixel);
                }

                using (Graphics g = Graphics.FromImage(half))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(screen, new Rectangle(0, 0, half.Width, half.Height));
                }

                string path = Path.Combine(outputDir, fileName);
                half.Save(path, ImageFormat.Png);
                Console.WriteLine(fileName + " -> " + path + " (" + half.Width + "x" + half.Height + ")");
            }
        }
    }

    // What one tick costs in drawing time, measured rather than asserted: a second tick (cached
    // layer copy + seconds) against a minute tick (full static rebuild). Presenting the bitmap to
    // the desktop is not included -- there is no window here to present to.
    private static void MeasureRenderCost(WidgetSettings settings)
    {
        using (CenterClockWidgetForm form = new CenterClockWidgetForm(settings))
        {
            form.SetLayerScale(2.0f);
            form.dimPercentOverride = 100;
            Size size = form.MeasureWindowSize();
            using (Bitmap bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb))
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                DateTime start = new DateTime(2026, 11, 26, 14, 27, 0, DateTimeKind.Local);
                form.shownTime = start;
                form.DrawWindowContent(g);

                const int SecondTicks = 600;
                Stopwatch watch = Stopwatch.StartNew();
                for (int i = 0; i < SecondTicks; i++)
                {
                    form.shownTime = start.AddSeconds(i % 60);
                    g.Clear(Color.Transparent);
                    form.DrawWindowContent(g);
                }

                watch.Stop();
                double secondMs = watch.Elapsed.TotalMilliseconds / SecondTicks;

                const int MinuteTicks = 60;
                watch = Stopwatch.StartNew();
                for (int i = 0; i < MinuteTicks; i++)
                {
                    form.shownTime = start.AddMinutes(i + 1);
                    g.Clear(Color.Transparent);
                    form.DrawWindowContent(g);
                }

                watch.Stop();
                double minuteMs = watch.Elapsed.TotalMilliseconds / MinuteTicks;
                Console.WriteLine(
                    settings.CenterClockStyle + " draw cost at " + size.Width + "x" + size.Height +
                    ": second tick " + secondMs.ToString("0.000", CultureInfo.InvariantCulture) + " ms" +
                    ", minute tick " + minuteMs.ToString("0.000", CultureInfo.InvariantCulture) + " ms");
            }
        }
    }
}
