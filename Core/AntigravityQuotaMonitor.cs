using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

internal sealed class AntigravityQuotaWindow
{
    internal double? RemainingPercent;
    internal DateTime? ResetUtc;
    internal AntigravityQuotaWindow Clone() { return (AntigravityQuotaWindow)MemberwiseClone(); }
}

internal sealed class AntigravityQuotaPool
{
    internal AntigravityQuotaWindow FiveHour = new AntigravityQuotaWindow();
    internal AntigravityQuotaWindow Weekly = new AntigravityQuotaWindow();
    internal AntigravityQuotaPool Clone()
    {
        return new AntigravityQuotaPool { FiveHour = FiveHour.Clone(), Weekly = Weekly.Clone() };
    }
}

// No credentials, accounts, raw responses, or conversation data enter the published snapshot.
// Each response replaces both pools together; partial windows stay unknown instead of borrowing
// a previous account's values. No disk cache is needed for a locally discoverable provider.
internal sealed class AntigravityQuotaSnapshot
{
    internal AntigravityQuotaPool Gemini = new AntigravityQuotaPool();
    internal AntigravityQuotaPool ClaudeGpt = new AntigravityQuotaPool();
    internal DateTime CheckedAtUtc;
    internal bool Connected;
    internal bool Refreshing;
    internal string ErrorCode = "NOT_READ";
    internal AntigravityQuotaSnapshot Clone()
    {
        AntigravityQuotaSnapshot copy = (AntigravityQuotaSnapshot)MemberwiseClone();
        copy.Gemini = Gemini.Clone();
        copy.ClaudeGpt = ClaudeGpt.Clone();
        return copy;
    }

    internal Dictionary<string, object> ToPayload()
    {
        return new Dictionary<string, object>
        {
            { "provider", "antigravity" }, { "unit", "percent_remaining" },
            { "connected", Connected }, { "refreshing", Refreshing },
            { "error_code", string.IsNullOrEmpty(ErrorCode) ? null : ErrorCode },
            { "source", Connected ? "local_quota_summary" : null },
            { "source_updated_at_utc", CheckedAtUtc == DateTime.MinValue ? null : CheckedAtUtc.ToString("O", CultureInfo.InvariantCulture) },
            { "gemini", PoolPayload(Gemini) }, { "claude_gpt", PoolPayload(ClaudeGpt) }
        };
    }

    private static object PoolPayload(AntigravityQuotaPool pool)
    {
        return new Dictionary<string, object>
        {
            { "five_hour", WindowPayload(pool.FiveHour) }, { "weekly", WindowPayload(pool.Weekly) }
        };
    }

    private static object WindowPayload(AntigravityQuotaWindow window)
    {
        return new Dictionary<string, object>
        {
            { "known", window.RemainingPercent.HasValue },
            { "remaining_percent", window.RemainingPercent },
            { "reset_at_utc", window.ResetUtc.HasValue ? window.ResetUtc.Value.ToString("O", CultureInfo.InvariantCulture) : null }
        };
    }
}

internal static class AntigravityQuotaReader
{
    internal const string SummaryMethod = "/exa.language_server_pb.LanguageServerService/RetrieveUserQuotaSummary";
    private const int DeadlineMs = 12000;

