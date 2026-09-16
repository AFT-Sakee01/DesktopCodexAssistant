using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Threading;

// Owner of the calendar board's external data. WidgetForm drives it from the shared maintenance
// tick; the worker never touches the UI and the UI never waits on the worker. A generation counter
// invalidates in-flight work across hide / settings change / display suspend, and one single-flight
// slot covers both feeds so a slow Google response cannot queue a second fetch behind it.
//
// Nothing here is ever written to disk. Calendar bodies are user privacy data: the published
// snapshot is the only copy, it lives in memory, and the logs carry counts and error codes only.
internal sealed class CalendarAgendaCollector : IDisposable
{
    internal const int FetchTimeoutMs = 15000;
    internal const int MaxFeedBytes = 2 * 1024 * 1024;
    // Backoff ceiling after repeated failures, so an unreachable feed stops retrying every cycle
    // while the board stays expanded.
    internal const int MaxFailureBackoffMinutes = 60;

    private readonly object gate = new object();
    private readonly Func<CalendarSourceKind, string> linkReader;
    private CalendarBoardSnapshot published = CalendarBoardSnapshot.CreateEmpty();
    private DateTime nextFetchUtc = DateTime.MinValue;
    private DateTime lastManualUtc = DateTime.MinValue;
    private string settingsSignature = string.Empty;
    private int generation;
    private int running;
    private int failures;
    private bool visible;
    private bool disposed;

    internal CalendarAgendaCollector()
        : this(null)
    {
    }

    // The link reader is injectable so the self-test can exercise the state machine without
    // touching DPAPI or the user's real subscription links.
    internal CalendarAgendaCollector(Func<CalendarSourceKind, string> linkReader)
    {
        this.linkReader = linkReader ?? new Func<CalendarSourceKind, string>(ReadStoredLink);
    }

    private static string ReadStoredLink(CalendarSourceKind source)
    {
        string errorCode;
        return CalendarIcsLinkStore.TryRead(source, out errorCode);
    }

    internal void SetVisible(bool value)
    {
        lock (this.gate)
        {
            if (this.visible == value)
            {
                return;
            }

            this.visible = value;
            this.generation++;
            if (value)
            {
                // Expanding the board is the user asking to see current data; drop any backoff.
                this.nextFetchUtc = DateTime.MinValue;
                this.failures = 0;
            }
        }
    }

    internal void Resume()
    {
        lock (this.gate)
        {
            this.generation++;
            this.nextFetchUtc = DateTime.MinValue;
        }
    }

    internal void RequestRefresh()
    {
        lock (this.gate)
        {
            DateTime now = DateTime.UtcNow;
            if (this.disposed || now - this.lastManualUtc < TimeSpan.FromSeconds(10))
            {
                return;
            }

            this.lastManualUtc = now;
            this.failures = 0;
            this.nextFetchUtc = DateTime.MinValue;
        }
    }

    internal CalendarBoardSnapshot GetSnapshot()
    {
        lock (this.gate)
        {
            return this.published.Clone();
        }
    }

    internal void Tick(WidgetSettings settings)
    {
        if (settings == null)
        {
            return;
        }

        WidgetSettings copy;
        int epoch;
        lock (this.gate)
        {
            if (this.disposed)
            {
                return;
            }

            string signature =
                settings.CalendarGoogleIcsEnabled + "|" + settings.CalendarMicrosoftIcsEnabled + "|" +
                settings.CalendarRefreshMinutes.ToString(CultureInfo.InvariantCulture);
            if (!string.Equals(signature, this.settingsSignature, StringComparison.Ordinal))
            {
                this.settingsSignature = signature;
                this.generation++;
                this.failures = 0;
                this.nextFetchUtc = DateTime.MinValue;
                // Reflect the new enable flags immediately even if no fetch is due: a source the
                // user just switched off must stop claiming its old events on the very next draw.
                ApplyEnableFlagsLocked(settings);
            }

            if (!this.visible || this.running != 0 || DateTime.UtcNow < this.nextFetchUtc)
            {
                return;
            }

            this.running = 1;
            epoch = this.generation;
            copy = settings.Clone();
        }

        ThreadPool.QueueUserWorkItem(delegate { Collect(copy, epoch); });
    }

