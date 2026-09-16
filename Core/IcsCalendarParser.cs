using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

internal sealed class IcsParseResult
{
    public List<CalendarBoardEvent> Events { get; private set; }
    // True when the feed used a recurrence construct this parser only approximates. The board
    // surfaces this instead of silently drawing a series that does not match the real calendar.
    public bool Degraded { get; set; }
    public string DegradedReason { get; set; }
    public int ComponentCount { get; set; }

    public IcsParseResult()
    {
        this.Events = new List<CalendarBoardEvent>();
        this.DegradedReason = string.Empty;
    }
}

// RFC 5545 subset reader for the two published-calendar links this app accepts (Google's
// "iCal 格式的私密地址" and Outlook's published ICS). Read-only and allocation-bounded: the caller
// passes the display window and the expander never produces an instance outside it.
//
// Deliberately NOT implemented: VTODO/VJOURNAL, attendees, attachments, alarms, and the
// BYSETPOS/BYWEEKNO/BYYEARDAY recurrence parts. A rule using one of those degrades to a single
// occurrence and raises Degraded, because a wrong series is worse than an honest "只显示首次".
internal static class IcsCalendarParser
{
    // One malformed or hostile feed must not be able to allocate without bound. 2000 instances is
    // far past what a 67-day window can legitimately show (a 15-minute all-day-long daily series
    // would be ~6400, and nobody draws that).
    internal const int MaxInstancesPerSeries = 2000;
    internal const int MaxEvents = 6000;

    internal static IcsParseResult Parse(
        string text,
        CalendarSourceKind source,
        DateTime windowStartLocal,
        DateTime windowEndLocal)
    {
        IcsParseResult result = new IcsParseResult();
        if (string.IsNullOrEmpty(text))
        {
            return result;
        }

        List<string> lines = Unfold(text);
        Dictionary<string, TimeSpan> timeZoneOffsets = CollectTimeZoneOffsets(lines);

        List<IcsEvent> components = new List<IcsEvent>();
        IcsEvent current = null;
        int depth = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            string name;
            Dictionary<string, string> parameters;
            string value;
            if (!TryParseProperty(lines[i], out name, out parameters, out value))
            {
                continue;
            }

            if (string.Equals(name, "BEGIN", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(value, "VEVENT", StringComparison.OrdinalIgnoreCase))
                {
                    current = new IcsEvent();
                    depth = 0;
                }
                else if (current != null)
                {
                    // VALARM and friends nest inside VEVENT; ignore their properties wholesale.
                    depth++;
                }

                continue;
            }

            if (string.Equals(name, "END", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(value, "VEVENT", StringComparison.OrdinalIgnoreCase))
                {
                    if (current != null)
                    {
                        components.Add(current);
                    }

                    current = null;
                    depth = 0;
                }
                else if (depth > 0)
                {
                    depth--;
                }

                continue;
            }

            if (current == null || depth > 0)
            {
                continue;
            }

            ApplyProperty(current, name, parameters, value, timeZoneOffsets);
        }

