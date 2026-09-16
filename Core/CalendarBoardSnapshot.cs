using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

// Cache-only data contract for the ninth left-dock board. Every field is already projected for
// display: the board never sees an ICS line, a URL or an HTTP response. Calendar bodies are user
// privacy data, so nothing in this file is ever persisted or logged — it lives in memory only,
// the same boundary CaptionTranscript holds for caption text.
internal enum CalendarSourceKind
{
    Google,
    Microsoft,
    Internal
}

internal enum CalendarEventKind
{
    External,
    Internal
}

// DCA's own scheduled time, merged onto the same axis as the account events. Every one of these is
// derived from an already-published cache snapshot; none of them starts sampling or I/O.
internal enum CalendarInternalKind
{
    None,
    Night,
    GuardDisplay,
    GuardPowerMode,
    BatteryCarePause,
    QuotaFiveHourReset,
    QuotaWeeklyReset,
    SpeedWindow,
    ResetCreditExpiry
}

internal sealed class CalendarBoardEvent
{
    public string Key { get; set; }
    public CalendarEventKind Kind { get; set; }
    public CalendarSourceKind Source { get; set; }
    public CalendarInternalKind InternalKind { get; set; }
    public string Title { get; set; }
    public string Location { get; set; }
    public DateTime StartLocal { get; set; }
    public DateTime EndLocal { get; set; }
    public bool AllDay { get; set; }
    // A moment rather than a span (a quota reset instant). Drawn as a tick, never as a block.
    public bool PointInTime { get; set; }
    public bool Cancelled { get; set; }

    public CalendarBoardEvent()
    {
        this.Key = string.Empty;
        this.Title = string.Empty;
        this.Location = string.Empty;
    }

    public TimeSpan Duration
    {
        get
        {
            TimeSpan span = this.EndLocal - this.StartLocal;
            return span > TimeSpan.Zero ? span : TimeSpan.Zero;
        }
    }

    // Inclusive day membership. An event that ends exactly at midnight belongs to the day it
    // started in, not to the next one: otherwise every 23:00-24:00 block would print twice.
    public bool CoversDay(DateTime dayLocal)
    {
        DateTime dayStart = dayLocal.Date;
        DateTime dayEnd = dayStart.AddDays(1);
        if (this.PointInTime || this.EndLocal <= this.StartLocal)
        {
            return this.StartLocal >= dayStart && this.StartLocal < dayEnd;
        }

        return this.StartLocal < dayEnd && this.EndLocal > dayStart;
    }

    public CalendarBoardEvent Clone()
    {
        return new CalendarBoardEvent
        {
            Key = this.Key,
            Kind = this.Kind,
            Source = this.Source,
            InternalKind = this.InternalKind,
            Title = this.Title,
            Location = this.Location,
            StartLocal = this.StartLocal,
            EndLocal = this.EndLocal,
            AllDay = this.AllDay,
            PointInTime = this.PointInTime,
            Cancelled = this.Cancelled
        };
    }
}

internal sealed class CalendarBoardSourceState
{
    public CalendarSourceKind Source { get; set; }
    public bool Enabled { get; set; }
    public bool Configured { get; set; }
    public bool Available { get; set; }
    public string UnavailableReason { get; set; }
    public int EventCount { get; set; }
    public bool FetchedKnown { get; set; }
    public DateTime FetchedLocal { get; set; }
    // Set when the feed used a recurrence rule this parser only approximates. The board says so
    // instead of silently showing a wrong series.
    public bool Degraded { get; set; }

    public CalendarBoardSourceState()
    {
        this.UnavailableReason = string.Empty;
    }

    public string DisplayName
    {
        get { return CalendarBoardSnapshot.DescribeSource(this.Source); }
    }

    public CalendarBoardSourceState Clone()
    {
        return new CalendarBoardSourceState
        {
            Source = this.Source,
            Enabled = this.Enabled,
            Configured = this.Configured,
            Available = this.Available,
            UnavailableReason = this.UnavailableReason,
            EventCount = this.EventCount,
            FetchedKnown = this.FetchedKnown,
            FetchedLocal = this.FetchedLocal,
            Degraded = this.Degraded
        };
    }
}

internal sealed class CalendarBoardSnapshot
{
    // Expansion window. Past days keep a week so "上周三那个会" is still reachable by paging back;
    // the forward horizon covers two months of month-grid paging without unbounded RRULE work.
    internal const int WindowPastDays = 7;
    internal const int WindowFutureDays = 60;

