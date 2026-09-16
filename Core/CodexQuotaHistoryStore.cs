using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Web.Script.Serialization;

// Seven-day, credential-free quota history owned by CodexRadarForm. Record() updates the in-memory
// projection immediately and buffers disk work onto a ThreadPool timer, so owner/UI ticks never wait
// for an append. Snapshot construction only clones memory and therefore remains cache-only.
internal sealed class CodexQuotaHistoryStore : IDisposable
{
    private const int RetentionDays = 7;
    private const int MaximumEntries = 2048;
    private const int FlushIntervalMs = 15000;
    private const int MinimumSampleMinutes = 15;
    private const int ImmediateChangePercent = 3;
    private const int ResetJumpPercent = 5;
    // A reset refills the pool, so the reading it lands on must be at or near full. Without this
    // floor any upward step qualified, and the two biggest sources of upward steps on this machine
    // are not resets at all: a stale provider/session reading arriving after a newer one (the two
    // series alternate, e.g. 20% <-> 51% within the same second), and a switch between quota pools
    // that carry different reset anchors. Both produced "hard" rows the user never experienced.
    private const int ResetLandingFloorPercent = 95;
    private readonly object syncRoot = new object();
    private readonly object flushSyncRoot = new object();
    private readonly string path;
    private readonly Timer flushTimer;
    private readonly List<CodexQuotaHistoryEntry> entries = new List<CodexQuotaHistoryEntry>();
    private readonly List<string> pendingLines = new List<string>();
    private DateTime lastTrimUtc = DateTime.MinValue;
    private bool disposed;

