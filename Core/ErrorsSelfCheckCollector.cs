using System;
using System.Threading;

// Health is observed at existing producers; no self-check opens files, probes a service or asks
// the translator for captions. Only booleans, timestamps and counters cross this boundary.
internal static class ErrorsRuntimeHealth
{
    internal static bool DeviceKnown, DeviceSupported;
    internal static int LogWriteFailures;
    internal static int SettingsWriteFailures;
    internal static long LastFatalUtcTicks;
    internal static long BridgeDisconnectedUtcTicks;
    internal static int BridgeFailures;
}
internal sealed class ErrorsSelfCheckInput
{
    internal bool NetworkKnown, NetworkOnline, ClaudeKnown, ClaudeNoAuth, GuardFailed, DeviceKnown, DeviceSupported;
    internal int ClaudeFailures;
    internal DateTime RadarFetchedUtc, IqSourceUtc, ClaudeLastSuccessUtc;
    internal int ClaudeExpectedSeconds = 300;
}
internal static class ErrorsSelfCheckCollector
{
    internal static ErrorsBoardSectionState Collect(ErrorsSelfCheckInput input, DateTime now, int hours)
    {
        var result = ErrorsBoardCollector.NewSection(ErrorsBoardSectionKind.AppStatus, true, null, now);
        if (input == null) { result.CollectorAvailable = false; result.UnavailableReason = "等待已有 owner 发布状态"; return result; }
        result.ChecksRun = 9;
        if (input.NetworkKnown && !input.NetworkOnline) { result.CollectorAvailable = false; result.UnavailableReason = "网络离线，在线读取器暂不可用"; }
        if (input.ClaudeNoAuth || input.ClaudeFailures >= 3)
        {
            Add(result, "Claude", "NOAUTH", "Claude 额度未接入或连续读取失败", ErrorsBoardSeverity.Critical, now);
            result.CollectorAvailable = false; result.UnavailableReason = "Claude 凭据未接入或读取失败";
        }
        if (input.RadarFetchedUtc != DateTime.MinValue && now - input.RadarFetchedUtc > TimeSpan.FromHours(24)) Add(result, "Codex Radar", "STALE", "缓存超过 24 小时未更新", ErrorsBoardSeverity.Warning, input.RadarFetchedUtc);
        if (input.IqSourceUtc != DateTime.MinValue && now - input.IqSourceUtc > TimeSpan.FromDays(7)) Add(result, "Codex IQ", "STALE", "上游数据日期落后超过七天", ErrorsBoardSeverity.Warning, input.IqSourceUtc);
        if (input.ClaudeLastSuccessUtc != DateTime.MinValue && input.NetworkOnline && now - input.ClaudeLastSuccessUtc > TimeSpan.FromSeconds(input.ClaudeExpectedSeconds * 3)) Add(result, "Claude reader", "STALL", "额度读取器超过三个预期间隔未成功", ErrorsBoardSeverity.Warning, input.ClaudeLastSuccessUtc);
        long bridge = Interlocked.Read(ref ErrorsRuntimeHealth.BridgeDisconnectedUtcTicks);
        if (bridge != 0 && now - new DateTime(bridge, DateTimeKind.Utc) > TimeSpan.FromSeconds(60)) Add(result, "字幕桥", "PIPE", "本地字幕桥断开超过一分钟", ErrorsBoardSeverity.Warning, new DateTime(bridge, DateTimeKind.Utc));
        else if (Volatile.Read(ref ErrorsRuntimeHealth.BridgeFailures) >= 3) Add(result, "字幕桥", "PIPE", "本地字幕桥连续重连", ErrorsBoardSeverity.Info, now);
        if (input.DeviceKnown && !input.DeviceSupported) Add(result, "NPU", "NPU-MISS", "设备不在 UX3407N/UX3607O 校准名单", ErrorsBoardSeverity.Warning, now);
        long fatal = Interlocked.Read(ref ErrorsRuntimeHealth.LastFatalUtcTicks);
        if (fatal > now.AddHours(-hours).Ticks) Add(result, "DCA", "FATAL", "进程发生未处理异常", ErrorsBoardSeverity.Critical, new DateTime(fatal, DateTimeKind.Utc));
        if (Volatile.Read(ref ErrorsRuntimeHealth.LogWriteFailures) + Volatile.Read(ref ErrorsRuntimeHealth.SettingsWriteFailures) > 0) Add(result, "本地存储", "IO", "本次运行发生设置或日志写入失败", ErrorsBoardSeverity.Critical, now);
        if (input.GuardFailed) Add(result, "GUARD", "GUARD", "底层电源守护调用未成功", ErrorsBoardSeverity.Warning, now);
        ErrorsBoardCollector.Sort(result);
        return result;
    }
    private static void Add(ErrorsBoardSectionState section, string source, string code, string message, ErrorsBoardSeverity severity, DateTime time)
    {
        section.Entries.Add(new ErrorsBoardEntry { Key = ErrorsSystemEventCollector.Fingerprint(source + "|" + code), Section = section.Kind, Source = source, Code = code, Message = message, Severity = severity, TimeKnown = true, TimeLocal = time.ToLocalTime(), Repeats = 1 });
    }
}

internal sealed partial class CodexRadarForm
{
    internal ErrorsSelfCheckInput BuildErrorsSelfCheckInput()
    {
        var state = ClonePublishedProjectionState();
        var result = new ErrorsSelfCheckInput();
        if (state.Services != null)
        {
            result.NetworkKnown = true;
            result.NetworkOnline = state.Services.NetworkAvailable;
            result.ClaudeKnown = state.Services.ClaudeQuotaKnown;
            result.ClaudeExpectedSeconds = ClaudeCodeUsageReader.NormalRefreshSeconds;
            string error = state.Services.ClaudeUsageErrorCode ?? string.Empty;
            result.ClaudeNoAuth = error.IndexOf("401", StringComparison.OrdinalIgnoreCase) >= 0 || error.IndexOf("credential", StringComparison.OrdinalIgnoreCase) >= 0 || error.IndexOf("token", StringComparison.OrdinalIgnoreCase) >= 0 || error == "NO_STATUSLINE_CACHE";
        }
        var radar = state.CodexFamily == null ? null : state.CodexFamily.RadarSnapshot;
        if (radar != null)
        {
            if (radar.FetchedAtKnown) result.RadarFetchedUtc = radar.FetchedAtLocal.ToUniversalTime();
            if (radar.ModelIqSourceUpdatedAtKnown) result.IqSourceUtc = radar.ModelIqSourceUpdatedAtLocal.ToUniversalTime();
        }
        var quota = state.ClaudeFamily == null ? null : state.ClaudeFamily.QuotaSnapshot;
        if (quota != null && quota.SourceUpdatedKnown) result.ClaudeLastSuccessUtc = quota.SourceUpdatedUtc;
        result.ClaudeFailures = ClaudeCodeUsageScheduler.ErrorsConsecutiveFailures;
        return result;
    }
}
