using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

// Only Application/System are queried, with a finite lookback, record cap and read timeout.
// Never call FormatDescription: its free text can contain accounts, paths and command lines.
internal sealed class ErrorsSystemEventCollector
{
    internal long LastRecordId;
    private readonly string channel;
    private readonly Func<EventLogQuery, EventLogReader> openReader;
    private bool windowTruncated;
    private readonly ErrorsBoardSectionKind kind;
    private readonly Dictionary<string, ErrorsBoardEntry> entries = new Dictionary<string, ErrorsBoardEntry>();
    internal ErrorsSystemEventCollector(string channel, Func<EventLogQuery, EventLogReader> openReader = null)
    {
        if (channel != "System" && channel != "Application") throw new ArgumentException("Unsupported event channel");
        this.channel = channel;
        this.openReader = openReader ?? delegate(EventLogQuery query) { return new EventLogReader(query); };
        this.kind = channel == "System" ? ErrorsBoardSectionKind.System : ErrorsBoardSectionKind.Program;
    }

    internal ErrorsBoardSectionState Collect(int hours, bool full, Func<bool> cancelled)
    {
        DateTime now = DateTime.UtcNow;
        var section = ErrorsBoardCollector.NewSection(kind, true, null, now);
        bool truncated = !full && windowTruncated;
        var replacement = full ? new Dictionary<string, ErrorsBoardEntry>() : CloneEntries(entries);
        long cursor = full ? 0 : LastRecordId;
        long newest = cursor;
        var incoming = new List<ErrorsBoardEntry>();
        // Include informational events for WHEA/processor/DCOM mappings: Level<=3 alone would
        // contradict those explicit mappings. Unknown providers/IDs are discarded below.
        string query = BuildQuery(channel, hours, cursor);
        try
        {
            if (cancelled()) return null;
            if (cursor > 0)
            {
                using (var tipReader = openReader(new EventLogQuery(channel, PathType.LogName, "*[System]") { ReverseDirection = true }))
                using (var tip = tipReader.ReadEvent(TimeSpan.FromMilliseconds(250)))
                {
                    // Clearing a Windows log resets RecordId. A cursor larger than the new tail
                    // must trigger rehydration; otherwise incremental reads would stay empty.
                    if (tip == null || (tip.RecordId ?? 0) < cursor)
                    {
                        replacement.Clear(); cursor = 0; newest = 0; truncated = false;
                        query = BuildQuery(channel, hours, 0);
                    }
                }
            }
            var request = new EventLogQuery(channel, PathType.LogName, query) { ReverseDirection = true, TolerateQueryErrors = false };
            using (var reader = openReader(request))
            {
                for (int i = 0; i < 1024; i++)
                {
                    if (cancelled()) return null;
                    using (EventRecord record = reader.ReadEvent(TimeSpan.FromMilliseconds(250)))
                    {
                        if (record == null) break;
                        section.ChecksRun++;
                        newest = Math.Max(newest, record.RecordId ?? 0);
                        var row = Parse(channel, record.ProviderName, record.Id, record.TimeCreated ?? now.ToLocalTime(), record.ToXml());
                        if (row != null) incoming.Add(row);
                        if (i == 1023) truncated = true;
                    }
                }
            }
            if (cancelled()) return null;
            // Replay chronologically, so full rehydration and incremental scans derive the same
            // first-event group identity, including a repeat that crosses a wall-clock boundary.
            incoming.Sort(delegate(ErrorsBoardEntry a, ErrorsBoardEntry b) { return a.TimeLocal.CompareTo(b.TimeLocal); });
            foreach (var row in incoming) Merge(replacement, row);
            entries.Clear();
            foreach (var pair in replacement)
            {
                pair.Value.Occurrences.RemoveAll(x => x.ToUniversalTime() < now.AddHours(-hours));
                pair.Value.Repeats = pair.Value.Occurrences.Count;
                if (pair.Value.Repeats > 0) entries[pair.Key] = pair.Value;
            }
            LastRecordId = newest;
            windowTruncated = truncated;
            if (truncated) { section.CollectorAvailable = false; section.UnavailableReason = "扫描达到 1024 条上限，请缩短窗口后重新扫描"; }
        }
        catch (UnauthorizedAccessException) { section.CollectorAvailable = false; section.UnavailableReason = "无权读取 " + channel + " 事件频道"; }
        catch (EventLogNotFoundException) { section.CollectorAvailable = false; section.UnavailableReason = channel + " 事件频道不可用"; }
        catch (Exception ex) { section.CollectorAvailable = false; section.UnavailableReason = "事件读取失败 (" + ex.GetType().Name + ")"; }
        foreach (var row in entries.Values) if (row.TimeLocal.ToUniversalTime() >= now.AddHours(-hours)) section.Entries.Add(row.Clone());
        ErrorsBoardCollector.Sort(section);
        return section;
    }