        result.ComponentCount = components.Count;
        ExpandComponents(components, source, windowStartLocal, windowEndLocal, result);
        return result;
    }

    // ── Line handling ────────────────────────────────────────────────────

    // RFC 5545 folding: a line continues when the next physical line starts with a space or a tab.
    // Feeds in the wild mix CRLF and LF, so split on both.
    internal static List<string> Unfold(string text)
    {
        List<string> lines = new List<string>();
        StringBuilder builder = new StringBuilder();
        int index = 0;
        bool started = false;
        while (index <= text.Length)
        {
            int lineEnd = index;
            while (lineEnd < text.Length && text[lineEnd] != '\n' && text[lineEnd] != '\r')
            {
                lineEnd++;
            }

            string physical = text.Substring(index, lineEnd - index);
            if (physical.Length > 0 && (physical[0] == ' ' || physical[0] == '\t') && started)
            {
                builder.Append(physical, 1, physical.Length - 1);
            }
            else
            {
                if (started)
                {
                    lines.Add(builder.ToString());
                }

                builder.Length = 0;
                builder.Append(physical);
                started = true;
            }

            if (lineEnd >= text.Length)
            {
                break;
            }

            index = lineEnd + 1;
            if (text[lineEnd] == '\r' && index < text.Length && text[index] == '\n')
            {
                index++;
            }
        }

        if (started)
        {
            lines.Add(builder.ToString());
        }

        return lines;
    }

    internal static bool TryParseProperty(
        string line,
        out string name,
        out Dictionary<string, string> parameters,
        out string value)
    {
        name = string.Empty;
        parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        value = string.Empty;
        if (string.IsNullOrEmpty(line))
        {
            return false;
        }

        // The value separator is the first colon that is not inside a quoted parameter value.
        bool quoted = false;
        int colon = -1;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (c == ':' && !quoted)
            {
                colon = i;
                break;
            }
        }

        if (colon < 0)
        {
            return false;
        }

        string head = line.Substring(0, colon);
        value = line.Substring(colon + 1);

        List<string> parts = SplitUnquoted(head, ';');
        if (parts.Count == 0 || parts[0].Length == 0)
        {
            return false;
        }

        name = parts[0].Trim();
        for (int i = 1; i < parts.Count; i++)
        {
            int equals = parts[i].IndexOf('=');
            if (equals <= 0)
            {
                continue;
            }

            string key = parts[i].Substring(0, equals).Trim();
            string parameterValue = parts[i].Substring(equals + 1).Trim().Trim('"');
            parameters[key] = parameterValue;
        }

        return true;
    }

    private static List<string> SplitUnquoted(string value, char separator)
    {
        List<string> parts = new List<string>();
        StringBuilder builder = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '"')
            {
                quoted = !quoted;
                continue;
            }

            if (c == separator && !quoted)
            {
                parts.Add(builder.ToString());
                builder.Length = 0;
                continue;
            }

            builder.Append(c);
        }

        parts.Add(builder.ToString());
        return parts;
    }

    internal static string UnescapeText(string value)
    {
        if (string.IsNullOrEmpty(value) || value.IndexOf('\\') < 0)
        {
            return value ?? string.Empty;
        }

        StringBuilder builder = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c != '\\' || i + 1 >= value.Length)
            {
                builder.Append(c);
                continue;
            }

            char next = value[++i];
            switch (next)
            {
                case 'n':
                case 'N':
                    builder.Append(' ');
                    break;
                case ',':
                case ';':
                case '\\':
                    builder.Append(next);
                    break;
                default:
                    builder.Append(next);
                    break;
            }
        }

        return builder.ToString();
    }

    // ── Time zones ───────────────────────────────────────────────────────

    // Fallback offsets read straight out of the feed's own VTIMEZONE blocks. Used only when the
    // TZID is neither a Windows id nor a mapped IANA id; a fixed standard offset can be an hour off
    // during DST, which is still far better than silently reading the timestamp as local time.
    private static Dictionary<string, TimeSpan> CollectTimeZoneOffsets(List<string> lines)
    {
        Dictionary<string, TimeSpan> offsets = new Dictionary<string, TimeSpan>(StringComparer.OrdinalIgnoreCase);
        string activeId = null;
        bool inTimeZone = false;
        bool inStandard = false;
        for (int i = 0; i < lines.Count; i++)
        {
            string name;
            Dictionary<string, string> parameters;
            string value;
            if (!TryParseProperty(lines[i], out name, out parameters, out value))
            {
                continue;
            }

            if (string.Equals(name, "BEGIN", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(value, "VTIMEZONE", StringComparison.OrdinalIgnoreCase))
                {
                    inTimeZone = true;
                    activeId = null;
                }
                else if (inTimeZone && string.Equals(value, "STANDARD", StringComparison.OrdinalIgnoreCase))
                {
                    inStandard = true;
                }

                continue;
            }

            if (string.Equals(name, "END", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(value, "VTIMEZONE", StringComparison.OrdinalIgnoreCase))
                {
                    inTimeZone = false;
                    activeId = null;
                }
                else if (string.Equals(value, "STANDARD", StringComparison.OrdinalIgnoreCase))
                {
                    inStandard = false;
                }

                continue;
            }

            if (!inTimeZone)
            {
                continue;
            }

            if (string.Equals(name, "TZID", StringComparison.OrdinalIgnoreCase))
            {
                activeId = value.Trim();
            }
            else if (inStandard && activeId != null &&
                string.Equals(name, "TZOFFSETTO", StringComparison.OrdinalIgnoreCase))
            {
                TimeSpan offset;
                if (TryParseUtcOffset(value, out offset) && !offsets.ContainsKey(activeId))
                {
                    offsets[activeId] = offset;
                }
            }
        }

        return offsets;
    }

    internal static bool TryParseUtcOffset(string value, out TimeSpan offset)
    {
        offset = TimeSpan.Zero;
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        string text = value.Trim();
        int sign = 1;
        if (text[0] == '+' || text[0] == '-')
        {
            sign = text[0] == '-' ? -1 : 1;
            text = text.Substring(1);
        }

        if (text.Length != 4 && text.Length != 6)
        {
            return false;
        }

        int hours, minutes, seconds = 0;
        if (!int.TryParse(text.Substring(0, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out hours) ||
            !int.TryParse(text.Substring(2, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out minutes))
        {
            return false;
        }

        if (text.Length == 6 &&
            !int.TryParse(text.Substring(4, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out seconds))
        {
            return false;
        }

        offset = new TimeSpan(sign * hours, sign * minutes, sign * seconds);
        return true;
    }

    private static readonly Dictionary<string, string> IanaToWindows = BuildIanaMap();

    private static Dictionary<string, string> BuildIanaMap()
    {
        // Google publishes IANA ids; .NET Framework only resolves Windows ids. This covers the
        // zones a user of this app plausibly keeps a calendar in. Unmapped ids fall through to the
        // feed's own VTIMEZONE offset.
        Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        map["UTC"] = "UTC";
        map["Etc/UTC"] = "UTC";
        map["Etc/GMT"] = "UTC";
        map["Asia/Tokyo"] = "Tokyo Standard Time";
        map["Asia/Seoul"] = "Korea Standard Time";
        map["Asia/Shanghai"] = "China Standard Time";
        map["Asia/Chongqing"] = "China Standard Time";
        map["Asia/Hong_Kong"] = "China Standard Time";
        map["Asia/Macau"] = "China Standard Time";
        map["Asia/Taipei"] = "Taipei Standard Time";
        map["Asia/Singapore"] = "Singapore Standard Time";
        map["Asia/Kuala_Lumpur"] = "Singapore Standard Time";
        map["Asia/Bangkok"] = "SE Asia Standard Time";
        map["Asia/Jakarta"] = "SE Asia Standard Time";
        map["Asia/Ho_Chi_Minh"] = "SE Asia Standard Time";
        map["Asia/Manila"] = "Singapore Standard Time";
        map["Asia/Kolkata"] = "India Standard Time";
        map["Asia/Calcutta"] = "India Standard Time";
        map["Asia/Dubai"] = "Arabian Standard Time";
        map["Asia/Karachi"] = "Pakistan Standard Time";
        map["Asia/Jerusalem"] = "Israel Standard Time";
        map["Asia/Istanbul"] = "Turkey Standard Time";
        map["Europe/Istanbul"] = "Turkey Standard Time";
        map["Europe/London"] = "GMT Standard Time";
        map["Europe/Dublin"] = "GMT Standard Time";
        map["Europe/Lisbon"] = "GMT Standard Time";
        map["Europe/Paris"] = "Romance Standard Time";
        map["Europe/Madrid"] = "Romance Standard Time";
        map["Europe/Brussels"] = "Romance Standard Time";
        map["Europe/Berlin"] = "W. Europe Standard Time";
        map["Europe/Amsterdam"] = "W. Europe Standard Time";
        map["Europe/Rome"] = "W. Europe Standard Time";
        map["Europe/Vienna"] = "W. Europe Standard Time";
        map["Europe/Stockholm"] = "W. Europe Standard Time";
        map["Europe/Oslo"] = "W. Europe Standard Time";
        map["Europe/Copenhagen"] = "Romance Standard Time";
        map["Europe/Zurich"] = "W. Europe Standard Time";
        map["Europe/Prague"] = "Central Europe Standard Time";
        map["Europe/Budapest"] = "Central Europe Standard Time";
        map["Europe/Warsaw"] = "Central European Standard Time";
        map["Europe/Athens"] = "GTB Standard Time";
        map["Europe/Helsinki"] = "FLE Standard Time";
        map["Europe/Kiev"] = "FLE Standard Time";
        map["Europe/Kyiv"] = "FLE Standard Time";
        map["Europe/Moscow"] = "Russian Standard Time";
        map["America/New_York"] = "Eastern Standard Time";
        map["America/Toronto"] = "Eastern Standard Time";
        map["America/Detroit"] = "Eastern Standard Time";
        map["America/Chicago"] = "Central Standard Time";
        map["America/Winnipeg"] = "Central Standard Time";
        map["America/Mexico_City"] = "Central Standard Time (Mexico)";
        map["America/Denver"] = "Mountain Standard Time";
        map["America/Edmonton"] = "Mountain Standard Time";
        map["America/Phoenix"] = "US Mountain Standard Time";
        map["America/Los_Angeles"] = "Pacific Standard Time";
        map["America/Vancouver"] = "Pacific Standard Time";
        map["America/Anchorage"] = "Alaskan Standard Time";
        map["America/Sao_Paulo"] = "E. South America Standard Time";
        map["America/Bogota"] = "SA Pacific Standard Time";
        map["America/Lima"] = "SA Pacific Standard Time";
        map["America/Argentina/Buenos_Aires"] = "Argentina Standard Time";
        map["America/Santiago"] = "Pacific SA Standard Time";
        map["Pacific/Honolulu"] = "Hawaiian Standard Time";
        map["Pacific/Auckland"] = "New Zealand Standard Time";
        map["Australia/Sydney"] = "AUS Eastern Standard Time";
        map["Australia/Melbourne"] = "AUS Eastern Standard Time";
        map["Australia/Brisbane"] = "E. Australia Standard Time";
        map["Australia/Adelaide"] = "Cen. Australia Standard Time";
        map["Australia/Perth"] = "W. Australia Standard Time";
        map["Africa/Cairo"] = "Egypt Standard Time";
        map["Africa/Johannesburg"] = "South Africa Standard Time";
        map["Africa/Lagos"] = "W. Central Africa Standard Time";
        map["Africa/Nairobi"] = "E. Africa Standard Time";
        return map;
    }

    internal static TimeZoneInfo ResolveTimeZone(string tzid)
    {
        if (string.IsNullOrWhiteSpace(tzid))
        {
            return null;
        }

        string id = tzid.Trim();
        // Outlook prefixes published ids like "(UTC+09:00) Osaka, Sapporo, Tokyo" occasionally; the
        // trailing Windows id is what FindSystemTimeZoneById accepts, so try the raw id first.
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (TimeZoneNotFoundException)
        {
        }
        catch (InvalidTimeZoneException)
        {
        }

        string windows;
        if (IanaToWindows.TryGetValue(id, out windows))
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(windows);
            }
            catch (TimeZoneNotFoundException)
            {
            }
            catch (InvalidTimeZoneException)
            {
            }
        }

        return null;
    }

    // ── Value parsing ────────────────────────────────────────────────────

    internal static bool TryParseDateTime(
        string value,
        string tzid,
        Dictionary<string, TimeSpan> feedOffsets,
        out DateTime local,
        out bool dateOnly)
    {
        local = DateTime.MinValue;
        dateOnly = false;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string text = value.Trim();
        bool utc = text.EndsWith("Z", StringComparison.OrdinalIgnoreCase);
        if (utc)
        {
            text = text.Substring(0, text.Length - 1);
        }

        DateTime naive;
        if (text.Length == 8)
        {
            if (!DateTime.TryParseExact(text, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out naive))
            {
                return false;
            }

            // A DATE value is a calendar day, not an instant: never shift it across zones.
            local = naive;
            dateOnly = true;
            return true;
        }

        if (text.Length < 15 ||
            !DateTime.TryParseExact(
                text.Substring(0, 15),
                "yyyyMMdd'T'HHmmss",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out naive))
        {
            return false;
        }

        if (utc)
        {
            local = DateTime.SpecifyKind(naive, DateTimeKind.Utc).ToLocalTime();
            return true;
        }

        if (!string.IsNullOrWhiteSpace(tzid))
        {
            TimeZoneInfo zone = ResolveTimeZone(tzid);
            if (zone != null)
            {
                try
                {
                    local = TimeZoneInfo.ConvertTime(
                        DateTime.SpecifyKind(naive, DateTimeKind.Unspecified),
                        zone,
                        TimeZoneInfo.Local);
                    return true;
                }
                catch (ArgumentException)
                {
                    // Invalid local time inside a DST gap: fall through to the offset path.
                }
            }

            TimeSpan offset;
            if (feedOffsets != null && feedOffsets.TryGetValue(tzid.Trim(), out offset))
            {
                local = new DateTimeOffset(naive, offset).ToLocalTime().DateTime;
                return true;
            }
        }

        // Floating time: RFC 5545 says it means "wall clock wherever the reader is".
        local = naive;
        return true;
    }

    internal static bool TryParseDuration(string value, out TimeSpan duration)
    {
        duration = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string text = value.Trim();
        int sign = 1;
        if (text[0] == '-')
        {
            sign = -1;
            text = text.Substring(1);
        }
        else if (text[0] == '+')
        {
            text = text.Substring(1);
        }

        if (text.Length == 0 || (text[0] != 'P' && text[0] != 'p'))
        {
            return false;
        }

        text = text.Substring(1);
        bool time = false;
        int number = 0;
        bool hasNumber = false;
        TimeSpan total = TimeSpan.Zero;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c >= '0' && c <= '9')
            {
                number = number * 10 + (c - '0');
                hasNumber = true;
                continue;
            }

            if (c == 'T' || c == 't')
            {
                time = true;
                number = 0;
                hasNumber = false;
                continue;
            }

            if (!hasNumber)
            {
                return false;
            }

            switch (char.ToUpperInvariant(c))
            {
                case 'W':
                    total += TimeSpan.FromDays(number * 7);
                    break;
                case 'D':
                    total += TimeSpan.FromDays(number);
                    break;
                case 'H':
                    if (!time) return false;
                    total += TimeSpan.FromHours(number);
                    break;
                case 'M':
                    if (!time) return false;
                    total += TimeSpan.FromMinutes(number);
                    break;
                case 'S':
                    if (!time) return false;
                    total += TimeSpan.FromSeconds(number);
                    break;
                default:
                    return false;
            }

            number = 0;
            hasNumber = false;
        }

        duration = sign < 0 ? total.Negate() : total;
        return true;
    }

    // ── Component assembly ───────────────────────────────────────────────

    private sealed class IcsEvent
    {
        public string Uid = string.Empty;
        public string Summary = string.Empty;
        public string Location = string.Empty;
        public bool Cancelled;
        public bool HasStart;
        public bool AllDay;
        public DateTime StartLocal;
        public bool HasEnd;
        public DateTime EndLocal;
        public bool HasDuration;
        public TimeSpan Duration;
        public string RecurrenceRule = string.Empty;
        public bool HasRecurrenceId;
        public DateTime RecurrenceIdLocal;
        public readonly List<DateTime> ExceptionDates = new List<DateTime>();
        public readonly List<DateTime> AdditionalDates = new List<DateTime>();
    }

    private static void ApplyProperty(
        IcsEvent target,
        string name,
        Dictionary<string, string> parameters,
        string value,
        Dictionary<string, TimeSpan> feedOffsets)
    {
        string tzid;
        parameters.TryGetValue("TZID", out tzid);
        string valueType;
        parameters.TryGetValue("VALUE", out valueType);
        bool declaredDate = string.Equals(valueType, "DATE", StringComparison.OrdinalIgnoreCase);

        if (string.Equals(name, "UID", StringComparison.OrdinalIgnoreCase))
        {
            target.Uid = value.Trim();
            return;
        }

        if (string.Equals(name, "SUMMARY", StringComparison.OrdinalIgnoreCase))
        {
            target.Summary = UnescapeText(value).Trim();
            return;
        }

        if (string.Equals(name, "LOCATION", StringComparison.OrdinalIgnoreCase))
        {
            target.Location = UnescapeText(value).Trim();
            return;
        }

        if (string.Equals(name, "STATUS", StringComparison.OrdinalIgnoreCase))
        {
            target.Cancelled = string.Equals(value.Trim(), "CANCELLED", StringComparison.OrdinalIgnoreCase);
            return;
        }

        if (string.Equals(name, "RRULE", StringComparison.OrdinalIgnoreCase))
        {
            target.RecurrenceRule = value.Trim();
            return;
        }

        DateTime parsed;
        bool dateOnly;
        if (string.Equals(name, "DTSTART", StringComparison.OrdinalIgnoreCase))
        {
            if (TryParseDateTime(value, tzid, feedOffsets, out parsed, out dateOnly))
            {
                target.StartLocal = parsed;
                target.AllDay = dateOnly || declaredDate;
                target.HasStart = true;
            }

            return;
        }

        if (string.Equals(name, "DTEND", StringComparison.OrdinalIgnoreCase))
        {
            if (TryParseDateTime(value, tzid, feedOffsets, out parsed, out dateOnly))
            {
                target.EndLocal = parsed;
                target.HasEnd = true;
            }

            return;
        }

        if (string.Equals(name, "DURATION", StringComparison.OrdinalIgnoreCase))
        {
            TimeSpan duration;
            if (TryParseDuration(value, out duration))
            {
                target.Duration = duration;
                target.HasDuration = true;
            }

            return;
        }

        if (string.Equals(name, "RECURRENCE-ID", StringComparison.OrdinalIgnoreCase))
        {
            if (TryParseDateTime(value, tzid, feedOffsets, out parsed, out dateOnly))
            {
                target.RecurrenceIdLocal = parsed;
                target.HasRecurrenceId = true;
            }

            return;
        }

        if (string.Equals(name, "EXDATE", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "RDATE", StringComparison.OrdinalIgnoreCase))
        {
            bool exception = string.Equals(name, "EXDATE", StringComparison.OrdinalIgnoreCase);
            string[] items = value.Split(',');
            for (int i = 0; i < items.Length; i++)
            {
                if (TryParseDateTime(items[i], tzid, feedOffsets, out parsed, out dateOnly))
                {
                    (exception ? target.ExceptionDates : target.AdditionalDates).Add(parsed);
                }
            }
        }
    }

    private static void ExpandComponents(
        List<IcsEvent> components,
        CalendarSourceKind source,
        DateTime windowStartLocal,
        DateTime windowEndLocal,
        IcsParseResult result)
    {
        // Overrides first: a RECURRENCE-ID component replaces exactly one instance of its series.
        HashSet<string> overridden = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < components.Count; i++)
        {
            IcsEvent item = components[i];
            if (item.HasRecurrenceId && item.HasStart)
            {
                overridden.Add(item.Uid + "|" + item.RecurrenceIdLocal.Ticks.ToString(CultureInfo.InvariantCulture));
            }
        }

        for (int i = 0; i < components.Count && result.Events.Count < MaxEvents; i++)
        {
            IcsEvent item = components[i];
            if (!item.HasStart || item.Cancelled)
            {
                continue;
            }

            TimeSpan length = ResolveLength(item);
            List<DateTime> starts = new List<DateTime>();
            if (item.HasRecurrenceId || string.IsNullOrEmpty(item.RecurrenceRule))
            {
                starts.Add(item.StartLocal);
            }
            else
            {
                bool degraded;
                // Back the expansion window off by the event length so a block that began before
                // the window but runs into it is still produced; the per-instance overlap test
                // below is what actually decides membership.
                starts = RecurrenceExpander.Expand(
                    item.StartLocal,
                    item.RecurrenceRule,
                    windowStartLocal.AddTicks(-length.Ticks),
                    windowEndLocal,
                    out degraded);
                if (degraded && !result.Degraded)
                {
                    result.Degraded = true;
                    result.DegradedReason = "含本读取器不展开的重复规则，该系列只显示首次";
                }
            }

            for (int a = 0; a < item.AdditionalDates.Count; a++)
            {
                starts.Add(item.AdditionalDates[a]);
            }

            for (int s = 0; s < starts.Count && result.Events.Count < MaxEvents; s++)
            {
                DateTime start = starts[s];
                if (IsExcluded(item, start) ||
                    (!item.HasRecurrenceId &&
                        overridden.Contains(item.Uid + "|" + start.Ticks.ToString(CultureInfo.InvariantCulture))))
                {
                    continue;
                }

                DateTime end = start + length;
                if (end <= windowStartLocal || start >= windowEndLocal)
                {
                    continue;
                }

                result.Events.Add(new CalendarBoardEvent
                {
                    Key = source.ToString() + "|" + item.Uid + "|" + start.Ticks.ToString(CultureInfo.InvariantCulture),
                    Kind = CalendarEventKind.External,
                    Source = source,
                    InternalKind = CalendarInternalKind.None,
                    Title = item.Summary.Length == 0 ? "(无标题)" : item.Summary,
                    Location = item.Location,
                    StartLocal = start,
                    EndLocal = end,
                    AllDay = item.AllDay,
                    PointInTime = false,
                    Cancelled = false
                });
            }
        }
    }

    private static TimeSpan ResolveLength(IcsEvent item)
    {
        if (item.HasEnd && item.EndLocal > item.StartLocal)
        {
            return item.EndLocal - item.StartLocal;
        }

        if (item.HasDuration && item.Duration > TimeSpan.Zero)
        {
            return item.Duration;
        }

        // RFC 5545 defaults: a DATE start lasts one day, a DATE-TIME start is instantaneous. A
        // zero-length block is unreadable on a timeline, so give timed events a 30-minute body.
        return item.AllDay ? TimeSpan.FromDays(1) : TimeSpan.FromMinutes(30);
    }

    private static bool IsExcluded(IcsEvent item, DateTime start)
    {
        for (int i = 0; i < item.ExceptionDates.Count; i++)
        {
            DateTime excluded = item.ExceptionDates[i];
            if (excluded == start || (item.AllDay && excluded.Date == start.Date))
            {
                return true;
            }
        }

        return false;
    }

    internal static void RunSelfTest()
    {
        string folded = "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:a\r\nSUMMARY:Long\r\n  title\\, folded\r\n" +
            "DTSTART;TZID=Asia/Tokyo:20260917T090000\r\nDTEND;TZID=Asia/Tokyo:20260917T103000\r\nEND:VEVENT\r\nEND:VCALENDAR";
        IcsParseResult one = Parse(folded, CalendarSourceKind.Google, new DateTime(2026, 9, 1), new DateTime(2026, 11, 1));
        if (one.Events.Count != 1 || !string.Equals(one.Events[0].Title, "Long title, folded", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("ICS unfolding or TEXT unescaping self-test failed.");
        }

        string allDay = "BEGIN:VEVENT\nUID:b\nSUMMARY:Holiday\nDTSTART;VALUE=DATE:20260919\nDTEND;VALUE=DATE:20260920\nEND:VEVENT";
        IcsParseResult two = Parse(allDay, CalendarSourceKind.Microsoft, new DateTime(2026, 9, 1), new DateTime(2026, 11, 1));
        if (two.Events.Count != 1 || !two.Events[0].AllDay ||
            two.Events[0].StartLocal != new DateTime(2026, 9, 19) ||
            two.Events[0].EndLocal != new DateTime(2026, 9, 20))
        {
            throw new InvalidOperationException("ICS all-day DATE handling self-test failed.");
        }

        // Floating (no trailing Z) on purpose: a UTC fixture would land on a different weekday
        // depending on the machine's zone and this assertion would only hold east of Greenwich.
        string weekly = "BEGIN:VEVENT\nUID:c\nSUMMARY:Standup\nDTSTART:20260907T000000\nDURATION:PT15M\n" +
            "RRULE:FREQ=WEEKLY;BYDAY=MO,WE;COUNT=6\nEXDATE:20260909T000000\nEND:VEVENT";
        IcsParseResult three = Parse(weekly, CalendarSourceKind.Google, new DateTime(2026, 9, 1), new DateTime(2026, 11, 1));
        if (three.Events.Count != 5)
        {
            throw new InvalidOperationException(
                "ICS weekly BYDAY/COUNT/EXDATE self-test failed: " + three.Events.Count + " instances.");
        }

        string cancelled = "BEGIN:VEVENT\nUID:d\nSUMMARY:Gone\nDTSTART:20260918T010000\nSTATUS:CANCELLED\nEND:VEVENT";
        if (Parse(cancelled, CalendarSourceKind.Google, new DateTime(2026, 9, 1), new DateTime(2026, 11, 1)).Events.Count != 0)
        {
            throw new InvalidOperationException("ICS cancelled events must not reach the board.");
        }

        TimeSpan duration;
        if (!TryParseDuration("P1DT2H30M", out duration) || duration != new TimeSpan(1, 2, 30, 0) ||
            !TryParseDuration("PT45S", out duration) || duration != TimeSpan.FromSeconds(45))
        {
            throw new InvalidOperationException("ICS duration parsing self-test failed.");
        }

        TimeSpan offset;
        if (!TryParseUtcOffset("+0930", out offset) || offset != new TimeSpan(9, 30, 0) ||
            !TryParseUtcOffset("-0500", out offset) || offset != new TimeSpan(-5, 0, 0))
        {
            throw new InvalidOperationException("ICS UTC offset parsing self-test failed.");
        }

        string unsupported = "BEGIN:VEVENT\nUID:e\nSUMMARY:Odd\nDTSTART:20260907T000000\n" +
            "RRULE:FREQ=MONTHLY;BYSETPOS=2;BYDAY=TU\nEND:VEVENT";
        IcsParseResult four = Parse(unsupported, CalendarSourceKind.Google, new DateTime(2026, 9, 1), new DateTime(2026, 11, 1));
        if (!four.Degraded || four.Events.Count != 1)
        {
            throw new InvalidOperationException("ICS unsupported recurrence must degrade to one honest occurrence.");
        }

        RecurrenceExpander.RunSelfTest();
        Console.WriteLine("ICS parser: PASS folding, DATE/DATE-TIME, duration, EXDATE, cancelled and degraded recurrence");
    }
}