    private void ApplyEnableFlagsLocked(WidgetSettings settings)
    {
        CalendarBoardSourceState google = this.published.GetSource(CalendarSourceKind.Google);
        CalendarBoardSourceState microsoft = this.published.GetSource(CalendarSourceKind.Microsoft);
        google.Enabled = settings.CalendarGoogleIcsEnabled;
        microsoft.Enabled = settings.CalendarMicrosoftIcsEnabled;
        if (!google.Enabled || !microsoft.Enabled)
        {
            List<CalendarBoardEvent> kept = new List<CalendarBoardEvent>();
            for (int i = 0; i < this.published.Events.Count; i++)
            {
                CalendarBoardEvent item = this.published.Events[i];
                if (item.Kind != CalendarEventKind.External ||
                    (item.Source == CalendarSourceKind.Google && google.Enabled) ||
                    (item.Source == CalendarSourceKind.Microsoft && microsoft.Enabled))
                {
                    kept.Add(item);
                }
            }

            this.published.Events.Clear();
            this.published.Events.AddRange(kept);
            if (!google.Enabled) google.EventCount = 0;
            if (!microsoft.Enabled) microsoft.EventCount = 0;
        }
    }

    private bool Cancelled(int epoch)
    {
        lock (this.gate)
        {
            return this.disposed || !this.visible || this.generation != epoch;
        }
    }

    private void Collect(WidgetSettings settings, int epoch)
    {
        try
        {
            DateTime today = DateTime.Now.Date;
            DateTime windowStart = today.AddDays(-CalendarBoardSnapshot.WindowPastDays);
            DateTime windowEnd = today.AddDays(CalendarBoardSnapshot.WindowFutureDays);

            CalendarBoardSnapshot next = CalendarBoardSnapshot.CreateEmpty();
            next.WindowStartLocal = windowStart;
            next.WindowEndLocal = windowEnd;

            bool anyFailure = false;
            anyFailure |= !CollectSource(
                next, CalendarSourceKind.Google, settings.CalendarGoogleIcsEnabled, windowStart, windowEnd, epoch);
            if (Cancelled(epoch))
            {
                return;
            }

            anyFailure |= !CollectSource(
                next, CalendarSourceKind.Microsoft, settings.CalendarMicrosoftIcsEnabled, windowStart, windowEnd, epoch);
            if (Cancelled(epoch))
            {
                return;
            }

            next.SortEvents();
            next.UpdatedKnown = true;
            next.UpdatedLocal = DateTime.Now;

            lock (this.gate)
            {
                if (this.disposed || !this.visible || this.generation != epoch)
                {
                    return;
                }

                this.published = next;
                this.failures = anyFailure ? Math.Min(this.failures + 1, 6) : 0;
                int minutes = Math.Max(WidgetSettings.MinCalendarRefreshMinutes, settings.CalendarRefreshMinutes);
                if (anyFailure)
                {
                    minutes = Math.Min(MaxFailureBackoffMinutes, minutes * (1 << Math.Min(this.failures, 4)));
                }

                this.nextFetchUtc = DateTime.UtcNow.AddMinutes(minutes);
            }

            Program.LogInfo(
                "Calendar feeds refreshed. Events=" + next.Events.Count.ToString(CultureInfo.InvariantCulture) +
                " Google=" + DescribeSourceForLog(next, CalendarSourceKind.Google) +
                " Microsoft=" + DescribeSourceForLog(next, CalendarSourceKind.Microsoft));
        }
        catch (Exception ex)
        {
            Program.LogException(ex);
        }
        finally
        {
            lock (this.gate)
            {
                this.running = 0;
                if (this.nextFetchUtc == DateTime.MinValue)
                {
                    // A throw before the schedule was set must not spin the tick every 500 ms.
                    this.nextFetchUtc = DateTime.UtcNow.AddMinutes(WidgetSettings.MinCalendarRefreshMinutes);
                }
            }
        }
    }