    internal static string BuildQuery(string channel, int hours, long cursor)
    {
        string providers = channel == "Application"
            ? "((Provider[@Name='Application Error'] and EventID=1000) or (Provider[@Name='Windows Error Reporting'] and EventID=1001) or (Provider[@Name='.NET Runtime'] and EventID=1026))"
            : "((Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41) or ((Provider[@Name='BugCheck'] or Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting']) and EventID=1001) or (Provider[@Name='Service Control Manager'] and (EventID=7034 or EventID=7031 or EventID=7000 or EventID=7009)) or ((Provider[@Name='disk'] or Provider[@Name='Disk']) and (EventID=7 or EventID=11 or EventID=51 or EventID=153)) or ((Provider[@Name='Ntfs'] or Provider[@Name='Microsoft-Windows-Ntfs']) and EventID=55) or (Provider[@Name='storahci'] and EventID=129) or (Provider[@Name='Microsoft-Windows-WHEA-Logger'] and (EventID=17 or EventID=18 or EventID=19 or EventID=47)) or (Provider[@Name='Display'] and EventID=4101) or (Provider[@Name='Microsoft-Windows-Kernel-Processor-Power'] and (EventID=35 or EventID=37)) or (Provider[@Name='Microsoft-Windows-DistributedCOM'] and EventID=10016))";
        return "*[System[TimeCreated[timediff(@SystemTime) <= " + ((long)hours * 3600000).ToString(CultureInfo.InvariantCulture) + "] and " + providers +
            (cursor > 0 ? " and EventRecordID > " + cursor.ToString(CultureInfo.InvariantCulture) : "") + "]]";
    }