    // Windows IPv4 TCP_TABLE_OWNER_PID_LISTENER. Ports are discovered from the matching process,
    // never guessed or swept. The byte-array port fields avoid host/network endian ambiguity.
    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int family, int tableClass, uint reserved);

    private sealed class Candidate
    {
        internal int Pid;
        internal string Token;
    }

    internal static AntigravityQuotaSnapshot Read(CancellationToken cancellation)
    {
        if (cancellation.IsCancellationRequested) return Failure("CANCELLED");
        // Same TLS minimum as the existing provider readers; certificate policy remains request-local.
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        Stopwatch deadline = Stopwatch.StartNew();
        string error = "NOT_RUNNING";
        try
        {
            foreach (Candidate candidate in Discover(cancellation))
            {
                error = "LOCAL_API_UNAVAILABLE";
                foreach (int port in ListeningPorts(candidate.Pid))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (deadline.ElapsedMilliseconds >= DeadlineMs) return Failure("TIMEOUT");
                    // These app builds expose TLS plus a separate non-TLS port. Only TLS is used
                    // here; unsupported/older protocols produce unknown quota, not invented data.
                    HttpWebRequest request = (HttpWebRequest)WebRequest.Create(
                        "https://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + SummaryMethod);
                    request.Proxy = null;
                    request.AllowAutoRedirect = false;
                    request.Method = "POST";
                    request.ContentType = "application/json";
                    request.Headers["X-Codeium-Csrf-Token"] = candidate.Token;
                    request.Headers["Connect-Protocol-Version"] = "1";
                    request.Timeout = request.ReadWriteTimeout = (int)Math.Min(2500, DeadlineMs - deadline.ElapsedMilliseconds);
                    request.KeepAlive = false;
                    // The app uses a self-signed certificate. This callback belongs to THIS request
                    // only, to a PID-owned loopback port with redirects/proxy disabled; never change
                    // ServicePointManager validation for Google or any other remote provider.
                    request.ServerCertificateValidationCallback = delegate { return true; };
                    byte[] body = Encoding.UTF8.GetBytes("{}");
                    request.ContentLength = body.Length;
                    try
                    {
                        using (cancellation.Register(request.Abort))
                        {
                            BoundedHttpTextResult response = BoundedHttpTextReader.Execute(request,
                                BoundedHttpTextReader.TinyProbeMaxBytes, request.Timeout, cancellation, body);
                            if (!response.Success)
                            {
                                error = response.StatusCode > 0 ? "HTTP_" + response.StatusCode.ToString(CultureInfo.InvariantCulture) : response.ErrorCode;
                                continue;
                            }
                            AntigravityQuotaSnapshot parsed = Parse(response.Content, DateTime.UtcNow);
                            if (parsed.Connected) return parsed;
                            error = parsed.ErrorCode;
                        }
                    }
                    catch (WebException ex) { error = "TRANSPORT_" + ex.Status.ToString().ToUpperInvariant(); }
                    catch (IOException) { }
                    finally { request.Abort(); }
                }
            }
        }
        catch (OperationCanceledException) { return Failure("CANCELLED"); }
        catch (Exception ex) { return Failure("LOCAL_READ_" + ex.GetType().Name.ToUpperInvariant()); } // Never log command lines or exception bodies.
        return Failure(error);
    }

    private static List<Candidate> Discover(CancellationToken cancellation)
    {
        List<Candidate> result = new List<Candidate>();
        string sid;
        using (WindowsIdentity identity = WindowsIdentity.GetCurrent()) sid = identity.User.Value;
        EnumerationOptions options = new EnumerationOptions { Timeout = TimeSpan.FromSeconds(3), ReturnImmediately = false };
        using (ManagementObjectSearcher search = new ManagementObjectSearcher("root\\cimv2",
            "SELECT * FROM Win32_Process WHERE Name LIKE 'language_server%'", options))
        using (ManagementObjectCollection processes = search.Get())
        {
            foreach (ManagementObject process in processes)
            using (process)
            {
                cancellation.ThrowIfCancellationRequested();
                string path = Convert.ToString(process["ExecutablePath"], CultureInfo.InvariantCulture);
                if (path.IndexOf("\\antigravity\\", StringComparison.OrdinalIgnoreCase) < 0) continue;
                // Never attach to another Windows user's session, even when the caller is elevated.
                using (ManagementBaseObject owner = process.InvokeMethod("GetOwnerSid", null, null))
                {
                    if (owner == null || !string.Equals(Convert.ToString(owner["Sid"]), sid, StringComparison.Ordinal)) continue;
                }
                string command = Convert.ToString(process["CommandLine"], CultureInfo.InvariantCulture);
                Match token = Regex.Match(command, "--csrf_token(?:=|\\s+)(?:\"([^\"]+)\"|'([^']+)'|(\\S+))");
                if (!token.Success) continue;
                string value = token.Groups[1].Success ? token.Groups[1].Value : token.Groups[2].Success ? token.Groups[2].Value : token.Groups[3].Value;
                if (value.Length == 0 || value.Length > 1024 || value.IndexOfAny(new char[] { '\r', '\n' }) >= 0) continue;
                result.Add(new Candidate { Pid = Convert.ToInt32(process["ProcessId"]), Token = value });
                if (result.Count == 4) break;
            }
        }
        // Multiple app backends may belong to different accounts. Fail closed instead of choosing
        // one arbitrarily and displaying another account's quota under the active app's name.
        if (result.Count > 1) throw new InvalidOperationException("Multiple local account candidates");
        return result;
    }

    private static List<int> ListeningPorts(int pid)
    {
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 3, 0);
        if (size < 4 || size > 4 * 1024 * 1024) return new List<int>();
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buffer, ref size, false, 2, 3, 0) != 0) return new List<int>();
            int count = Marshal.ReadInt32(buffer);
            List<int> ports = new List<int>();
            for (int i = 0; i < count && 4L + (i + 1L) * 24 <= size; i++)
            {
                int offset = 4 + i * 24;
                // MIB_TCPROW_OWNER_PID: state, local addr, port, remote addr, port, pid.
                if (Marshal.ReadInt32(buffer, offset + 20) != pid || Marshal.ReadInt32(buffer, offset) != 2) continue;
                if (Marshal.ReadByte(buffer, offset + 4) != 127 || Marshal.ReadByte(buffer, offset + 5) != 0 ||
                    Marshal.ReadByte(buffer, offset + 6) != 0 || Marshal.ReadByte(buffer, offset + 7) != 1) continue;
                int port = Marshal.ReadByte(buffer, offset + 8) * 256 + Marshal.ReadByte(buffer, offset + 9);
                if (port > 0 && !ports.Contains(port)) ports.Add(port);
                if (ports.Count == 8) break;
            }
            ports.Sort();
            return ports;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    internal static AntigravityQuotaSnapshot Parse(string json, DateTime nowUtc)
    {
        try
        {
            Dictionary<string, object> root = BoundedHttpTextReader.CreateJsonSerializer(
                BoundedHttpTextReader.TinyProbeMaxBytes).DeserializeObject(json) as Dictionary<string, object>;
            Dictionary<string, object> response = Object(root, "response") ?? root;
            object groupsValue;
            if (response == null || !response.TryGetValue("groups", out groupsValue)) return Failure("QUOTA_UNAVAILABLE");
            object[] groups = groupsValue as object[];
            if (groups == null || groups.Length > 16) return Failure("INVALID_RESPONSE");
            AntigravityQuotaSnapshot snapshot = new AntigravityQuotaSnapshot { CheckedAtUtc = nowUtc, ErrorCode = string.Empty };
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (object item in groups)
            {
                Dictionary<string, object> group = item as Dictionary<string, object>;
                object value;
                object[] buckets = group != null && group.TryGetValue("buckets", out value) ? value as object[] : null;
                if (buckets == null || buckets.Length > 32) continue;
                foreach (object entry in buckets)
                {
                    Dictionary<string, object> bucket = entry as Dictionary<string, object>;
                    string id = Text(bucket, "bucketId");
                    AntigravityQuotaWindow window = id == "gemini-5h" ? snapshot.Gemini.FiveHour :
                        id == "gemini-weekly" ? snapshot.Gemini.Weekly : id == "3p-5h" ? snapshot.ClaudeGpt.FiveHour :
                        id == "3p-weekly" ? snapshot.ClaudeGpt.Weekly : null;
                    if (window == null) continue;
                    if (!seen.Add(id)) return Failure("AMBIGUOUS_BUCKET");
                    string duration = Text(bucket, "window");
                    if (duration.Length > 0 && duration != (id.EndsWith("-5h", StringComparison.Ordinal) ? "5h" : "weekly"))
                        return Failure("INVALID_WINDOW");
                    object fraction;
                    double number;
                    if (bucket.TryGetValue("remainingFraction", out fraction) && fraction != null && !(fraction is bool) &&
                        double.TryParse(Convert.ToString(fraction, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out number) &&
                        !double.IsNaN(number) && !double.IsInfinity(number) && number >= 0 && number <= 1)
                        window.RemainingPercent = Math.Round(number * 100.0, 6);
                    DateTimeOffset reset;
                    string resetText = Text(bucket, "resetTime");
                    if (Regex.IsMatch(resetText, "(Z|[+-][0-9]{2}:[0-9]{2})$", RegexOptions.IgnoreCase) &&
                        DateTimeOffset.TryParse(resetText, CultureInfo.InvariantCulture, DateTimeStyles.None, out reset))
                        window.ResetUtc = reset.UtcDateTime;
                    snapshot.Connected |= window.RemainingPercent.HasValue;
                }
            }
            if (!snapshot.Connected) return Failure("QUOTA_UNAVAILABLE");
            return snapshot;
        }
        catch { return Failure("INVALID_RESPONSE"); }
    }

    private static Dictionary<string, object> Object(Dictionary<string, object> data, string key)
    { object value; return data != null && data.TryGetValue(key, out value) ? value as Dictionary<string, object> : null; }
    private static string Text(Dictionary<string, object> data, string key)
    { object value; return data != null && data.TryGetValue(key, out value) && value is string ? (string)value : string.Empty; }
    internal static AntigravityQuotaSnapshot Failure(string code)
    { return new AntigravityQuotaSnapshot { ErrorCode = code }; }
}

