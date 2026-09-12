using System;
using System.Collections.Generic;

// Clone-only projection of independent DCA-Livetranslator status for the existing captions board.
internal sealed class TranslatorControlSnapshot
{
    // Running describes the translation pipeline, separately from dependency readiness.
    public bool IsRunning { get; set; }
    public bool GenieXRunning { get; set; }
    public bool LiveCaptionsRunning { get; set; }
    public bool RestartInProgress { get; set; }

    // Source language is configured and applied by the independent translator.
    public bool CaptionLanguageKnown { get; set; }
    public string CaptionLanguage { get; set; }

    public bool SettingsFileFound { get; set; }
    public bool ContextAwareKnown { get; set; }
    public bool ContextAware { get; set; }
    public bool NumContextsKnown { get; set; }
    public int NumContexts { get; set; }
    public bool ModelNameKnown { get; set; }
    public string ModelName { get; set; }
    public string ApiUrl { get; set; }

    // Model IDs are supplied by the independent program; DCA never scans model files.
    public List<string> AvailableModels { get; private set; }

    public bool LastSuccessKnown { get; set; }
    public DateTime LastSuccessLocal { get; set; }

    public bool HistoryDatabaseFound { get; set; }
    public List<TranslatorHistoryEntry> RecentHistory { get; private set; }

    public static TranslatorControlSnapshot CreateEmpty()
    {
        return new TranslatorControlSnapshot
        {
            ModelName = string.Empty,
            ApiUrl = string.Empty,
            CaptionLanguage = string.Empty,
            AvailableModels = new List<string>(),
            RecentHistory = new List<TranslatorHistoryEntry>()
        };
    }

    public TranslatorControlSnapshot Clone()
    {
        TranslatorControlSnapshot clone = CreateEmpty();
        clone.IsRunning = this.IsRunning;
        clone.GenieXRunning = this.GenieXRunning;
        clone.LiveCaptionsRunning = this.LiveCaptionsRunning;
        clone.RestartInProgress = this.RestartInProgress;
        clone.CaptionLanguageKnown = this.CaptionLanguageKnown;
        clone.CaptionLanguage = this.CaptionLanguage;
        clone.SettingsFileFound = this.SettingsFileFound;
        clone.ContextAwareKnown = this.ContextAwareKnown;
        clone.ContextAware = this.ContextAware;
        clone.NumContextsKnown = this.NumContextsKnown;
        clone.NumContexts = this.NumContexts;
        clone.ModelNameKnown = this.ModelNameKnown;
        clone.ModelName = this.ModelName;
        clone.ApiUrl = this.ApiUrl;
        clone.LastSuccessKnown = this.LastSuccessKnown;
        clone.LastSuccessLocal = this.LastSuccessLocal;
        clone.HistoryDatabaseFound = this.HistoryDatabaseFound;
        for (int i = 0; i < this.AvailableModels.Count; i++)
        {
            clone.AvailableModels.Add(this.AvailableModels[i]);
        }

        for (int i = 0; i < this.RecentHistory.Count; i++)
        {
            if (this.RecentHistory[i] != null)
            {
                clone.RecentHistory.Add(this.RecentHistory[i].Clone());
            }
        }

        return clone;
    }
}

internal sealed class TranslatorHistoryEntry
{
    public bool TimestampKnown { get; set; }
    public DateTime TimestampLocal { get; set; }
    public string SourceText { get; set; }
    public string TranslatedText { get; set; }
    public string TargetLanguage { get; set; }
    public bool IsError { get; set; }

    public TranslatorHistoryEntry Clone()
    {
        return (TranslatorHistoryEntry)this.MemberwiseClone();
    }
}
