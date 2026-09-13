using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Forms;

// UI-facing cache adapter. Independent DCA-Livetranslator owns capture, translation, models,
// source-language writes and settings. This reader never reads its files or an old translator DB.
internal sealed class TranslatorControlReader : IDisposable
{
    internal enum SettingChangeKind { ContextAware, NumContexts, ModelName }
    internal enum MonitoredServiceKind { GenieX, LiveCaptions }
    internal const string CaptionLanguageOriginalEnglish = "en-US";
    internal const string CaptionLanguageMicrosoftChinese = "zh-CN";
    private const int FailureAlertDebounceSeconds=10, AlertReasonMaxLength=80;
    internal struct CaptionLanguageOption { public string Tag; public string Label; }
    internal static readonly CaptionLanguageOption[] CaptionLanguageOptions = {
        new CaptionLanguageOption{Tag="en-US",Label="EN"},new CaptionLanguageOption{Tag="zh-CN",Label="ZH"},
        new CaptionLanguageOption{Tag="es-ES",Label="ES"},new CaptionLanguageOption{Tag="ja-JP",Label="JA"},
        new CaptionLanguageOption{Tag="de-DE",Label="DE"},new CaptionLanguageOption{Tag="fr-FR",Label="FR"},
        new CaptionLanguageOption{Tag="ru-RU",Label="RU"},new CaptionLanguageOption{Tag="ko-KR",Label="KO"},
        new CaptionLanguageOption{Tag="ar-SA",Label="AR"},new CaptionLanguageOption{Tag="pt-BR",Label="PT"}
    };
    private readonly Action<string,string,ToolTipIcon> showNotification;
    private readonly Dictionary<string,ServiceAlertDebounceState> alertStates = new Dictionary<string,ServiceAlertDebounceState>(StringComparer.OrdinalIgnoreCase);
    private bool lastFailureAlertActive, started, disposed, restartInProgress;
    private DateTime nextRefreshUtc;
    private int refreshing;
    internal TranslatorControlReader(Action<string,string,ToolTipIcon> notification) { showNotification=notification; }
    internal void StartHeadlessDataOwner(){if(disposed)throw new ObjectDisposedException(nameof(TranslatorControlReader));started=true;nextRefreshUtc=DateTime.MinValue;}
    internal void StopHeadlessDataOwner(){started=false;}
    public void Dispose(){disposed=true;started=false;}
    internal void SetRestartInProgress(bool value){restartInProgress=value;}
    internal TranslatorControlSnapshot GetSnapshot()
    {
        var s=Project(CaptionBridgeClient.Cached());s.RestartInProgress=restartInProgress;return s;
    }
    internal static TranslatorControlSnapshot Project(BridgeSnapshot remote)
    {
        var s=TranslatorControlSnapshot.CreateEmpty();
        if(remote==null||!remote.ok)return s;
        s.IsRunning=remote.running;s.GenieXRunning=remote.geniex;s.LiveCaptionsRunning=remote.live_captions;
        s.SettingsFileFound=true;s.ContextAwareKnown=true;s.ContextAware=remote.context_aware;s.NumContextsKnown=true;s.NumContexts=remote.context_pairs;
        s.ModelNameKnown=true;s.ModelName=remote.model??"";s.ApiUrl="本机命名管道 · DCA-Livetranslator";
        s.CaptionLanguageKnown=!string.IsNullOrEmpty(remote.source_language);s.CaptionLanguage=remote.source_language??"";
        if(remote.models!=null)s.AvailableModels.AddRange(remote.models);
        DateTime success;if(DateTime.TryParse(remote.last_success_utc,out success)){s.LastSuccessKnown=true;s.LastSuccessLocal=success.ToLocalTime();}
        // Existing failure strip/toast contract is retained using a metadata-only synthetic entry;
        // no SQLite or caption-body logging is involved.
        if(remote.status!=null&&remote.status.Contains("失败"))s.RecentHistory.Add(new TranslatorHistoryEntry{IsError=true,TranslatedText="[ERROR] "+remote.status,SourceText="",TargetLanguage=remote.target_language});
        return s;
    }
    internal void RefreshIfDue(DateTime now,bool force)
    {
        if(!started||disposed)return;
        UpdateFailureAlert(GetSnapshot());
        if(!force&&now<nextRefreshUtc)return;nextRefreshUtc=now.AddSeconds(2);
        if(Interlocked.CompareExchange(ref refreshing,1,0)!=0)return;
        ThreadPool.QueueUserWorkItem(delegate{
            try{CaptionBridgeClient.Request(new BridgeRequest{command="status"});}catch{}finally{Interlocked.Exchange(ref refreshing,0);}
        });
    }
    internal bool TryApplySettingChange(SettingChangeKind kind,bool b,int n,string text,out string detail)
    {
        string command=kind==SettingChangeKind.ContextAware?"context_aware":kind==SettingChangeKind.NumContexts?"context_pairs":"model";
        string value=kind==SettingChangeKind.ContextAware?b.ToString():kind==SettingChangeKind.NumContexts?n.ToString(System.Globalization.CultureInfo.InvariantCulture):text;
        return CaptionBridgeClient.Command(command,value,true,out detail);
    }
    internal bool TryToggleTranslatorRunning(bool start,out string detail)
    {
        BridgeSnapshot reply;
        if(!CaptionBridgeClient.Command(start?"start":"pause",null,start,out detail,out reply))return false;
        // Check this command's response, not the shared cache: an overlapping poll may still carry
        // the pre-start state. Process launch/IPC acknowledgement alone does not prove capture started.
        if(reply.running!=start){detail=start?"翻译程序尚未进入运行状态":"翻译程序尚未暂停";return false;}
        if(start&&reply.temporarily_hidden)
        {
            if(!CaptionBridgeClient.Command("toggle_hidden",null,false,out detail,out reply))return false;
            if(reply.temporarily_hidden){detail="翻译已启动，但字幕显示尚未恢复";return false;}
        }
        return true;
    }
    internal bool TryApplyCaptionLanguage(string language,out string detail){return CaptionBridgeClient.Command("source_language",language,true,out detail);}
    internal static bool TryOpenSettings(out string detail){return CaptionBridgeClient.Command("settings",null,true,out detail);}
    internal static bool TryStartMonitoredService(MonitoredServiceKind kind,out string detail){return CaptionBridgeClient.Command("ensure_services",null,true,out detail);}
    internal static bool TryEnsureStackAlive(out string detail){bool started;return TryEnsureStackAlive(out detail,out started);}
    internal static bool TryEnsureStackAlive(out string detail,out bool translatorStarted)
    {
        bool existed=CaptionBridgeClient.Cached()!=null;bool ok=CaptionBridgeClient.EnsureProcess(out detail);translatorStarted=ok&&!existed;
        // A keep-alive recovery starts the independent application in standby. Only an explicit
        // Start command begins capture; DCA exit and guard sweeps never seize its lifecycle.
        if(translatorStarted)detail="已恢复 DCA-Livetranslator（待命）";return ok;
    }
    internal static bool IsTranslatorRunning(){var s=CaptionBridgeClient.Cached();return s!=null&&s.running;}
    internal static bool IsGenieXRunning(){var s=CaptionBridgeClient.Cached();return s!=null&&s.geniex;}
    internal static bool IsLiveCaptionsRunning(){var s=CaptionBridgeClient.Cached();return s!=null&&s.live_captions;}
    internal static bool IsOriginalCaptionLanguage(string language){return true;}
    internal static string DescribeCaptionLanguage(string language){foreach(var o in CaptionLanguageOptions)if(o.Tag==language)return o.Label;return language??"未知";}
    internal static string FormatModelDisplayName(string fullModelName)
    {
        if (string.IsNullOrEmpty(fullModelName))
        {
            return "--";
        }

        string display = fullModelName;
        int slashIndex = display.LastIndexOf('/');
        if (slashIndex >= 0 && slashIndex < display.Length - 1)
        {
            display = display.Substring(slashIndex + 1);
        }

        int colonIndex = display.IndexOf(':');
        if (colonIndex >= 0)
        {
            display = display.Substring(0, colonIndex);
        }

        return display;
    }

