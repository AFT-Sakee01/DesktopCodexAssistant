using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;

// Data model shared by the right-edge tile column and its hover-expanded detail window
// (canonical edge tile column, 1.0.6.09).
//
// The column and the expand window are two separate layered windows that must always agree on what
// they show, so neither samples anything: WidgetForm pushes one MetricTileFeed per control tick and
// both windows render from that. The feed carries the same PerfSnapshot, history buffers, power
// strip snapshot and guard state the classic dense-grid panel reads, which is what keeps the two
// presentation modes numerically identical.
internal enum MetricTileId
{
    Cpu,
    Memory,
    Disk,
    Network,
    Gpu,
    Npu,
    Power,
    Guard,
    // Quota tiles are permanent members of the same thirteen-tile column.
    // The model-quality (IQ) tiles were retired in favour of the left-docked Codex IQ board, so only
    // Codex/Claude, DeepSeek balance and the two Antigravity quota pools remain here.
    CodexQuota,
    ClaudeQuota,
    DeepSeekQuota,
    AntigravityGeminiQuota,
    AntigravityClaudeGptQuota
}

internal enum QuotaEasterEggVisual
{
    None,
    FallenLookElsewhere,
    FallenTogether,
    Revived
}

internal sealed class QuotaEasterEggSnapshot
{
    public bool Enabled;
    public bool CodexEmpty;
    public bool ClaudeEmpty;
}

// Process-lifetime transition tracker. A refill is announced only when a family was actually seen
// empty earlier in this run, and the pending announcement is consumed by the first hover-open of
// that family's expanded panel. Repeated feed construction cannot retrigger the same resurrection.
internal sealed class QuotaEasterEggTracker
{
    private bool initialized;
    private bool previousCodexEmpty;
    private bool previousClaudeEmpty;
    private bool previousCodexKnown;
    private bool previousClaudeKnown;
    private bool codexRevivalPending;
    private bool claudeRevivalPending;
    private QuotaEasterEggSnapshot current = new QuotaEasterEggSnapshot();

    public QuotaEasterEggSnapshot Update(
        bool enabled,
        RadarTileSnapshot codex,
        RadarTileSnapshot claude)
    {
        bool codexEmpty = MetricTileModel.IsQuotaEmpty(codex);
        bool claudeEmpty = MetricTileModel.IsQuotaEmpty(claude);
        bool codexKnown = codex != null && codex.QuotaKnown;
        bool claudeKnown = claude != null && claude.QuotaKnown;
        if (!enabled)
        {
            this.initialized = false;
            this.codexRevivalPending = false;
            this.claudeRevivalPending = false;
        }
        else if (!this.initialized)
        {
            this.initialized = true;
            this.previousCodexEmpty = codexEmpty;
            this.previousClaudeEmpty = claudeEmpty;
            this.previousCodexKnown = codexKnown;
            this.previousClaudeKnown = claudeKnown;
        }
        else
        {
            if (this.previousCodexKnown && this.previousCodexEmpty && !codexEmpty)
            {
                this.codexRevivalPending = true;
            }

            if (this.previousClaudeKnown && this.previousClaudeEmpty && !claudeEmpty)
            {
                this.claudeRevivalPending = true;
            }

            if (codexEmpty)
            {
                this.codexRevivalPending = false;
            }

            if (claudeEmpty)
            {
                this.claudeRevivalPending = false;
            }

            this.previousCodexEmpty = codexEmpty;
            this.previousClaudeEmpty = claudeEmpty;
            this.previousCodexKnown = codexKnown;
            this.previousClaudeKnown = claudeKnown;
        }

        this.current = new QuotaEasterEggSnapshot
        {
            Enabled = enabled,
            CodexEmpty = codexEmpty,
            ClaudeEmpty = claudeEmpty
        };
        return CloneCurrent();
    }

    public bool TryConsumeRevival(MetricTileId id)
    {
        if (!this.current.Enabled)
        {
            return false;
        }

        if (id == MetricTileId.CodexQuota && !this.current.CodexEmpty && this.codexRevivalPending)
        {
            this.codexRevivalPending = false;
            return true;
        }

        if (id == MetricTileId.ClaudeQuota && !this.current.ClaudeEmpty && this.claudeRevivalPending)
        {
            this.claudeRevivalPending = false;
            return true;
        }

        return false;
    }

    private QuotaEasterEggSnapshot CloneCurrent()
    {
        return new QuotaEasterEggSnapshot
        {
            Enabled = this.current.Enabled,
            CodexEmpty = this.current.CodexEmpty,
            ClaudeEmpty = this.current.ClaudeEmpty
        };
    }
}

// One guard row: the same four guards the classic panel's badge strip carries, in the same order,
// so the tile's 2x2 dot pad and the expanded list cannot drift apart.
internal sealed class MetricTileGuardEntry
{
    public string Label = string.Empty;
    public string Description = string.Empty;
    public bool Active;
    public string Detail = string.Empty;
    public Color Accent;
}