    public List<CalendarBoardEvent> Events { get; private set; }
    public List<CalendarBoardSourceState> Sources { get; private set; }
    public bool UpdatedKnown { get; set; }
    public DateTime UpdatedLocal { get; set; }
    public DateTime WindowStartLocal { get; set; }
    public DateTime WindowEndLocal { get; set; }

    private CalendarBoardSnapshot()
    {
        this.Events = new List<CalendarBoardEvent>();
        this.Sources = new List<CalendarBoardSourceState>();
    }

    public static CalendarBoardSnapshot CreateEmpty()
    {
        CalendarBoardSnapshot snapshot = new CalendarBoardSnapshot();
        DateTime today = DateTime.Now.Date;
        snapshot.WindowStartLocal = today.AddDays(-WindowPastDays);
        snapshot.WindowEndLocal = today.AddDays(WindowFutureDays);
        snapshot.Sources.Add(new CalendarBoardSourceState { Source = CalendarSourceKind.Google });
        snapshot.Sources.Add(new CalendarBoardSourceState { Source = CalendarSourceKind.Microsoft });
        return snapshot;
    }

    public CalendarBoardSourceState GetSource(CalendarSourceKind kind)
    {
        for (int i = 0; i < this.Sources.Count; i++)
        {
            if (this.Sources[i].Source == kind)
            {
                return this.Sources[i];
            }
        }

        CalendarBoardSourceState created = new CalendarBoardSourceState { Source = kind };
        this.Sources.Add(created);
        return created;
    }

    public bool AnySourceConfigured
    {
        get
        {
            for (int i = 0; i < this.Sources.Count; i++)
            {
                if (this.Sources[i].Enabled && this.Sources[i].Configured)
                {
                    return true;
                }
            }

            return false;
        }
    }

    public List<CalendarBoardEvent> EventsForDay(DateTime dayLocal)
    {
        List<CalendarBoardEvent> result = new List<CalendarBoardEvent>();
        for (int i = 0; i < this.Events.Count; i++)
        {
            if (this.Events[i].CoversDay(dayLocal))
            {
                result.Add(this.Events[i]);
            }
        }

        result.Sort(CompareByStart);
        return result;
    }

    public int CountExternalOnDay(DateTime dayLocal)
    {
        int count = 0;
        for (int i = 0; i < this.Events.Count; i++)
        {
            if (this.Events[i].Kind == CalendarEventKind.External && this.Events[i].CoversDay(dayLocal))
            {
                count++;
            }
        }

        return count;
    }

    public static int CompareByStart(CalendarBoardEvent left, CalendarBoardEvent right)
    {
        if (left == null || right == null)
        {
            return left == null ? (right == null ? 0 : -1) : 1;
        }

        // All-day first inside a day, then by start, then by title so the order never flickers
        // between refreshes when two events share a start time.
        if (left.AllDay != right.AllDay)
        {
            return left.AllDay ? -1 : 1;
        }

        int byStart = left.StartLocal.CompareTo(right.StartLocal);
        if (byStart != 0)
        {
            return byStart;
        }

        int byEnd = right.Duration.CompareTo(left.Duration);
        if (byEnd != 0)
        {
            return byEnd;
        }

        return string.Compare(left.Title, right.Title, StringComparison.Ordinal);
    }

    public void SortEvents()
    {
        this.Events.Sort(CompareByStart);
    }

    public static string DescribeSource(CalendarSourceKind kind)
    {
        switch (kind)
        {
            case CalendarSourceKind.Google:
                return "Google";
            case CalendarSourceKind.Microsoft:
                return "Microsoft";
            default:
                return "DCA";
        }
    }

    public static string DescribeInternalKind(CalendarInternalKind kind)
    {
        switch (kind)
        {
            case CalendarInternalKind.Night:
                return "夜间时段";
            case CalendarInternalKind.GuardDisplay:
                return "GUARD 亮屏";
            case CalendarInternalKind.GuardPowerMode:
                return "电源模式锁定";
            case CalendarInternalKind.BatteryCarePause:
                return "电池保养暂停";
            case CalendarInternalKind.QuotaFiveHourReset:
                return "5 小时额度重置";
            case CalendarInternalKind.QuotaWeeklyReset:
                return "周额度重置";
            case CalendarInternalKind.SpeedWindow:
                return "速蹬窗口";
            case CalendarInternalKind.ResetCreditExpiry:
                return "重置卡到期";
            default:
                return "DCA";
        }
    }