    // Short labels for a row of side-by-side model buttons: the shortest leading run of "-"-separated
    // tokens that is still unique across the installed set. On this machine that turns
    // Qwen3-4B-Instruct-2507 / Qwen3-8B / Qwen3-VL-8B-Instruct into 4B / 8B / VL -- three buttons have
    // to fit where one chip used to, and everything they share ("Qwen3-", the quantisation variant)
    // tells the user nothing about which one to press.
    //
    // Uniqueness is the stopping rule rather than a length budget, so a machine with two models whose
    // names diverge late gets longer labels instead of two identical buttons. If even the full names
    // collide, they are returned as-is: a duplicate label is honest about a duplicate entry.
    internal static string[] BuildModelSegmentLabels(IList<string> models)
    {
        if (models == null || models.Count == 0)
        {
            return new string[0];
        }

        string[] display = new string[models.Count];
        for (int i = 0; i < models.Count; i++)
        {
            display[i] = FormatModelDisplayName(models[i]);
        }

        string[] stripped = new string[display.Length];
        int sharedHead = MeasureSharedTokenHead(display);
        string[] labels = new string[display.Length];
        for (int i = 0; i < display.Length; i++)
        {
            string[] tokens = display[i].Split('-');
            stripped[i] = sharedHead < tokens.Length
                ? string.Join("-", tokens, sharedHead, tokens.Length - sharedHead)
                : display[i];
            if (stripped[i].Length == 0)
            {
                stripped[i] = display[i];
            }
        }

        for (int i = 0; i < stripped.Length; i++)
        {
            labels[i] = ResolveShortestUniqueLabel(stripped, i);
        }

        return labels;
    }