    private static Dictionary<string, ErrorsBoardEntry> CloneEntries(Dictionary<string, ErrorsBoardEntry> value)
    {
        var result = new Dictionary<string, ErrorsBoardEntry>();
        foreach (var pair in value) result[pair.Key] = pair.Value.Clone();
        return result;
    }
    internal static void Merge(Dictionary<string, ErrorsBoardEntry> rows, ErrorsBoardEntry row)
    {
        ErrorsBoardEntry previous;
        rows.TryGetValue(row.Key, out previous);
        if (row.Section == ErrorsBoardSectionKind.System)
        {
            previous = null;
            foreach (var candidate in rows.Values)
                if (candidate.DedupFingerprint == row.DedupFingerprint &&
                    row.TimeLocal >= candidate.TimeLocal && row.TimeLocal - candidate.TimeLocal <= TimeSpan.FromMinutes(10) &&
                    (previous == null || candidate.TimeLocal > previous.TimeLocal)) previous = candidate;
        }
        if (previous != null)
        {
            previous.Repeats += row.Repeats;
            previous.Occurrences.AddRange(row.Occurrences);
            if (row.TimeLocal > previous.TimeLocal) previous.TimeLocal = row.TimeLocal;
        }
        else rows[row.Key] = row;
    }
    internal static string Fingerprint(string value)
    {
        using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "").ToLowerInvariant();
    }
    internal static string SafeName(string value)
    {
        string name = (value ?? string.Empty).Replace('/', '\\');
        int slash = name.LastIndexOf('\\');
        if (slash >= 0) name = name.Substring(slash + 1);
        return Regex.IsMatch(name, @"^[A-Za-z0-9_. -]{1,64}$") ? name : "应用程序";
    }
    private static string Data(XmlDocument document, string name)
    {
        XmlNode node = document.SelectSingleNode("//*[local-name()='Data' and @Name='" + name + "']");
        return node == null ? string.Empty : node.InnerText;
    }
    internal static ErrorsBoardEntry Parse(string channel, string provider, int id, DateTime local, string xml)
    {
        string p = provider ?? string.Empty, message = null, code = id.ToString(CultureInfo.InvariantCulture), source = p;
        var severity = ErrorsBoardSeverity.Warning;
        var kind = channel == "Application" ? ErrorsBoardSectionKind.Program : ErrorsBoardSectionKind.System;
        var doc = new XmlDocument { XmlResolver = null };
        using (var input = new System.IO.StringReader(xml ?? "<Event/>"))
        using (var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 262144 })) doc.Load(reader);
        if (channel == "Application")
        {
            if (!((p == "Application Error" && id == 1000) || (p == "Windows Error Reporting" && id == 1001) || (p == ".NET Runtime" && id == 1026))) return null;
            string app = Data(doc, "AppName");
            if (app.Length == 0) app = Data(doc, "P1");
            if (app.Length == 0 && p == ".NET Runtime")
            {
                Match executable = Regex.Match(doc.InnerText, @"(?:Application|应用程序|應用程式):\s*([A-Za-z0-9_.-]+\.exe)");
                if (executable.Success) app = executable.Groups[1].Value;
            }
            source = app.Length > 0 ? SafeName(app) : p;
            string exception = Data(doc, "ExceptionCode");
            if (exception.Length == 0) exception = Data(doc, "P7");
            if (Regex.IsMatch(exception, @"^(0x)?[0-9a-fA-F]{8}$")) code = "0x" + exception.Replace("0x", "").ToUpperInvariant();
            message = "应用崩溃或异常退出";
            severity = ErrorsBoardSeverity.Critical;
        }
        else if (p == "Microsoft-Windows-Kernel-Power" && id == 41)
        {
            message = "系统未正常关机后重启"; severity = ErrorsBoardSeverity.Critical;
            uint bugcheck; if (uint.TryParse(Data(doc, "BugcheckCode"), out bugcheck) && bugcheck != 0) code = "0x" + bugcheck.ToString("X8");
        }
        else if ((p == "Microsoft-Windows-WER-SystemErrorReporting" || p == "BugCheck") && id == 1001)
        {
            message = "系统蓝屏后恢复"; severity = ErrorsBoardSeverity.Critical;
            Match stop = Regex.Match(Data(doc, "param1"), @"0x[0-9a-fA-F]{8}"); if (stop.Success) code = stop.Value;
        }
        else if (p == "Service Control Manager" && (id == 7034 || id == 7031 || id == 7000 || id == 7009))
        { message = SafeName(Data(doc, "param1")) + " · 服务启动失败或意外终止"; severity = id == 7034 || id == 7031 ? ErrorsBoardSeverity.Critical : ErrorsBoardSeverity.Warning; }
        else if ((p.Equals("disk", StringComparison.OrdinalIgnoreCase) && (id == 7 || id == 11 || id == 51 || id == 153)) || ((p == "Ntfs" || p == "Microsoft-Windows-Ntfs") && id == 55) || (p == "storahci" && id == 129))
        { message = "磁盘或存储控制器报告异常"; severity = id == 7 || id == 11 || id == 55 ? ErrorsBoardSeverity.Critical : ErrorsBoardSeverity.Warning; }
        else if (p == "Microsoft-Windows-WHEA-Logger" && (id == 17 || id == 18 || id == 19 || id == 47))
        { message = id == 18 ? "硬件报告不可纠正错误" : "硬件报告已纠正错误"; severity = id == 18 ? ErrorsBoardSeverity.Warning : ErrorsBoardSeverity.Info; }
        else if (p == "Display" && id == 4101) message = "显示驱动已重置并恢复";
        else if (p == "Microsoft-Windows-Kernel-Processor-Power" && (id == 35 || id == 37)) { message = "固件或功耗限制处理器性能"; severity = ErrorsBoardSeverity.Info; }
        else if (p == "Microsoft-Windows-DistributedCOM" && id == 10016) { message = "组件本地激活权限受限"; severity = ErrorsBoardSeverity.Info; }
        if (message == null) return null;
        // Keep only a hash of normalized event parameters. No raw event text leaves this method.
        XmlNode eventData = doc.SelectSingleNode("//*[local-name()='EventData']");
        string parameters = kind == ErrorsBoardSectionKind.Program ? source + "|" + code : Regex.Replace(eventData == null ? string.Empty : eventData.InnerText, @"\s+", " ").Trim();
        string fingerprint = Fingerprint(p + "|" + id + "|" + parameters);
        string key = kind == ErrorsBoardSectionKind.Program ? fingerprint : Fingerprint(fingerprint + "|" + local.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture));
        var result = new ErrorsBoardEntry { Key = key, DedupFingerprint = fingerprint, Section = kind, Severity = severity, TimeLocal = local, TimeKnown = true, Source = source, Message = message, Code = code, Repeats = 1 };
        result.Occurrences.Add(local);
        return result;
    }
}
