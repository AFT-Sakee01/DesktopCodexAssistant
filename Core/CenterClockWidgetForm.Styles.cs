using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;

// The six large styles of the centre clock. Classic (the original compact layout) stays in the
// Layout partial; everything here goes through StyleRenderer.
//
//   Tape      time above a ruler of minutes that slides under a fixed needle        (default)
//   Horizon   time resting on a line two thirds of the screen wide
//   Duo       hours in the heaviest weight, minutes in the lightest, no colon
//   Orbit     a ring of sixty ticks, the second as a point of light walking round it
//   Oriental  hours stacked over minutes, the date set vertically, seconds in a seal
//   Hollow    giant outlined digits that fill with water as the minute passes
//
// The contract every style keeps, because the form's cost and burn-in guarantees rest on it:
//
//   DrawMinute   everything that changes at most once a minute. Called once per minute into the
//                cached layer the form copies on every tick.
//   DrawSeconds  only what a second changes, drawn over that copy.
//   Measure      a window size that depends on settings and scale, never on the time shown.
//   colours      every lit colour goes through Tone(), which applies the shared burn-in dimming;
//                only black (glow, shadow) is exempt. The slow pixel orbit is applied by the form
//                to the whole window, so no style can opt out of it.
internal enum CenterClockStyle
{
    Tape,
    Horizon,
    Duo,
    Orbit,
    Oriental,
    Hollow,
    Classic
}

internal sealed partial class CenterClockWidgetForm
{
    private static readonly string[] LightFamilies = new string[] { "Segoe UI Light", "Segoe UI Semilight", "Segoe UI", DesignTokens.UiFontFamily };
    private static readonly string[] BlackFamilies = new string[] { "Segoe UI Black", "Segoe UI", DesignTokens.UiFontFamily };
    private static readonly string[] SemiboldFamilies = new string[] { "Segoe UI Semibold", "Segoe UI", DesignTokens.UiFontFamily };
    private static readonly string[] UiFamilies = new string[] { DesignTokens.UiFontFamily, "Segoe UI" };
    private static readonly string[] MinchoLightFamilies = new string[] { "Yu Mincho Light", "Yu Mincho", "Cambria", "Georgia" };
    private static readonly string[] MinchoFamilies = new string[] { "Yu Mincho", "DengXian", "SimSun", DesignTokens.UiFontFamily };
    private static readonly string[] MinchoBoldFamilies = new string[] { "Yu Mincho Demibold", "Yu Mincho", "Cambria", "Georgia" };
    // A static face on purpose. Variable fonts such as Bahnschrift build glyphs from overlapping
    // contours; filled, nobody can tell, but stroked as an outline every overlap shows as a line
    // through the digit (and the water would be drawn twice where they cross).
    private static readonly string[] GiantFamilies = new string[] { "Segoe UI", DesignTokens.UiFontFamily };
    private static readonly Color Vermilion = Color.FromArgb(198, 59, 44);
    private static readonly Color SealInk = Color.FromArgb(255, 245, 238);
    private static readonly string[] ChineseDigits = new string[] { "", "一", "二", "三", "四", "五", "六", "七", "八", "九", "十" };

    private StyleRenderer renderer;
    private string rendererKey = string.Empty;

    private CenterClockStyle Style
    {
        get { return this.CurrentSettings == null ? CenterClockStyle.Tape : this.CurrentSettings.CenterClockStyle; }
    }

    private StyleRenderer EnsureRenderer()
    {
        string key = BuildLayoutKey();
        if (this.renderer != null && string.Equals(key, this.rendererKey, StringComparison.Ordinal))
        {
            return this.renderer;
        }

        DisposeRenderer();
        StyleRenderer next;
        switch (Style)
        {
            case CenterClockStyle.Horizon: next = new HorizonRenderer(this); break;
            case CenterClockStyle.Duo: next = new DuoRenderer(this); break;
            case CenterClockStyle.Orbit: next = new OrbitRenderer(this); break;
            case CenterClockStyle.Oriental: next = new OrientalRenderer(this); break;
            case CenterClockStyle.Hollow: next = new HollowRenderer(this); break;
            default: next = new TapeRenderer(this); break;
        }

        using (Bitmap probe = new Bitmap(1, 1, PixelFormat.Format32bppPArgb))
        using (Graphics g = Graphics.FromImage(probe))
        {
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            next.Measure(g);
        }

        this.renderer = next;
        this.rendererKey = key;
        return next;
    }

    private void DisposeRenderer()
    {
        if (this.renderer != null)
        {
            this.renderer.Dispose();
            this.renderer = null;
        }

        this.rendererKey = string.Empty;
        DisposeMinuteLayer();
    }

    internal static string FormatDateWeekFirst(DateTime value)
    {
        return WeekdayNames[(int)value.DayOfWeek] + "　" +
            value.Month.ToString(CultureInfo.InvariantCulture) + "月" +
            value.Day.ToString(CultureInfo.InvariantCulture) + "日";
    }

    // 1..31 in Chinese numerals, for the vertical date: 十, 十一, 二十, 二十六, 三十一.
    internal static string ChineseNumber(int value)
    {
        if (value <= 10)
        {
            return ChineseDigits[Math.Max(0, value)];
        }

        if (value < 20)
        {
            return "十" + ChineseDigits[value - 10];
        }

        return ChineseDigits[value / 10] + "十" + ChineseDigits[value % 10];
    }

    internal static string FormatDateVertical(DateTime value)
    {
        return ChineseNumber(value.Month) + "月" + ChineseNumber(value.Day) + "日　" + WeekdayNames[(int)value.DayOfWeek];
    }

    // One typeface at one size, with the measurements a clock needs from it: the advance of every
    // digit, the cell that holds the widest one, and where the digits' ink sits under the origin.
    private sealed class Face
    {
        public FontFamily Family;
        public FontStyle Style;
        public float Em;
        public float[] DigitAdvance = new float[10];
        public float Cell;
        public float InkTop;
        public float InkHeight;
        public float ColonAdvance;
        public float ColonLift;

        public float InkBottom
        {
            get { return this.InkTop + this.InkHeight; }
        }
    }

    private abstract class StyleRenderer : IDisposable
    {
        protected readonly CenterClockWidgetForm Owner;
        protected readonly float K;
        protected readonly bool Seconds;
        protected readonly bool Date;
        protected readonly StringFormat Format;
        private readonly List<FontFamily> families = new List<FontFamily>();

        public Size WindowSize;