// Snapshot handed to the tile windows. Every list is a reference to WidgetForm's live history
// buffer: both windows only read them, and only on the UI thread that mutates them, so no copy is
// taken. Null lists are tolerated by every renderer.
internal sealed class MetricTileFeed
{
    public PerfSnapshot Snapshot = new PerfSnapshot();
    public List<double> CpuHistory;
    public List<double> MemoryHistory;
    public List<double> MemoryHardwareReservedHistory;
    public List<MemoryPressureHistoryPoint> MemoryPressureHistory;
    public List<double> DiskWriteHistory;
    public List<double> DiskReadHistory;
    public List<double> NetworkSentHistory;
    public List<double> NetworkReceivedHistory;
    public List<double> GpuHistory;
    public List<double> GpuMemoryHistory;
    public List<double> NpuHistory;
    public List<double> NpuMemoryHistory;
    public PowerStripSnapshot Power;
    public SystemDayBoardSnapshot PowerDay;
    public List<MetricTileGuardEntry> Guards = new List<MetricTileGuardEntry>();
    public bool AlertTestEnabled;
    public bool NpuAlertIconActive;
    // Radar families. Null when the Radar window is not available yet; every renderer tolerates it.
    public RadarTileSnapshot CodexRadar;
    public RadarTileSnapshot ClaudeRadar;
    public AntigravityQuotaSnapshot AntigravityQuota;
    public DeepSeekBalanceSnapshot DeepSeekBalance;
    public DeepSeekServiceSnapshot DeepSeekService;
    public QuotaEasterEggSnapshot QuotaEasterEgg = new QuotaEasterEggSnapshot();

    public RadarTileSnapshot GetRadar(bool claude)
    {
        RadarTileSnapshot s = claude ? this.ClaudeRadar : this.CodexRadar;
        return s ?? RadarTileSnapshot.CreateEmpty(claude ? CodexRadarSoftwareMode.Claude : CodexRadarSoftwareMode.Codex);
    }

    public DeepSeekBalanceSnapshot GetDeepSeekBalance()
    {
        return this.DeepSeekBalance == null ? DeepSeekBalanceSnapshot.CreateEmpty() : this.DeepSeekBalance;
    }

    public DeepSeekServiceSnapshot GetDeepSeekService()
    {
        return this.DeepSeekService == null ? DeepSeekServiceSnapshot.CreateUnknown() : this.DeepSeekService;
    }
}

// What one 60x60 tile draws. Most roles use up to two concentric rings and one centre value; Network
// instead carries two compact rate lanes and five recent pulse levels per direction, while Guard uses
// its dot pad. OuterPercent/InnerPercent below zero suppress the shared ring renderer.
internal sealed class MetricTileData
{
    public MetricTileId Id;
    public string Label = string.Empty;
    public Color Accent;
    public Color InnerAccent;
    public double OuterPercent = -1.0;
    public double InnerPercent = -1.0;
    public string CenterValue = string.Empty;
    public string CenterSuffix = string.Empty;
    // Overrides the centre reading's colour when set. Color.Empty keeps the neutral TextStrong, and
    // an alert still wins over both. Only PWR uses it today, to separate charge from discharge.
    public Color CenterAccent = Color.Empty;
    // Alert drives the tile's own red treatment (outer ring + centre number), replacing the classic
    // panel's red card background — a 60x60 tile has no background area worth tinting.
    public double AlertPercent;
    public bool AlertIconVisible;
    public bool BatteryDrainAlertActive;
    public bool NetworkConnected;
    public string NetworkDownValue = string.Empty;
    public string NetworkDownUnit = string.Empty;
    public string NetworkUpValue = string.Empty;
    public string NetworkUpUnit = string.Empty;
    public int[] NetworkDownPulses;
    public int[] NetworkUpPulses;
    // Guard tile only: the four dots, in the same order as MetricTileFeed.Guards.
    public List<MetricTileGuardEntry> Guards;
    public QuotaEasterEggVisual EasterEggVisual;
    public string EasterEggSecondLine = string.Empty;
}

internal static class MetricTileModel
{
    // Metric tiles only. Radar tiles live in RadarOrder and are counted separately, because the two
    // groups are switched on by independent settings.
    internal const int TileCount = 8;
    internal const int RadarTileCount = 5;
    internal const int AllTileCount = TileCount + RadarTileCount;

    // Fixed order top-to-bottom. Unlike the classic panel this does not follow MetricOrder or the
    // per-metric Show* flags: the column is a fixed-height edge fixture, and letting it grow and
    // shrink would move every tile's hover target whenever a metric is toggled. The Show* flags
    // still gate the classic panel.
    internal static readonly MetricTileId[] Order =
    {
        MetricTileId.Cpu,
        MetricTileId.Memory,
        MetricTileId.Disk,
        MetricTileId.Network,
        MetricTileId.Gpu,
        MetricTileId.Npu,
        MetricTileId.Power,
        MetricTileId.Guard
    };

    // Radar tiles, in column order. Codex and Claude each keep a quota tile; the model-quality (IQ)
    // tiles moved to the left-docked Codex IQ board. Service health is deliberately absent — it lives
    // in the network dock panel's cloud-service section instead of taking a tile of its own.
    internal static readonly MetricTileId[] RadarOrder =
    {
        MetricTileId.CodexQuota,
        MetricTileId.ClaudeQuota,
        MetricTileId.DeepSeekQuota,
        MetricTileId.AntigravityGeminiQuota, MetricTileId.AntigravityClaudeGptQuota
    };

    // Every tile, in the order their positions are stored in settings: metric tiles 0-7, Radar
    // tiles 8-12.
    internal static readonly MetricTileId[] AllOrder =
    {
        MetricTileId.Cpu, MetricTileId.Memory, MetricTileId.Disk, MetricTileId.Network,
        MetricTileId.Gpu, MetricTileId.Npu, MetricTileId.Power, MetricTileId.Guard,
        MetricTileId.CodexQuota, MetricTileId.ClaudeQuota, MetricTileId.DeepSeekQuota,
        MetricTileId.AntigravityGeminiQuota, MetricTileId.AntigravityClaudeGptQuota
    };

    internal static bool IsRadarTile(MetricTileId id)
    {
        return id == MetricTileId.CodexQuota ||
            id == MetricTileId.ClaudeQuota ||
            id == MetricTileId.DeepSeekQuota || IsAntigravityTile(id);
    }