// RRULE expansion split out so the recurrence maths is testable without an ICS document around it.
internal static class RecurrenceExpander
{
    internal static List<DateTime> Expand(
        DateTime startLocal,
        string rule,
        DateTime windowStartLocal,
        DateTime windowEndLocal,
        out bool degraded)
    {
        degraded = false;
        List<DateTime> results = new List<DateTime>();
        Dictionary<string, string> parts = ParseRule(rule);
        string frequency;
        if (!parts.TryGetValue("FREQ", out frequency))
        {
            results.Add(startLocal);
            return results;
        }

        if (parts.ContainsKey("BYSETPOS") || parts.ContainsKey("BYWEEKNO") || parts.ContainsKey("BYYEARDAY"))
        {
            // Honest degradation: show the series start and let the board say the rule is partial.
            degraded = true;
            results.Add(startLocal);
            return results;
        }

        int interval = ReadInt(parts, "INTERVAL", 1);
        if (interval < 1)
        {
            interval = 1;
        }

        int count = ReadInt(parts, "COUNT", 0);
        DateTime until = DateTime.MaxValue;
        string untilText;
        if (parts.TryGetValue("UNTIL", out untilText))
        {
            DateTime parsedUntil;
            bool dateOnly;
            if (IcsCalendarParser.TryParseDateTime(untilText, null, null, out parsedUntil, out dateOnly))
            {
                until = dateOnly ? parsedUntil.Date.AddDays(1) : parsedUntil;
            }
        }

        List<DayOfWeek> byDay = ReadByDay(parts);
        List<int> byMonthDay = ReadIntList(parts, "BYMONTHDAY");
        List<int> byMonth = ReadIntList(parts, "BYMONTH");
        DayOfWeek weekStart = ReadWeekStart(parts);
        TimeSpan timeOfDay = startLocal.TimeOfDay;
        if (byDay.Count == 0 && string.Equals(frequency, "WEEKLY", StringComparison.OrdinalIgnoreCase))
        {
            // RFC 5545: a WEEKLY rule without BYDAY repeats on the weekday of DTSTART. Filling it in
            // here keeps the week-aligned walk below correct; stepping the cursor by seven days from
            // the start of the week instead would silently move the series onto WKST.
            byDay.Add(startLocal.DayOfWeek);
        }

        if (until <= windowStartLocal)
        {
            return results;
        }

        int emitted = 0;
        int guard = 0;
        // A rule with no COUNT can start years before the window (a standing weekly meeting from
        // 2015). Walking day by day from there would exhaust the iteration guard before reaching
        // today and the series would silently vanish, so skip whole periods arithmetically first.
        // COUNT rules deliberately keep the walk: the count is measured from the first instance.
        DateTime cursor = count > 0
            ? startLocal
            : FastForwardCursor(frequency, startLocal, interval, windowStartLocal, timeOfDay, weekStart);
        while (guard++ < IcsCalendarParser.MaxInstancesPerSeries * 4 &&
            results.Count < IcsCalendarParser.MaxInstancesPerSeries)
        {
            List<DateTime> candidates = new List<DateTime>();
            if (string.Equals(frequency, "DAILY", StringComparison.OrdinalIgnoreCase))
            {
                candidates.Add(cursor);
                cursor = cursor.AddDays(interval);
            }
            else if (string.Equals(frequency, "WEEKLY", StringComparison.OrdinalIgnoreCase))
            {
                DateTime weekBase = StartOfWeek(cursor.Date, weekStart);
                for (int i = 0; i < 7; i++)
                {
                    DateTime day = weekBase.AddDays(i);
                    if (byDay.Contains(day.DayOfWeek) && day >= startLocal.Date)
                    {
                        candidates.Add(day.Add(timeOfDay));
                    }
                }

                cursor = weekBase.AddDays(7 * interval).Add(timeOfDay);
            }
            else if (string.Equals(frequency, "MONTHLY", StringComparison.OrdinalIgnoreCase))
            {
                AddMonthlyCandidates(candidates, cursor, startLocal, parts, byDay, byMonthDay, timeOfDay);
                cursor = new DateTime(cursor.Year, cursor.Month, 1).AddMonths(interval).Add(timeOfDay);
            }
            else if (string.Equals(frequency, "YEARLY", StringComparison.OrdinalIgnoreCase))
            {
                AddYearlyCandidates(candidates, cursor, startLocal, parts, byDay, byMonthDay, byMonth, timeOfDay);
                cursor = new DateTime(cursor.Year, 1, 1).AddYears(interval).Add(timeOfDay);
            }
            else
            {
                degraded = true;
                results.Add(startLocal);
                return results;
            }

            candidates.Sort();
            for (int i = 0; i < candidates.Count; i++)
            {
                DateTime candidate = candidates[i];
                if (candidate < startLocal || candidate >= until)
                {
                    continue;
                }

                if (byMonth.Count > 0 && !byMonth.Contains(candidate.Month))
                {
                    continue;
                }

                emitted++;
                if (count > 0 && emitted > count)
                {
                    return results;
                }

                if (candidate >= windowStartLocal && candidate < windowEndLocal)
                {
                    results.Add(candidate);
                }
            }

            if (cursor >= windowEndLocal || cursor >= until)
            {
                break;
            }

            if (count > 0 && emitted >= count)
            {
                break;
            }
        }

        return results;
    }