    // Change detection only. Deliberately excludes titles and locations so a signature can be
    // compared, held in a field and compared again without the private text ever leaving Events.
    public static string Signature(CalendarBoardSnapshot value)
    {
        if (value == null)
        {
            return string.Empty;
        }

        StringBuilder builder = new StringBuilder();
        builder.Append(value.Events.Count).Append('|');
        for (int i = 0; i < value.Sources.Count; i++)
        {
            CalendarBoardSourceState source = value.Sources[i];
            builder.Append((int)source.Source).Append(':')
                .Append(source.Enabled ? '1' : '0')
                .Append(source.Configured ? '1' : '0')
                .Append(source.Available ? '1' : '0')
                .Append(source.EventCount).Append(';');
        }

        for (int i = 0; i < value.Events.Count; i++)
        {
            CalendarBoardEvent item = value.Events[i];
            builder.Append(item.Key.GetHashCode().ToString("x8", CultureInfo.InvariantCulture))
                .Append(item.StartLocal.Ticks).Append('-').Append(item.EndLocal.Ticks).Append(',');
        }

        return builder.ToString();
    }

    public CalendarBoardSnapshot Clone()
    {
        CalendarBoardSnapshot copy = new CalendarBoardSnapshot
        {
            UpdatedKnown = this.UpdatedKnown,
            UpdatedLocal = this.UpdatedLocal,
            WindowStartLocal = this.WindowStartLocal,
            WindowEndLocal = this.WindowEndLocal
        };

        for (int i = 0; i < this.Events.Count; i++)
        {
            copy.Events.Add(this.Events[i].Clone());
        }

        for (int i = 0; i < this.Sources.Count; i++)
        {
            copy.Sources.Add(this.Sources[i].Clone());
        }

        return copy;
    }

    internal static void RunSelfTest()
    {
        CalendarBoardSnapshot snapshot = CreateEmpty();
        if (snapshot.Sources.Count != 2 || snapshot.AnySourceConfigured)
        {
            throw new InvalidOperationException("Calendar snapshot must start with two unconfigured sources.");
        }

        DateTime day = new DateTime(2026, 9, 17);
        snapshot.Events.Add(new CalendarBoardEvent
        {
            Key = "a",
            Kind = CalendarEventKind.External,
            Source = CalendarSourceKind.Google,
            Title = "晨会",
            StartLocal = day.AddHours(23),
            EndLocal = day.AddDays(1)
        });
        snapshot.Events.Add(new CalendarBoardEvent
        {
            Key = "b",
            Kind = CalendarEventKind.External,
            Source = CalendarSourceKind.Microsoft,
            Title = "全天",
            StartLocal = day,
            EndLocal = day.AddDays(1),
            AllDay = true
        });
        snapshot.Events.Add(new CalendarBoardEvent
        {
            Key = "c",
            Kind = CalendarEventKind.Internal,
            Source = CalendarSourceKind.Internal,
            InternalKind = CalendarInternalKind.QuotaWeeklyReset,
            Title = "周额度重置",
            StartLocal = day.AddDays(1).AddHours(3),
            EndLocal = day.AddDays(1).AddHours(3),
            PointInTime = true
        });

        if (snapshot.EventsForDay(day).Count != 2 ||
            snapshot.EventsForDay(day)[0].Key != "b" ||
            snapshot.CountExternalOnDay(day) != 2 ||
            snapshot.EventsForDay(day.AddDays(1)).Count != 1)
        {
            throw new InvalidOperationException("Calendar day membership or ordering self-test failed.");
        }

        CalendarBoardSnapshot clone = snapshot.Clone();
        clone.Events[0].Title = "changed";
        if (!string.Equals(snapshot.Events[0].Title, "晨会", StringComparison.Ordinal) ||
            !string.Equals(Signature(snapshot), Signature(snapshot.Clone()), StringComparison.Ordinal) ||
            Signature(snapshot).IndexOf("晨会", StringComparison.Ordinal) >= 0)
        {
            throw new InvalidOperationException("Calendar snapshot clone isolation or signature privacy self-test failed.");
        }

        Console.WriteLine("Calendar snapshot: PASS clone isolation, day membership and title-free signature");
    }
}