    internal static bool IsAntigravityTile(MetricTileId id)
    {
        return id == MetricTileId.AntigravityGeminiQuota || id == MetricTileId.AntigravityClaudeGptQuota;
    }

    internal static bool IsClaudeTile(MetricTileId id)
    {
        return id == MetricTileId.ClaudeQuota;
    }

    internal static Color GetAccent(MetricTileId id)
    {
        switch (id)
        {
            case MetricTileId.Cpu: return DesignTokens.Colors.Accent;
            case MetricTileId.Memory: return DesignTokens.Colors.AccentAlt;
            case MetricTileId.Disk: return DesignTokens.Colors.Warning;
            case MetricTileId.Network: return DesignTokens.Colors.Success;
            case MetricTileId.Gpu: return DesignTokens.Colors.AccentSoft;
            case MetricTileId.Npu: return DesignTokens.Colors.TextMuted;
            case MetricTileId.Power: return DesignTokens.Colors.Success;
            // Radar: each quota tile carries its service colour.
            case MetricTileId.CodexQuota: return DesignTokens.Colors.Success;
            case MetricTileId.ClaudeQuota: return DesignTokens.Colors.Warning;
            case MetricTileId.DeepSeekQuota: return DesignTokens.Colors.Accent;
            case MetricTileId.AntigravityGeminiQuota: return Color.FromArgb(80, 195, 230);
            case MetricTileId.AntigravityClaudeGptQuota: return Color.FromArgb(190, 150, 245);
            default: return DesignTokens.Colors.AccentAlt;
        }
    }

    internal static string GetLabel(MetricTileId id)
    {
        switch (id)
        {
            case MetricTileId.Cpu: return "CPU";
            case MetricTileId.Memory: return "MEM";
            case MetricTileId.Disk: return "DISK";
            case MetricTileId.Network: return "NET";
            case MetricTileId.Gpu: return "GPU";
            case MetricTileId.Npu: return "NPU";
            case MetricTileId.Power: return "PWR";
            case MetricTileId.CodexQuota: return "CDX";
            case MetricTileId.ClaudeQuota: return "CLD";
            case MetricTileId.DeepSeekQuota: return "DS";
            case MetricTileId.AntigravityGeminiQuota: return "AG GEM";
            case MetricTileId.AntigravityClaudeGptQuota: return "AG C/G";
            default: return "守护";
        }
    }

    internal static List<MetricTileData> BuildTiles(MetricTileFeed feed)
    {
        List<MetricTileData> tiles = new List<MetricTileData>();
        for (int i = 0; i < Order.Length; i++)
        {
            tiles.Add(BuildTile(Order[i], feed));
        }

        return tiles;
    }