    // Advances the walk to the first period at or before the display window without emitting the
    // skipped instances. Only legal when the rule has no COUNT, which the caller enforces.
    private static DateTime FastForwardCursor(
        string frequency,
        DateTime startLocal,
        int interval,
        DateTime windowStartLocal,
        TimeSpan timeOfDay,
        DayOfWeek weekStart)
    {
        if (startLocal >= windowStartLocal)
        {
            return startLocal;
        }

        if (string.Equals(frequency, "DAILY", StringComparison.OrdinalIgnoreCase))
        {
            long steps = (long)((windowStartLocal - startLocal).TotalDays / interval);
            return steps <= 0 ? startLocal : startLocal.AddDays(steps * interval);
        }

        if (string.Equals(frequency, "WEEKLY", StringComparison.OrdinalIgnoreCase))
        {
            DateTime firstWeek = StartOfWeek(startLocal.Date, weekStart);
            long steps = (long)((windowStartLocal.Date - firstWeek).TotalDays / (7.0 * interval));
            return steps <= 0 ? startLocal : firstWeek.AddDays(steps * 7 * interval).Add(timeOfDay);
        }

        if (string.Equals(frequency, "MONTHLY", StringComparison.OrdinalIgnoreCase))
        {
            int months = (windowStartLocal.Year - startLocal.Year) * 12 + (windowStartLocal.Month - startLocal.Month);
            int steps = months / interval;
            return steps <= 0
                ? startLocal
                : new DateTime(startLocal.Year, startLocal.Month, 1).AddMonths(steps * interval).Add(timeOfDay);
        }

        if (string.Equals(frequency, "YEARLY", StringComparison.OrdinalIgnoreCase))
        {
            int steps = (windowStartLocal.Year - startLocal.Year) / interval;
            return steps <= 0
                ? startLocal
                : new DateTime(startLocal.Year, 1, 1).AddYears(steps * interval).Add(timeOfDay);
        }

        return startLocal;
    }

