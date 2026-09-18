using System;

// Cache-only projection of independent DCA-Livetranslator caption state. Published by
// TranslatorCaptionReader and consumed by CaptionOverlayForm; like every other reader snapshot in
// this app it is cloned before it leaves the owner, so the UI never holds reader-owned state.
internal sealed class TranslatorCaptionSnapshot
{
    internal bool TranslatorRunning { get; set; }

    // True once the independent process has resolved the native caption source. Distinguishes "the
    // translator is up but has not said anything yet" from "we cannot read it", which the overlay
    // needs: the first is a blank screen on purpose, the second is a fault worth reporting.
    internal bool CaptionElementsResolved { get; set; }

    internal string OriginalCaption { get; set; }

    // Speech the translator has recognized but not translated yet. Shown in the original slot ahead
    // of OriginalCaption so the strip says what is being said now rather than only what has already
    // been translated; empty once the translation for it is the one on screen.
    internal string PendingSource { get; set; }

    internal string TranslatedCaption { get; set; }

    // Sentences that are done, oldest first. The translator draws the same settled/in-progress
    // split in its own overlay (OverlayPreviousTranslation + OverlayCurrentTranslation, the latter
    // in a shifted colour); this keeps several of them so the last few seconds stay readable after
    // the speaker has moved on.
    internal string[] SettledTranslations { get; set; }

    // Running, shown through DCA, and nothing translated yet: the window between pressing 开始 and
    // the first caption. The strip shows its progress during it instead of waiting in the dark --
    // starting the translator means starting Windows' caption host and a local model, which takes
    // long enough that an empty screen reads as a failure.
    internal bool Starting { get; set; }

    // The translator's own one-line account of what it is doing ("正在准备字幕与 GenieX…",
    // "等待 Windows 实时字幕", "正在聆听"), plus the code behind it so the strip can colour a
    // missing dependency differently from ordinary waiting.
    internal string StatusText { get; set; }

    internal string DiagnosticCode { get; set; }

    // The translator is folding older captions into a summary right now. Drawn as a hint on the
    // strip because that work shares the one local model with translation: a caption that is slow
    // to appear while this is lit is explained rather than mysterious.
    internal bool Compressing { get; set; }

    internal DateTime UpdatedUtc { get; set; }

    internal TranslatorCaptionSnapshot()
    {
        this.OriginalCaption = string.Empty;
        this.PendingSource = string.Empty;
        this.StatusText = string.Empty;
        this.DiagnosticCode = string.Empty;
        this.TranslatedCaption = string.Empty;
        this.SettledTranslations = new string[0];
        this.UpdatedUtc = DateTime.MinValue;
    }

    internal static TranslatorCaptionSnapshot CreateEmpty()
    {
        return new TranslatorCaptionSnapshot();
    }

    internal TranslatorCaptionSnapshot Clone()
    {
        return new TranslatorCaptionSnapshot
        {
            TranslatorRunning = this.TranslatorRunning,
            CaptionElementsResolved = this.CaptionElementsResolved,
            OriginalCaption = this.OriginalCaption ?? string.Empty,
            PendingSource = this.PendingSource ?? string.Empty,
            TranslatedCaption = this.TranslatedCaption ?? string.Empty,
            SettledTranslations = (string[])(this.SettledTranslations ?? new string[0]).Clone(),
            Compressing = this.Compressing,
            Starting = this.Starting,
            StatusText = this.StatusText ?? string.Empty,
            DiagnosticCode = this.DiagnosticCode ?? string.Empty,
            UpdatedUtc = this.UpdatedUtc,
        };
    }

    // Everything the overlay draws, in one comparable string. The overlay repaints only when this
    // changes -- caption text updates a few times a second and an unconditional repaint of a
    // full-width layered window would be the most expensive thing this app does.
    internal string BuildRenderSignature()
    {
        return (this.TranslatorRunning ? "1" : "0") +
            (this.CaptionElementsResolved ? "1" : "0") +
            (this.Compressing ? "1" : "0") +
            (this.Starting ? "1" : "0") + "|" +
            (this.Starting ? (this.StatusText ?? string.Empty) + "" + (this.DiagnosticCode ?? string.Empty) : string.Empty) + "|" +
            string.Join("\u0001", this.SettledTranslations ?? new string[0]) + "|" +
            (this.TranslatedCaption ?? string.Empty) + "|" +
            (this.OriginalCaption ?? string.Empty) + "|" +
            (this.PendingSource ?? string.Empty);
    }

    internal bool HasText()
    {
        return !string.IsNullOrWhiteSpace(this.TranslatedCaption) ||
            (this.SettledTranslations != null && this.SettledTranslations.Length > 0) ||
            !string.IsNullOrWhiteSpace(this.OriginalCaption) ||
            !string.IsNullOrWhiteSpace(this.PendingSource);
    }
}