        protected StyleRenderer(CenterClockWidgetForm owner)
        {
            this.Owner = owner;
            this.K = owner.LayerScale;
            this.Seconds = owner.ShowSeconds;
            this.Date = owner.ShowDate;
            this.Format = CreateTypographicFormat();
        }

        public abstract void Measure(Graphics g);

        public abstract void DrawMinute(Graphics g, DateTime shown, int dim);

        public abstract void DrawSeconds(Graphics g, DateTime shown, int dim);

        public virtual void Dispose()
        {
            for (int i = 0; i < this.families.Count; i++)
            {
                this.families[i].Dispose();
            }

            this.families.Clear();
            this.Format.Dispose();
        }

        // Logical pixels to device pixels.
        protected float U(float logical)
        {
            return logical * this.K;
        }

        protected int PadX
        {
            get { return (int)Math.Round(U(PadXLogical)); }
        }

        protected int PadY
        {
            get { return (int)Math.Round(U(PadYLogical)); }
        }

        protected FontFamily Family(string[] candidates)
        {
            FontFamily family = ResolveFamily(candidates);
            this.families.Add(family);
            return family;
        }

        protected Face MakeFace(Graphics g, string[] candidates, bool bold, float emLogical)
        {
            Face face = new Face();
            face.Family = Family(candidates);
            face.Style = bold && face.Family.IsStyleAvailable(FontStyle.Bold) ? FontStyle.Bold : FontStyle.Regular;
            face.Em = Math.Max(6.0f, U(emLogical));
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            using (Font font = new Font(face.Family, face.Em, face.Style, GraphicsUnit.Pixel))
            {
                for (int digit = 0; digit < 10; digit++)
                {
                    face.DigitAdvance[digit] = g.MeasureString(
                        digit.ToString(CultureInfo.InvariantCulture), font, PointF.Empty, this.Format).Width;
                    face.Cell = Math.Max(face.Cell, face.DigitAdvance[digit]);
                }

                face.ColonAdvance = g.MeasureString(":", font, PointF.Empty, this.Format).Width;
            }

            using (GraphicsPath digits = new GraphicsPath())
            using (GraphicsPath colon = new GraphicsPath())
            {
                digits.AddString("0123456789", face.Family, (int)face.Style, face.Em, PointF.Empty, this.Format);
                colon.AddString(":", face.Family, (int)face.Style, face.Em, PointF.Empty, this.Format);
                RectangleF digitInk = digits.GetBounds();
                RectangleF colonInk = colon.GetBounds();
                face.InkTop = digitInk.Top;
                face.InkHeight = digitInk.Height;
                // A text face sets its colon for lowercase; lift it to the digits' vertical centre.
                face.ColonLift = (digitInk.Top + digitInk.Height / 2.0f) - (colonInk.Top + colonInk.Height / 2.0f);
            }

            return face;
        }

        protected float Advance(Graphics g, Face face, string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0.0f;
            }

            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            using (Font font = new Font(face.Family, face.Em, face.Style, GraphicsUnit.Pixel))
            {
                return g.MeasureString(text, font, PointF.Empty, this.Format).Width;
            }
        }

        // Width of digits (and colons) laid out in cells -- needs no Graphics, so the per-second
        // path can centre a label without measuring anything.
        protected static float CellWidth(Face face, string text)
        {
            float width = 0.0f;
            for (int i = 0; i < text.Length; i++)
            {
                width += text[i] == ':' ? face.ColonAdvance : face.Cell;
            }

            return width;
        }

        // Digits each centred in a cell as wide as the widest digit, so nothing shifts when one
        // changes; a colon takes its own advance and is lifted. `originY` is the top of the em box.
        protected float AddCells(GraphicsPath digits, GraphicsPath colons, Face face, string text, float x, float originY)
        {
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == ':')
                {
                    (colons ?? digits).AddString(":", face.Family, (int)face.Style, face.Em, new PointF(x, originY + face.ColonLift), this.Format);
                    x += face.ColonAdvance;
                    continue;
                }