    private static void AddMonthlyCandidates(
        List<DateTime> candidates,
        DateTime cursor,
        DateTime startLocal,
        Dictionary<string, string> parts,
        List<DayOfWeek> byDay,
        List<int> byMonthDay,
        TimeSpan timeOfDay)
    {
        int daysInMonth = DateTime.DaysInMonth(cursor.Year, cursor.Month);
        if (byMonthDay.Count > 0)
        {
            for (int i = 0; i < byMonthDay.Count; i++)
            {
                int day = byMonthDay[i] > 0 ? byMonthDay[i] : daysInMonth + byMonthDay[i] + 1;
                if (day >= 1 && day <= daysInMonth)
                {
                    candidates.Add(new DateTime(cursor.Year, cursor.Month, day).Add(timeOfDay));
                }
            }

            return;
        }

        List<KeyValuePair<int, DayOfWeek>> ordinals = ReadOrdinalByDay(parts);
        if (ordinals.Count > 0)
        {
            for (int i = 0; i < ordinals.Count; i++)
            {
                DateTime resolved;
                if (TryResolveOrdinalDay(cursor.Year, cursor.Month, ordinals[i].Key, ordinals[i].Value, out resolved))
                {
                    candidates.Add(resolved.Add(timeOfDay));
                }
            }

            return;
        }

        if (byDay.Count > 0)
        {
            for (int day = 1; day <= daysInMonth; day++)
            {
                DateTime candidate = new DateTime(cursor.Year, cursor.Month, day);
                if (byDay.Contains(candidate.DayOfWeek))
                {
                    candidates.Add(candidate.Add(timeOfDay));
                }
            }

            return;
        }

        // The day comes from the series start, not from the walking cursor: the cursor is parked on
        // the first of the month, so reading its day would turn a "31st of every month" series into
        // a "1st of every month" one after the first iteration.
        int target = Math.Min(startLocal.Day, daysInMonth);
        candidates.Add(new DateTime(cursor.Year, cursor.Month, target).Add(timeOfDay));
    }

