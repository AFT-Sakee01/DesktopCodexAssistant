using System;
using System.Globalization;
using System.Threading.Tasks;

// Bridge-backed settings and operations. These used to live in a ContextMenuStrip behind a single
// 字幕操作 ▾ footer button; they are rows on the settings page now (see DrawSettingsPage), so all
// that remains here is the label text those rows show and the one call that sends a command.
internal sealed partial class CaptionsBoardForm
{
    // 0..5, matching the translator's own RecentSentences range. Stepping from a board that has
    // never reached the translator would send a value derived from nothing, so an unknown current
    // value refuses to step rather than guessing at 0.
    private string ResolveRecentSentences(bool increase)
    {
        BridgeSnapshot current = CaptionBridgeClient.Cached();
        if (current == null)
        {
            return null;
        }

        int next = Math.Max(0, Math.Min(5, current.recent_sentences + (increase ? 1 : -1)));
        return next.ToString(CultureInfo.InvariantCulture);
    }

    private static string ContextUsageLabel(BridgeSnapshot s)
    {
        if(s==null)return "翻译程序未连接";
        if(!s.context_aware)return "上下文已关闭";
        if(string.IsNullOrEmpty(s.context_format))return "上限 "+s.context_pairs+" 句 · 当前翻译器版本尚不提供实际用量";
        if(!s.context_usage_known)return "上限 "+s.context_pairs+" 句 · 等待下一次翻译统计";
        return "上次带入 "+s.context_used+(s.context_summary_used?"＋摘要":"")+" / 可用 "+s.context_available+" 句 · 上限 "+s.context_pairs+(s.context_budget_limited?" · 长度预算截断":"");
    }

    private static string DiagnosticLabel(BridgeSnapshot s)
    {
        switch(s.diagnostic_code)
        {
            case "standby":return "待命 · 点击启动翻译";
            case "capture_stopped":return "Windows 实时字幕未运行";
            case "capture_unresolved":return "未读到字幕 · 检查音源与语言包";
            case "translation_pending":return "已收到原文 · 等待模型翻译";
            case "translation_failed":return "模型翻译失败 · 检查模型或重试";
            default:return string.IsNullOrEmpty(s.status)?"正在聆听":s.status;
        }
    }

    // The command runs on a background Task because the bridge is a named pipe with a timeout, and
    // the board must not stall its own paint waiting for a translator that may not be listening.
    // pendingAction carries the row that was pressed so the busy state shows on that control rather
    // than on whichever one the old menu button happened to be.
    private void RunBridgeOperation(CaptionsHitAction action, string command, string value)
    {
        if (this.operationRunning || string.IsNullOrEmpty(command))
        {
            return;
        }

        // A stepper that could not resolve its next value (no translator reached yet) is a no-op
        // rather than a command carrying null.
        if (value == null && (action == CaptionsHitAction.RecentSentencesMinus || action == CaptionsHitAction.RecentSentencesPlus))
        {
            return;
        }

        TranslatorControlReader reader = ResolveReader();
        if (reader == null)
        {
            return;
        }

        this.operationRunning = true;
        this.pendingAction = action;
        RenderLayeredWindow();
        Task.Run((Action)delegate
        {
            string detail;
            bool ok = CaptionBridgeClient.Command(command, value, true, out detail);
            CompleteAsyncOperation(reader, ok, detail);
        });
    }
}
