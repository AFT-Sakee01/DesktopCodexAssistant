using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

// Drawing for the caption strip: a fixed stack of single-line slots.
//
//   three settled sentences   white, small, oldest at the top
//   the sentence in progress  tinted, one step larger
//   the original              faint, smallest
//
// Every slot is one line, never wrapped, and every slot is reserved whether or not it has text, so
// the strip's height and every line's y stay put while captions come and go. That is the whole point
// of the shape: an earlier version laid the settled and live text out as one wrapped paragraph, which
// re-flowed on every update and made the text visibly jump around.
//
// Heights come from measured font metrics, never from hand-typed pixel counts.
internal sealed partial class CaptionOverlayForm
{
    // Ratios of the configured font size. The in-progress line is the one being read, so it is the
    // largest; the settled lines are context and the original is a backstop for a word you missed.
    private const float SettledFontScale = 0.72f;
    private const float LiveFontScale = 0.88f;
    private const float OriginalFontScale = 0.58f;
    private const int ShadowOffsetLogical = 2;
    // Width of the draggable edge zones in edit mode, and of the frame drawn around the strip.
    internal const int EditGripLogical = 14;
    // Long enough for at least one sentence to finish while the current-state renderer is watching.
    private const int WatchSeconds = 20;

    private int ResolveRenderWidth()
    {
        return this.renderWidth > 0 ? this.renderWidth : this.Width;
    }

    // How many settled slots to reserve. The reader always keeps the maximum, so raising this from
    // the board shows real history immediately instead of starting from an empty block. Slots are
    // reserved whether or not they have text, which is what keeps the strip a fixed height.
    private int SettledLineCount
    {
        get
        {
            return this.CurrentSettings == null
                ? WidgetSettings.DefaultCaptionOverlaySettledLines
                : this.CurrentSettings.CaptionOverlaySettledLines;
        }
    }

    private int MeasureDesiredHeight(int width)
    {
        using (Bitmap probe = new Bitmap(1, 1, PixelFormat.Format32bppPArgb))
        using (Graphics g = Graphics.FromImage(probe))
        {
            return MeasureDesiredHeight(g, width);
        }
    }

    // Constant for a given font size and scale: slot count times slot height plus the gaps. No caption
    // text enters this, which is why the strip never resizes mid-sentence. `width` is accepted only so
    // callers can stay uniform with the rest of the layout code.
    private int MeasureDesiredHeight(Graphics g, int width)
    {
        int padY = S(10);
        int settledLine = MeasureLineHeight(g, ResolveSettledFont());
        int liveLine = MeasureLineHeight(g, ResolveLiveFont());
        int slots = SettledLineCount;
        int height = padY * 2 + settledLine * slots + (slots > 0 ? S(3) : 0) + liveLine;
        if (this.CurrentSettings != null && this.CurrentSettings.CaptionOverlayShowOriginal)
        {
            height += S(2) + MeasureLineHeight(g, ResolveOriginalFont());
        }

        return height;
    }

    private static int MeasureLineHeight(Graphics g, Font font)
    {
        using (StringFormat format = CreateCaptionFormat())
        {
            return (int)Math.Ceiling(g.MeasureString("Ag国", font, int.MaxValue, format).Height);
        }
    }

    private Font ResolveSettledFont()
    {
        return this.fontCache.GetUi(ScaledFontSize(SettledFontScale), FontStyle.Regular);
    }

    private Font ResolveLiveFont()
    {
        return this.fontCache.GetUi(ScaledFontSize(LiveFontScale), FontStyle.Bold);
    }

    private Font ResolveOriginalFont()
    {
        return this.fontCache.GetUi(ScaledFontSize(OriginalFontScale), FontStyle.Regular);
    }

    private float ScaledFontSize(float scale)
    {
        int size = this.CurrentSettings == null
            ? WidgetSettings.DefaultCaptionOverlayFontSize
            : this.CurrentSettings.CaptionOverlayFontSize;
        return S(Math.Max(7.0f, size * scale));
    }

    // One line, centred, ellipsised. NoWrap is what keeps a slot a slot: a long sentence is trimmed
    // rather than allowed to push everything below it down the screen.
    private static StringFormat CreateCaptionFormat()
    {
        StringFormat format = new StringFormat(StringFormat.GenericTypographic);
        format.Alignment = StringAlignment.Center;
        format.LineAlignment = StringAlignment.Center;
        format.Trimming = StringTrimming.EllipsisCharacter;
        format.FormatFlags |= StringFormatFlags.NoWrap;
        return format;
    }