    private static void AddYearlyCandidates(
        List<DateTime> candidates,
        DateTime cursor,
        DateTime startLocal,
        Dictionary<string, string> parts,
        List<DayOfWeek> byDay,
        List<int> byMonthDay,
        List<int> byMonth,
        TimeSpan timeOfDay)
    {
        List<int> months = byMonth.Count > 0 ? byMonth : new List<int> { startLocal.Month };
        for (int m = 0; m < months.Count; m++)
        {
            int month = months[m];
            if (month < 1 || month > 12)
            {
                continue;
            }

            DateTime monthCursor = new DateTime(cursor.Year, month, 1);
            if (byMonthDay.Count == 0 && byDay.Count == 0)
            {
                int daysInMonth = DateTime.DaysInMonth(cursor.Year, month);
                candidates.Add(new DateTime(cursor.Year, month, Math.Min(startLocal.Day, daysInMonth)).Add(timeOfDay));
                continue;
            }

            AddMonthlyCandidates(candidates, monthCursor.Add(timeOfDay), startLocal, parts, byDay, byMonthDay, timeOfDay);
        }
    }

    private static bool TryResolveOrdinalDay(int year, int month, int ordinal, DayOfWeek day, out DateTime resolved)
    {
        resolved = DateTime.MinValue;
        int daysInMonth = DateTime.DaysInMonth(year, month);
        List<DateTime> matches = new List<DateTime>();
        for (int d = 1; d <= daysInMonth; d++)
        {
            DateTime candidate = new DateTime(year, month, d);
            if (candidate.DayOfWeek == day)
            {
                matches.Add(candidate);
            }
        }

        int index = ordinal > 0 ? ordinal - 1 : matches.Count + ordinal;
        if (index < 0 || index >= matches.Count)
        {
            return false;
        }

        resolved = matches[index];
        return true;
    }