    // Never includes the URL: the subscription link is the credential.
    private static string DescribeSourceForLog(CalendarBoardSnapshot snapshot, CalendarSourceKind kind)
    {
        CalendarBoardSourceState state = snapshot.GetSource(kind);
        if (!state.Enabled)
        {
            return "off";
        }

        if (!state.Configured)
        {
            return "unlinked";
        }

        return state.Available
            ? state.EventCount.ToString(CultureInfo.InvariantCulture)
            : "err:" + state.UnavailableReason;
    }

    private bool CollectSource(
        CalendarBoardSnapshot target,
        CalendarSourceKind source,
        bool enabled,
        DateTime windowStart,
        DateTime windowEnd,
        int epoch)
    {
        CalendarBoardSourceState state = target.GetSource(source);
        state.Enabled = enabled;
        if (!enabled)
        {
            state.Configured = false;
            state.Available = false;
            state.UnavailableReason = "设置中未启用";
            return true;
        }

        string url = string.Empty;
        try
        {
            url = this.linkReader(source);
        }
        catch (Exception ex)
        {
            Program.LogException(ex);
        }

        state.Configured = !string.IsNullOrEmpty(url);
        if (!state.Configured)
        {
            state.Available = false;
            state.UnavailableReason = "未在设置中链接";
            return true;
        }

        string reason;
        if (!CalendarIcsLinkStore.TryValidate(url, out reason))
        {
            state.Available = false;
            state.UnavailableReason = reason;
            return false;
        }

        string body;
        string errorCode;
        if (!TryFetch(url, out body, out errorCode))
        {
            state.Available = false;
            state.UnavailableReason = DescribeFetchError(errorCode);
            return false;
        }

        if (Cancelled(epoch))
        {
            return true;
        }

        try
        {
            IcsParseResult parsed = IcsCalendarParser.Parse(body, source, windowStart, windowEnd);
            for (int i = 0; i < parsed.Events.Count; i++)
            {
                target.Events.Add(parsed.Events[i]);
            }

            state.Available = true;
            state.Degraded = parsed.Degraded;
            state.UnavailableReason = parsed.Degraded ? parsed.DegradedReason : string.Empty;
            state.EventCount = parsed.Events.Count;
            state.FetchedKnown = true;
            state.FetchedLocal = DateTime.Now;
            return true;
        }
        catch (Exception ex)
        {
            Program.LogException(ex);
            state.Available = false;
            state.UnavailableReason = "日历内容无法解析";
            return false;
        }
    }