    protected override void DrawWindowContent(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.Bilinear;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        int padX = S(22);
        int padY = S(10);
        int width = ResolveRenderWidth();
        int textWidth = Math.Max(S(80), width - padX * 2);

        DrawScrim(g, width);

        Font settledFont = ResolveSettledFont();
        Font liveFont = ResolveLiveFont();
        int settledLine = MeasureLineHeight(g, settledFont);
        int liveLine = MeasureLineHeight(g, liveFont);

        // Oldest at the top, newest directly above the live line, so the eye travels down the same
        // path the speaker took.
        string[] settled = this.snapshot.SettledTranslations ?? new string[0];
        int slots = SettledLineCount;
        int y = padY;
        for (int slot = 0; slot < slots; slot++)
        {
            // Bottom-aligned into the slots: with fewer settled sentences than slots the empty ones
            // are at the top, so the newest line keeps its place instead of climbing as history
            // fills in.
            int index = settled.Length - slots + slot;
            string text = index >= 0 && index < settled.Length ? settled[index] : string.Empty;
            DrawCaptionLine(g, text, settledFont, new Rectangle(padX, y, textWidth, settledLine),
                DesignTokens.Colors.TextStrong, 215);
            y += settledLine;
        }

        if (slots > 0)
        {
            y += S(3);
        }

        // Before the first translation the live slot carries the translator's own progress line
        // instead of standing empty. Same slot, same height: when the first caption arrives it
        // simply replaces the text, and nothing on the strip moves.
        bool showingProgress = this.snapshot.Starting && string.IsNullOrEmpty(this.snapshot.TranslatedCaption);
        if (showingProgress)
        {
            DrawCaptionLine(g, ResolveStartupText(), liveFont, new Rectangle(padX, y, textWidth, liveLine),
                ResolveStartupColor(), 235);
        }
        else
        {
            DrawCaptionLine(g, this.snapshot.TranslatedCaption, liveFont, new Rectangle(padX, y, textWidth, liveLine),
                ResolveUnsettledColor(DesignTokens.Colors.TextStrong), 255);
        }

        y += liveLine;

        if (this.CurrentSettings != null && this.CurrentSettings.CaptionOverlayShowOriginal)
        {
            Font originalFont = ResolveOriginalFont();
            int originalLine = MeasureLineHeight(g, originalFont);
            y += S(2);
            // What is being said now, if that is ahead of what is being read. The accent colour is
            // the difference between "this line has not been translated yet" and "this is the source
            // of the translation above it" -- without it the two are indistinguishable and the strip
            // looks like it is showing a stale original.
            bool awaiting = !string.IsNullOrEmpty(this.snapshot.PendingSource);
            string source = awaiting ? this.snapshot.PendingSource : this.snapshot.OriginalCaption;
            DrawCaptionLine(g, source, originalFont,
                new Rectangle(padX, y, textWidth, originalLine),
                awaiting ? DesignTokens.Colors.Accent : DesignTokens.Colors.TextMuted, awaiting ? 200 : 150);
        }

        if (this.snapshot.Compressing)
        {
            DrawCompressionGlow(g, width);
        }

        if (this.editMode)
        {
            DrawEditChrome(g, width);
        }
    }

    // Two lit edges while the translator is folding older captions into a summary. That work shares
    // the one local model with translation, so a caption can arrive late while it runs; the strip
    // says so instead of just being slow.
    //
    // It rides the strip's own top and bottom edges rather than boxing the text: the strip spans the
    // whole screen over arbitrary video, and a frame would read as a UI panel dropped onto the
    // picture. Each edge is a hard core line plus a halo fading away from it, and both fade out
    // horizontally on the same 12%/88% stops the scrim uses, so the lit part sits under the text and
    // nothing reaches the screen edges.
    //
    // Deliberately not animated: this window repaints only when its render signature changes, and a
    // pulse would mean repainting a full-width layered window continuously for the seconds a summary
    // takes. A steady line carries the same information for one repaint at each end of the state.
    private void DrawCompressionGlow(Graphics g, int width)
    {
        int height = Math.Max(1, this.Height);
        int core = Math.Max(1, S(2));
        int halo = Math.Max(core + 1, S(8));
        Color accent = DesignTokens.Colors.CaptionsAccent;

        DrawGlowEdge(g, width, 0, core, halo, accent, true);
        DrawGlowEdge(g, width, height - core, core, halo, accent, false);
    }

    private void DrawGlowEdge(Graphics g, int width, int coreTop, int core, int halo, Color accent, bool haloBelow)
    {
        using (Brush coreBrush = CreateEdgeFadeBrush(width, DesignTokens.WithAlpha(accent, 0), DesignTokens.WithAlpha(accent, 235)))
        {
            g.FillRectangle(coreBrush, 0, Math.Max(0, coreTop), Math.Max(1, width), core);
        }

        // The halo is drawn as single-pixel strips stepping away from the core rather than one
        // vertical gradient: every strip needs the same horizontal fade as the core, and a vertical
        // gradient brush cannot carry both. A handful of thin fills is cheaper than the alternative
        // of a path gradient, and this only runs while a summary is in flight.
        for (int step = 0; step < halo; step++)
        {
            int alpha = (int)Math.Round(72.0 * (1.0 - (step + 1) / (double)halo));
            if (alpha <= 0)
            {
                continue;
            }

            int y = haloBelow ? coreTop + core + step : coreTop - 1 - step;
            if (y < 0 || y >= this.Height)
            {
                continue;
            }

            using (Brush strip = CreateEdgeFadeBrush(width, DesignTokens.WithAlpha(accent, 0), DesignTokens.WithAlpha(accent, alpha)))
            {
                g.FillRectangle(strip, 0, y, Math.Max(1, width), 1);
            }
        }
    }