    internal static DateTime StartOfWeek(DateTime date, DayOfWeek weekStart)
    {
        int diff = (7 + (date.DayOfWeek - weekStart)) % 7;
        return date.Date.AddDays(-diff);
    }

    private static Dictionary<string, string> ParseRule(string rule)
    {
        Dictionary<string, string> parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(rule))
        {
            return parts;
        }

        string[] segments = rule.Split(';');
        for (int i = 0; i < segments.Length; i++)
        {
            int equals = segments[i].IndexOf('=');
            if (equals <= 0)
            {
                continue;
            }

            parts[segments[i].Substring(0, equals).Trim()] = segments[i].Substring(equals + 1).Trim();
        }

        return parts;
    }

    private static int ReadInt(Dictionary<string, string> parts, string key, int fallback)
    {
        string text;
        int value;
        if (parts.TryGetValue(key, out text) &&
            int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            return value;
        }

        return fallback;
    }

    private static List<int> ReadIntList(Dictionary<string, string> parts, string key)
    {
        List<int> values = new List<int>();
        string text;
        if (!parts.TryGetValue(key, out text))
        {
            return values;
        }

        string[] items = text.Split(',');
        for (int i = 0; i < items.Length; i++)
        {
            int value;
            if (int.TryParse(items[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            {
                values.Add(value);
            }
        }

        return values;
    }

    private static List<DayOfWeek> ReadByDay(Dictionary<string, string> parts)
    {
        List<DayOfWeek> days = new List<DayOfWeek>();
        List<KeyValuePair<int, DayOfWeek>> entries = ReadByDayEntries(parts);
        for (int i = 0; i < entries.Count; i++)
        {
            if (!days.Contains(entries[i].Value))
            {
                days.Add(entries[i].Value);
            }
        }

        return days;
    }

    // Only the entries that carry an ordinal prefix ("2TU", "-1FR"). A plain "MO,WE" list has no
    // ordinal meaning and must not reach TryResolveOrdinalDay, where ordinal 0 resolves to nothing.
    private static List<KeyValuePair<int, DayOfWeek>> ReadOrdinalByDay(Dictionary<string, string> parts)
    {
        List<KeyValuePair<int, DayOfWeek>> entries = ReadByDayEntries(parts);
        List<KeyValuePair<int, DayOfWeek>> ordinals = new List<KeyValuePair<int, DayOfWeek>>();
        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i].Key != 0)
            {
                ordinals.Add(entries[i]);
            }
        }

        return ordinals;
    }

    private static List<KeyValuePair<int, DayOfWeek>> ReadByDayEntries(Dictionary<string, string> parts)
    {
        List<KeyValuePair<int, DayOfWeek>> result = new List<KeyValuePair<int, DayOfWeek>>();
        string text;
        if (!parts.TryGetValue("BYDAY", out text))
        {
            return result;
        }

        string[] items = text.Split(',');
        for (int i = 0; i < items.Length; i++)
        {
            string item = items[i].Trim();
            if (item.Length < 2)
            {
                continue;
            }

            string code = item.Substring(item.Length - 2);
            string prefix = item.Substring(0, item.Length - 2);
            DayOfWeek day;
            if (!TryParseDayCode(code, out day))
            {
                continue;
            }

            int ordinal = 0;
            if (prefix.Length > 0)
            {
                int.TryParse(prefix, NumberStyles.Integer, CultureInfo.InvariantCulture, out ordinal);
            }

            result.Add(new KeyValuePair<int, DayOfWeek>(ordinal, day));
        }

        return result;
    }

    private static bool TryParseDayCode(string code, out DayOfWeek day)
    {
        switch (code.ToUpperInvariant())
        {
            case "SU": day = DayOfWeek.Sunday; return true;
            case "MO": day = DayOfWeek.Monday; return true;
            case "TU": day = DayOfWeek.Tuesday; return true;
            case "WE": day = DayOfWeek.Wednesday; return true;
            case "TH": day = DayOfWeek.Thursday; return true;
            case "FR": day = DayOfWeek.Friday; return true;
            case "SA": day = DayOfWeek.Saturday; return true;
            default: day = DayOfWeek.Monday; return false;
        }
    }

    private static DayOfWeek ReadWeekStart(Dictionary<string, string> parts)
    {
        string text;
        DayOfWeek day;
        if (parts.TryGetValue("WKST", out text) && TryParseDayCode(text.Trim(), out day))
        {
            return day;
        }

        return DayOfWeek.Monday;
    }

    internal static void RunSelfTest()
    {
        bool degraded;
        DateTime start = new DateTime(2026, 9, 7, 9, 0, 0);

        List<DateTime> daily = Expand(start, "FREQ=DAILY;INTERVAL=2;COUNT=4",
            new DateTime(2026, 9, 1), new DateTime(2026, 10, 1), out degraded);
        if (degraded || daily.Count != 4 || daily[3] != new DateTime(2026, 9, 13, 9, 0, 0))
        {
            throw new InvalidOperationException("Recurrence DAILY/INTERVAL/COUNT self-test failed.");
        }

        List<DateTime> weekly = Expand(start, "FREQ=WEEKLY;BYDAY=MO,FR;UNTIL=20260925T000000",
            new DateTime(2026, 9, 1), new DateTime(2026, 10, 1), out degraded);
        if (degraded || weekly.Count != 5 || weekly[0] != start ||
            weekly[1] != new DateTime(2026, 9, 11, 9, 0, 0))
        {
            throw new InvalidOperationException(
                "Recurrence WEEKLY/BYDAY/UNTIL self-test failed: " + weekly.Count + " instances.");
        }

        List<DateTime> monthly = Expand(new DateTime(2026, 1, 31, 8, 0, 0), "FREQ=MONTHLY;COUNT=3",
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 1), out degraded);
        if (degraded || monthly.Count != 3 || monthly[1] != new DateTime(2026, 2, 28, 8, 0, 0))
        {
            throw new InvalidOperationException("Recurrence MONTHLY month-end clamping self-test failed.");
        }

        List<DateTime> ordinal = Expand(new DateTime(2026, 9, 8, 10, 0, 0), "FREQ=MONTHLY;BYDAY=2TU;COUNT=3",
            new DateTime(2026, 9, 1), new DateTime(2026, 12, 31), out degraded);
        if (degraded || ordinal.Count != 3 ||
            ordinal[0] != new DateTime(2026, 9, 8, 10, 0, 0) ||
            ordinal[1] != new DateTime(2026, 10, 13, 10, 0, 0))
        {
            throw new InvalidOperationException("Recurrence MONTHLY ordinal BYDAY self-test failed.");
        }

        List<DateTime> yearly = Expand(new DateTime(2026, 3, 14, 0, 0, 0), "FREQ=YEARLY;COUNT=2",
            new DateTime(2026, 1, 1), new DateTime(2028, 1, 1), out degraded);
        if (degraded || yearly.Count != 2 || yearly[1] != new DateTime(2027, 3, 14))
        {
            throw new InvalidOperationException("Recurrence YEARLY self-test failed.");
        }

        List<DateTime> bounded = Expand(start, "FREQ=DAILY",
            new DateTime(2026, 9, 1), new DateTime(2026, 9, 20), out degraded);
        if (bounded.Count != 13 || bounded[bounded.Count - 1] >= new DateTime(2026, 9, 20))
        {
            throw new InvalidOperationException(
                "An endless rule must stop at the display window: " + bounded.Count + " instances.");
        }

        Console.WriteLine("Recurrence expander: PASS daily, weekly, monthly clamp/ordinal, yearly and unbounded window stop");
    }
}