internal static class AntigravityQuotaMonitor
{
    internal const int NormalRefreshSeconds = 60;
    internal const int ErrorRefreshSeconds = 120;
    private static readonly object SyncRoot = new object();
    private static AntigravityQuotaSnapshot snapshot = new AntigravityQuotaSnapshot();
    private static DateTime nextRefreshUtc;
    private static bool running;

    internal static AntigravityQuotaSnapshot GetSnapshot()
    {
        lock (SyncRoot)
        {
            AntigravityQuotaSnapshot copy = snapshot.Clone();
            // Cached values are never presented as current indefinitely while the owner sleeps.
            if (copy.Connected && DateTime.UtcNow - copy.CheckedAtUtc > TimeSpan.FromMinutes(3))
                copy = AntigravityQuotaReader.Failure("STALE");
            copy.Refreshing = running;
            return copy;
        }
    }

    internal static void RequestRefresh() { lock (SyncRoot) nextRefreshUtc = DateTime.MinValue; }

    internal static void RefreshIfNeeded(OwnerOperationGeneration owner, OwnerOperationLease lease)
    {
        if (lease == null || lease.CancellationToken.IsCancellationRequested) return;
        lock (SyncRoot)
        {
            if (running || DateTime.UtcNow < nextRefreshUtc) return;
            running = true;
        }
        Task.Run((Action)delegate
        {
            AntigravityQuotaSnapshot next = AntigravityQuotaReader.Read(lease.CancellationToken);
            try
            {
                // Commit under the owner's generation lock, then our snapshot lock. Never reverse
                // that order: suspend must invalidate an in-flight read before it can publish.
                owner.TryExecuteCurrent(lease, delegate
                {
                    lock (SyncRoot)
                    {
                        snapshot = next;
                        nextRefreshUtc = DateTime.UtcNow.AddSeconds(next.Connected ? NormalRefreshSeconds : ErrorRefreshSeconds);
                    }
                    Program.LogInfo("Antigravity quota: " + (next.Connected ? "OK" : next.ErrorCode));
                });
            }
            finally { lock (SyncRoot) running = false; }
        });
    }
}