    private static Brush CreateEdgeFadeBrush(int width, Color edge, Color middle)
    {
        LinearGradientBrush brush = new LinearGradientBrush(
            new Rectangle(0, 0, Math.Max(1, width), 1), edge, edge, LinearGradientMode.Horizontal);
        ColorBlend blend = new ColorBlend(4);
        blend.Colors = new Color[] { edge, middle, middle, edge };
        blend.Positions = new float[] { 0.0f, 0.12f, 0.88f, 1.0f };
        brush.InterpolationColors = blend;
        return brush;
    }

    // Edit mode has to look unmistakably different from the normal strip, because in this state the
    // strip swallows clicks meant for the video underneath. A full accent frame plus solid grab
    // bars on the two resizable edges says both "this is movable" and "this is not the usual mode".
    private void DrawEditChrome(Graphics g, int width)
    {
        int height = Math.Max(1, this.Height);
        int grip = S(EditGripLogical);
        using (SolidBrush wash = new SolidBrush(DesignTokens.WithAlpha(DesignTokens.Colors.CaptionsAccent, 26)))
        {
            g.FillRectangle(wash, 0, 0, width, height);
        }

        using (Pen frame = new Pen(DesignTokens.WithAlpha(DesignTokens.Colors.CaptionsAccent, 230), Math.Max(1, S(2))))
        {
            int inset = (int)Math.Ceiling(frame.Width / 2.0);
            g.DrawRectangle(frame, inset, inset, Math.Max(1, width - inset * 2 - 1), Math.Max(1, height - inset * 2 - 1));
        }

        using (SolidBrush handle = new SolidBrush(DesignTokens.WithAlpha(DesignTokens.Colors.CaptionsAccent, 150)))
        {
            g.FillRectangle(handle, 0, 0, grip, height);
            g.FillRectangle(handle, width - grip, 0, grip, height);
        }

        if (this.snapshot.HasText())
        {
            // Real captions are the better placement guide; the hint would only overprint them.
            return;
        }

        // Owned by the font cache, so it is not disposed here.
        Font hintFont = ResolveLiveFont();
        using (StringFormat format = CreateCaptionFormat())
        using (SolidBrush shadow = new SolidBrush(Color.FromArgb(190, 0, 0, 0)))
        using (SolidBrush brush = new SolidBrush(DesignTokens.WithAlpha(DesignTokens.Colors.CaptionsAccent, 255)))
        {
            Rectangle bounds = new Rectangle(grip, 0, Math.Max(1, width - grip * 2), height);
            int offset = Math.Max(1, S(ShadowOffsetLogical));
            const string Hint = "编辑模式：拖动移动，拖两端改宽度，在字幕面板按「完成」保存";
            g.DrawString(Hint, hintFont, shadow, new Rectangle(bounds.Left + offset, bounds.Top + offset, bounds.Width, bounds.Height), format);
            g.DrawString(Hint, hintFont, brush, bounds, format);
        }
    }

    // The startup line is the only reason an empty strip may be on screen, so the boundaries of that
    // exception are what this checks: it shows while the translator is starting, it disappears the
    // moment a translation exists, and a silence that hid the strip must not bring it back.
    // Two properties that would break silently. The strip has to appear for speech that has been
    // recognized but not yet translated -- otherwise the whole point of showing it is lost, because
    // the strip stays hidden until the translation lands. And the render signature has to move with
    // it, or the layered window keeps the previous frame and the line never updates.
    private static void VerifyPendingSourceReachesTheStrip()
    {
        TranslatorCaptionSnapshot only = new TranslatorCaptionSnapshot
        {
            TranslatorRunning = true,
            CaptionElementsResolved = true,
            PendingSource = "まだ翻訳されていない文",
            UpdatedUtc = DateTime.UtcNow,
        };
        AssertSelfTest(
            only.HasText(),
            "recognized-but-untranslated speech must make the strip visible on its own");

        TranslatorCaptionSnapshot before = CreateFixtureSnapshot("source", "译文", new string[0]);
        TranslatorCaptionSnapshot after = before.Clone();
        after.PendingSource = "次の文";
        AssertSelfTest(
            before.BuildRenderSignature() != after.BuildRenderSignature(),
            "a new pending source must change the render signature or the strip never repaints");
        AssertSelfTest(
            after.Clone().PendingSource == "次の文",
            "the pending source must survive the clone the UI actually draws from");
    }

