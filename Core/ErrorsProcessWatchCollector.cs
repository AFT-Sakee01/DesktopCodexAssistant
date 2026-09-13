using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

internal sealed class ErrorsMemoryPoint
{
    public long utc_ticks;
    public long bytes;
}
internal sealed class ErrorsProcessWatchCollector
{
    internal readonly Dictionary<string, List<ErrorsMemoryPoint>> Baselines = new Dictionary<string, List<ErrorsMemoryPoint>>();
    private sealed class ProcessTrack
    {
        internal long StartTicks;
        internal int MemoryStreak;
        internal readonly List<ErrorsMemoryPoint> Io = new List<ErrorsMemoryPoint>();
    }
    private readonly Dictionary<int, ProcessTrack> tracks = new Dictionary<int, ProcessTrack>();
    internal ErrorsBoardSectionState Collect(WidgetSettings settings, Func<bool> cancelled)
    {
        DateTime now = DateTime.UtcNow;
        var section = ErrorsBoardCollector.NewSection(ErrorsBoardSectionKind.Program, true, null, now);
        var watched = new HashSet<string>(settings.ErrorsProcessWatchList.Split(','), StringComparer.OrdinalIgnoreCase);
        var samples = new List<Tuple<Process, long>>();
        Process[] all = Process.GetProcesses();
        try
        {
            // Discover Top-8 using cheap working-set reads once per sampling deadline. Expensive
            // handles/IO are read only for that bounded set plus the user whitelist, never at paint.
            foreach (Process p in all)
            {
                if (cancelled()) return null;
                try { samples.Add(Tuple.Create(p, p.WorkingSet64)); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
            }
            var top = new HashSet<int>(samples.OrderByDescending(x => x.Item2).Take(8).Select(x => x.Item1.Id));
            var seen = new HashSet<int>();
            foreach (var sample in samples)
            {
                if (cancelled()) return null;
                Process p = sample.Item1;
                try
                {
                    string name = p.ProcessName;
                    if (!watched.Contains(name) && !top.Contains(p.Id)) continue;
                    if (seen.Count >= 64) break;
                    seen.Add(p.Id); section.ChecksRun++;
                    string key = ErrorsSystemEventCollector.Fingerprint(name.ToLowerInvariant());
                    List<ErrorsMemoryPoint> baseline;
                    if (!Baselines.TryGetValue(key, out baseline)) Baselines[key] = baseline = new List<ErrorsMemoryPoint>();
                    baseline.RemoveAll(x => x.utc_ticks < now.AddHours(-24).Ticks || x.utc_ticks > now.Ticks);
                    long start = p.StartTime.ToUniversalTime().Ticks;
                    ProcessTrack track;
                    // PID reuse resets streaks and IO counters; otherwise a new process inherits a
                    // predecessor's burst or memory warning. Reopening after a long gap resets IO.
                    if (!tracks.TryGetValue(p.Id, out track) || track.StartTicks != start) tracks[p.Id] = track = new ProcessTrack { StartTicks = start };
                    double median = Median(baseline);
                    if (ObserveMemory(sample.Item2, median, baseline.Count, settings.ErrorsMemoryBaselineMultiplier, ref track.MemoryStreak))
                        section.Entries.Add(Row(key + "MEM", name, "内存连续三次高于基线与 1 GiB 阈值", "MEM", now));
                    baseline.Add(new ErrorsMemoryPoint { utc_ticks = now.Ticks, bytes = sample.Item2 });
                    if (baseline.Count > 2880) baseline.RemoveRange(0, baseline.Count - 2880);
                    NativeMethods.ErrorsIoCounters io;
                    if (NativeMethods.GetProcessIoCounters(p.Handle, out io))
                    {
                        ulong total = io.ReadTransferCount + io.WriteTransferCount;
                        long value = total > long.MaxValue ? long.MaxValue : (long)total;
                        if (track.Io.Count > 0 && (now.Ticks - track.Io[track.Io.Count - 1].utc_ticks > TimeSpan.FromSeconds(90).Ticks || value < track.Io[track.Io.Count - 1].bytes)) track.Io.Clear();
                        track.Io.RemoveAll(x => x.utc_ticks < now.AddMinutes(-10).Ticks);
                        if (track.Io.Count > 0 && value - track.Io[0].bytes > settings.ErrorsDiskBurstGib * 1024L * 1024 * 1024)
                            section.Entries.Add(Row(key + "IO", name, "十分钟内进程读写超过设定阈值", "IO", now));
                        track.Io.Add(new ErrorsMemoryPoint { utc_ticks = now.Ticks, bytes = value });
                    }
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
            foreach (int id in tracks.Keys.Where(x => !seen.Contains(x)).ToArray()) tracks.Remove(id);
            foreach (string key in Baselines.Keys.ToArray())
            {
                Baselines[key].RemoveAll(x => x.utc_ticks < now.AddHours(-24).Ticks);
                if (Baselines[key].Count == 0) Baselines.Remove(key);
            }
            while (Baselines.Count > 64) Baselines.Remove(Baselines.Keys.First());
            return section;
        }
        finally { foreach (Process p in all) p.Dispose(); }
    }
    internal static double Median(List<ErrorsMemoryPoint> values)
    {
        if (values.Count == 0) return 0;
        long[] sorted = values.Select(x => x.bytes).OrderBy(x => x).ToArray();
        int middle = sorted.Length / 2;
        return sorted.Length % 2 == 0 ? sorted[middle - 1] / 2.0 + sorted[middle] / 2.0 : sorted[middle];
    }
    internal static bool ObserveMemory(long bytes, double median, int baselineCount, int multiplier, ref int streak)
    {
        streak = baselineCount >= 3 && bytes > Math.Max(median * multiplier, 1024.0 * 1024 * 1024) ? Math.Min(3, streak + 1) : 0;
        return streak >= 3;
    }
    private static ErrorsBoardEntry Row(string key, string name, string message, string code, DateTime now)
    {
        return new ErrorsBoardEntry { Key = ErrorsSystemEventCollector.Fingerprint(key), Section = ErrorsBoardSectionKind.Program, Severity = ErrorsBoardSeverity.Warning, TimeLocal = now.ToLocalTime(), TimeKnown = true, Source = ErrorsSystemEventCollector.SafeName(name), Message = message, Code = code, Repeats = 1 };
    }
}