    internal static MetricTileData BuildTile(MetricTileId id, MetricTileFeed feed)
    {
        if (feed == null)
        {
            feed = new MetricTileFeed();
        }

        PerfSnapshot s = feed.Snapshot ?? new PerfSnapshot();
        MetricTileData tile = new MetricTileData
        {
            Id = id,
            Label = GetLabel(id),
            Accent = GetAccent(id)
        };
        tile.InnerAccent = Dimmed(tile.Accent);

        switch (id)
        {
            case MetricTileId.Cpu:
                tile.OuterPercent = s.CpuPercent;
                // Inner ring is the clock ratio, not a second load figure: at a glance it separates
                // "busy and boosting" from "busy but throttled", which the classic panel only told
                // you by reading two GHz numbers.
                tile.InnerPercent = s.CpuBaseFrequencyGhz > 0.0
                    ? Clamp(s.CpuFrequencyGhz / s.CpuBaseFrequencyGhz * 100.0, 0.0, 100.0)
                    : -1.0;
                tile.CenterValue = Round(s.CpuPercent);
                tile.AlertPercent = feed.AlertTestEnabled ? 100.0 : 0.0;
                tile.AlertIconVisible = feed.AlertTestEnabled;
                break;

            case MetricTileId.Memory:
                tile.OuterPercent = s.MemoryPercent;
                // The outer ring and centre keep the familiar physical-use reading. The inner ring
                // is the service-efficiency pressure index: available headroom and sustained
                // page-outs lead, while commit is only a late allocation-safety guard.
                tile.InnerPercent = Clamp(s.MemoryPressurePercent, 0.0, 100.0);
                tile.InnerAccent = GetMemoryPressureColor(s.MemoryPressureLevel);
                tile.CenterValue = Round(s.MemoryPercent);
                tile.AlertPercent = s.MemoryPressureLevel == MemoryPressureLevel.Critical ? 100.0 : 0.0;
                tile.AlertIconVisible = s.MemoryPressureLevel == MemoryPressureLevel.Critical;
                break;

            case MetricTileId.Disk:
                tile.OuterPercent = s.DiskPercent;
                tile.InnerPercent = s.DiskTotalGb > 0.0
                    ? Clamp(s.DiskUsedGb / s.DiskTotalGb * 100.0, 0.0, 100.0)
                    : -1.0;
                tile.CenterValue = Round(s.DiskPercent);
                tile.AlertPercent = s.DiskPercent;
                break;

            case MetricTileId.Network:
                {
                    tile.OuterPercent = -1.0;
                    tile.InnerPercent = -1.0;
                    tile.NetworkConnected = s.NetworkConnected;
                    SplitCompactRate(
                        s.NetworkConnected ? FormatCompactRate(s.NetworkReceivedBytesPerSecond) : "--",
                        out tile.NetworkDownValue,
                        out tile.NetworkDownUnit);
                    SplitCompactRate(
                        s.NetworkConnected ? FormatCompactRate(s.NetworkSentBytesPerSecond) : "--",
                        out tile.NetworkUpValue,
                        out tile.NetworkUpUnit);
                    tile.NetworkDownPulses = BuildNetworkPulseLevels(
                        feed.NetworkReceivedHistory,
                        ToKbps(s.NetworkReceivedBytesPerSecond),
                        s.NetworkConnected);
                    tile.NetworkUpPulses = BuildNetworkPulseLevels(
                        feed.NetworkSentHistory,
                        ToKbps(s.NetworkSentBytesPerSecond),
                        s.NetworkConnected);
                    tile.CenterValue = tile.NetworkDownValue + tile.NetworkDownUnit;
                    if (!s.NetworkConnected)
                    {
                        tile.AlertPercent = 100.0;
                    }

                    break;
                }

            case MetricTileId.Gpu:
                tile.OuterPercent = s.GpuPercent;
                tile.InnerPercent = Clamp(s.GpuMemoryPercent, 0.0, 100.0);
                tile.CenterValue = Round(s.GpuPercent);
                tile.AlertPercent = Math.Max(s.GpuPercent, s.GpuMemoryPercent);
                break;

            case MetricTileId.Npu:
                tile.OuterPercent = s.NpuPercent;
                tile.InnerPercent = Clamp(s.NpuMemoryPercent, 0.0, 100.0);
                tile.CenterValue = Round(s.NpuPercent);
                tile.AlertPercent = Math.Max(s.NpuPercent, s.NpuMemoryPercent);
                tile.AlertIconVisible = feed.NpuAlertIconActive;
                break;

            case MetricTileId.Power:
                {
                    PowerStripSnapshot p = feed.Power;
                    tile.BatteryDrainAlertActive = p != null && p.BatteryDrainAlertActive;
                    int battery = p != null && p.BatteryPercentKnown ? p.BatteryPercent : -1;
                    tile.OuterPercent = battery >= 0 ? battery : -1.0;
                    // Preserve the battery-capacity ring, but use the centre for the instantaneous
                    // battery-side charge/discharge rate (not adapter or whole-system power).
                    // The headless owner already exposes the legacy v1 BatteryStatus
                    // ChargeRate/DischargeRate reading, so the compact surface must consume the cached
                    // snapshot instead of starting a second WMI query from presentation code.
                    tile.InnerPercent = -1.0;
                    tile.CenterValue = p != null && p.WattsKnown
                        ? FormatCompactWatts(p.Watts)
                        : "--";
                    tile.CenterSuffix = "W";
                    if (p != null && p.Charging)
                    {
                        tile.Accent = DesignTokens.Colors.Success;
                        // The centre number is a battery-side rate with no sign, so charging and
                        // discharging render identically. Colour is the only channel left at 60 px:
                        // yellow while power flows in, neutral white while it flows out.
                        tile.CenterAccent = DesignTokens.Colors.Warning;
                    }
                    else if (battery >= 0 && battery <= 20)
                    {
                        tile.Accent = DesignTokens.Colors.DangerStrong;
                        tile.AlertPercent = 100.0;
                    }

                    break;
                }

            case MetricTileId.Guard:
                // No rings: four independent on/off states have no shared axis, so the tile shows a
                // 2x2 dot pad instead and the expanded window carries the timers.
                tile.Guards = feed.Guards ?? new List<MetricTileGuardEntry>();
                break;

            case MetricTileId.CodexQuota:
            case MetricTileId.ClaudeQuota:
                {
                    RadarTileSnapshot r = feed.GetRadar(id == MetricTileId.ClaudeQuota);
                    // Outer ring is the weekly balance, inner the 5-hour window — the same pairing
                    // the Radar rings use, so the tile reads as a compression of that window rather
                    // than a new metric. Both are REMAINING, so a full ring means "plenty left".
                    tile.OuterPercent = r.QuotaKnown ? Clamp(r.WeeklyPercent, 0.0, 100.0) : -1.0;
                    tile.InnerPercent = r.QuotaKnown && !r.FiveHourLimitAbsent
                        ? Clamp(r.FiveHourPercent, 0.0, 100.0)
                        : -1.0;
                    tile.CenterValue = r.QuotaKnown
                        ? Math.Round(Clamp(r.WeeklyPercent, 0.0, 100.0)).ToString("0", CultureInfo.InvariantCulture)
                        : "--";
                    // Running out is the alert, so the alert axis is inverted against the ring.
                    if (r.QuotaKnown && r.WeeklyPercent <= 10)
                    {
                        tile.AlertPercent = 100.0;
                    }

                    tile.EasterEggVisual = ResolveQuotaEasterEggVisual(
                        id,
                        feed.QuotaEasterEgg,
                        out tile.EasterEggSecondLine);

                    break;
                }

            case MetricTileId.AntigravityGeminiQuota:
            case MetricTileId.AntigravityClaudeGptQuota:
                {
                    AntigravityQuotaSnapshot a = feed.AntigravityQuota ?? new AntigravityQuotaSnapshot();
                    AntigravityQuotaPool pool = id == MetricTileId.AntigravityGeminiQuota ? a.Gemini : a.ClaudeGpt;
                    // A lighter tint preserves each pool identity without the low contrast
                    // of the shared dimmed secondary colour at compact tile sizes.
                    tile.InnerAccent = id == MetricTileId.AntigravityGeminiQuota
                        ? Color.FromArgb(151, 217, 235) : Color.FromArgb(200, 181, 236);
                    tile.OuterPercent = pool.Weekly.RemainingPercent ?? -1.0;
                    tile.InnerPercent = pool.FiveHour.RemainingPercent ?? -1.0;
                    tile.CenterValue = pool.Weekly.RemainingPercent.HasValue
                        ? Math.Round(pool.Weekly.RemainingPercent.Value).ToString("0", CultureInfo.InvariantCulture) : "--";
                    if ((pool.Weekly.RemainingPercent.HasValue && pool.Weekly.RemainingPercent.Value <= 10) ||
                        (pool.FiveHour.RemainingPercent.HasValue && pool.FiveHour.RemainingPercent.Value <= 10)) tile.AlertPercent = 100;
                    break;
                }

            case MetricTileId.DeepSeekQuota:
                {
                    DeepSeekBalanceSnapshot d = feed.GetDeepSeekBalance();
                    tile.InnerAccent = DesignTokens.Colors.Warning;
                    tile.OuterPercent = d.Known
                        ? (d.ReferenceBalance > 0.0001
                            ? Clamp(d.Balance / d.ReferenceBalance * 100.0, 0.0, 100.0)
                            : (d.Balance > 0.0 ? 100.0 : 0.0))
                        : -1.0;
                    tile.InnerPercent = d.Known && d.Last24HourUsageKnown
                        ? Clamp(d.Last24HourUsage / Math.Max(0.0001, d.Balance + d.Last24HourUsage) * 100.0, 0.0, 100.0)
                        : -1.0;
                    tile.CenterValue = d.Known ? FormatCompactBalance(d.Balance) : (d.RequestRunning ? "..." : "--");
                    if (d.Known && (!d.IsAvailable || d.Balance <= 0.0001))
                    {
                        tile.AlertPercent = 100.0;
                    }

                    break;
                }
        }

        return tile;
    }