    private static void VerifyStartupProgressVisibility()
    {
        WidgetSettings settings = WidgetSettings.CreateDefaults();
        settings.Normalize();
        using (CaptionOverlayForm form = new CaptionOverlayForm(settings))
        {
            form.snapshot = new TranslatorCaptionSnapshot
            {
                TranslatorRunning = true,
                Starting = true,
                StatusText = "正在准备字幕与 GenieX…",
                DiagnosticCode = "standby",
            };
            AssertSelfTest(form.ShouldBeVisible(), "a starting translator must show the strip before the first caption");
            AssertSelfTest(form.ResolveStartupText() == "正在准备字幕与 GenieX…", "the strip must show the translator's own status line verbatim");

            form.snapshot.StatusText = string.Empty;
            AssertSelfTest(form.ResolveStartupText().Length > 0, "a translator too old to send a status still needs a line to show");

            form.snapshot.DiagnosticCode = "capture_stopped";
            AssertSelfTest(form.ResolveStartupColor() == DesignTokens.Colors.Warning, "a missing dependency must not read like ordinary waiting");

            // Idle hide blanks the text but is not a startup: the reader reports Starting=false, and
            // the strip has to go away rather than reappear announcing itself.
            form.snapshot = new TranslatorCaptionSnapshot { TranslatorRunning = true, Starting = false };
            AssertSelfTest(!form.ShouldBeVisible(), "a hidden-by-silence strip must stay hidden");

            form.snapshot = new TranslatorCaptionSnapshot { TranslatorRunning = true, Starting = true, TranslatedCaption = "第一句译文。" };
            AssertSelfTest(form.ShouldBeVisible(), "a translated caption keeps the strip up");
        }
    }

    // Entering edit mode is the one path that shows the strip before the translator has said
    // anything, and the rectangle it lands on is the rectangle 完成 saves. It therefore has to be a
    // real band across the work area, never the placeholder size WinForms gives an unshown form --
    // a stub in the corner is both unreachable and, once saved, permanent.
    private static void VerifyEditModeEntryPlacesTheStrip()
    {
        WidgetSettings settings = WidgetSettings.CreateDefaults();
        settings.Normalize();
        using (CaptionOverlayForm form = new CaptionOverlayForm(settings))
        {
            form.snapshot = TranslatorCaptionSnapshot.CreateEmpty();
            AssertSelfTest(!form.ShouldBeVisible(), "a silent translator must leave the strip hidden before this check means anything");

            form.SetEditMode(true);
            Rectangle logical = form.GetLogicalBounds();
            Rectangle workArea = form.ResolveWorkArea();
            float scale = form.LayerScale <= 0 ? 1.0f : form.LayerScale;
            int expectedWidth = (int)Math.Round(workArea.Width / scale);
            AssertSelfTest(
                logical.Width >= expectedWidth - 2 && logical.Width <= expectedWidth + 2,
                "edit mode entered on a hidden strip must span the work area, got width " + logical.Width + " against " + expectedWidth);
            AssertSelfTest(
                logical.Height >= WidgetSettings.MinCaptionOverlayHeight,
                "edit mode entered on a hidden strip must keep a usable height, got " + logical.Height);
            form.SetEditMode(false);
        }
    }

    // A scrim, not a panel: the strip spans the whole screen width, so a solid bar would black out a
    // band of the video. The fill is heaviest behind the text and fades out at both edges.
    private void DrawScrim(Graphics g, int width)
    {
        using (LinearGradientBrush scrim = new LinearGradientBrush(
            new Rectangle(0, 0, Math.Max(1, width), Math.Max(1, this.Height)),
            DesignTokens.WithAlpha(DesignTokens.Colors.AppBackground, 0),
            DesignTokens.WithAlpha(DesignTokens.Colors.AppBackground, 0),
            LinearGradientMode.Horizontal))
        {
            ColorBlend blend = new ColorBlend(4);
            blend.Colors = new Color[]
            {
                DesignTokens.WithAlpha(DesignTokens.Colors.AppBackground, 0),
                DesignTokens.WithAlpha(DesignTokens.Colors.AppBackground, 170),
                DesignTokens.WithAlpha(DesignTokens.Colors.AppBackground, 170),
                DesignTokens.WithAlpha(DesignTokens.Colors.AppBackground, 0),
            };
            blend.Positions = new float[] { 0.0f, 0.12f, 0.88f, 1.0f };
            scrim.InterpolationColors = blend;
            g.FillRectangle(scrim, 0, 0, width, this.Height);
        }
    }

    // The translator's own status line, which already reads as a sequence: preparing the caption
    // host and the model, waiting for Windows' captions, waiting for speech. It is shown verbatim
    // rather than reworded here, so the strip and the board's diagnostics never disagree about what
    // is happening; only the fallback exists, for a translator too old to send one.
    private string ResolveStartupText()
    {
        string status = (this.snapshot.StatusText ?? string.Empty).Trim();
        return status.Length > 0 ? status : "正在启动翻译…";
    }