    private static bool TryFetch(string url, out string body, out string errorCode)
    {
        body = string.Empty;
        errorCode = string.Empty;
        try
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(CalendarIcsLinkStore.NormalizeUrl(url));
            request.Method = "GET";
            request.Accept = "text/calendar, text/plain;q=0.8, */*;q=0.5";
            request.UserAgent = ProductIdentity.UserAgent;
            request.Timeout = FetchTimeoutMs;
            request.ReadWriteTimeout = FetchTimeoutMs;
            // Both providers answer the private address with a redirect chain of their own; follow
            // it, but keep the hop count small so a redirect loop cannot hold the worker.
            request.AllowAutoRedirect = true;
            request.MaximumAutomaticRedirections = 5;
            request.Headers["Cache-Control"] = "no-store, no-cache";

            BoundedHttpTextResult response = BoundedHttpTextReader.Execute(
                request,
                MaxFeedBytes,
                FetchTimeoutMs,
                CancellationToken.None);
            if (!response.Success)
            {
                errorCode = response.ErrorCode + (response.StatusCode > 0
                    ? ":" + response.StatusCode.ToString(CultureInfo.InvariantCulture)
                    : string.Empty);
                return false;
            }

            body = response.Content ?? string.Empty;
            if (body.IndexOf("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase) < 0)
            {
                errorCode = "NOT_ICS";
                return false;
            }

            return true;
        }
        catch (NotSupportedException)
        {
            errorCode = "SCHEME";
            return false;
        }
        catch (UriFormatException)
        {
            errorCode = "URI";
            return false;
        }
        catch (Exception ex)
        {
            Program.LogException(ex);
            errorCode = "FETCH";
            return false;
        }
    }

    internal static string DescribeFetchError(string errorCode)
    {
        if (string.IsNullOrEmpty(errorCode))
        {
            return "读取失败";
        }

        if (errorCode.StartsWith("HTTP_STATUS:", StringComparison.Ordinal))
        {
            string code = errorCode.Substring("HTTP_STATUS:".Length);
            if (string.Equals(code, "401", StringComparison.Ordinal) ||
                string.Equals(code, "403", StringComparison.Ordinal) ||
                string.Equals(code, "404", StringComparison.Ordinal))
            {
                return "链接已失效，请在日历里重新生成并粘贴（HTTP " + code + "）";
            }

            return "服务端返回 HTTP " + code;
        }

        if (errorCode.StartsWith("NOT_ICS", StringComparison.Ordinal))
        {
            return "返回的不是 ICS 日历文档";
        }

        if (errorCode.StartsWith("BODY_TOO_LARGE", StringComparison.Ordinal) ||
            errorCode.StartsWith("BODY_LIMIT", StringComparison.Ordinal))
        {
            return "日历超过 2 MiB 上限";
        }

        if (errorCode.StartsWith("BODY_DEADLINE", StringComparison.Ordinal) ||
            errorCode.StartsWith("TIMEOUT", StringComparison.Ordinal))
        {
            return "读取超时";
        }

        if (errorCode.StartsWith("SCHEME", StringComparison.Ordinal) ||
            errorCode.StartsWith("URI", StringComparison.Ordinal))
        {
            return "链接格式不受支持";
        }

        return "网络不可用（" + errorCode + "）";
    }

    public void Dispose()
    {
        lock (this.gate)
        {
            this.disposed = true;
            this.generation++;
        }
    }

    internal static void RunSelfTest()
    {
        CalendarIcsLinkStore.RunSelfTest();

        // The collector must publish nothing until it is visible, and must never leave a stale
        // event behind when its source is switched off.
        WidgetSettings settings = WidgetSettings.CreateDefaults();
        settings.CalendarGoogleIcsEnabled = true;
        settings.CalendarMicrosoftIcsEnabled = false;
        using (CalendarAgendaCollector collector = new CalendarAgendaCollector(
            delegate { return string.Empty; }))
        {
            collector.Tick(settings);
            CalendarBoardSnapshot hidden = collector.GetSnapshot();
            if (hidden.Events.Count != 0 || hidden.UpdatedKnown)
            {
                throw new InvalidOperationException("A collapsed calendar board must not trigger a fetch.");
            }

            collector.published.Events.Add(new CalendarBoardEvent
            {
                Key = "stale",
                Kind = CalendarEventKind.External,
                Source = CalendarSourceKind.Google
            });
            collector.published.GetSource(CalendarSourceKind.Google).EventCount = 1;
            settings.CalendarGoogleIcsEnabled = false;
            collector.Tick(settings);
            CalendarBoardSnapshot cleared = collector.GetSnapshot();
            if (cleared.Events.Count != 0 || cleared.GetSource(CalendarSourceKind.Google).EventCount != 0)
            {
                throw new InvalidOperationException("Disabling a calendar source must drop its cached events at once.");
            }
        }

        if (!DescribeFetchError("HTTP_STATUS:404").Contains("重新生成") ||
            !DescribeFetchError("NOT_ICS").Contains("ICS") ||
            !DescribeFetchError(string.Empty).Contains("读取失败"))
        {
            throw new InvalidOperationException("Calendar fetch error messages must stay actionable.");
        }

        CalendarInternalAgendaBuilder.RunSelfTest();
        Console.WriteLine("Calendar collector: PASS collapsed-board idleness, source disable purge and error wording");
    }
}