    // How many leading "-" tokens every name shares. Cut on token boundaries, never mid-token: a
    // label that begins in the middle of a word reads as a typo.
    private static int MeasureSharedTokenHead(string[] display)
    {
        if (display.Length < 2)
        {
            return 0;
        }

        string[] first = display[0].Split('-');
        int shared = 0;
        while (shared < first.Length - 1)
        {
            string token = first[shared];
            bool common = true;
            for (int i = 1; i < display.Length && common; i++)
            {
                string[] tokens = display[i].Split('-');
                // Never consume a name entirely: the last token is what is left to identify it by.
                common = shared < tokens.Length - 1 &&
                    string.Equals(tokens[shared], token, StringComparison.OrdinalIgnoreCase);
            }

            if (!common)
            {
                break;
            }

            shared++;
        }

        return shared;
    }

    private static string ResolveShortestUniqueLabel(string[] stripped, int index)
    {
        if (stripped.Length < 2)
        {
            // Nothing to tell it apart from, so nothing to shorten against: any prefix would be
            // trivially "unique" and the loop below would cut the name down to its first token.
            return stripped[index];
        }

        string[] tokens = stripped[index].Split('-');
        for (int take = 1; take <= tokens.Length; take++)
        {
            string candidate = string.Join("-", tokens, 0, take);
            bool unique = true;
            for (int other = 0; other < stripped.Length && unique; other++)
            {
                if (other == index)
                {
                    continue;
                }

                string[] otherTokens = stripped[other].Split('-');
                string otherCandidate = string.Join("-", otherTokens, 0, Math.Min(take, otherTokens.Length));
                unique = !string.Equals(candidate, otherCandidate, StringComparison.OrdinalIgnoreCase);
            }

            if (unique)
            {
                return candidate;
            }
        }

        return stripped[index];
    }
    private void UpdateFailureAlert(TranslatorControlSnapshot snapshot)
    {
        List<ServiceAlertCandidate> candidates = new List<ServiceAlertCandidate>();
        if (snapshot.RecentHistory.Count > 0 && snapshot.RecentHistory[0].IsError)
        {
            candidates.Add(new ServiceAlertCandidate
            {
                Key = "translator:failure",
                Name = "字幕翻译",
                Reason = ExtractFailureReason(snapshot.RecentHistory[0].TranslatedText),
                State = "Error",
                Color = DesignTokens.Colors.Danger,
                Checking = false
            });
        }

        List<ServiceAlertCandidate> active = ServiceAlertDebouncer.Apply(
            this.alertStates,
            candidates,
            DateTime.UtcNow,
            TimeSpan.FromSeconds(FailureAlertDebounceSeconds),
            false);

        bool isActiveNow = active.Count > 0;
        if (isActiveNow && !this.lastFailureAlertActive)
        {
            NotifyFailure(active[0]);
        }

        this.lastFailureAlertActive = isActiveNow;
    }

    private void NotifyFailure(ServiceAlertCandidate candidate)
    {
        Action<string, string, ToolTipIcon> notify = this.showNotification;
        if (notify == null)
        {
            return;
        }

        try
        {
            notify("字幕翻译", "最近一次翻译失败：" + candidate.Reason, ToolTipIcon.Warning);
        }
        catch (Exception ex)
        {
            Program.LogException(ex);
        }
    }

    internal static string ExtractFailureReason(string translatedText)
    {
        string reason = (translatedText ?? string.Empty).Trim();
        const string prefix = "[ERROR]";
        if (reason.StartsWith(prefix, StringComparison.Ordinal))
        {
            reason = reason.Substring(prefix.Length).Trim();
        }

        if (reason.Length == 0)
        {
            return "未知错误";
        }

        return reason.Length > AlertReasonMaxLength
            ? reason.Substring(0, AlertReasonMaxLength) + "…"
            : reason;
    }


    internal static void RunSelfTest()
    {
        var s=Project(new BridgeSnapshot{ok=true,running=true,geniex=true,context_pairs=24,context_aware=true,models=new[]{"test/model"},source_language="ja-JP",model="test/model"});
        if(!s.IsRunning||s.NumContexts!=24||s.CaptionLanguage!="ja-JP"||s.AvailableModels.Count!=1)throw new InvalidOperationException("Bridge control projection failed");
        if(ExtractFailureReason("[ERROR] test")!="test")throw new InvalidOperationException("Failure projection failed");
        TranslatorCaptionReader.RunBridgeSelfTest();
        Console.WriteLine("TranslatorControlReader: PASS independent bridge projection, caption replay and source ownership");
    }
}