    // A missing dependency is not the same as waiting, and the strip is often the only thing the
    // user is looking at: the two states that need action are warned, the rest stay quiet.
    private Color ResolveStartupColor()
    {
        string code = this.snapshot.DiagnosticCode ?? string.Empty;
        if (string.Equals(code, "capture_stopped", StringComparison.Ordinal) ||
            string.Equals(code, "capture_unresolved", StringComparison.Ordinal) ||
            string.Equals(code, "translation_failed", StringComparison.Ordinal))
        {
            return DesignTokens.Colors.Warning;
        }

        return DesignTokens.Colors.TextMuted;
    }

    // The in-progress line is tinted the same way the translator tints it in its own overlay
    // (OverlayWindow.UpdateTranslationColor): push each channel toward the opposite luminance by
    // 30/40/30 percent. Weighting green hardest is what turns near-white into the mauve that reads as
    // "not settled yet" -- reproducing the formula rather than hard-coding that colour keeps it
    // correct if this app's text colour ever changes.
    private static Color ResolveUnsettledColor(Color settled)
    {
        double target = 0.299 * settled.R + 0.587 * settled.G + 0.114 * settled.B > 127 ? 0 : 255;
        int r = DesignTokens.ClampByte((int)Math.Round(settled.R + (target - settled.R) * 0.3));
        int g = DesignTokens.ClampByte((int)Math.Round(settled.G + (target - settled.G) * 0.4));
        int b = DesignTokens.ClampByte((int)Math.Round(settled.B + (target - settled.B) * 0.3));
        return Color.FromArgb(settled.A, r, g, b);
    }

