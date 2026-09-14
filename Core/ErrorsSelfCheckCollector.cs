using System;
using System.Threading;

// Health is observed at existing producers; no self-check opens files, probes a service or asks
// the translator for captions. Only metadata and closed diagnostic codes cross this boundary.
internal static class ErrorsRuntimeHealth
{
    internal static bool DeviceKnown, DeviceSupported;
    internal static int LogWriteFailures;
    internal static int SettingsWriteFailures;
    internal static long LastFatalUtcTicks;
    internal static readonly ErrorsBridgeHealth Bridge = new ErrorsBridgeHealth();
    private static readonly object RadarGate = new object();
    private static ErrorsRadarReadHealth radarHealth;
    internal static void PublishRadar(ErrorsRadarReadHealth value) { lock (RadarGate) radarHealth = value.Clone(); }
    internal static ErrorsRadarReadHealth ReadRadar() { lock (RadarGate) return radarHealth == null ? null : radarHealth.Clone(); }
}
// A failed idle discovery is not a reconnect. Retain the last acknowledged running state across
// transport failures, so an active translator crash still alerts; an acknowledged stop clears it.
internal sealed class ErrorsBridgeHealth
{
    private readonly object gate = new object();
    private bool running;
    private int failures;
    private DateTime disconnected;
    internal void Observe(bool success, bool active, DateTime now)
    {
        lock (gate)
        {
            if (success) { running = active; failures = 0; disconnected = DateTime.MinValue; }
            else if (running) { failures++; if (disconnected == DateTime.MinValue) disconnected = now; }
            else { failures = 0; disconnected = DateTime.MinValue; }
        }
    }
    internal void Read(out int count, out DateTime since) { lock (gate) { count = failures; since = disconnected; } }
}
internal sealed class ErrorsRadarReadHealth
{
    internal bool IqEnabled, ResetEnabled;
    internal string IqFailure, ResetFailure;
    internal DateTime AttemptUtc;
    internal ErrorsRadarReadHealth Clone() { return (ErrorsRadarReadHealth)MemberwiseClone(); }
}
internal sealed class ErrorsSelfCheckInput
{
    internal bool NetworkKnown, NetworkOnline, ClaudeKnown, ClaudeNoAuth, GuardFailed, DeviceKnown, DeviceSupported;
    internal int ClaudeFailures;
    internal ErrorsRadarReadHealth RadarHealth;
    internal DateTime RadarFetchedUtc, IqSourceUtc, ClaudeLastSuccessUtc;
    internal int ClaudeExpectedSeconds = 300;
}
internal static class ErrorsSelfCheckCollector
{
    internal static ErrorsBoardSectionState Collect(ErrorsSelfCheckInput input, DateTime now, int hours)
    {
        var result = ErrorsBoardCollector.NewSection(ErrorsBoardSectionKind.AppStatus, true, null, now);
        if (input == null) { result.CollectorAvailable = false; result.UnavailableReason = "等待已有 owner 发布状态"; return result; }
        result.ChecksRun = 11;
        if (input.NetworkKnown && !input.NetworkOnline) { result.CollectorAvailable = false; result.UnavailableReason = "网络离线，在线读取器暂不可用"; }
        if (input.ClaudeNoAuth || input.ClaudeFailures >= 3)
        {
            Add(result, "Claude", "NOAUTH", "Claude 额度未接入或连续读取失败", ErrorsBoardSeverity.Critical, now);
            result.CollectorAvailable = false; result.UnavailableReason = "Claude 凭据未接入或读取失败";
        }
        if (input.RadarFetchedUtc != DateTime.MinValue && now - input.RadarFetchedUtc > TimeSpan.FromHours(24)) Add(result, "Codex Radar", "STALE", "缓存超过 24 小时未更新", ErrorsBoardSeverity.Warning, input.RadarFetchedUtc);
        if (input.IqSourceUtc != DateTime.MinValue && now - input.IqSourceUtc > TimeSpan.FromDays(7)) Add(result, "Codex IQ", "STALE", "上游数据日期落后超过七天", ErrorsBoardSeverity.Warning, input.IqSourceUtc);
        if (input.ClaudeLastSuccessUtc != DateTime.MinValue && input.NetworkOnline && now - input.ClaudeLastSuccessUtc > TimeSpan.FromSeconds(input.ClaudeExpectedSeconds * 3)) Add(result, "Claude reader", "STALL", "额度读取器超过三个预期间隔未成功", ErrorsBoardSeverity.Warning, input.ClaudeLastSuccessUtc);
        ErrorsRadarReadHealth radarHealth = input.RadarHealth;
        if (radarHealth != null)
        {
            if (radarHealth.IqEnabled && !string.IsNullOrEmpty(radarHealth.IqFailure))
                Add(result, "Models IQ", radarHealth.IqFailure, DescribeReadFailure(radarHealth.IqFailure), ErrorsBoardSeverity.Warning, radarHealth.AttemptUtc);
            if (radarHealth.ResetEnabled && !string.IsNullOrEmpty(radarHealth.ResetFailure))
                Add(result, "Reset 模块", radarHealth.ResetFailure, DescribeReadFailure(radarHealth.ResetFailure), ErrorsBoardSeverity.Warning, radarHealth.AttemptUtc);
        }
        int bridgeFailures; DateTime bridgeSince;
        ErrorsRuntimeHealth.Bridge.Read(out bridgeFailures, out bridgeSince);
        if (bridgeSince != DateTime.MinValue && now - bridgeSince > TimeSpan.FromSeconds(60)) Add(result, "字幕桥", "PIPE", "已启动的字幕会话断连超过一分钟", ErrorsBoardSeverity.Warning, bridgeSince);
        else if (bridgeFailures >= 3) Add(result, "字幕桥", "PIPE", "已启动的字幕会话连续连接失败", ErrorsBoardSeverity.Info, bridgeSince);
        if (input.DeviceKnown && !input.DeviceSupported) Add(result, "NPU", "NPU-MISS", "设备不在 UX3407N/UX3607O 校准名单", ErrorsBoardSeverity.Warning, now);
        long fatal = Interlocked.Read(ref ErrorsRuntimeHealth.LastFatalUtcTicks);
        if (fatal > now.AddHours(-hours).Ticks) Add(result, "DCA", "FATAL", "进程发生未处理异常", ErrorsBoardSeverity.Critical, new DateTime(fatal, DateTimeKind.Utc));
        if (Volatile.Read(ref ErrorsRuntimeHealth.LogWriteFailures) + Volatile.Read(ref ErrorsRuntimeHealth.SettingsWriteFailures) > 0) Add(result, "本地存储", "IO", "本次运行发生设置或日志写入失败", ErrorsBoardSeverity.Critical, now);
        if (input.GuardFailed) Add(result, "GUARD", "GUARD", "底层电源守护调用未成功", ErrorsBoardSeverity.Warning, now);
        ErrorsBoardCollector.Sort(result);
        return result;
    }
    internal static void RunSelfTest()
    {
        DateTime now = DateTime.UtcNow;
        var bridge = new ErrorsBridgeHealth();
        int count; DateTime since;
        for (int i = 0; i < 40; i++) bridge.Observe(false, false, now.AddSeconds(i * 2));
        bridge.Read(out count, out since);
        if (count != 0 || since != DateTime.MinValue) throw new InvalidOperationException("Idle caption discovery must not alert");
        bridge.Observe(true, true, now);
        bridge.Observe(false, false, now); bridge.Observe(false, false, now.AddSeconds(61));
        bridge.Read(out count, out since);
        if (count != 2 || since != now) throw new InvalidOperationException("Active caption disconnect must retain first failure");
        bridge.Observe(true, true, now.AddSeconds(62)); bridge.Read(out count, out since);
        if (count != 0 || since != DateTime.MinValue) throw new InvalidOperationException("Caption recovery must clear failures");
        bridge.Observe(true, false, now.AddSeconds(63)); bridge.Observe(false, false, now.AddSeconds(64));
        bridge.Read(out count, out since);
        if (count != 0 || since != DateTime.MinValue) throw new InvalidOperationException("Stopped captions must remain quiet");
        var health = new ErrorsRadarReadHealth { IqEnabled = true, ResetEnabled = true, AttemptUtc = now, IqFailure = "SCHEMA" };
        var input = new ErrorsSelfCheckInput { RadarHealth = health, RadarFetchedUtc = now, IqSourceUtc = now };
        var result = Collect(input, now, 24);
        if (!result.Entries.Exists(e => e.Source == "Models IQ" && e.Code == "SCHEMA") || result.Entries.Exists(e => e.Source == "Reset 模块"))
            throw new InvalidOperationException("Fresh cache and healthy Reset must not conceal IQ schema failure");
        health.IqFailure = null; health.ResetFailure = "MISSING";
        result = Collect(input, now, 24);
        if (!result.Entries.Exists(e => e.Source == "Reset 模块") || result.Entries.Exists(e => e.Source == "Models IQ"))
            throw new InvalidOperationException("Healthy IQ must not conceal Reset failure");
        health.ResetEnabled = false; result = Collect(input, now, 24);
        if (result.Entries.Exists(e => e.Source == "Reset 模块")) throw new InvalidOperationException("Disabled Reset must not alert");
        health.ResetEnabled = true; health.ResetFailure = null; result = Collect(input, now, 24);
        if (result.Entries.Exists(e => e.Source == "Reset 模块" || e.Source == "Models IQ")) throw new InvalidOperationException("Radar recovery must clear fault");
    }
    private static string DescribeReadFailure(string code)
    {
        if (code == "SCHEMA") return "网站接口结构或模型字段无法识别，可能已更新；本轮未取得新数据";
        if (code == "MISSING") return "本轮未取得 Reset/速蹬字段，页面或接口可能已变更；历史缓存不代表本轮成功";
        return "网站接口连接或 HTTP 请求失败；本轮未取得新数据";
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
        result.RadarHealth = ErrorsRuntimeHealth.ReadRadar();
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
