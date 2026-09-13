using System;
using System.Collections.Generic;

// Read-only projection painted by the left-dock ERRORS board. The board never probes anything on
// its own: the three collectors (application self-check, process watch, Windows event log) publish
// cloned snapshots from their owner and the board only paints what it is handed, matching the
// cache-only contract every other dock board already follows.
internal enum ErrorsBoardSeverity
{
    // Ordered by escalation so a plain comparison over an entry list yields a section's worst state.
    Ok = 0,
    Info = 1,
    Warning = 2,
    Critical = 3
}

internal enum ErrorsBoardSectionKind
{
    AppStatus = 0,
    Program = 1,
    System = 2
}

internal sealed class ErrorsBoardEntry
{
    internal string DedupFingerprint;
    internal readonly List<DateTime> Occurrences = new List<DateTime>();
    // Stable identity across scans. Collectors build it from source + code + a normalized message so
    // a fault that repeats collapses into one row carrying Repeats instead of flooding the list.
    public string Key { get; set; }
    public ErrorsBoardSectionKind Section { get; set; }
    public ErrorsBoardSeverity Severity { get; set; }
    public DateTime TimeLocal { get; set; }
    public bool TimeKnown { get; set; }
    public string Source { get; set; }
    public string Message { get; set; }
    public string Code { get; set; }
    public int Repeats { get; set; }
    public bool Acknowledged { get; set; }

    public ErrorsBoardEntry Clone()
    {
        var clone = new ErrorsBoardEntry
        {
            DedupFingerprint = this.DedupFingerprint,
            Key = this.Key ?? string.Empty,
            Section = this.Section,
            Severity = this.Severity,
            TimeLocal = this.TimeLocal,
            TimeKnown = this.TimeKnown,
            Source = this.Source ?? string.Empty,
            Message = this.Message ?? string.Empty,
            Code = this.Code ?? string.Empty,
            Repeats = this.Repeats,
            Acknowledged = this.Acknowledged
        };
        clone.Occurrences.AddRange(this.Occurrences);
        return clone;
    }
}

internal sealed class ErrorsBoardSectionState
{
    public ErrorsBoardSectionKind Kind { get; set; }
    public string Title { get; set; }
    // What produced the rows, shown verbatim in the section header so a row is always attributable.
    public string SourceLabel { get; set; }
    public DateTime ScanLocal { get; set; }
    public bool ScanKnown { get; set; }
    public int ChecksRun { get; set; }
    // False when the collector cannot run at all (missing privilege, disabled in settings). The
    // section then states why instead of claiming a clean result, because "no rows" and "no data"
    // must never look the same on a fault board.
    public bool CollectorAvailable { get; set; }
    public string UnavailableReason { get; set; }
    public readonly List<ErrorsBoardEntry> Entries = new List<ErrorsBoardEntry>();

    public ErrorsBoardSeverity WorstSeverity
    {
        get
        {
            ErrorsBoardSeverity worst = this.CollectorAvailable ? ErrorsBoardSeverity.Ok : ErrorsBoardSeverity.Warning;
            for (int i = 0; i < this.Entries.Count; i++)
            {
                ErrorsBoardEntry entry = this.Entries[i];
                if (entry != null && entry.Severity > worst)
                {
                    worst = entry.Severity;
                }
            }

            return worst;
        }
    }

    public int CountOf(ErrorsBoardSeverity severity)
    {
        int count = 0;
        for (int i = 0; i < this.Entries.Count; i++)
        {
            ErrorsBoardEntry entry = this.Entries[i];
            if (entry != null && entry.Severity == severity)
            {
                count++;
            }
        }

        return count;
    }