    // Drawn twice: a dark copy offset by a couple of pixels, then the text itself. Captions sit on top
    // of arbitrary video, so light text on a light frame needs something behind every glyph, and a
    // shadow costs one extra DrawString where an opaque bar would cost a band of the picture.
    private void DrawCaptionLine(Graphics g, string text, Font font, Rectangle bounds, Color color, int alpha)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        int offset = Math.Max(1, S(ShadowOffsetLogical));
        using (StringFormat format = CreateCaptionFormat())
        using (SolidBrush shadow = new SolidBrush(Color.FromArgb(ScaleAlpha(alpha, 190), 0, 0, 0)))
        using (SolidBrush brush = new SolidBrush(DesignTokens.WithAlpha(color, alpha)))
        {
            g.DrawString(text, font, shadow, new Rectangle(bounds.Left + offset, bounds.Top + offset, bounds.Width, bounds.Height), format);
            g.DrawString(text, font, brush, bounds, format);
        }
    }

    private static int ScaleAlpha(int alpha, int scale)
    {
        return DesignTokens.ClampByte(alpha * scale / 255);
    }

    // Layout self-test. The failure this guards against is the strip resizing or its lines moving as
    // captions change -- the thing the fixed slots exist to prevent, and the thing a reader notices
    // immediately when a line they were halfway through slides somewhere else.
    internal static void RunSelfTest()
    {
        VerifyEditModeEntryPlacesTheStrip();
        VerifyStartupProgressVisibility();
        VerifyPendingSourceReachesTheStrip();

        WidgetSettings settings = WidgetSettings.CreateDefaults();
        settings.Normalize();
        using (CaptionOverlayForm form = new CaptionOverlayForm(settings))
        using (Bitmap bitmap = new Bitmap(1440, 400, PixelFormat.Format32bppPArgb))
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            form.snapshot = CreateFixtureSnapshot("Short line.", "短句。", new string[0]);
            int emptyHistoryHeight = form.MeasureDesiredHeight(g, 1440);

            form.snapshot = CreateFixtureSnapshot(
                "These are both transport layer protocols, meaning they handle how data moves from one machine to another over the network.",
                "这些都是传输层协议，意味着它们负责数据如何在一台机器和另一台机器之间移动，这一句相当长。",
                new string[] { "第一句已经定稿。", "第二句也定稿了，而且长一些。", "第三句同样定稿，长度再长一点点。" });
            int fullHistoryHeight = form.MeasureDesiredHeight(g, 1440);
            AssertSelfTest(
                emptyHistoryHeight == fullHistoryHeight,
                "the strip height must not depend on the caption text: " + emptyHistoryHeight + " vs " + fullHistoryHeight);

            int narrowHeight = form.MeasureDesiredHeight(g, 600);
            AssertSelfTest(narrowHeight == fullHistoryHeight, "the strip height must not depend on its width either");

            WidgetSettings noOriginal = WidgetSettings.CreateDefaults();
            noOriginal.CaptionOverlayShowOriginal = false;
            noOriginal.Normalize();
            form.ApplySettings(noOriginal);
            AssertSelfTest(
                form.MeasureDesiredHeight(g, 1440) < fullHistoryHeight,
                "hiding the original line must reduce the strip height");

            // The history count is a board control, so it has to move the strip height both ways --
            // including all the way to zero settled lines, which must still leave a usable strip.
            WidgetSettings threeLines = WidgetSettings.CreateDefaults();
            threeLines.CaptionOverlaySettledLines = 3;
            threeLines.Normalize();
            form.ApplySettings(threeLines);
            int threeLineHeight = form.MeasureDesiredHeight(g, 1440);
            AssertSelfTest(
                threeLineHeight > fullHistoryHeight,
                "more settled lines must make the strip taller: " + threeLineHeight + " vs " + fullHistoryHeight);

            WidgetSettings noHistory = WidgetSettings.CreateDefaults();
            noHistory.CaptionOverlaySettledLines = 0;
            noHistory.Normalize();
            form.ApplySettings(noHistory);
            int noHistoryHeight = form.MeasureDesiredHeight(g, 1440);
            AssertSelfTest(
                noHistoryHeight > 0 && noHistoryHeight < fullHistoryHeight,
                "zero settled lines must still leave the live and original lines: " + noHistoryHeight);

            form.ApplySettings(settings);
            form.snapshot = CreateFixtureSnapshot(string.Empty, string.Empty, new string[0]);
            AssertSelfTest(!form.ShouldBeVisible(), "an empty caption must not show the strip");
            TranslatorCaptionSnapshot stopped = CreateFixtureSnapshot("x", "y", new string[0]);
            stopped.TranslatorRunning = false;
            form.snapshot = stopped;
            AssertSelfTest(!form.ShouldBeVisible(), "no translator means no strip");

            // Hidden from the board: a running translator with text on screen must still paint
            // nothing. What this cannot assert from here is the other half of the contract -- that
            // the article keeps recording -- and that holds structurally: TranslatorCaptionReader,
            // which owns the transcript, never reads this setting, and WidgetForm keeps polling it
            // on the same clock either way.
            WidgetSettings hidden = WidgetSettings.CreateDefaults();
            hidden.CaptionOverlayDisplayEnabled = false;
            hidden.Normalize();
            form.ApplySettings(hidden);
            form.snapshot = CreateFixtureSnapshot("Speaking right now.", "正在说话。", new string[] { "上一句。" });
            AssertSelfTest(!form.ShouldBeVisible(), "a hidden strip must not paint even with live captions");

            form.ApplySettings(settings);
            AssertSelfTest(form.ShouldBeVisible(), "showing it again must bring the strip back");

            VerifyHoverFade();
        }

        Console.WriteLine("Caption overlay layout: PASS fixed-height slots, settled-line count, optional original line, hidden when silent, hidden on request, shared hover poll with enter/exit debounce");
    }

    // Hover auto-hide, driven through the shared poll in LayeredWidgetFormBase with an injected
    // cursor. The strip is click-through, so there are no mouse messages to test against -- the
    // polled rectangle comparison is the whole mechanism. What is worth pinning down is the shared
    // enter/exit debounce (the right tiles and left dock tabs behave identically) and which states
    // suppress the fade entirely.
    private static void VerifyHoverFade()
    {
        WidgetSettings hover = WidgetSettings.CreateDefaults();
        hover.CaptionOverlayHoverAutoHideEnabled = true;
        hover.Normalize();
        using (CaptionOverlayForm form = new CaptionOverlayForm(hover))
        {
            Point probeOrigin = ApplySelfTestOffscreenOffset(new Point(100, 200));
            form.Bounds = new Rectangle(probeOrigin.X, probeOrigin.Y, 800, 120);
            form.snapshot = CreateFixtureSnapshot("Speaking.", "正在说。", new string[0]);
            // A window that is not on screen has no hover, so the test needs a shown one.
            // 光标点一律相对窗口的实际落点取，不写死屏幕坐标：自检期间可见层会被整体
            // 移出屏幕，写死的 (500,260) 会落在窗口之外，测出来的就不是悬停行为了。
            form.Show();
            form.CursorPositionProvider = delegate { return new Point(form.Left + 4000, form.Top + 4000); };
            form.PollHoverForSelfTest();
            AssertSelfTest(
                form.WindowTransparencyOverridePercent == -1,
                "a pointer away from the strip must leave the window alpha alone");

            // HoverEnterTicks = 1: the fade reacts on the first poll inside.
            form.CursorPositionProvider = delegate { return new Point(form.Left + 400, form.Top + 60); };
            form.PollHoverForSelfTest();
            AssertSelfTest(
                form.WindowTransparencyOverridePercent == WidgetSettings.CaptionOverlayHoverTransparencyPercent,
                "hovering must fade the strip to the hover transparency, got " + form.WindowTransparencyOverridePercent);

            // HoverExitTicks = 3: a single poll outside must not restore it, or a pointer grazing
            // the edge would make the strip flicker.
            form.CursorPositionProvider = delegate { return new Point(form.Left + 4000, form.Top + 4000); };
            form.PollHoverForSelfTest();
            AssertSelfTest(
                form.WindowTransparencyOverridePercent == WidgetSettings.CaptionOverlayHoverTransparencyPercent,
                "one poll outside must not undo the fade -- the exit debounce is three");
            form.PollHoverForSelfTest();
            form.PollHoverForSelfTest();
            AssertSelfTest(
                form.WindowTransparencyOverridePercent == -1,
                "three polls outside must restore the strip");

            // Nothing to place if it fades out from under the pointer that is dragging it.
            form.CursorPositionProvider = delegate { return new Point(form.Left + 400, form.Top + 60); };
            form.PollHoverForSelfTest();
            form.SetEditMode(true);
            AssertSelfTest(
                form.WindowTransparencyOverridePercent == -1,
                "edit mode must suppress the hover fade");
            form.SetEditMode(false);

            WidgetSettings off = WidgetSettings.CreateDefaults();
            off.Normalize();
            form.ApplySettings(off);
            form.PollHoverForSelfTest();
            AssertSelfTest(
                form.WindowTransparencyOverridePercent == -1,
                "the fade must not happen at all while the setting is off");
            AssertSelfTest(
                !form.IsHoverPollingActive,
                "turning the setting off must stop the poll rather than leave it spinning");
        }
    }

    private static TranslatorCaptionSnapshot CreateFixtureSnapshot(string original, string translated, string[] settled)
    {
        return new TranslatorCaptionSnapshot
        {
            TranslatorRunning = true,
            CaptionElementsResolved = true,
            OriginalCaption = original,
            TranslatedCaption = translated,
            SettledTranslations = settled,
            UpdatedUtc = DateTime.UtcNow,
        };
    }

    private static void AssertSelfTest(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Caption overlay layout self-test failed: " + message);
        }
    }

    // Renders whatever the strip would be showing, from the live reader. The fixtures prove the
    // layout; this proves the whole chain -- reader, settled history, colours -- against the
    // translator that is actually running, which is the only way to check it without photographing
    // the screen.
    //
    // Watches for a stretch rather than taking one sample: the settled lines are latched when the
    // reader sees one sentence give way to the next, so a single read would always report them empty.
    internal static void RenderCurrent(string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        TranslatorCaptionReader reader = new TranslatorCaptionReader();
        TranslatorCaptionSnapshot live = TranslatorCaptionSnapshot.CreateEmpty();
        string lastPrinted = string.Empty;
        DateTime deadline = DateTime.UtcNow.AddSeconds(WatchSeconds);
        while (DateTime.UtcNow < deadline)
        {
            reader.RefreshIfDue();
            live = reader.GetSnapshot();
            string line = "settled=" + live.SettledTranslations.Length + " [" +
                string.Join(" / ", live.SettledTranslations) + "]  live=[" + live.TranslatedCaption + "]";
            if (!string.Equals(line, lastPrinted, StringComparison.Ordinal))
            {
                lastPrinted = line;
                Console.WriteLine(DateTime.Now.ToString("HH:mm:ss") + "  " + line);
            }

            System.Threading.Thread.Sleep(TranslatorCaptionReader.RefreshIntervalMs);
        }

        Console.WriteLine("translator running = " + live.TranslatorRunning.ToString());
        Console.WriteLine("original           = [" + live.OriginalCaption + "]");

        WidgetSettings settings = WidgetSettings.Load();
        settings.Normalize();
        RenderSnapshot(outputDir, "caption-overlay-current.png", settings, live);
    }

    internal static void RenderSamples(string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        WidgetSettings settings = WidgetSettings.CreateDefaults();
        // The samples exist to show the shape, so they ask for the three-line history rather than the
        // one-line default a first run gets.
        settings.CaptionOverlaySettledLines = 3;
        settings.Normalize();

        RenderSnapshot(outputDir, "caption-overlay-full.png", settings, CreateFixtureSnapshot(
            "and that is why the handshake matters here.",
            "所以握手过程在这里才重要。",
            new string[]
            {
                "这些都是传输层协议，负责数据在机器之间的移动。",
                "你首先会收到一个未授权的响应，因为你没有提供凭证。",
                "于是我们提示用户或服务在访问前提供凭证。",
            }));

        // One settled sentence: the empty slots must be the top ones, so the live line does not move
        // as history fills in.
        RenderSnapshot(outputDir, "caption-overlay-warmup.png", settings, CreateFixtureSnapshot(
            "So the first thing you want to do is grab the health potion.",
            "所以你要做的第一件事是拿到恢复药水。",
            new string[] { "我们先把这段讲完。" }));

        // Starting up: the strip is on screen before a single caption exists, so this sample is the
        // only way to see what the user sees in the seconds after pressing 开始.
        TranslatorCaptionSnapshot starting = new TranslatorCaptionSnapshot
        {
            TranslatorRunning = true,
            Starting = true,
            StatusText = "正在准备字幕与 GenieX…",
            DiagnosticCode = "standby",
        };
        RenderSnapshot(outputDir, "caption-overlay-starting.png", settings, starting);

        TranslatorCaptionSnapshot waitingCaptions = new TranslatorCaptionSnapshot
        {
            TranslatorRunning = true,
            Starting = true,
            StatusText = "等待 Windows 实时字幕",
            DiagnosticCode = "capture_stopped",
        };
        RenderSnapshot(outputDir, "caption-overlay-starting-blocked.png", settings, waitingCaptions);

        // Summarizing: the two lit edges have to read as a hint at a glance and must not compete
        // with the text, which is the whole reason this state gets its own sample.
        TranslatorCaptionSnapshot compressing = CreateFixtureSnapshot(
            "and that is why the handshake matters here.",
            "所以握手过程在这里才重要。",
            new string[]
            {
                "这些都是传输层协议，负责数据在机器之间的移动。",
                "你首先会收到一个未授权的响应，因为你没有提供凭证。",
                "于是我们提示用户或服务在访问前提供凭证。",
            });
        compressing.Compressing = true;
        RenderSnapshot(outputDir, "caption-overlay-compressing.png", settings, compressing);

        // Recognized but not yet translated: the source line runs ahead of the translation below it,
        // in the accent colour, so the two states are told apart at a glance.
        TranslatorCaptionSnapshot awaiting = CreateFixtureSnapshot(
            "So the first thing you want to do is grab the health potion.",
            "所以你要做的第一件事是拿到生命药水。",
            new[] { "先把门锁上，别让它们跟进来。" });
        awaiting.PendingSource = "And once you have it, head straight back through the tunnel.";
        RenderSnapshot(outputDir, "caption-overlay-pending-source.png", settings, awaiting);

        // The shipped default: one settled line above the sentence being spoken.
        WidgetSettings defaults = WidgetSettings.CreateDefaults();
        defaults.Normalize();
        RenderSnapshot(outputDir, "caption-overlay-default.png", defaults, CreateFixtureSnapshot(
            "So the first thing you want to do is grab the health potion.",
            "所以你要做的第一件事是拿到恢复药水。",
            new string[] { "我们先把这段讲完。" }));

        // Edit mode with nothing to say: the frame, the two grab bars and the hint, which is what
        // the user sees when they press 编辑 before the translator has produced a caption.
        RenderSnapshot(
            outputDir,
            "caption-overlay-edit.png",
            defaults,
            CreateFixtureSnapshot(string.Empty, string.Empty, new string[0]),
            true);

        WidgetSettings noOriginal = WidgetSettings.CreateDefaults();
        noOriginal.CaptionOverlaySettledLines = 3;
        noOriginal.CaptionOverlayShowOriginal = false;
        noOriginal.Normalize();
        RenderSnapshot(outputDir, "caption-overlay-translation-only.png", noOriginal, CreateFixtureSnapshot(
            "So the first thing you want to do is grab the health potion.",
            "所以你要做的第一件事是拿到恢复药水。",
            new string[]
            {
                "这些都是传输层协议，负责数据在机器之间的移动。",
                "你首先会收到一个未授权的响应，因为你没有提供凭证。",
                "于是我们提示用户或服务在访问前提供凭证。",
            }));
    }

    private static void RenderSnapshot(string outputDir, string fileName, WidgetSettings settings, TranslatorCaptionSnapshot snapshot)
    {
        RenderSnapshot(outputDir, fileName, settings, snapshot, false);
    }

    private static void RenderSnapshot(
        string outputDir,
        string fileName,
        WidgetSettings settings,
        TranslatorCaptionSnapshot snapshot,
        bool editing)
    {
        using (CaptionOverlayForm form = new CaptionOverlayForm(settings))
        {
            form.SetLayerScale(2.0f);
            form.snapshot = snapshot;
            // Set directly rather than through SetEditMode: that call also changes window styles and
            // shows the window, neither of which a bitmap render has or wants.
            form.editMode = editing;
            // Device pixels of a 1440-wide screen at LayerScale 2. Set on the layout, not through
            // Form.Size, which Windows would clamp to the real screen.
            int width = 1440 * 2;
            form.renderWidth = width;
            int height = form.MeasureDesiredHeight(width);
            using (Bitmap bitmap = new Bitmap(width, Math.Max(1, height), PixelFormat.Format32bppPArgb))
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                g.Clear(Color.FromArgb(255, 96, 104, 112));
                form.DrawWindowContent(g);
                string path = Path.Combine(outputDir, fileName);
                bitmap.Save(path, ImageFormat.Png);
                Console.WriteLine(fileName + " -> " + path + " (" + width + "x" + height + ")");
            }
        }
    }
}