    internal static bool IsQuotaEmpty(RadarTileSnapshot snapshot)
    {
        if (snapshot == null || !snapshot.QuotaKnown || snapshot.WeeklyPercent <= 0)
        {
            return true;
        }

        return !snapshot.FiveHourLimitAbsent && snapshot.FiveHourPercent <= 0;
    }

    internal static QuotaEasterEggVisual ResolveQuotaEasterEggVisual(
        MetricTileId id,
        QuotaEasterEggSnapshot snapshot,
        out string secondLine)
    {
        secondLine = string.Empty;
        if (snapshot == null || !snapshot.Enabled ||
            (id != MetricTileId.CodexQuota && id != MetricTileId.ClaudeQuota))
        {
            return QuotaEasterEggVisual.None;
        }

        if (snapshot.CodexEmpty && snapshot.ClaudeEmpty)
        {
            secondLine = "已经陨落...";
            return QuotaEasterEggVisual.FallenTogether;
        }

        bool currentEmpty = id == MetricTileId.CodexQuota ? snapshot.CodexEmpty : snapshot.ClaudeEmpty;
        if (!currentEmpty)
        {
            return QuotaEasterEggVisual.None;
        }

        secondLine = id == MetricTileId.CodexQuota
            ? "陨落...了吗？看向Claude"
            : "陨落...了吗？看向Codex";
        return QuotaEasterEggVisual.FallenLookElsewhere;
    }