                int digit = c - '0';
                float advance = digit >= 0 && digit <= 9 ? face.DigitAdvance[digit] : face.Cell;
                digits.AddString(c.ToString(), face.Family, (int)face.Style, face.Em, new PointF(x + (face.Cell - advance) / 2.0f, originY), this.Format);
                x += face.Cell;
            }

            return x;
        }

        protected void AddText(GraphicsPath path, Face face, string text, float x, float originY)
        {
            if (!string.IsNullOrEmpty(text))
            {
                path.AddString(text, face.Family, (int)face.Style, face.Em, new PointF(x, originY), this.Format);
            }
        }

        // Letter-spaced text, one glyph at a time. Returns the x after the last glyph's tracking.
        protected float AddTracked(Graphics g, GraphicsPath path, Face face, string text, float x, float originY, float tracking)
        {
            for (int i = 0; i < text.Length; i++)
            {
                string glyph = text.Substring(i, 1);
                if (path != null)
                {
                    path.AddString(glyph, face.Family, (int)face.Style, face.Em, new PointF(x, originY), this.Format);
                }

                x += Advance(g, face, glyph) + tracking;
            }

            return x;
        }

        // GraphicsPath.AddPath throws on an empty source, and a switched-off row is exactly that.
        protected static void Append(GraphicsPath target, GraphicsPath source)
        {
            if (source.PointCount > 0)
            {
                target.AddPath(source, false);
            }
        }

        protected static Color Tone(Color color, int alpha, int dim)
        {
            return Dim(DesignTokens.WithAlpha(color, alpha), dim);
        }

        protected static void Prepare(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingMode = CompositingMode.SourceOver;
        }

        protected void Glow(Graphics g, GraphicsPath path, bool large)
        {
            if (path.PointCount == 0)
            {
                return;
            }

            if (large)
            {
                this.Owner.StrokeGlow(g, path, TimeGlowWidthLogical, TimeGlowPasses, TimeGlowPeakAlpha);
            }
            else
            {
                this.Owner.StrokeGlow(g, path, RowGlowWidthLogical, RowGlowPasses, RowGlowPeakAlpha);
            }
        }

        protected void Fill(Graphics g, GraphicsPath path, Color color)
        {
            if (path.PointCount == 0)
            {
                return;
            }

            using (SolidBrush brush = new SolidBrush(color))
            {
                g.FillPath(brush, path);
            }
        }

        // A dark copy offset down-right, then the shape itself.
        protected void FillShadowed(Graphics g, GraphicsPath path, Color color, float offsetLogical, int shadowAlpha)
        {
            if (path.PointCount == 0)
            {
                return;
            }

            float offset = Math.Max(1.0f, U(offsetLogical));
            GraphicsState state = g.Save();
            g.TranslateTransform(offset, offset);
            Fill(g, path, Color.FromArgb(shadowAlpha, 0, 0, 0));
            g.Restore(state);
            Fill(g, path, color);
        }

        protected void FillRect(Graphics g, Color color, float x, float y, float width, float height)
        {
            if (width <= 0.0f || height <= 0.0f)
            {
                return;
            }

            using (SolidBrush brush = new SolidBrush(color))
            {
                g.FillRectangle(brush, x, y, width, height);
            }
        }

        // Two digits of seconds in cells, with a small shadow. The glow under them is drawn once a
        // minute for the shape "88" (AddSecondsPlaceholder), which covers any two digits.
        protected void DrawSecondsDigits(Graphics g, Face face, int second, float x, float originY, Color color)
        {
            using (GraphicsPath path = new GraphicsPath())
            {
                AddCells(path, null, face, second.ToString("00", CultureInfo.InvariantCulture), x, originY);
                FillShadowed(g, path, color, 1.0f, 150);
            }
        }

        protected void AddSecondsPlaceholder(GraphicsPath path, Face face, float x, float originY)
        {
            AddCells(path, null, face, "88", x, originY);
        }
    }

    // ── Tape ─────────────────────────────────────────────────────────────────────────────────────

    private sealed class TapeRenderer : StyleRenderer
    {
        private const float ContentLogical = 1160.0f;
        private const float StepLogical = 24.0f;
        private Face time;
        private Face sec;
        private Face minuteLabel;
        private Face hourLabel;
        private Face date;
        private float centreX;
        private float content;
        private float timeLeft;
        private float timeOriginY;
        private float timeInkBottom;
        private float tapeTop;
        private float dateOriginY;

        public TapeRenderer(CenterClockWidgetForm owner) : base(owner)
        {
        }

        public override void Measure(Graphics g)
        {
            this.time = MakeFace(g, LightFamilies, false, 168.0f);
            this.sec = MakeFace(g, SemiboldFamilies, false, 34.0f);
            this.minuteLabel = MakeFace(g, UiFamilies, false, 15.0f);
            this.hourLabel = MakeFace(g, UiFamilies, false, 19.0f);
            this.date = MakeFace(g, UiFamilies, false, 20.0f);
            this.content = U(ContentLogical);
            int width = (int)Math.Ceiling(this.content) + PadX * 2;
            this.centreX = width / 2.0f;
            float timeWidth = CellWidth(this.time, "00:00");
            this.timeLeft = this.centreX - timeWidth / 2.0f;
            float y = PadY;
            this.timeOriginY = y - this.time.InkTop;
            y += this.time.InkHeight;
            this.timeInkBottom = y;
            y += U(50.0f);
            this.tapeTop = (float)Math.Round(y);
            // Ticks reach 34 below the top; the labels sit under them and end near 68.
            y = this.tapeTop + U(46.0f) + this.hourLabel.InkHeight + U(6.0f);
            if (this.Date)
            {
                y += U(18.0f);
                this.dateOriginY = y - this.date.InkTop;
                y += this.date.InkHeight * 1.3f;
            }

            this.WindowSize = new Size(width, (int)Math.Ceiling(y) + PadY);
        }

        public override void DrawMinute(Graphics g, DateTime shown, int dim)
        {
            Prepare(g);
            using (GraphicsPath digits = new GraphicsPath())
            using (GraphicsPath colon = new GraphicsPath())
            using (GraphicsPath small = new GraphicsPath())
            using (GraphicsPath dateText = new GraphicsPath())
            {
                float right = AddCells(digits, colon, this.time, shown.ToString("HH:mm", CultureInfo.InvariantCulture), this.timeLeft, this.timeOriginY);
                if (this.Seconds)
                {
                    AddSecondsPlaceholder(small, this.sec, right + U(14.0f), SecondsOriginY());
                }

                if (this.Date)
                {
                    string text = FormatDate(shown);
                    AddText(dateText, this.date, text, this.centreX - Advance(g, this.date, text) / 2.0f, this.dateOriginY);
                    Append(small, dateText);
                }

                using (GraphicsPath large = new GraphicsPath(FillMode.Winding))
                {
                    Append(large, digits);
                    Append(large, colon);
                    Glow(g, large, true);
                }

                Glow(g, small, false);
                FillShadowed(g, digits, Tone(DesignTokens.Colors.TextStrong, 255, dim), ShadowOffsetLogical, 84);
                FillShadowed(g, colon, Tone(DesignTokens.Colors.TextStrong, 176, dim), ShadowOffsetLogical, 84);
                FillShadowed(g, dateText, Tone(DesignTokens.Colors.TextMuted, 236, dim), 1.0f, 150);
            }

            if (!this.Seconds)
            {
                // With seconds off the tape still marks the minute; it just moves once a minute.
                DrawTape(g, shown, 0.0f, dim);
            }
        }

        public override void DrawSeconds(Graphics g, DateTime shown, int dim)
        {
            Prepare(g);
            DrawTape(g, shown, shown.Second / 60.0f, dim);
            DrawSecondsDigits(
                g,
                this.sec,
                shown.Second,
                this.timeLeft + CellWidth(this.time, "00:00") + U(14.0f),
                SecondsOriginY(),
                Tone(DesignTokens.Colors.Accent, 255, dim));
        }

        // Seconds share the big digits' baseline.
        private float SecondsOriginY()
        {
            return this.timeInkBottom - this.sec.InkBottom;
        }

        // The ruler. "Now" is always under the needle at the centre: the tape is drawn shifted left
        // by the fraction of the minute already spent. Drawn tick by tick rather than as a moving
        // bitmap so each mark can carry the edge fade for where it currently is -- the fade is
        // fixed to the window, the marks are not.
        private void DrawTape(Graphics g, DateTime shown, float fraction, int dim)
        {
            DateTime minute = new DateTime(shown.Ticks - (shown.Ticks % TimeSpan.TicksPerMinute), shown.Kind);
            float step = U(StepLogical);
            float half = this.content / 2.0f;
            float thin = Math.Max(1.0f, U(1.0f));
            float shadow = Math.Max(1.0f, U(1.0f));
            int reach = (int)Math.Ceiling(half / step) + 1;
            for (int k = -reach; k <= reach; k++)
            {
                float x = this.centreX + (k - fraction) * step;
                float distance = Math.Abs(x - this.centreX) / half;
                if (distance >= 1.0f)
                {
                    continue;
                }

                // Full strength across the middle 60%, fading to nothing at both ends.
                float fade = distance <= 0.6f ? 1.0f : (1.0f - distance) / 0.4f;
                DateTime mark = minute.AddMinutes(k);
                bool hour = mark.Minute == 0;
                bool five = mark.Minute % 5 == 0;
                float height = U(hour ? 34.0f : (five ? 22.0f : 12.0f));
                float width = hour ? thin * 2.0f : thin;
                int alpha = (int)Math.Round((hour ? 255 : (five ? 184 : 108)) * fade);
                FillRect(g, Color.FromArgb((int)Math.Round(120 * fade), 0, 0, 0), x - width / 2.0f + shadow, this.tapeTop + shadow, width, height);
                FillRect(g, Tone(Color.White, alpha, dim), x - width / 2.0f, this.tapeTop, width, height);

                if (!hour && mark.Minute % 10 != 0)
                {
                    continue;
                }

                Face face = hour ? this.hourLabel : this.minuteLabel;
                string label = hour
                    ? mark.ToString("HH", CultureInfo.InvariantCulture) + ":00"
                    : mark.ToString("mm", CultureInfo.InvariantCulture);
                using (GraphicsPath path = new GraphicsPath())
                {
                    float labelTop = this.tapeTop + U(46.0f) + (this.hourLabel.InkHeight - face.InkHeight);
                    AddCells(path, null, face, label, x - CellWidth(face, label) / 2.0f, labelTop - face.InkTop);
                    Color color = hour
                        ? Tone(DesignTokens.Colors.TextStrong, (int)Math.Round(255 * fade), dim)
                        : Tone(DesignTokens.Colors.TextMuted, (int)Math.Round(236 * fade), dim);
                    FillShadowed(g, path, color, 1.0f, (int)Math.Round(160 * fade));
                }
            }

            float needle = Math.Max(2.0f, U(2.0f));
            float needleHeight = U(40.0f);
            FillRect(g, Tone(DesignTokens.Colors.Accent, 46, dim), this.centreX - needle * 2.5f, this.tapeTop - U(2.0f), needle * 5.0f, needleHeight + U(4.0f));
            FillRect(g, Tone(DesignTokens.Colors.Accent, 96, dim), this.centreX - needle * 1.5f, this.tapeTop - U(1.0f), needle * 3.0f, needleHeight + U(2.0f));
            FillRect(g, Tone(DesignTokens.Colors.Accent, 255, dim), this.centreX - needle / 2.0f, this.tapeTop, needle, needleHeight);
        }
    }

    // ── Horizon ──────────────────────────────────────────────────────────────────────────────────

    private sealed class HorizonRenderer : StyleRenderer
    {
        private const float ContentLogical = 960.0f;
        private Face time;
        private Face sec;
        private Face date;
        private float left;
        private float content;
        private float timeLeft;
        private float timeOriginY;
        private RectangleF line;
        private float rowBottom;

        public HorizonRenderer(CenterClockWidgetForm owner) : base(owner)
        {
        }

        public override void Measure(Graphics g)
        {
            this.time = MakeFace(g, LightFamilies, false, 220.0f);
            this.sec = MakeFace(g, SemiboldFamilies, false, 27.0f);
            this.date = MakeFace(g, UiFamilies, false, 21.0f);
            this.content = U(ContentLogical);
            int width = (int)Math.Ceiling(this.content) + PadX * 2;
            this.left = (width - this.content) / 2.0f;
            this.timeLeft = width / 2.0f - CellWidth(this.time, "00:00") / 2.0f;
            float y = PadY;
            this.timeOriginY = y - this.time.InkTop;
            y += this.time.InkHeight + U(52.0f);
            float thickness = Math.Max(1.0f, (float)Math.Round(U(2.0f)));
            this.line = new RectangleF(this.left, (float)Math.Round(y), this.content, thickness);
            y = this.line.Bottom + (this.Seconds ? U(14.0f) : 0.0f);
            if (this.Seconds || this.Date)
            {
                y += U(14.0f);
                this.rowBottom = y + Math.Max(this.sec.InkHeight, this.date.InkHeight);
                y = this.rowBottom + this.date.InkHeight * 0.3f;
            }

            this.WindowSize = new Size(width, (int)Math.Ceiling(y) + PadY);
        }

        public override void DrawMinute(Graphics g, DateTime shown, int dim)
        {
            Prepare(g);
            using (GraphicsPath digits = new GraphicsPath())
            using (GraphicsPath colon = new GraphicsPath())
            using (GraphicsPath small = new GraphicsPath(FillMode.Winding))
            using (GraphicsPath dateText = new GraphicsPath())
            {
                AddCells(digits, colon, this.time, shown.ToString("HH:mm", CultureInfo.InvariantCulture), this.timeLeft, this.timeOriginY);
                small.AddRectangle(this.line);
                if (this.Seconds)
                {
                    AddSecondsPlaceholder(small, this.sec, this.line.Right - this.sec.Cell * 2.0f, this.rowBottom - this.sec.InkBottom);
                }

                if (this.Date)
                {
                    string text = FormatDate(shown);
                    // Under the line's left end beside the seconds; centred when it has the row alone.
                    float x = this.Seconds ? this.left : this.left + (this.content - Advance(g, this.date, text)) / 2.0f;
                    AddText(dateText, this.date, text, x, this.rowBottom - this.date.InkBottom);
                    Append(small, dateText);
                }

                using (GraphicsPath large = new GraphicsPath(FillMode.Winding))
                {
                    Append(large, digits);
                    Append(large, colon);
                    Glow(g, large, true);
                }

                Glow(g, small, false);
                FillShadowed(g, digits, Tone(DesignTokens.Colors.TextStrong, 255, dim), ShadowOffsetLogical, 84);
                FillShadowed(g, colon, Tone(DesignTokens.Colors.TextStrong, 176, dim), ShadowOffsetLogical, 84);
                FillRect(g, Tone(Color.White, 62, dim), this.line.Left, this.line.Top, this.line.Width, this.line.Height);
                if (this.Seconds)
                {
                    // A mark every five seconds, so the line reads as a scale and not only a bar.
                    float tick = Math.Max(1.0f, U(1.0f));
                    for (int i = 0; i <= 12; i++)
                    {
                        float x = this.line.Left + (this.line.Width - tick) * i / 12.0f;
                        FillRect(g, Tone(Color.White, 108, dim), x, this.line.Bottom + U(5.0f), tick, U(7.0f));
                    }
                }

                FillShadowed(g, dateText, Tone(DesignTokens.Colors.TextMuted, 236, dim), 1.0f, 150);
            }
        }

        public override void DrawSeconds(Graphics g, DateTime shown, int dim)
        {
            Prepare(g);
            FillRect(g, Tone(DesignTokens.Colors.Accent, 255, dim), this.line.Left, this.line.Top, this.line.Width * shown.Second / 60.0f, this.line.Height);
            DrawSecondsDigits(
                g,
                this.sec,
                shown.Second,
                this.line.Right - this.sec.Cell * 2.0f,
                this.rowBottom - this.sec.InkBottom,
                Tone(DesignTokens.Colors.Accent, 255, dim));
        }
    }

    // ── Duo ──────────────────────────────────────────────────────────────────────────────────────

    private sealed class DuoRenderer : StyleRenderer
    {
        private Face hours;
        private Face minutes;
        private Face sec;
        private Face caption;
        private float digitsLeft;
        private float digitsWidth;
        private float originY;
        private float inkTop;
        private RectangleF rule;
        private float captionOriginY;
        private float tracking;
        private float centreX;

        public DuoRenderer(CenterClockWidgetForm owner) : base(owner)
        {
        }

        public override void Measure(Graphics g)
        {
            this.hours = MakeFace(g, BlackFamilies, true, 272.0f);
            this.minutes = MakeFace(g, LightFamilies, false, 272.0f);
            this.sec = MakeFace(g, SemiboldFamilies, false, 30.0f);
            this.caption = MakeFace(g, UiFamilies, false, 21.0f);
            this.tracking = this.caption.Em * 0.46f;
            this.digitsWidth = this.hours.Cell * 2.0f + U(20.0f) + this.minutes.Cell * 2.0f;
            // The seconds hang off the top-right corner; the same space is reserved on the left so
            // the big digits stay on the screen's centre line.
            float side = this.Seconds ? this.sec.Cell * 2.0f + U(10.0f) : 0.0f;
            float captionWidth = this.Date ? AddTracked(g, null, this.caption, "星期日　88月88日", 0.0f, 0.0f, this.tracking) : 0.0f;
            float content = Math.Max(this.digitsWidth + side * 2.0f, captionWidth);
            int width = (int)Math.Ceiling(content) + PadX * 2;
            this.centreX = width / 2.0f;
            this.digitsLeft = this.centreX - this.digitsWidth / 2.0f;
            // Same size, so one origin puts both weights on one baseline.
            this.inkTop = PadY;
            this.originY = this.inkTop - Math.Min(this.hours.InkTop, this.minutes.InkTop);
            float y = this.originY + Math.Max(this.hours.InkBottom, this.minutes.InkBottom);
            if (this.Seconds)
            {
                y += U(44.0f);
                this.rule = new RectangleF(this.digitsLeft, (float)Math.Round(y), this.digitsWidth, Math.Max(1.0f, (float)Math.Round(U(1.0f))));
                y = this.rule.Bottom;
            }

            if (this.Date)
            {
                y += U(this.Seconds ? 22.0f : 40.0f);
                this.captionOriginY = y - this.caption.InkTop;
                y += this.caption.InkHeight * 1.3f;
            }

            this.WindowSize = new Size(width, (int)Math.Ceiling(y) + PadY);
        }

        private float SecondsLeft
        {
            get { return this.digitsLeft + this.digitsWidth + U(8.0f); }
        }

        private float SecondsOriginY
        {
            get { return this.inkTop + U(4.0f) - this.sec.InkTop; }
        }

        public override void DrawMinute(Graphics g, DateTime shown, int dim)
        {
            Prepare(g);
            using (GraphicsPath big = new GraphicsPath(FillMode.Winding))
            using (GraphicsPath small = new GraphicsPath(FillMode.Winding))
            using (GraphicsPath captionText = new GraphicsPath())
            {
                float x = AddCells(big, null, this.hours, shown.ToString("HH", CultureInfo.InvariantCulture), this.digitsLeft, this.originY);
                AddCells(big, null, this.minutes, shown.ToString("mm", CultureInfo.InvariantCulture), x + U(20.0f), this.originY);
                if (this.Seconds)
                {
                    small.AddRectangle(this.rule);
                    AddSecondsPlaceholder(small, this.sec, SecondsLeft, SecondsOriginY);
                }

                if (this.Date)
                {
                    string text = FormatDateWeekFirst(shown);
                    float width = AddTracked(g, null, this.caption, text, 0.0f, 0.0f, this.tracking) - this.tracking;
                    AddTracked(g, captionText, this.caption, text, this.centreX - width / 2.0f, this.captionOriginY, this.tracking);
                    Append(small, captionText);
                }

                Glow(g, big, true);
                Glow(g, small, false);
                FillShadowed(g, big, Tone(DesignTokens.Colors.TextStrong, 255, dim), ShadowOffsetLogical, 84);
                if (this.Seconds)
                {
                    FillRect(g, Tone(Color.White, 66, dim), this.rule.Left, this.rule.Top, this.rule.Width, this.rule.Height);
                }

                FillShadowed(g, captionText, Tone(DesignTokens.Colors.TextMuted, 236, dim), 1.0f, 150);
            }
        }

        public override void DrawSeconds(Graphics g, DateTime shown, int dim)
        {
            Prepare(g);
            float thick = Math.Max(2.0f, U(3.0f));
            FillRect(
                g,
                Tone(DesignTokens.Colors.Accent, 255, dim),
                this.rule.Left,
                this.rule.Top + this.rule.Height / 2.0f - thick / 2.0f,
                this.rule.Width * shown.Second / 60.0f,
                thick);
            DrawSecondsDigits(g, this.sec, shown.Second, SecondsLeft, SecondsOriginY, Tone(DesignTokens.Colors.Accent, 255, dim));
        }
    }

    // ── Orbit ────────────────────────────────────────────────────────────────────────────────────

    private sealed class OrbitRenderer : StyleRenderer
    {
        private const float DayRadius = 292.0f;
        private const float SecondRadius = 262.0f;
        private Face time;
        private Face sec;
        private Face date;
        private PointF centre;
        private float timeOriginY;
        private float dateOriginY;
        private float secOriginY;

        public OrbitRenderer(CenterClockWidgetForm owner) : base(owner)
        {
        }

        public override void Measure(Graphics g)
        {
            this.time = MakeFace(g, LightFamilies, false, 132.0f);
            this.sec = MakeFace(g, SemiboldFamilies, false, 22.0f);
            this.date = MakeFace(g, UiFamilies, false, 20.0f);
            // The outer ring plus room for the travelling point's halo.
            int side = (int)Math.Ceiling(U(DayRadius * 2.0f + 44.0f));
            this.centre = new PointF(side / 2.0f, side / 2.0f);
            float block = this.time.InkHeight;
            if (this.Date)
            {
                block += U(24.0f) + this.date.InkHeight;
            }

            if (this.Seconds)
            {
                block += U(16.0f) + this.sec.InkHeight;
            }

            float y = this.centre.Y - block / 2.0f - U(4.0f);
            this.timeOriginY = y - this.time.InkTop;
            y += this.time.InkHeight;
            if (this.Date)
            {
                y += U(24.0f);
                this.dateOriginY = y - this.date.InkTop;
                y += this.date.InkHeight;
            }

            if (this.Seconds)
            {
                y += U(16.0f);
                this.secOriginY = y - this.sec.InkTop;
            }

            this.WindowSize = new Size(side, side);
        }

        private RectangleF Circle(float radiusLogical)
        {
            float r = U(radiusLogical);
            return new RectangleF(this.centre.X - r, this.centre.Y - r, r * 2.0f, r * 2.0f);
        }

        private PointF OnCircle(float radiusLogical, double angle)
        {
            float r = U(radiusLogical);
            return new PointF(this.centre.X + (float)(Math.Sin(angle) * r), this.centre.Y - (float)(Math.Cos(angle) * r));
        }

        public override void DrawMinute(Graphics g, DateTime shown, int dim)
        {
            Prepare(g);
            double dayFraction = (shown.Hour * 60 + shown.Minute) / 1440.0;

            // Dark underlay first, so the thin white marks survive a bright wallpaper.
            using (Pen under = new Pen(Color.FromArgb(46, 0, 0, 0), U(5.0f)))
            using (Pen underWide = new Pen(Color.FromArgb(22, 0, 0, 0), U(10.0f)))
            {
                g.DrawEllipse(underWide, Circle(DayRadius));
                g.DrawEllipse(under, Circle(DayRadius));
                for (int i = 0; i < 60; i += 5)
                {
                    double a = i * Math.PI / 30.0;
                    g.DrawLine(under, OnCircle(226.0f, a), OnCircle(248.0f, a));
                }

                g.DrawEllipse(underWide, Circle(243.0f));
            }

            using (Pen track = new Pen(Tone(Color.White, 38, dim), Math.Max(1.0f, U(1.0f))))
            using (Pen day = new Pen(Tone(Color.White, 164, dim), Math.Max(1.0f, U(1.5f))))
            using (Pen minor = new Pen(Tone(Color.White, 96, dim), Math.Max(1.0f, U(1.0f))))
            using (Pen major = new Pen(Tone(Color.White, 220, dim), Math.Max(1.0f, U(2.0f))))
            {
                g.DrawEllipse(track, Circle(DayRadius));
                // How much of today is gone, clockwise from the top.
                if (dayFraction > 0.0005)
                {
                    g.DrawArc(day, Circle(DayRadius), -90.0f, (float)(360.0 * dayFraction));
                }

                for (int i = 0; i < 60; i++)
                {
                    double a = i * Math.PI / 30.0;
                    bool five = i % 5 == 0;
                    g.DrawLine(five ? major : minor, OnCircle(five ? 226.0f : 238.0f, a), OnCircle(248.0f, a));
                }
            }

            using (GraphicsPath digits = new GraphicsPath())
            using (GraphicsPath colon = new GraphicsPath())
            using (GraphicsPath small = new GraphicsPath(FillMode.Winding))
            using (GraphicsPath dateText = new GraphicsPath())
            {
                AddCells(digits, colon, this.time, shown.ToString("HH:mm", CultureInfo.InvariantCulture), this.centre.X - CellWidth(this.time, "00:00") / 2.0f, this.timeOriginY);
                if (this.Date)
                {
                    string text = FormatDate(shown);
                    AddText(dateText, this.date, text, this.centre.X - Advance(g, this.date, text) / 2.0f, this.dateOriginY);
                    Append(small, dateText);
                }

                if (this.Seconds)
                {
                    AddSecondsPlaceholder(small, this.sec, this.centre.X - this.sec.Cell, this.secOriginY);
                }

                using (GraphicsPath large = new GraphicsPath(FillMode.Winding))
                {
                    Append(large, digits);
                    Append(large, colon);
                    Glow(g, large, true);
                }

                Glow(g, small, false);
                FillShadowed(g, digits, Tone(DesignTokens.Colors.TextStrong, 255, dim), ShadowOffsetLogical, 84);
                FillShadowed(g, colon, Tone(DesignTokens.Colors.TextStrong, 176, dim), ShadowOffsetLogical, 84);
                FillShadowed(g, dateText, Tone(DesignTokens.Colors.TextMuted, 236, dim), 1.0f, 150);
            }
        }

        public override void DrawSeconds(Graphics g, DateTime shown, int dim)
        {
            Prepare(g);
            float sweep = 360.0f * shown.Second / 60.0f;
            if (sweep > 0.0f)
            {
                using (Pen under = new Pen(Color.FromArgb(60, 0, 0, 0), U(6.0f)))
                using (Pen arc = new Pen(Tone(DesignTokens.Colors.Accent, 255, dim), Math.Max(2.0f, U(3.0f))))
                {
                    under.StartCap = LineCap.Round;
                    under.EndCap = LineCap.Round;
                    arc.StartCap = LineCap.Round;
                    arc.EndCap = LineCap.Round;
                    g.DrawArc(under, Circle(SecondRadius), -90.0f, sweep);
                    g.DrawArc(arc, Circle(SecondRadius), -90.0f, sweep);
                }
            }

            // The point of light at the head of the arc, with two soft halos.
            PointF head = OnCircle(SecondRadius, shown.Second * Math.PI / 30.0);
            float[] radii = new float[] { 15.0f, 11.0f, 7.0f };
            int[] alphas = new int[] { 40, 86, 255 };
            for (int i = 0; i < radii.Length; i++)
            {
                float r = U(radii[i]);
                using (SolidBrush brush = new SolidBrush(Tone(DesignTokens.Colors.Accent, alphas[i], dim)))
                {
                    g.FillEllipse(brush, head.X - r, head.Y - r, r * 2.0f, r * 2.0f);
                }
            }

            DrawSecondsDigits(g, this.sec, shown.Second, this.centre.X - this.sec.Cell, this.secOriginY, Tone(DesignTokens.Colors.Accent, 255, dim));
        }
    }

    // ── Oriental ─────────────────────────────────────────────────────────────────────────────────

    private sealed class OrientalRenderer : StyleRenderer
    {
        private const int VerticalCapacity = 11;
        private Face numerals;
        private Face vertical;
        private Face seal;
        private float centreX;
        private float numeralsLeft;
        private float hoursOriginY;
        private float minutesOriginY;
        private RectangleF separator;
        private float dateColumnX;
        private float dateTop;
        private float pitch;
        private RectangleF verticalLine;
        private RectangleF sealBox;

        public OrientalRenderer(CenterClockWidgetForm owner) : base(owner)
        {
        }

        public override void Measure(Graphics g)
        {
            this.numerals = MakeFace(g, MinchoLightFamilies, false, 246.0f);
            this.vertical = MakeFace(g, MinchoFamilies, false, 27.0f);
            this.seal = MakeFace(g, MinchoBoldFamilies, false, 25.0f);
            this.pitch = this.vertical.Em * 1.42f;
            float numeralsWidth = this.numerals.Cell * 2.0f;
            float ink = this.numerals.InkHeight;
            float stack = ink + U(34.0f) + Math.Max(1.0f, U(1.0f)) + U(30.0f) + ink;
            float gap = U(54.0f);
            float dateHeight = this.pitch * VerticalCapacity;
            float sealSide = U(50.0f);
            float lineHeight = U(330.0f);
            float rightHeight = lineHeight + U(18.0f) + sealSide;
            // The same room on both sides whichever columns are shown, so the numerals stay on the
            // screen's centre line.
            float side = Math.Max(this.Date ? this.vertical.Em + gap : 0.0f, this.Seconds ? sealSide + gap : 0.0f);
            float height = Math.Max(stack, Math.Max(this.Date ? dateHeight : 0.0f, this.Seconds ? rightHeight : 0.0f));
            int width = (int)Math.Ceiling(numeralsWidth + side * 2.0f) + PadX * 2;
            int windowHeight = (int)Math.Ceiling(height) + PadY * 2;
            this.centreX = width / 2.0f;
            this.numeralsLeft = this.centreX - numeralsWidth / 2.0f;
            float top = (windowHeight - stack) / 2.0f;
            this.hoursOriginY = top - this.numerals.InkTop;
            float separatorY = (float)Math.Round(top + ink + U(34.0f));
            float separatorWidth = numeralsWidth * 0.46f;
            this.separator = new RectangleF(this.centreX - separatorWidth / 2.0f, separatorY, separatorWidth, Math.Max(1.0f, (float)Math.Round(U(1.0f))));
            this.minutesOriginY = this.separator.Bottom + U(30.0f) - this.numerals.InkTop;
            this.dateColumnX = this.numeralsLeft - gap - this.vertical.Em;
            this.dateTop = (windowHeight - dateHeight) / 2.0f;
            float rightCentre = this.numeralsLeft + numeralsWidth + gap + sealSide / 2.0f;
            float rightTop = (windowHeight - rightHeight) / 2.0f;
            float thin = Math.Max(1.0f, (float)Math.Round(U(1.0f)));
            this.verticalLine = new RectangleF(rightCentre - thin / 2.0f, rightTop, thin, lineHeight);
            this.sealBox = new RectangleF(rightCentre - sealSide / 2.0f, rightTop + lineHeight + U(18.0f), sealSide, sealSide);
            this.WindowSize = new Size(width, windowHeight);
        }

        public override void DrawMinute(Graphics g, DateTime shown, int dim)
        {
            Prepare(g);
            using (GraphicsPath big = new GraphicsPath(FillMode.Winding))
            using (GraphicsPath small = new GraphicsPath(FillMode.Winding))
            using (GraphicsPath dateText = new GraphicsPath())
            using (GraphicsPath sealShape = RoundedRectangle(this.sealBox, U(7.0f)))
            {
                AddCells(big, null, this.numerals, shown.ToString("HH", CultureInfo.InvariantCulture), this.numeralsLeft, this.hoursOriginY);
                AddCells(big, null, this.numerals, shown.ToString("mm", CultureInfo.InvariantCulture), this.numeralsLeft, this.minutesOriginY);
                small.AddRectangle(this.separator);
                if (this.Date)
                {
                    // One glyph per row, each centred on the column: vertical setting without
                    // relying on a vertical font variant.
                    string text = FormatDateVertical(shown);
                    float y = this.dateTop + (VerticalCapacity - Math.Min(VerticalCapacity, text.Length)) * this.pitch / 2.0f;
                    for (int i = 0; i < text.Length && i < VerticalCapacity; i++)
                    {
                        string glyph = text.Substring(i, 1);
                        float advance = Advance(g, this.vertical, glyph);
                        AddText(dateText, this.vertical, glyph, this.dateColumnX + (this.vertical.Em - advance) / 2.0f, y);
                        y += this.pitch;
                    }

                    Append(small, dateText);
                }

                if (this.Seconds)
                {
                    small.AddRectangle(this.verticalLine);
                    Append(small, sealShape);
                }

                Glow(g, big, true);
                Glow(g, small, false);
                FillShadowed(g, big, Tone(DesignTokens.Colors.TextStrong, 255, dim), ShadowOffsetLogical, 84);
                FillRect(g, Tone(Color.White, 128, dim), this.separator.Left, this.separator.Top, this.separator.Width, this.separator.Height);
                FillShadowed(g, dateText, Tone(DesignTokens.Colors.TextMuted, 236, dim), 1.0f, 150);
                if (this.Seconds)
                {
                    FillRect(g, Tone(Color.White, 72, dim), this.verticalLine.Left, this.verticalLine.Top, this.verticalLine.Width, this.verticalLine.Height);
                    // The seal is the one saturated block in the design; it dims with everything else.
                    Fill(g, sealShape, Tone(Vermilion, 255, dim));
                    RectangleF inner = RectangleF.Inflate(this.sealBox, -U(3.0f), -U(3.0f));
                    using (GraphicsPath innerShape = RoundedRectangle(inner, U(5.0f)))
                    using (Pen edge = new Pen(Tone(Color.White, 56, dim), Math.Max(1.0f, U(1.5f))))
                    {
                        g.DrawPath(edge, innerShape);
                    }
                }
            }
        }

        public override void DrawSeconds(Graphics g, DateTime shown, int dim)
        {
            Prepare(g);
            float thick = Math.Max(2.0f, U(3.0f));
            FillRect(
                g,
                Tone(Vermilion, 255, dim),
                this.verticalLine.Left + this.verticalLine.Width / 2.0f - thick / 2.0f,
                this.verticalLine.Top,
                thick,
                this.verticalLine.Height * shown.Second / 60.0f);
            using (GraphicsPath path = new GraphicsPath())
            {
                AddCells(
                    path,
                    null,
                    this.seal,
                    shown.Second.ToString("00", CultureInfo.InvariantCulture),
                    this.sealBox.Left + this.sealBox.Width / 2.0f - this.seal.Cell,
                    this.sealBox.Top + (this.sealBox.Height - this.seal.InkHeight) / 2.0f - this.seal.InkTop);
                Fill(g, path, Tone(SealInk, 255, dim));
            }
        }
    }

    // ── Hollow ───────────────────────────────────────────────────────────────────────────────────

    private sealed class HollowRenderer : StyleRenderer
    {
        // The giant face is set slightly condensed, by scaling its outline horizontally.
        private const float Stretch = 0.88f;
        private Face giant;
        private Face info;
        private float giantLeft;
        private float giantOriginY;
        private float inkTop;
        private float inkBottom;
        private float infoOriginY;
        private float tracking;
        private float centreX;
        private float secondsX;
        // The digits filled solid with the water colour, built once a minute. A second tick copies
        // the rows below the current level out of it -- no clipping region, no path filling.
        private Bitmap water;

        public HollowRenderer(CenterClockWidgetForm owner) : base(owner)
        {
        }

        public override void Dispose()
        {
            if (this.water != null)
            {
                this.water.Dispose();
                this.water = null;
            }

            base.Dispose();
        }

        public override void Measure(Graphics g)
        {
            this.giant = MakeFace(g, GiantFamilies, true, 440.0f);
            this.info = MakeFace(g, UiFamilies, false, 23.0f);
            this.tracking = this.info.Em * 0.22f;
            float giantWidth = CellWidth(this.giant, "00:00") * Stretch;
            float infoWidth = AddTracked(g, null, this.info, "88月88日 星期日　　00:00:00", 0.0f, 0.0f, this.tracking);
            int width = (int)Math.Ceiling(Math.Max(giantWidth, infoWidth)) + PadX * 2;
            this.centreX = width / 2.0f;
            this.giantLeft = this.centreX - giantWidth / 2.0f;
            this.inkTop = PadY;
            this.giantOriginY = this.inkTop - this.giant.InkTop;
            this.inkBottom = this.inkTop + this.giant.InkHeight;
            float y = this.inkBottom;
            if (this.Date || this.Seconds)
            {
                y += U(44.0f);
                this.infoOriginY = y - this.info.InkTop;
                y += this.info.InkHeight * 1.3f;
            }

            this.WindowSize = new Size(width, (int)Math.Ceiling(y) + PadY);
        }

        private GraphicsPath BuildGiant(DateTime shown)
        {
            GraphicsPath path = new GraphicsPath(FillMode.Winding);
            AddCells(path, null, this.giant, shown.ToString("HH:mm", CultureInfo.InvariantCulture), 0.0f, this.giantOriginY);
            using (Matrix matrix = new Matrix(Stretch, 0.0f, 0.0f, 1.0f, this.giantLeft, 0.0f))
            {
                path.Transform(matrix);
            }

            return path;
        }

        public override void DrawMinute(Graphics g, DateTime shown, int dim)
        {
            Prepare(g);
            using (GraphicsPath digits = BuildGiant(shown))
            using (GraphicsPath infoMuted = new GraphicsPath())
            using (GraphicsPath infoStrong = new GraphicsPath())
            using (GraphicsPath small = new GraphicsPath(FillMode.Winding))
            {
                string date = this.Date ? FormatDate(shown) : string.Empty;
                string clock = this.Seconds ? shown.ToString("HH:mm", CultureInfo.InvariantCulture) + ":" : string.Empty;
                string spacer = this.Date && this.Seconds ? "　　" : string.Empty;
                float width = AddTracked(g, null, this.info, date + spacer + clock + (this.Seconds ? "00" : string.Empty), 0.0f, 0.0f, this.tracking) - this.tracking;
                float x = this.centreX - width / 2.0f;
                x = AddTracked(g, infoMuted, this.info, date, x, this.infoOriginY, this.tracking);
                x = AddTracked(g, null, this.info, spacer, x, this.infoOriginY, this.tracking);
                x = AddTracked(g, infoStrong, this.info, clock, x, this.infoOriginY, this.tracking);
                this.secondsX = x;
                Append(small, infoMuted);
                Append(small, infoStrong);
                if (this.Seconds)
                {
                    AddTracked(g, small, this.info, "88", x, this.infoOriginY, this.tracking);
                }

                Glow(g, digits, true);
                Glow(g, small, false);
                using (Pen outline = new Pen(Tone(Color.White, 204, dim), Math.Max(1.5f, U(2.5f))))
                {
                    outline.LineJoin = LineJoin.Round;
                    g.DrawPath(outline, digits);
                }

                FillShadowed(g, infoMuted, Tone(DesignTokens.Colors.TextMuted, 236, dim), 1.0f, 150);
                FillShadowed(g, infoStrong, Tone(DesignTokens.Colors.TextStrong, 255, dim), 1.0f, 150);

                if (this.Seconds)
                {
                    if (this.water == null || this.water.Size != this.WindowSize)
                    {
                        if (this.water != null)
                        {
                            this.water.Dispose();
                        }

                        this.water = new Bitmap(this.WindowSize.Width, this.WindowSize.Height, PixelFormat.Format32bppPArgb);
                    }

                    using (Graphics waterGraphics = Graphics.FromImage(this.water))
                    {
                        waterGraphics.Clear(Color.Transparent);
                        Prepare(waterGraphics);
                        Fill(waterGraphics, digits, Tone(DesignTokens.Colors.Accent, 120, dim));
                    }
                }
            }
        }

        public override void DrawSeconds(Graphics g, DateTime shown, int dim)
        {
            if (this.water != null)
            {
                // Empty at :00, one sixtieth short of full at :59.
                int bottom = (int)Math.Ceiling(this.inkBottom);
                int level = (int)Math.Round(this.inkBottom - this.giant.InkHeight * shown.Second / 60.0f);
                level = Math.Max(0, Math.Min(bottom, level));
                if (bottom > level)
                {
                    g.CompositingMode = CompositingMode.SourceOver;
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    Rectangle band = new Rectangle(0, level, this.water.Width, bottom - level);
                    g.DrawImage(this.water, band, band.X, band.Y, band.Width, band.Height, GraphicsUnit.Pixel);
                }
            }

            Prepare(g);
            using (GraphicsPath path = new GraphicsPath())
            {
                AddTracked(g, path, this.info, shown.Second.ToString("00", CultureInfo.InvariantCulture), this.secondsX, this.infoOriginY, this.tracking);
                FillShadowed(g, path, Tone(DesignTokens.Colors.Accent, 255, dim), 1.0f, 150);
            }
        }
    }
}