    internal CodexQuotaHistoryStore(string pathOverride = null)
    {
        this.path = string.IsNullOrWhiteSpace(pathOverride)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                ProductIdentity.MachineName,
                "codex-quota-seven-day-history.jsonl")
            : pathOverride;
        Load();
        this.flushTimer = new Timer(delegate { Flush(false); }, null, FlushIntervalMs, FlushIntervalMs);
    }

    internal string PathForDiagnostics
    {
        get { return this.path; }
    }

    internal void Record(
        string accountKey,
        int fiveHourRemainingPercent,
        int weeklyRemainingPercent,
        bool weeklyResetKnown,
        DateTime weeklyResetLocal,
        bool resetCreditsKnown,
        int resetCreditCount,
        DateTime nowUtc)
    {
        Record(accountKey, fiveHourRemainingPercent, weeklyRemainingPercent, weeklyResetKnown,
            weeklyResetLocal, resetCreditsKnown, resetCreditCount, false, DateTime.MinValue, nowUtc);
    }

    internal void Record(
        string accountKey,
        int fiveHourRemainingPercent,
        int weeklyRemainingPercent,
        bool weeklyResetKnown,
        DateTime weeklyResetLocal,
        bool resetCreditsKnown,
        int resetCreditCount,
        bool sourceUpdatedKnown,
        DateTime sourceUpdatedUtc,
        DateTime nowUtc)
    {
        DateTime normalizedUtc = nowUtc.Kind == DateTimeKind.Utc ? nowUtc : nowUtc.ToUniversalTime();
        string normalizedAccount = NormalizeAccountKey(accountKey);
        CodexQuotaHistoryEntry next = new CodexQuotaHistoryEntry
        {
            TimestampUtc = normalizedUtc,
            AccountKey = normalizedAccount,
            FiveHourRemainingPercent = ClampPercent(fiveHourRemainingPercent),
            WeeklyRemainingPercent = ClampPercent(weeklyRemainingPercent),
            WeeklyResetKnown = weeklyResetKnown && weeklyResetLocal != DateTime.MinValue,
            WeeklyResetLocal = weeklyResetKnown ? weeklyResetLocal : DateTime.MinValue,
            ResetCreditsKnown = resetCreditsKnown,
            ResetCreditCount = Math.Max(0, resetCreditCount),
            SourceUpdatedKnown = sourceUpdatedKnown && sourceUpdatedUtc != DateTime.MinValue,
            SourceUpdatedUtc = sourceUpdatedKnown
                ? (sourceUpdatedUtc.Kind == DateTimeKind.Utc ? sourceUpdatedUtc : sourceUpdatedUtc.ToUniversalTime())
                : DateTime.MinValue,
            ResetKind = string.Empty
        };

        lock (this.syncRoot)
        {
            if (this.disposed)
            {
                return;
            }

            // Reset classification and the sampling-interval filter compare against this account's
            // own last reading; the entry immediately before may belong to a different sign-in.
            CodexQuotaHistoryEntry previous = FindLastEntryForAccountLocked(normalizedAccount);
            if (previous != null)
            {
                // Monotonic source order. Codex publishes the same quota through two sources at
                // independent cadences, and a rollout reading routinely arrives after the newer
                // provider reading it predates. Recorded in arrival order the two series interleave
                // (observed: 51% and 20% alternating within the same second), and every upward step
                // of that sawtooth used to be read as a reset. A reading older than what this account
                // already recorded describes the past and is dropped, whatever source it came from.
                if (next.SourceUpdatedKnown &&
                    previous.SourceUpdatedKnown &&
                    next.SourceUpdatedUtc < previous.SourceUpdatedUtc)
                {
                    return;
                }

                int weeklyIncrease = next.WeeklyRemainingPercent - previous.WeeklyRemainingPercent;
                // Positive evidence only. There is no "everything else is a hard reset" fallback any
                // more: a hard reset is something the provider announces, so it is read from the
                // public Radar feed rather than guessed from a local balance jump. A jump this code
                // cannot explain is recorded as an ordinary sample with no reset kind.
                if (weeklyIncrease >= ResetJumpPercent &&
                    next.WeeklyRemainingPercent >= ResetLandingFloorPercent)
                {
                    DateTime observedLocal = normalizedUtc.ToLocalTime();
                    // TIME: the window this balance belonged to had actually run out. Requiring the
                    // previous anchor to have elapsed also rejects a pool switch, which changes the
                    // anchor while the old one is still in the future.
                    bool elapsedWindow = previous.WeeklyResetKnown &&
                        previous.WeeklyResetLocal != DateTime.MinValue &&
                        observedLocal >= previous.WeeklyResetLocal.AddMinutes(-15.0) &&
                        observedLocal <= previous.WeeklyResetLocal.AddHours(6.0);
                    bool usedCard = previous.ResetCreditsKnown && next.ResetCreditsKnown &&
                        next.ResetCreditCount < previous.ResetCreditCount;
                    next.ResetKind = elapsedWindow ? "time" : usedCard ? "card" : string.Empty;
                }

                double minutes = (normalizedUtc - previous.TimestampUtc).TotalMinutes;
                int materialChange = Math.Abs(next.WeeklyRemainingPercent - previous.WeeklyRemainingPercent);
                bool resetChanged = !string.Equals(next.ResetKind, string.Empty, StringComparison.Ordinal);
                if (!resetChanged && minutes < MinimumSampleMinutes && materialChange < ImmediateChangePercent)
                {
                    return;
                }
            }

            this.entries.Add(next);
            this.pendingLines.Add(Serialize(next));
            TrimMemoryLocked(normalizedUtc);
        }
    }

    // Account-scoped projection. The seven-day board must chart one account, otherwise two accounts'
    // remaining-% points join into a single curve whose drops and jumps never happened.
    internal CodexQuotaHistorySnapshot GetSnapshot(DateTime nowUtc, string accountKey)
    {
        DateTime cutoffUtc = (nowUtc.Kind == DateTimeKind.Utc ? nowUtc : nowUtc.ToUniversalTime()).AddDays(-RetentionDays);
        string normalizedAccount = NormalizeAccountKey(accountKey);
        CodexQuotaHistorySnapshot snapshot = new CodexQuotaHistorySnapshot();
        lock (this.syncRoot)
        {
            for (int i = 0; i < this.entries.Count; i++)
            {
                CodexQuotaHistoryEntry entry = this.entries[i];
                if (entry != null &&
                    entry.TimestampUtc >= cutoffUtc &&
                    AccountKeysEqual(entry.AccountKey, normalizedAccount))
                {
                    snapshot.Entries.Add(entry.Clone());
                }
            }
        }

        return snapshot;
    }

    private CodexQuotaHistoryEntry FindLastEntryForAccountLocked(string normalizedAccount)
    {
        for (int i = this.entries.Count - 1; i >= 0; i--)
        {
            CodexQuotaHistoryEntry entry = this.entries[i];
            if (entry != null && AccountKeysEqual(entry.AccountKey, normalizedAccount))
            {
                return entry;
            }
        }

        return null;
    }

    internal static string NormalizeAccountKey(string accountKey)
    {
        return string.IsNullOrWhiteSpace(accountKey)
            ? CodexAccountIdentity.UnknownAccountKey
            : accountKey.Trim();
    }

    private static bool AccountKeysEqual(string left, string right)
    {
        return string.Equals(
            NormalizeAccountKey(left),
            NormalizeAccountKey(right),
            StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        lock (this.syncRoot)
        {
            if (this.disposed)
            {
                return;
            }
            this.disposed = true;
        }
        this.flushTimer.Change(Timeout.Infinite, Timeout.Infinite);
        Flush(true);
        this.flushTimer.Dispose();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(this.path)) return;
            string[] lines = File.ReadAllLines(this.path, SharedEncoding.Utf8NoBom);
            DateTime cutoff = DateTime.UtcNow.AddDays(-RetentionDays);
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            // Only discard unattributed rows on a machine that can actually name its account. Where
            // no identity is resolvable at all, the board itself runs on the "unknown" key, so those
            // rows are still the best available history and dropping them would just empty the chart.
            bool canAttribute = CodexHome.ReadCurrentIdentity().Known;
            int discardedUnattributed = 0;
            for (int i = Math.Max(0, lines.Length - MaximumEntries); i < lines.Length; i++)
            {
                CodexQuotaHistoryEntry entry;
                if (!TryDeserialize(serializer, lines[i], out entry) || entry.TimestampUtc < cutoff)
                {
                    continue;
                }

                // One-time migration: rows written before account awareness carry no owning account
                // and can mix two sign-ins on one curve. An unattributable row can never be charged
                // to an account after the fact, so it is dropped rather than parked in a bucket the
                // board can never show. The file rewrite below makes the drop permanent.
                if (canAttribute && IsUnattributedAccountKey(entry.AccountKey))
                {
                    discardedUnattributed++;
                    continue;
                }

                this.entries.Add(entry);
            }

            this.lastTrimUtc = DateTime.UtcNow;
            if (discardedUnattributed > 0)
            {
                RewriteRetainedFile();
                Program.LogInfo(
                    "Codex quota seven-day history dropped " +
                    discardedUnattributed.ToString(CultureInfo.InvariantCulture) +
                    " rows without an owning account; " +
                    this.entries.Count.ToString(CultureInfo.InvariantCulture) +
                    " attributed rows retained.");
            }
        }
        catch
        {
            // History is advisory. Corruption or an unavailable disk must not affect quota reads.
        }
    }

    internal static bool IsUnattributedAccountKey(string accountKey)
    {
        return string.Equals(
            NormalizeAccountKey(accountKey),
            CodexAccountIdentity.UnknownAccountKey,
            StringComparison.OrdinalIgnoreCase);
    }

    private void Flush(bool forceTrim)
    {
        // The timer and Dispose can meet during shutdown. Serialize the complete append/rewrite
        // transaction so two flushes cannot race on the shared .tmp file or replace each other.
        lock (this.flushSyncRoot)
        {
            List<string> lines;
            bool trim;
            lock (this.syncRoot)
            {
                lines = new List<string>(this.pendingLines);
                this.pendingLines.Clear();
                DateTime nowUtc = DateTime.UtcNow;
                trim = forceTrim || this.lastTrimUtc == DateTime.MinValue ||
                    (nowUtc - this.lastTrimUtc).TotalHours >= 6.0;
                if (trim) this.lastTrimUtc = nowUtc;
            }

            try
            {
                string directory = Path.GetDirectoryName(this.path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                if (lines.Count > 0)
                {
                    File.AppendAllText(this.path, string.Concat(lines), SharedEncoding.Utf8NoBom);
                }
                if (trim) RewriteRetainedFile();
            }
            catch
            {
                // A missed history flush must never take down the owner or surface credentials.
            }
        }
    }

    private void RewriteRetainedFile()
    {
        CodexQuotaHistoryEntry[] retained;
        lock (this.syncRoot)
        {
            TrimMemoryLocked(DateTime.UtcNow);
            retained = this.entries.ToArray();
        }

        string directory = Path.GetDirectoryName(this.path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        string temporary = this.path + ".tmp";
        using (StreamWriter writer = new StreamWriter(temporary, false, SharedEncoding.Utf8NoBom))
        {
            for (int i = 0; i < retained.Length; i++) writer.Write(Serialize(retained[i]));
        }
        if (File.Exists(this.path)) File.Replace(temporary, this.path, null);
        else File.Move(temporary, this.path);
    }

    private void TrimMemoryLocked(DateTime nowUtc)
    {
        DateTime cutoff = nowUtc.AddDays(-RetentionDays);
        while (this.entries.Count > 0 && this.entries[0].TimestampUtc < cutoff) this.entries.RemoveAt(0);
        while (this.entries.Count > MaximumEntries) this.entries.RemoveAt(0);
    }

    private static string Serialize(CodexQuotaHistoryEntry entry)
    {
        Dictionary<string, object> data = new Dictionary<string, object>
        {
            { "schema_version", 1 },
            { "timestamp_utc", entry.TimestampUtc.ToString("o", CultureInfo.InvariantCulture) },
            { "timestamp_local", entry.TimestampUtc.ToLocalTime().ToString("o", CultureInfo.InvariantCulture) },
            { "timezone", NetworkCheckHistoryLogger.GetTimezoneOffsetString() },
            { "account_key", NormalizeAccountKey(entry.AccountKey) },
            { "source_updated_known", entry.SourceUpdatedKnown },
            { "source_updated_utc", entry.SourceUpdatedKnown ? entry.SourceUpdatedUtc.ToString("o", CultureInfo.InvariantCulture) : null },
            { "five_hour_remaining_percent", entry.FiveHourRemainingPercent },
            { "weekly_remaining_percent", entry.WeeklyRemainingPercent },
            { "weekly_reset_known", entry.WeeklyResetKnown },
            { "weekly_reset_local", entry.WeeklyResetKnown ? entry.WeeklyResetLocal.ToString("o", CultureInfo.InvariantCulture) : null },
            { "reset_credits_known", entry.ResetCreditsKnown },
            { "reset_credit_count", entry.ResetCreditCount },
            { "reset_kind", entry.ResetKind ?? string.Empty }
        };
        return new JavaScriptSerializer().Serialize(data) + "\n";
    }

    private static bool TryDeserialize(JavaScriptSerializer serializer, string line, out CodexQuotaHistoryEntry entry)
    {
        entry = null;
        try
        {
            Dictionary<string, object> data = serializer.DeserializeObject(line) as Dictionary<string, object>;
            if (data == null || !data.ContainsKey("timestamp_utc") || !data.ContainsKey("weekly_remaining_percent")) return false;
            DateTime timestamp;
            if (!DateTime.TryParse(Convert.ToString(data["timestamp_utc"], CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out timestamp)) return false;
            DateTime resetLocal = DateTime.MinValue;
            bool resetKnown = ReadBool(data, "weekly_reset_known");
            if (resetKnown && data.ContainsKey("weekly_reset_local"))
            {
                DateTime.TryParse(Convert.ToString(data["weekly_reset_local"], CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out resetLocal);
            }
            entry = new CodexQuotaHistoryEntry
            {
                TimestampUtc = timestamp.Kind == DateTimeKind.Utc ? timestamp : timestamp.ToUniversalTime(),
                AccountKey = NormalizeAccountKey(
                    data.ContainsKey("account_key")
                        ? Convert.ToString(data["account_key"], CultureInfo.InvariantCulture)
                        : null),
                SourceUpdatedKnown = ReadBool(data, "source_updated_known"),
                SourceUpdatedUtc = ReadSourceUpdatedUtc(data),
                FiveHourRemainingPercent = ClampPercent(ReadInt(data, "five_hour_remaining_percent", 100)),
                WeeklyRemainingPercent = ClampPercent(ReadInt(data, "weekly_remaining_percent", 100)),
                WeeklyResetKnown = resetKnown && resetLocal != DateTime.MinValue,
                WeeklyResetLocal = resetLocal,
                ResetCreditsKnown = ReadBool(data, "reset_credits_known"),
                ResetCreditCount = Math.Max(0, ReadInt(data, "reset_credit_count", 0)),
                ResetKind = data.ContainsKey("reset_kind") ? Convert.ToString(data["reset_kind"], CultureInfo.InvariantCulture) : string.Empty
            };
            return true;
        }
        catch { return false; }
    }

    private static DateTime ReadSourceUpdatedUtc(Dictionary<string, object> data)
    {
        try
        {
            if (!data.ContainsKey("source_updated_utc")) return DateTime.MinValue;
            string text = Convert.ToString(data["source_updated_utc"], CultureInfo.InvariantCulture);
            DateTime parsed;
            if (string.IsNullOrWhiteSpace(text) ||
                !DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out parsed))
            {
                return DateTime.MinValue;
            }

            return parsed.Kind == DateTimeKind.Utc ? parsed : parsed.ToUniversalTime();
        }
        catch { return DateTime.MinValue; }
    }

    private static int ReadInt(Dictionary<string, object> data, string key, int fallback)
    {
        try { return data.ContainsKey(key) ? Convert.ToInt32(data[key], CultureInfo.InvariantCulture) : fallback; }
        catch { return fallback; }
    }

    private static bool ReadBool(Dictionary<string, object> data, string key)
    {
        try { return data.ContainsKey(key) && Convert.ToBoolean(data[key], CultureInfo.InvariantCulture); }
        catch { return false; }
    }

    private static int ClampPercent(int value)
    {
        return Math.Max(0, Math.Min(100, value));
    }

    internal static void RunSelfTest()
    {
        string root = Path.Combine(Path.GetTempPath(), ProductIdentity.MachineName + "-quota-seven-day-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(root, "history.jsonl");
        Directory.CreateDirectory(root);
        try
        {
            // Keep the fixture inside the seven-day retention window; a fixed historical date
            // makes the persistence assertion expire as wall time advances.
            DateTime now = DateTime.UtcNow;
            using (CodexQuotaHistoryStore store = new CodexQuotaHistoryStore(path))
            {
                store.Record("acct-A", 80, 40, true, now.ToLocalTime().AddDays(1), true, 3, now.AddHours(-2));
                store.Record("acct-A", 99, 95, true, now.ToLocalTime().AddDays(7), true, 2, now);
                CodexQuotaHistorySnapshot snapshot = store.GetSnapshot(now, "acct-A");
                if (snapshot.Entries.Count != 2 || !string.Equals(snapshot.Entries[1].ResetKind, "card", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("Codex seven-day history did not classify a spent reset card as CARD.");
                }

                // A second account writes into the same file but must never appear in, or influence
                // the classification of, the first account's projection.
                store.Record("acct-B", 10, 12, true, now.ToLocalTime().AddDays(3), true, 0, now.AddMinutes(1.0));
                if (store.GetSnapshot(now.AddMinutes(2.0), "acct-A").Entries.Count != 2 ||
                    store.GetSnapshot(now.AddMinutes(2.0), "acct-B").Entries.Count != 1 ||
                    !string.Equals(
                        store.GetSnapshot(now.AddMinutes(2.0), "acct-B").Entries[0].ResetKind,
                        string.Empty,
                        StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("Codex seven-day history did not separate accounts.");
                }

                // Legacy rows without a key stay in their own bucket instead of joining an account.
                if (store.GetSnapshot(now.AddMinutes(2.0), null).Entries.Count != 0)
                {
                    throw new InvalidOperationException("Codex seven-day history unknown-account bucket self-test failed.");
                }
            }
            // Out-of-order source readings. Replays the observed 2026-09-14 09:50 sequence: a rollout
            // reading whose SOURCE time lags the provider's arrives after it. Recorded in arrival
            // order the two series interleave and every upward step reads as a reset.
            using (CodexQuotaHistoryStore ooo = new CodexQuotaHistoryStore(Path.Combine(root, "ooo.jsonl")))
            {
                DateTime t0 = now.AddHours(-3.0);
                DateTime anchorFuture = t0.ToLocalTime().AddDays(5.0);
                // Provider at T, then a rollout reading produced 20 minutes EARLIER arriving later.
                ooo.Record("acct", 100, 20, true, anchorFuture, true, 2, true, t0, t0);
                ooo.Record("acct", 100, 51, true, anchorFuture, true, 2, true, t0.AddMinutes(-20.0), t0.AddSeconds(12.0));
                CodexQuotaHistorySnapshot snap = ooo.GetSnapshot(now, "acct");
                if (snap.Entries.Count != 1 || snap.Entries[0].WeeklyRemainingPercent != 20)
                {
                    throw new InvalidOperationException(
                        "A reading whose source time predates the last recorded one must be dropped; kept " +
                        snap.Entries.Count.ToString(CultureInfo.InvariantCulture) + " rows.");
                }

                // A genuinely newer reading from either source still lands.
                ooo.Record("acct", 100, 19, true, anchorFuture, true, 2, true, t0.AddMinutes(30.0), t0.AddMinutes(30.0));
                if (ooo.GetSnapshot(now, "acct").Entries.Count != 2)
                {
                    throw new InvalidOperationException("A newer source reading must still be recorded.");
                }

                // Unknown source time must not block recording: older builds and any source that
                // cannot date its reading would otherwise stop writing history entirely.
                ooo.Record("acct", 100, 15, true, anchorFuture, true, 2, false, DateTime.MinValue, t0.AddMinutes(60.0));
                if (ooo.GetSnapshot(now, "acct").Entries.Count != 3)
                {
                    throw new InvalidOperationException("An undated reading must still be recorded.");
                }
            }

            // Reset classification. Every case below is taken from the live history file, where the
            // old "anything unexplained is a hard reset" fallback produced 12 events the user never
            // experienced.
            using (CodexQuotaHistoryStore cls = new CodexQuotaHistoryStore(Path.Combine(root, "classify.jsonl")))
            {
                DateTime t0 = now.AddHours(-6.0);
                DateTime anchorPast = t0.ToLocalTime().AddHours(-1.0);
                DateTime anchorFuture = t0.ToLocalTime().AddDays(5.0);

                // The real false positive: two sources alternating 20% <-> 51% seconds apart, with the
                // credit count flapping alongside them. It lands far below full, so it is not a reset
                // no matter what the credits did.
                cls.Record("acct", 100, 20, true, anchorFuture, true, 2, t0);
                cls.Record("acct", 100, 51, true, anchorFuture, true, 0, t0.AddSeconds(12.0));
                if (cls.GetSnapshot(now, "acct").Entries[1].ResetKind.Length != 0)
                {
                    throw new InvalidOperationException(
                        "A jump that lands below full must not be classified as a reset.");
                }

                // A pool switch: balance jumps to full but the previous window had not run out and no
                // card was spent. Nothing explains it, so it is recorded as a plain sample.
                cls.Record("acct", 100, 99, true, anchorFuture.AddDays(1.0), true, 2, t0.AddMinutes(30.0));
                if (cls.GetSnapshot(now, "acct").Entries[2].ResetKind.Length != 0)
                {
                    throw new InvalidOperationException(
                        "A refill with neither an elapsed window nor a spent card must not be a reset.");
                }
            }

            using (CodexQuotaHistoryStore cls = new CodexQuotaHistoryStore(Path.Combine(root, "classify2.jsonl")))
            {
                DateTime t0 = now.AddHours(-6.0);
                DateTime anchorPast = t0.ToLocalTime().AddMinutes(-30.0);
                // TIME: the window's own reset time had arrived.
                cls.Record("acct", 100, 8, true, anchorPast, true, 2, t0);
                cls.Record("acct", 100, 100, true, anchorPast.AddDays(7.0), true, 2, t0.AddMinutes(20.0));
                if (cls.GetSnapshot(now, "acct").Entries[1].ResetKind != "time")
                {
                    throw new InvalidOperationException("An elapsed window refilling to full must be TIME.");
                }
            }

            using (CodexQuotaHistoryStore cls = new CodexQuotaHistoryStore(Path.Combine(root, "classify3.jsonl")))
            {
                DateTime t0 = now.AddHours(-6.0);
                DateTime anchorFuture = t0.ToLocalTime().AddDays(5.0);
                // CARD: credits dropped as the pool refilled, while the window was still open.
                cls.Record("acct", 100, 8, true, anchorFuture, true, 2, t0);
                cls.Record("acct", 100, 100, true, anchorFuture, true, 1, t0.AddMinutes(20.0));
                if (cls.GetSnapshot(now, "acct").Entries[1].ResetKind != "card")
                {
                    throw new InvalidOperationException("A spent card refilling to full must be CARD.");
                }
            }

            string[] lines = File.ReadAllLines(path, SharedEncoding.Utf8NoBom);
            if (lines.Length != 3)
            {
                throw new InvalidOperationException("Codex seven-day history did not persist buffered rows.");
            }

            // Migration: a reload on a machine that can name its account must drop the rows that
            // carry no owning account, rewrite the file, and keep every attributed row.
            List<string> mixed = new List<string>(lines);
            mixed.Insert(0, Serialize(new CodexQuotaHistoryEntry
            {
                TimestampUtc = now.AddHours(-3.0),
                AccountKey = CodexAccountIdentity.UnknownAccountKey,
                FiveHourRemainingPercent = 70,
                WeeklyRemainingPercent = 70,
                ResetKind = string.Empty
            }).Trim());
            File.WriteAllLines(path, mixed.ToArray(), SharedEncoding.Utf8NoBom);

            bool canAttribute = CodexHome.ReadCurrentIdentity().Known;
            using (CodexQuotaHistoryStore reloaded = new CodexQuotaHistoryStore(path))
            {
                int attributed = reloaded.GetSnapshot(now.AddMinutes(2.0), "acct-A").Entries.Count +
                    reloaded.GetSnapshot(now.AddMinutes(2.0), "acct-B").Entries.Count;
                int unattributed = reloaded.GetSnapshot(now.AddMinutes(2.0), null).Entries.Count;
                if (attributed != 3 || unattributed != (canAttribute ? 0 : 1))
                {
                    throw new InvalidOperationException(
                        "Codex seven-day history unattributed-row migration self-test failed.");
                }
            }

            string[] migrated = File.ReadAllLines(path, SharedEncoding.Utf8NoBom);
            if (migrated.Length != (canAttribute ? 3 : 4))
            {
                throw new InvalidOperationException(
                    "Codex seven-day history migration did not rewrite the retained file.");
            }

            Console.WriteLine("Codex seven-day history: PASS reset-credit classification, per-account separation, unattributed-row migration");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }
}

internal sealed class CodexQuotaHistorySnapshot
{
    public List<CodexQuotaHistoryEntry> Entries { get; private set; } = new List<CodexQuotaHistoryEntry>();
}

internal sealed class CodexQuotaHistoryEntry
{
    public DateTime TimestampUtc { get; set; }
    // Owning Codex account. Historical lines written before account awareness carry no key and stay
    // in the "unknown" bucket rather than being attributed to whichever account is active now.
    public string AccountKey { get; set; }

    // When the SOURCE produced this reading, not when it was written. The two Codex sources publish
    // at independent cadences and a rollout reading can arrive minutes after the provider reading it
    // predates, so arrival order is not source order. Kept per row to enforce monotonic ordering.
    public bool SourceUpdatedKnown { get; set; }
    public DateTime SourceUpdatedUtc { get; set; }
    public int FiveHourRemainingPercent { get; set; }
    public int WeeklyRemainingPercent { get; set; }
    public bool WeeklyResetKnown { get; set; }
    public DateTime WeeklyResetLocal { get; set; }
    public bool ResetCreditsKnown { get; set; }
    public int ResetCreditCount { get; set; }
    public string ResetKind { get; set; }

    public CodexQuotaHistoryEntry Clone()
    {
        return (CodexQuotaHistoryEntry)this.MemberwiseClone();
    }
}