    private static string FormatCompactBalance(double balance)
    {
        double value = Math.Max(0.0, balance);
        if (value >= 1000.0)
        {
            return (value / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + "K";
        }

        if (value >= 10.0)
        {
            return Math.Round(value, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);
        }

        return value.ToString("0.#", CultureInfo.InvariantCulture);
    }

    // The four guards, in the fixed order the tile's dot pad reads top-left, top-right,
    // bottom-left, bottom-right. Mirrors WidgetForm.BuildGuardBadges so both presentation modes
    // report the same state; kept here so the tile windows do not depend on WidgetForm internals.
    internal static List<MetricTileGuardEntry> BuildGuardEntries(GuardRuntime runtime, DateTime nowUtc)
    {
        List<MetricTileGuardEntry> entries = new List<MetricTileGuardEntry>();

        bool sleepOn = runtime != null && runtime.SleepGuardEnabled;
        entries.Add(new MetricTileGuardEntry
        {
            Label = "防睡眠",
            Description = "阻止系统进入睡眠",
            Active = sleepOn,
            Detail = sleepOn ? "已持续 " + FormatSpan(runtime.GetSleepGuardElapsed(nowUtc)) : "未启用",
            Accent = DesignTokens.Colors.Accent
        });

        bool displayOn = runtime != null && runtime.DisplayGuardActive;
        entries.Add(new MetricTileGuardEntry
        {
            Label = "防息屏",
            Description = "阻止显示器关闭",
            Active = displayOn,
            Detail = displayOn ? "剩余 " + FormatSpan(runtime.DisplayGuardUntilUtc - nowUtc) : "未启用",
            Accent = DesignTokens.Colors.Warning
        });

        bool careOn = runtime != null && runtime.BatteryCarePauseActive;
        entries.Add(new MetricTileGuardEntry
        {
            Label = "养护暂停",
            Description = "电池养护充电暂停",
            Active = careOn,
            Detail = careOn ? "剩余 " + FormatSpan(runtime.BatteryCarePauseUntilUtc - nowUtc) : "未启用",
            Accent = DesignTokens.Colors.AccentAlt
        });

        // Offline is the noteworthy state, matching the classic strip: the dot lights up when the
        // link is down rather than when it is healthy.
        bool offline = runtime != null && !runtime.Online;
        entries.Add(new MetricTileGuardEntry
        {
            Label = offline ? "离线" : "在线",
            Description = "网络与服务在线",
            Active = offline,
            Detail = offline ? "已离线 " + FormatSpan(nowUtc - runtime.OfflineSinceUtc) : "正常",
            Accent = offline ? DesignTokens.Colors.DangerStrong : DesignTokens.Colors.Success
        });

        return entries;
    }

    internal static string FormatSpan(TimeSpan value)
    {
        if (value < TimeSpan.Zero)
        {
            value = TimeSpan.Zero;
        }

        int totalMinutes = (int)value.TotalMinutes;
        int hours = totalMinutes / 60;
        int minutes = totalMinutes % 60;
        return hours > 0
            ? hours.ToString(CultureInfo.InvariantCulture) + "h" + minutes.ToString("00", CultureInfo.InvariantCulture)
            : minutes.ToString(CultureInfo.InvariantCulture) + "m";
    }

    // Compact enough for a 60x60 tile centre: "58K" rather than "58 Kbps". The expanded window
    // carries the full unit string.
    internal static string FormatCompactRate(double bytesPerSecond)
    {
        double kbps = ToKbps(bytesPerSecond);
        if (kbps < 1.0)
        {
            return "0";
        }

        if (kbps < 1000.0)
        {
            return Math.Round(kbps).ToString("0", CultureInfo.InvariantCulture) + "K";
        }

        double mbps = kbps / 1000.0;
        if (mbps < 1000.0)
        {
            return mbps < 10.0
                ? mbps.ToString("0.0", CultureInfo.InvariantCulture) + "M"
                : Math.Round(mbps).ToString("0", CultureInfo.InvariantCulture) + "M";
        }

        double gbps = mbps / 1000.0;
        return gbps < 10.0
            ? gbps.ToString("0.0", CultureInfo.InvariantCulture) + "G"
            : Math.Round(gbps).ToString("0", CultureInfo.InvariantCulture) + "G";
    }

    // Matches the legacy v1 power presentation precision while leaving the unit to the compact
    // renderer, which places a deliberately smaller W beneath the number.
    internal static string FormatCompactWatts(double watts)
    {
        if (double.IsNaN(watts) || double.IsInfinity(watts) || watts < 0.0)
        {
            return "--";
        }

        return watts >= 100.0
            ? watts.ToString("0", CultureInfo.InvariantCulture)
            : watts.ToString("0.0", CultureInfo.InvariantCulture);
    }

    internal static double ToKbps(double bytesPerSecond)
    {
        return Math.Max(0.0, bytesPerSecond) * 8.0 / 1000.0;
    }

    private static void SplitCompactRate(string compact, out string value, out string unit)
    {
        compact = compact ?? string.Empty;
        if (compact == "0")
        {
            value = compact;
            unit = "K";
            return;
        }

        if (compact.Length > 0)
        {
            char suffix = compact[compact.Length - 1];
            if (suffix == 'K' || suffix == 'M' || suffix == 'G')
            {
                value = compact.Substring(0, compact.Length - 1);
                unit = suffix.ToString();
                return;
            }
        }

        value = compact;
        unit = string.Empty;
    }

    internal static int[] BuildNetworkPulseLevels(List<double> history, double currentKbps, bool connected)
    {
        const int pulseCount = 5;
        int[] levels = new int[pulseCount];
        if (!connected)
        {
            for (int i = 0; i < levels.Length; i++)
            {
                levels[i] = 1;
            }

            return levels;
        }

        double[] samples = new double[pulseCount];
        int available = history == null ? 0 : Math.Min(pulseCount, history.Count);
        int padding = pulseCount - available;
        double peak = Math.Max(0.0, currentKbps);
        for (int i = 0; i < available; i++)
        {
            double sample = Math.Max(0.0, history[history.Count - available + i]);
            samples[padding + i] = sample;
            peak = Math.Max(peak, sample);
        }

        if (available == 0)
        {
            samples[pulseCount - 1] = Math.Max(0.0, currentKbps);
        }

        // Each lane uses its own five-sample peak because these bars communicate recent rhythm, not
        // a percentage of link capacity or a comparison between upload and download magnitudes.
        for (int i = 0; i < pulseCount; i++)
        {
            levels[i] = peak <= 0.0
                ? 1
                : 1 + (int)Math.Round(Clamp(samples[i] / peak, 0.0, 1.0) * 8.0);
        }

        return levels;
    }

    private static string Round(double percent)
    {
        return Math.Round(Clamp(percent, 0.0, 100.0)).ToString("0", CultureInfo.InvariantCulture);
    }

    private static Color Dimmed(Color color)
    {
        return Color.FromArgb(
            color.A,
            (int)(color.R * 0.62),
            (int)(color.G * 0.62),
            (int)(color.B * 0.62));
    }

    internal static Color GetMemoryPressureColor(MemoryPressureLevel level)
    {
        switch (level)
        {
            case MemoryPressureLevel.Warning: return DesignTokens.Colors.Warning;
            case MemoryPressureLevel.Critical: return DesignTokens.Colors.DangerStrong;
            default: return DesignTokens.Colors.Success;
        }
    }

    internal static string GetMemoryPressureLabel(MemoryPressureLevel level)
    {
        switch (level)
        {
            case MemoryPressureLevel.Warning: return "有压力";
            case MemoryPressureLevel.Critical: return "严重";
            default: return "正常";
        }
    }

    internal static double Clamp(double value, double min, double max)
    {
        if (double.IsNaN(value))
        {
            return min;
        }

        return value < min ? min : (value > max ? max : value);
    }

    internal static void RunSelfTest()
    {
        MetricTileFeed feed = new MetricTileFeed();
        feed.Snapshot.CpuPercent = 32.0;
        feed.Snapshot.CpuFrequencyGhz = 4.15;
        feed.Snapshot.CpuBaseFrequencyGhz = 4.45;
        feed.Snapshot.MemoryPercent = 63.0;
        feed.Snapshot.MemoryTotalGb = 47.6;
        feed.Snapshot.MemoryPressurePercent = 8.0;
        feed.Snapshot.MemoryPressureLevel = MemoryPressureLevel.Normal;
        feed.Snapshot.GpuMemoryUsedGb = 1.3;
        feed.Snapshot.NpuMemoryUsedGb = 0.7;
        feed.Snapshot.NetworkConnected = true;
        feed.Snapshot.NetworkReceivedBytesPerSecond = 58.0 * 1000.0 / 8.0;
        feed.Snapshot.NetworkSentBytesPerSecond = 17.0 * 1000.0 / 8.0;
        feed.NetworkReceivedHistory = new List<double> { 12.0, 38.0, 22.0, 58.0, 49.0 };
        feed.NetworkSentHistory = new List<double> { 4.0, 8.0, 6.0, 17.0, 13.0 };
        feed.Power = new PowerStripSnapshot
        {
            BatteryPercentKnown = true,
            BatteryPercent = 79,
            WattsKnown = true,
            Watts = 12.4
        };
        feed.Guards = BuildGuardEntries(null, DateTime.UtcNow);

        List<MetricTileData> tiles = BuildTiles(feed);
        if (tiles.Count != TileCount)
        {
            throw new InvalidOperationException("Metric tile column must build exactly " + TileCount + " tiles.");
        }

        MetricTileData cpu = tiles[0];
        if (cpu.Id != MetricTileId.Cpu || cpu.CenterValue != "32")
        {
            throw new InvalidOperationException("CPU tile centre value did not round the sampled percentage.");
        }

        if (Math.Abs(cpu.InnerPercent - (4.15 / 4.45 * 100.0)) > 0.01)
        {
            throw new InvalidOperationException("CPU tile inner ring must carry the clock ratio.");
        }

        MetricTileData memory = tiles[1];
        if (Math.Abs(memory.InnerPercent - 8.0) > 0.01 ||
            memory.InnerAccent != DesignTokens.Colors.Success ||
            memory.AlertPercent > 0.0)
        {
            throw new InvalidOperationException("Memory tile inner ring must carry normal pressure without alerting.");
        }

        feed.Snapshot.MemoryPressurePercent = 58.0;
        feed.Snapshot.MemoryPressureLevel = MemoryPressureLevel.Warning;
        memory = BuildTile(MetricTileId.Memory, feed);
        if (memory.InnerAccent != DesignTokens.Colors.Warning || memory.AlertPercent > 0.0 || memory.AlertIconVisible)
        {
            throw new InvalidOperationException("Warning memory pressure must use yellow without the critical alert treatment.");
        }

        feed.Snapshot.MemoryPressurePercent = 88.0;
        feed.Snapshot.MemoryPressureLevel = MemoryPressureLevel.Critical;
        memory = BuildTile(MetricTileId.Memory, feed);
        if (memory.InnerAccent != DesignTokens.Colors.DangerStrong ||
            memory.AlertPercent < 80.0 ||
            !memory.AlertIconVisible)
        {
            throw new InvalidOperationException("Critical memory pressure must drive the red inner ring and tile alert.");
        }

        MetricTileData network = tiles[3];
        if (network.OuterPercent >= 0.0 ||
            network.InnerPercent >= 0.0 ||
            network.NetworkDownValue != "58" ||
            network.NetworkDownUnit != "K" ||
            network.NetworkUpValue != "17" ||
            network.NetworkUpUnit != "K")
        {
            throw new InvalidOperationException(
                "Network tile must suppress rings and split both compact rates into directional lanes.");
        }

        // The lane number is coloured by magnitude so a three-orders jump is visible without reading
        // the one-letter suffix. The three colours must stay distinct from each other; collapsing any
        // two would silently remove the distinction the colouring exists for.
        // PWR centre watts: the battery-side rate is unsigned, so charge and discharge print the
        // same digits. Colour is the only thing separating them on a 60 px tile.
        MetricTileFeed powerFeed = new MetricTileFeed();
        powerFeed.Power = new PowerStripSnapshot { WattsKnown = true, Watts = 21.5, BatteryPercentKnown = true, BatteryPercent = 40 };
        powerFeed.Power.Charging = true;
        MetricTileData chargingTile = BuildTile(MetricTileId.Power, powerFeed);
        powerFeed.Power.Charging = false;
        MetricTileData dischargingTile = BuildTile(MetricTileId.Power, powerFeed);
        if (chargingTile.CenterAccent != DesignTokens.Colors.Warning ||
            !dischargingTile.CenterAccent.IsEmpty ||
            chargingTile.CenterAccent == dischargingTile.CenterAccent)
        {
            throw new InvalidOperationException(
                "PWR centre watts must be yellow while charging and neutral while discharging.");
        }

        powerFeed.Power.BatteryDrainAlertActive = true;
        if (!BuildTile(MetricTileId.Power, powerFeed).BatteryDrainAlertActive ||
            BuildTile(MetricTileId.Cpu, powerFeed).BatteryDrainAlertActive)
        {
            throw new InvalidOperationException("The battery drain alert must only reach the PWR tile.");
        }

        Color kiloColor = MetricTileForm.ResolveNetworkRateValueColor("K");
        Color megaColor = MetricTileForm.ResolveNetworkRateValueColor("M");
        Color gigaColor = MetricTileForm.ResolveNetworkRateValueColor("G");
        if (kiloColor != DesignTokens.Colors.TextStrong ||
            megaColor != DesignTokens.Colors.Warning ||
            gigaColor != DesignTokens.Colors.AccentAlt ||
            kiloColor == megaColor ||
            megaColor == gigaColor ||
            kiloColor == gigaColor)
        {
            throw new InvalidOperationException(
                "Network rate value colour must map K/M/G to distinct white/yellow/purple tokens.");
        }

        // A disconnected lane carries no unit and must fall back to the neutral reading colour
        // rather than inheriting whichever magnitude was shown last.
        if (MetricTileForm.ResolveNetworkRateValueColor(string.Empty) != DesignTokens.Colors.TextStrong ||
            MetricTileForm.ResolveNetworkRateValueColor(null) != DesignTokens.Colors.TextStrong)
        {
            throw new InvalidOperationException(
                "Network rate value colour must fall back to the neutral colour when no unit is known.");
        }

        if (network.NetworkDownPulses == null ||
            network.NetworkUpPulses == null ||
            network.NetworkDownPulses.Length != 5 ||
            network.NetworkUpPulses.Length != 5 ||
            network.NetworkDownPulses[3] != 9 ||
            network.NetworkUpPulses[3] != 9)
        {
            throw new InvalidOperationException(
                "Network tile must derive five recent pulse levels independently for each direction.");
        }

        feed.Snapshot.NetworkConnected = false;
        network = BuildTile(MetricTileId.Network, feed);
        if (network.NetworkConnected ||
            network.NetworkDownValue != "--" ||
            network.NetworkUpValue != "--" ||
            network.AlertPercent < 80.0)
        {
            throw new InvalidOperationException("Disconnected Network tile must show unavailable lanes and alert treatment.");
        }

        MetricTileData power = tiles[6];
        if (power.Id != MetricTileId.Power ||
            Math.Abs(power.OuterPercent - 79.0) > 0.01 ||
            power.InnerPercent >= 0.0 ||
            power.CenterValue != "12.4" ||
            power.CenterSuffix != "W")
        {
            throw new InvalidOperationException(
                "Power tile must preserve the battery ring while showing cached watts with a separate W suffix.");
        }

        feed.Power.WattsKnown = false;
        power = BuildTile(MetricTileId.Power, feed);
        if (power.CenterValue != "--" || power.CenterSuffix != "W")
        {
            throw new InvalidOperationException("Power tile must keep the W unit visible when the watts reading is unavailable.");
        }

        MetricTileData guard = tiles[7];
        if (guard.Id != MetricTileId.Guard || guard.Guards == null || guard.Guards.Count != 4)
        {
            throw new InvalidOperationException("Guard tile must carry exactly four guard entries.");
        }

        if (guard.OuterPercent >= 0.0 || guard.InnerPercent >= 0.0)
        {
            throw new InvalidOperationException("Guard tile must suppress both rings in favour of its dot pad.");
        }

        RadarTileSnapshot emptyCodex = RadarTileSnapshot.CreateEmpty(CodexRadarSoftwareMode.Codex);
        RadarTileSnapshot emptyClaude = RadarTileSnapshot.CreateEmpty(CodexRadarSoftwareMode.Claude);
        emptyCodex.QuotaKnown = true;
        emptyClaude.QuotaKnown = true;
        RadarTileSnapshot aliveCodex = RadarTileSnapshot.CreateEmpty(CodexRadarSoftwareMode.Codex);
        aliveCodex.QuotaKnown = true;
        aliveCodex.WeeklyPercent = 50;
        aliveCodex.FiveHourPercent = 50;
        RadarTileSnapshot aliveClaude = RadarTileSnapshot.CreateEmpty(CodexRadarSoftwareMode.Claude);
        aliveClaude.QuotaKnown = true;
        aliveClaude.WeeklyPercent = 50;
        aliveClaude.FiveHourPercent = 50;
        QuotaEasterEggTracker tracker = new QuotaEasterEggTracker();
        QuotaEasterEggSnapshot fallen = tracker.Update(true, emptyCodex, aliveClaude);
        string secondLine;
        if (ResolveQuotaEasterEggVisual(MetricTileId.CodexQuota, fallen, out secondLine) !=
                QuotaEasterEggVisual.FallenLookElsewhere ||
            secondLine.IndexOf("Claude", StringComparison.Ordinal) < 0)
        {
            throw new InvalidOperationException("Single-family quota easter-egg state failed.");
        }

        tracker.Update(true, aliveCodex, aliveClaude);
        if (!tracker.TryConsumeRevival(MetricTileId.CodexQuota) ||
            tracker.TryConsumeRevival(MetricTileId.CodexQuota))
        {
            throw new InvalidOperationException("Quota revival must be consumed exactly once.");
        }

        QuotaEasterEggSnapshot bothFallen = tracker.Update(true, emptyCodex, emptyClaude);
        if (ResolveQuotaEasterEggVisual(MetricTileId.ClaudeQuota, bothFallen, out secondLine) !=
                QuotaEasterEggVisual.FallenTogether ||
            !string.Equals(secondLine, "已经陨落...", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Dual-family quota easter-egg state failed.");
        }

        DeepSeekBalanceSnapshot deepSeek = DeepSeekBalanceSnapshot.CreateEmpty();
        deepSeek.ApiKeyConfigured = true;
        deepSeek.Known = true;
        deepSeek.IsAvailable = true;
        deepSeek.Balance = 88.5;
        deepSeek.ReferenceBalance = 100.0;
        deepSeek.Last24HourUsageKnown = true;
        deepSeek.Last24HourUsage = 11.5;
        feed.DeepSeekBalance = deepSeek;
        MetricTileData deepSeekTile = BuildTile(MetricTileId.DeepSeekQuota, feed);
        if (deepSeekTile.CenterValue != "89" || Math.Abs(deepSeekTile.OuterPercent - 88.5) > 0.01)
        {
            throw new InvalidOperationException("DeepSeek tile balance mapping failed.");
        }

        if (AllTileCount != 13 || AllOrder.Length != 13)
        {
            throw new InvalidOperationException("Metric tile topology must contain thirteen tiles.");
        }

        Console.WriteLine("Metric tile model: PASS 13-tile topology, quota easter egg, DeepSeek balance, memory and guard mapping");
    }
}