    public ErrorsBoardSectionState Clone()
    {
        ErrorsBoardSectionState clone = new ErrorsBoardSectionState
        {
            Kind = this.Kind,
            Title = this.Title ?? string.Empty,
            SourceLabel = this.SourceLabel ?? string.Empty,
            ScanLocal = this.ScanLocal,
            ScanKnown = this.ScanKnown,
            ChecksRun = this.ChecksRun,
            CollectorAvailable = this.CollectorAvailable,
            UnavailableReason = this.UnavailableReason ?? string.Empty
        };
        for (int i = 0; i < this.Entries.Count; i++)
        {
            if (this.Entries[i] != null)
            {
                clone.Entries.Add(this.Entries[i].Clone());
            }
        }

        return clone;
    }
}

internal sealed class ErrorsBoardSnapshot
{
    public const int DefaultWindowHours = 24;
    public const int DefaultScanIntervalSeconds = 60;

    public DateTime UpdatedLocal { get; set; }
    public bool UpdatedKnown { get; set; }
    // How far back the collectors looked. Shown in the footer so an empty board is never read as
    // "nothing ever went wrong".
    public int WindowHours { get; set; }
    public int ScanIntervalSeconds { get; set; }
    public readonly List<ErrorsBoardSectionState> Sections = new List<ErrorsBoardSectionState>();

    public static ErrorsBoardSnapshot CreateEmpty()
    {
        ErrorsBoardSnapshot snapshot = new ErrorsBoardSnapshot
        {
            UpdatedLocal = DateTime.MinValue,
            UpdatedKnown = false,
            WindowHours = DefaultWindowHours,
            ScanIntervalSeconds = DefaultScanIntervalSeconds
        };
        snapshot.Sections.Add(new ErrorsBoardSectionState
        {
            Kind = ErrorsBoardSectionKind.AppStatus,
            Title = "本程序状态",
            SourceLabel = "自检",
            CollectorAvailable = true,
            UnavailableReason = string.Empty
        });
        snapshot.Sections.Add(new ErrorsBoardSectionState
        {
            Kind = ErrorsBoardSectionKind.Program,
            Title = "程序报错",
            SourceLabel = "进程监视",
            CollectorAvailable = true,
            UnavailableReason = string.Empty
        });
        snapshot.Sections.Add(new ErrorsBoardSectionState
        {
            Kind = ErrorsBoardSectionKind.System,
            Title = "系统报错",
            SourceLabel = "系统事件日志",
            CollectorAvailable = true,
            UnavailableReason = string.Empty
        });
        return snapshot;
    }

    public ErrorsBoardSectionState GetSection(ErrorsBoardSectionKind kind)
    {
        for (int i = 0; i < this.Sections.Count; i++)
        {
            ErrorsBoardSectionState section = this.Sections[i];
            if (section != null && section.Kind == kind)
            {
                return section;
            }
        }

        return null;
    }

    public int CountOf(ErrorsBoardSeverity severity)
    {
        int count = 0;
        for (int i = 0; i < this.Sections.Count; i++)
        {
            ErrorsBoardSectionState section = this.Sections[i];
            if (section != null)
            {
                count += section.CountOf(severity);
            }
        }

        return count;
    }

    public ErrorsBoardSeverity WorstSeverity
    {
        get
        {
            ErrorsBoardSeverity worst = ErrorsBoardSeverity.Ok;
            for (int i = 0; i < this.Sections.Count; i++)
            {
                ErrorsBoardSectionState section = this.Sections[i];
                if (section != null && section.WorstSeverity > worst)
                {
                    worst = section.WorstSeverity;
                }
            }

            return worst;
        }
    }

    public ErrorsBoardSnapshot Clone()
    {
        ErrorsBoardSnapshot clone = new ErrorsBoardSnapshot
        {
            UpdatedLocal = this.UpdatedLocal,
            UpdatedKnown = this.UpdatedKnown,
            WindowHours = this.WindowHours,
            ScanIntervalSeconds = this.ScanIntervalSeconds
        };
        for (int i = 0; i < this.Sections.Count; i++)
        {
            if (this.Sections[i] != null)
            {
                clone.Sections.Add(this.Sections[i].Clone());
            }
        }

        return clone;
    }
}
