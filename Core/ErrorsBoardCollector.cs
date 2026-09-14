using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

internal sealed class ErrorsBoardPersistedState
{
    public int schema_version = 1;
    public string timestamp_utc;
    public long application_record_id;
    public long system_record_id;
    public Dictionary<string, int> fingerprints = new Dictionary<string, int>();
    public List<string> acknowledged = new List<string>();
    public Dictionary<string, List<ErrorsMemoryPoint>> memory_baselines = new Dictionary<string, List<ErrorsMemoryPoint>>();
}

// WidgetForm owns scheduling. A generation invalidates work across hide/settings/suspend. The
// worker never calls UI and the UI never waits for it; a single-flight slot covers both channels.
internal sealed class ErrorsBoardCollector : IDisposable
{
    private readonly object gate = new object();
    private readonly ErrorsSystemEventCollector application = new ErrorsSystemEventCollector("Application");
    private readonly ErrorsSystemEventCollector system = new ErrorsSystemEventCollector("System");
    private readonly ErrorsProcessWatchCollector process = new ErrorsProcessWatchCollector();
    private ErrorsBoardSnapshot published = ErrorsBoardSnapshot.CreateEmpty();
    private ErrorsBoardSectionState crashes, resources;
    private ErrorsBoardPersistedState persisted = new ErrorsBoardPersistedState();
    private DateTime nextSelf, nextProcess, nextEvents, lastManual;
    private int generation, running, failures;
    private bool visible, disposed, forceFull = true, loaded;
    private string settingsSignature;
    private readonly string statePath;
    internal static string StatePath { get { return Path.Combine(Logger.DirectoryPath, "errors-board-state.json"); } }
    internal ErrorsBoardCollector() : this(StatePath) { }
    private ErrorsBoardCollector(string statePath)
    {
        this.statePath = statePath;
        foreach (var section in published.Sections) { section.CollectorAvailable = false; section.UnavailableReason = "等待展开后首次扫描"; }
    }
    internal void SetVisible(bool value)
    {
        lock (gate)
        {
            if (visible == value) return;
            visible = value; generation++; forceFull = true;
            nextSelf = nextProcess = nextEvents = DateTime.MinValue;
        }
    }
    internal void Resume() { lock (gate) { generation++; forceFull = true; nextEvents = DateTime.MinValue; } }
    internal void RequestScan()
    {
        lock (gate)
        {
            DateTime now = DateTime.UtcNow;
            if (!visible || disposed || now - lastManual < TimeSpan.FromSeconds(5)) return;
            lastManual = now; forceFull = true; nextSelf = nextProcess = nextEvents = DateTime.MinValue;
        }
    }
    internal ErrorsBoardSnapshot GetSnapshot() { lock (gate) return published.Clone(); }
    internal void Tick(WidgetSettings settings, Func<ErrorsSelfCheckInput> selfProvider)
    {
        lock (gate)
        {
            if (!visible || disposed) return;
            DateTime now = DateTime.UtcNow;
            string sig = settings.ErrorsWindowHours + "|" + settings.ErrorsScanIntervalSeconds + "|" + settings.ErrorsSelfCheckEnabled + "|" + settings.ErrorsProcessWatchEnabled + "|" + settings.ErrorsSystemEventEnabled + "|" + settings.ErrorsProcessWatchList + "|" + settings.ErrorsMemoryBaselineMultiplier + "|" + settings.ErrorsDiskBurstGib;
            if (sig != settingsSignature) { settingsSignature = sig; generation++; forceFull = true; nextSelf = nextProcess = nextEvents = DateTime.MinValue; }
            if (now >= nextSelf)
            {
                try
                {
                    var input = selfProvider == null ? null : selfProvider();
                    published.Sections[0] = settings.ErrorsSelfCheckEnabled ? ErrorsSelfCheckCollector.Collect(input, now, settings.ErrorsWindowHours) : NewSection(ErrorsBoardSectionKind.AppStatus, false, "设置中已关闭自检", now);
                }
                catch (Exception ex) { published.Sections[0] = NewSection(ErrorsBoardSectionKind.AppStatus, false, "缓存状态不可用 (" + ex.GetType().Name + ")", now); }
                published.WindowHours = settings.ErrorsWindowHours; published.ScanIntervalSeconds = settings.ErrorsScanIntervalSeconds;
                published.UpdatedKnown = true; published.UpdatedLocal = now.ToLocalTime(); nextSelf = now.AddSeconds(5);
            }
            bool sample = now >= nextProcess, events = now >= nextEvents;
            if ((!sample && !events) || running != 0) return;
            running = 1;
            int epoch = generation;
            bool full = forceFull; forceFull = false;
            var copy = settings.Clone();
            if (sample) nextProcess = now.AddSeconds(30);
            if (events) nextEvents = now.AddSeconds(settings.ErrorsScanIntervalSeconds);
            ThreadPool.QueueUserWorkItem(delegate { Collect(copy, sample, events, full, epoch); });
        }
    }
    private bool Cancelled(int epoch) { lock (gate) return disposed || !visible || generation != epoch; }
    private void Collect(WidgetSettings settings, bool sample, bool events, bool full, int epoch)
    {
        Func<bool> cancelled = delegate { return Cancelled(epoch); };
        try
        {
            if (cancelled()) return;
            if (!loaded) { LoadState(); loaded = true; full = true; }
            ErrorsBoardSectionState sys = null;
            if (sample)
            {
                try { resources = settings.ErrorsProcessWatchEnabled ? process.Collect(settings, cancelled) : NewSection(ErrorsBoardSectionKind.Program, false, "设置中已关闭进程监视", DateTime.UtcNow); }
                catch (Exception ex) { resources = NewSection(ErrorsBoardSectionKind.Program, false, "进程采样不可用 (" + ex.GetType().Name + ")", DateTime.UtcNow); }
            }
            if (events && !cancelled())
            {
                crashes = settings.ErrorsProcessWatchEnabled ? application.Collect(settings.ErrorsWindowHours, full, cancelled) : null;
                sys = settings.ErrorsSystemEventEnabled ? system.Collect(settings.ErrorsWindowHours, full, cancelled) : NewSection(ErrorsBoardSectionKind.System, false, "设置中已关闭系统事件采集", DateTime.UtcNow);
            }
            if (cancelled()) return;
            ErrorsBoardSnapshot saved;
            lock (gate)
            {
                if (disposed || !visible || generation != epoch) return;
                if (resources != null)
                {
                    var combined = resources.Clone();
                    if (crashes != null)
                    {
                        combined.ChecksRun += crashes.ChecksRun;
                        combined.Entries.AddRange(crashes.Entries.Select(x => x.Clone()));
                        if (!crashes.CollectorAvailable) { combined.CollectorAvailable = false; combined.UnavailableReason = crashes.UnavailableReason; }
                        foreach (var crash in crashes.Entries)
                            if (string.Equals(crash.Source, ProductIdentity.ExecutableName, StringComparison.OrdinalIgnoreCase))
                                Interlocked.Exchange(ref ErrorsRuntimeHealth.LastFatalUtcTicks, Math.Max(Interlocked.Read(ref ErrorsRuntimeHealth.LastFatalUtcTicks), crash.TimeLocal.ToUniversalTime().Ticks));
                    }
                    ApplyAcknowledged(combined); Sort(combined); published.Sections[1] = combined;
                }
                if (sys != null) { ApplyAcknowledged(sys); published.Sections[2] = sys.Clone(); }
                if (events)
                {
                    bool failed = (sys != null && settings.ErrorsSystemEventEnabled && !sys.CollectorAvailable) || (crashes != null && !crashes.CollectorAvailable);
                    failures = failed ? Math.Min(failures + 1, 5) : 0;
                    if (failed) nextEvents = DateTime.UtcNow.AddSeconds(Math.Min(900, settings.ErrorsScanIntervalSeconds * (1 << failures)));
                }
                saved = published.Clone();
            }
            if (!cancelled()) SaveState(saved);
        }
        catch (Exception ex)
        {
            // Fixed error category only: exception messages can contain local paths/event payloads.
            Program.LogInfo("Errors collector failed: " + ex.GetType().Name);
            lock (gate) if (generation == epoch) { nextEvents = DateTime.UtcNow.AddMinutes(2); forceFull = true; }
        }
        finally { lock (gate) running = 0; }
    }
    private void ApplyAcknowledged(ErrorsBoardSectionState section)
    {
        foreach (var entry in section.Entries) entry.Acknowledged = persisted.acknowledged.Contains(entry.Key);
    }
    private void LoadState()
    {
        try
        {
            if (!File.Exists(statePath) || new FileInfo(statePath).Length > 16 * 1024 * 1024) return;
            var state = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 }.Deserialize<ErrorsBoardPersistedState>(File.ReadAllText(statePath));
            if (state == null || state.schema_version != 1) return;
            persisted = state;
            if (persisted.acknowledged == null) persisted.acknowledged = new List<string>();
            persisted.acknowledged = persisted.acknowledged.Where(x => x != null && System.Text.RegularExpressions.Regex.IsMatch(x, "^[a-f0-9]{64}$")).Distinct().Take(2048).ToList();
            if (state.memory_baselines != null) foreach (var pair in state.memory_baselines.Take(64))
                if (System.Text.RegularExpressions.Regex.IsMatch(pair.Key, "^[a-f0-9]{64}$") && pair.Value != null)
                    process.Baselines[pair.Key] = pair.Value.Where(x => x != null && x.utc_ticks >= DateTime.UtcNow.AddHours(-24).Ticks && x.utc_ticks <= DateTime.UtcNow.Ticks && x.bytes >= 0).Take(2880).ToList();
            // A fresh process has no event bodies. Rehydrate the full bounded window and recalculate
            // counts rather than starting at the saved cursor and falsely showing an empty board.
        }
        catch { Interlocked.Increment(ref ErrorsRuntimeHealth.SettingsWriteFailures); }
    }
    private void SaveState(ErrorsBoardSnapshot value)
    {
        try
        {
            var state = new ErrorsBoardPersistedState { timestamp_utc = DateTime.UtcNow.ToString("o"), application_record_id = application.LastRecordId, system_record_id = system.LastRecordId, acknowledged = persisted.acknowledged, memory_baselines = process.Baselines };
            foreach (var section in value.Sections) foreach (var entry in section.Entries) state.fingerprints[entry.Key] = entry.Repeats;
            string json = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 }.Serialize(state);
            if (Encoding.UTF8.GetByteCount(json) > 16 * 1024 * 1024) return;
            Directory.CreateDirectory(Path.GetDirectoryName(statePath));
            string temp = statePath + ".tmp";
            File.WriteAllText(temp, json, SharedEncoding.Utf8NoBom);
            if (File.Exists(statePath)) File.Replace(temp, statePath, null); else File.Move(temp, statePath);
            persisted = state;
        }
        catch { Interlocked.Increment(ref ErrorsRuntimeHealth.SettingsWriteFailures); }
    }
    internal static ErrorsBoardSectionState NewSection(ErrorsBoardSectionKind kind, bool available, string reason, DateTime now)
    {
        var section = ErrorsBoardSnapshot.CreateEmpty().GetSection(kind);
        section.ScanKnown = true; section.ScanLocal = now.ToLocalTime(); section.CollectorAvailable = available; section.UnavailableReason = reason ?? string.Empty;
        return section;
    }
    internal static void Sort(ErrorsBoardSectionState section)
    {
        section.Entries.Sort(delegate(ErrorsBoardEntry a, ErrorsBoardEntry b) { int c = a.Acknowledged.CompareTo(b.Acknowledged); if (c != 0) return c; c = b.Severity.CompareTo(a.Severity); return c != 0 ? c : b.TimeLocal.CompareTo(a.TimeLocal); });
    }
    internal static string Signature(ErrorsBoardSnapshot value)
    {
        var key = new StringBuilder();
        key.Append(value.WindowHours).Append('|').Append(value.ScanIntervalSeconds);
        foreach (var section in value.Sections)
        {
            key.Append('|').Append(section.CollectorAvailable).Append(section.UnavailableReason).Append(section.ChecksRun).Append(section.ScanKnown).Append(section.ScanLocal.Ticks);
            foreach (var entry in section.Entries) key.Append('|').Append(entry.Key).Append((int)entry.Severity).Append(entry.TimeLocal.Ticks).Append(entry.Source).Append(entry.Message).Append(entry.Code).Append(entry.Repeats).Append(entry.Acknowledged);
        }
        return key.ToString();
    }
    public void Dispose() { lock (gate) { disposed = true; visible = false; generation++; } }
    internal static void RunSelfTest()
    {
        DateTime now = DateTime.UtcNow;
        int streak = 0;
        long gib = 1024L * 1024 * 1024;
        if (ErrorsProcessWatchCollector.ObserveMemory(3 * gib, gib, 3, 2, ref streak) ||
            ErrorsProcessWatchCollector.ObserveMemory(3 * gib, gib, 3, 2, ref streak) ||
            !ErrorsProcessWatchCollector.ObserveMemory(3 * gib, gib, 3, 2, ref streak) ||
            ErrorsProcessWatchCollector.ObserveMemory(gib, gib, 3, 2, ref streak) || streak != 0)
            throw new InvalidOperationException("Errors memory persistence threshold / reset");
        var values = new List<ErrorsMemoryPoint> { new ErrorsMemoryPoint { bytes = 100 }, new ErrorsMemoryPoint { bytes = 200 }, new ErrorsMemoryPoint { bytes = 300 }, new ErrorsMemoryPoint { bytes = 10000 } };
        if (ErrorsProcessWatchCollector.Median(values) != 250) throw new InvalidOperationException("Errors robust median");
        string stateJson = new JavaScriptSerializer().Serialize(new ErrorsBoardPersistedState());
        if (stateJson.Contains("Message") || stateJson.Contains("Source") || stateJson.Contains("Entries")) throw new InvalidOperationException("Errors persistent state excludes event body");
        var crash = ErrorsSystemEventCollector.Parse("Application", "Application Error", 1000, now.ToLocalTime(), "<Event><EventData><Data Name='AppName'>C:\\Users\\private\\Code.exe</Data><Data Name='ExceptionCode'>c0000005</Data></EventData></Event>");
        if (crash.Source != "Code.exe" || crash.Code != "0xC0000005" || crash.Severity != ErrorsBoardSeverity.Critical) throw new InvalidOperationException("Errors crash mapping/redaction");
        var rows = new Dictionary<string, ErrorsBoardEntry>(); ErrorsSystemEventCollector.Merge(rows, crash.Clone()); ErrorsSystemEventCollector.Merge(rows, crash.Clone());
        if (rows.Count != 1 || rows.Values.First().Repeats != 2) throw new InvalidOperationException("Errors dedup");
        var info = ErrorsSystemEventCollector.Parse("System", "Microsoft-Windows-DistributedCOM", 10016, now.ToLocalTime(), "<Event/>");
        if (info == null || info.Severity != ErrorsBoardSeverity.Info) throw new InvalidOperationException("Errors info events");
        var repeated = ErrorsSystemEventCollector.Parse("System", "Microsoft-Windows-DistributedCOM", 10016, info.TimeLocal.AddMinutes(2), "<Event/>");
        var later = ErrorsSystemEventCollector.Parse("System", "Microsoft-Windows-DistributedCOM", 10016, info.TimeLocal.AddMinutes(15), "<Event/>");
        var groups = new Dictionary<string, ErrorsBoardEntry>();
        ErrorsSystemEventCollector.Merge(groups, info); ErrorsSystemEventCollector.Merge(groups, repeated); ErrorsSystemEventCollector.Merge(groups, later);
        if (groups.Count != 2 || groups[info.Key].Repeats != 2) throw new InvalidOperationException("Errors rolling 10-minute dedup");
        var denied = NewSection(ErrorsBoardSectionKind.System, false, "无权限", now);
        if (denied.WorstSeverity != ErrorsBoardSeverity.Warning) throw new InvalidOperationException("Errors unavailable state");
        var deniedReader = new ErrorsSystemEventCollector("System", delegate { throw new UnauthorizedAccessException(); });
        var failedRead = deniedReader.Collect(24, true, delegate { return false; });
        if (failedRead.CollectorAvailable || !failedRead.UnavailableReason.Contains("无权")) throw new InvalidOperationException("Errors denied query must not report all-clear");
        var cancelledReader = new ErrorsSystemEventCollector("Application", delegate { throw new InvalidOperationException("Cancelled scan opened event log"); });
        if (cancelledReader.Collect(24, true, delegate { return true; }) != null) throw new InvalidOperationException("Errors cancelled scan must not publish");
        var self = ErrorsSelfCheckCollector.Collect(new ErrorsSelfCheckInput { ClaudeNoAuth = true, NetworkKnown = true, NetworkOnline = false }, now, 24);
        if (self.CollectorAvailable || self.CountOf(ErrorsBoardSeverity.Critical) == 0) throw new InvalidOperationException("Errors self-check missing authentication");
        using (var owner = new ErrorsBoardCollector())
        {
            bool called = false;
            owner.Tick(WidgetSettings.CreateDefaults(), delegate { called = true; return null; });
            var clone = owner.GetSnapshot(); clone.Sections.Clear();
            if (called || owner.GetSnapshot().Sections.Count != 3 || owner.running != 0) throw new InvalidOperationException("Errors hidden/clone gate");
            owner.RequestScan(); if (owner.lastManual != DateTime.MinValue) throw new InvalidOperationException("Errors hidden manual gate");
            owner.SetVisible(true); owner.RequestScan(); DateTime first = owner.lastManual; owner.RequestScan(); if (first != owner.lastManual) throw new InvalidOperationException("Errors cooldown");
            int epoch = owner.generation; owner.SetVisible(false);
            if (!owner.Cancelled(epoch)) throw new InvalidOperationException("Errors hide must invalidate in-flight publication");
        }
        ErrorsSelfCheckCollector.RunSelfTest();
        Console.WriteLine("Errors collectors: PASS");
    }

    internal static int RunLiveSelfTest()
    {
        int failures = 0;
        foreach (string channel in new[] { "Application", "System" })
        {
            var collector = new ErrorsSystemEventCollector(channel);
            var first = collector.Collect(24, true, delegate { return false; });
            Console.WriteLine("Errors live " + channel + " available=" + first.CollectorAvailable + " scanned=" + first.ChecksRun + " rows=" + first.Entries.Count + " reason=" + first.UnavailableReason);
            if (!first.CollectorAvailable) failures++;
            var increment = collector.Collect(24, false, delegate { return false; });
            if (!increment.CollectorAvailable) failures++;
            Console.WriteLine("Errors live increment " + channel + " scanned=" + increment.ChecksRun + " rows=" + increment.Entries.Count);
        }
        var process = new ErrorsProcessWatchCollector();
        var sample = process.Collect(WidgetSettings.CreateDefaults(), delegate { return false; });
        Console.WriteLine("Errors live process available=" + sample.CollectorAvailable + " checked=" + sample.ChecksRun);
        string testPath = Path.Combine(Path.GetTempPath(), "DCA-errors-state-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            using (var owner = new ErrorsBoardCollector(testPath))
            {
                var settings = WidgetSettings.CreateDefaults();
                owner.SetVisible(true);
                owner.Tick(settings, delegate { return new ErrorsSelfCheckInput(); });
                DateTime timeout = DateTime.UtcNow.AddSeconds(15);
                while (DateTime.UtcNow < timeout) { lock (owner.gate) if (owner.running == 0) break; Thread.Sleep(25); }
                owner.SetVisible(false);
                owner.Tick(settings, delegate { throw new InvalidOperationException("Hidden self-check executed"); });
                if (!File.Exists(testPath)) throw new InvalidOperationException("Errors owner failed to persist metadata");
                var state = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 }.Deserialize<ErrorsBoardPersistedState>(File.ReadAllText(testPath));
                if (state.schema_version != 1 || state.memory_baselines.Count == 0) throw new InvalidOperationException("Errors metadata roundtrip");
                using (var restarted = new ErrorsBoardCollector(testPath))
                {
                    restarted.LoadState();
                    if (restarted.process.Baselines.Count == 0 || restarted.GetSnapshot().Sections[2].ScanKnown) throw new InvalidOperationException("Errors restart must restore baselines without claiming event bodies are loaded");
                }
                Console.WriteLine("Errors live owner: PASS background publish, metadata roundtrip, hidden gate, restart rehydration");
            }
        }
        finally { try { File.Delete(testPath); File.Delete(testPath + ".tmp"); } catch { } }
        return failures == 0 ? 0 : 1;
    }
}
