using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

// Test-only render harness for --render-tilecolumn. Paints the thirteen tiles (normal and hovered
// states) and every one of the thirteen expanded panels to PNGs so the layout can be reviewed
// without running the app: none of these windows is reachable from the Start menu and the panel only
// exists while the cursor is on its tile.
//
// The tiles are separate windows now, so the "column" image is composited here from the thirteen tile
// bitmaps at their auto-column offsets — that is what the default placement actually looks like.
internal sealed partial class MetricTileForm
{
    internal static void RenderSamples(string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        MetricTileFeed feed = BuildSampleFeed();

        WidgetSettings settings = WidgetSettings.CreateDefaults();
        settings.Normalize();

        RenderColumn(outputDir, settings, feed, "tilecolumn.png", -1, BurnInVisualLevel.Normal, false);
        RenderColumn(outputDir, settings, feed, "tilecolumn-hover.png", 0, BurnInVisualLevel.Normal, false);
        RenderColumn(outputDir, settings, feed, "tilecolumn-burnin-level1.png", -1, BurnInVisualLevel.LevelOne, false);
        RenderColumn(outputDir, settings, feed, "tilecolumn-burnin-level1-hover.png", 0, BurnInVisualLevel.LevelOne, true);
        RenderColumn(outputDir, settings, feed, "tilecolumn-burnin-level2.png", -1, BurnInVisualLevel.LevelTwo, false);
        RenderColumn(outputDir, settings, feed, "tilecolumn-burnin-level2-hover.png", 0, BurnInVisualLevel.LevelTwo, true);

        WidgetSettings large = WidgetSettings.CreateDefaults();
        large.MainWidgetTileLargeModeEnabled = true;
        large.Normalize();
        RenderColumn(outputDir, large, feed, "tilecolumn-large.png", -1, BurnInVisualLevel.Normal, false);

        for (int i = 0; i < MetricTileModel.AllOrder.Length; i++)
        {
            MetricTileId id = MetricTileModel.AllOrder[i];
            using (MetricTileExpandForm panel = new MetricTileExpandForm(settings))
            {
                panel.MaximumSize = new Size(4000, 4000);
                panel.Size = panel.GetDesiredSize();
                panel.PrepareForRenderSample(id, feed);
                using (Bitmap bitmap = new Bitmap(panel.Width, panel.Height, PixelFormat.Format32bppPArgb))
                using (Graphics g = Graphics.FromImage(bitmap))
                {
                    g.Clear(DesignTokens.Colors.AppBackground);
                    panel.DrawPanel(g);
                    string path = Path.Combine(outputDir, "tileexpand-" + id.ToString().ToLowerInvariant() + ".png");
                    bitmap.Save(path, ImageFormat.Png);
                    Console.WriteLine(id + " -> " + path + " (" + panel.Width + "x" + panel.Height + ")");
                }

                if (id == MetricTileId.Cpu ||
                    id == MetricTileId.Power ||
                    id == MetricTileId.CodexQuota ||
                    id == MetricTileId.ClaudeQuota || MetricTileModel.IsAntigravityTile(id))
                {
                    panel.SetBurnInVisualState(BurnInVisualLevel.LevelTwo, false);
                    using (Bitmap bitmap = new Bitmap(panel.Width, panel.Height, PixelFormat.Format32bppPArgb))
                    using (Graphics g = Graphics.FromImage(bitmap))
                    {
                        g.Clear(DesignTokens.Colors.AppBackground);
                        panel.DrawPanel(g);
                        BurnInProtection.ApplyLuminance(bitmap, BurnInProtection.LevelOneLuminancePercent);
                        string idName = id.ToString().ToLowerInvariant();
                        string path = Path.Combine(outputDir, "tileexpand-" + idName + "-burnin-level2.png");
                        bitmap.Save(path, ImageFormat.Png);
                        Console.WriteLine(id + " level two -> " + path + " (" + panel.Width + "x" + panel.Height + ")");
                    }
                }
            }
        }

        RenderExpandedSample(outputDir, large, feed, MetricTileId.AntigravityGeminiQuota, false, "tileexpand-antigravity-large.png");
        feed.AntigravityQuota = new AntigravityQuotaSnapshot();
        RenderExpandedSample(outputDir, settings, feed, MetricTileId.AntigravityGeminiQuota, false, "tileexpand-antigravity-unknown.png");
        feed.AntigravityQuota = AntigravityQuotaSelfTest.Sample();
        feed.AntigravityQuota.ClaudeGpt.FiveHour.RemainingPercent = 0;
        feed.AntigravityQuota.ClaudeGpt.Weekly.RemainingPercent = 0;
        RenderExpandedSample(outputDir, settings, feed, MetricTileId.AntigravityClaudeGptQuota, false, "tileexpand-antigravity-zero.png");
        RenderQuotaEasterEggSamples(outputDir, settings, feed);
        RenderPowerCareSamples(outputDir, settings);
    }

    private static void RenderPowerCareSamples(string outputDir, WidgetSettings settings)
    {
        MetricTileFeed feed = BuildSampleFeed();
        feed.Power.Charging = true;
        feed.Power.PluggedIn = true;
        feed.Power.BatteryPercent = 70;
        feed.PowerDay.BatteryEtaTargetPercent = 80;
        feed.PowerDay.BatteryEtaMinutes = 25;
        RenderExpandedSample(outputDir, settings, feed, MetricTileId.Power, false, "tileexpand-power-protected.png");
        feed.Power.BatteryCarePauseActive = true;
        feed.Power.BatteryCarePauseUntilUtc = DateTime.UtcNow.AddHours(23).AddMinutes(42);
        feed.PowerDay.BatteryEtaTargetPercent = 100;
        feed.PowerDay.BatteryEtaMinutes = 75;
        RenderExpandedSample(outputDir, settings, feed, MetricTileId.Power, false, "tileexpand-power-paused.png");
        WidgetSettings large = settings.Clone();
        large.MainWidgetTileLargeModeEnabled = true;
        large.Normalize();
        RenderExpandedSample(outputDir, large, feed, MetricTileId.Power, false, "tileexpand-power-paused-large.png");
        feed.Power.BatteryPercent = 80;
        feed.Power.Charging = false;
        feed.Power.BatteryCarePauseActive = false;
        feed.Power.BatteryCarePauseUntilUtc = DateTime.MinValue;
        RenderExpandedSample(outputDir, settings, feed, MetricTileId.Power, false, "tileexpand-power-ceiling.png");

        // The first minutes after plugging in, before the charging run has produced one whole
        // accepted percent of rise. This state had no reference image, which is how a caption that
        // never rendered its own qualifier went unnoticed.
        feed.Power.BatteryPercent = 27;
        feed.Power.Charging = true;
        feed.Power.PluggedIn = true;
        feed.PowerDay.BatteryEtaKnown = false;
        feed.PowerDay.BatteryEtaMinutes = 0;
        feed.PowerDay.BatteryEtaTargetPercent = 0;
        RenderExpandedSample(outputDir, settings, feed, MetricTileId.Power, false, "tileexpand-power-measuring.png");

        // Plugged in below the ceiling but not taking charge.
        feed.Power.Charging = false;
        RenderExpandedSample(outputDir, settings, feed, MetricTileId.Power, false, "tileexpand-power-idle-ac.png");

        // The 24h watts peak can sit anywhere on the curve. In real use it landed on the far left,
        // under the floating "PWR" header, and its badge was painted straight over the label; the
        // other two positions put it under the headline value and under the right-hand conclusion.
        feed.Power.BatteryPercent = 79;
        feed.Power.Watts = 0.0;
        RenderPowerPeakSample(outputDir, settings, feed, 0.03, "tileexpand-power-peak-left.png");
        RenderPowerPeakSample(outputDir, settings, feed, 0.22, "tileexpand-power-peak-header.png");
        RenderPowerPeakSample(outputDir, settings, feed, 0.97, "tileexpand-power-peak-right.png");
        WidgetSettings largePeak = settings.Clone();
        largePeak.MainWidgetTileLargeModeEnabled = true;
        largePeak.Normalize();
        RenderPowerPeakSample(outputDir, largePeak, feed, 0.03, "tileexpand-power-peak-left-large.png");
    }

    private static void RenderPowerPeakSample(
        string outputDir,
        WidgetSettings settings,
        MetricTileFeed feed,
        double peakRatio,
        string fileName)
    {
        feed.PowerDay = CreatePeakPowerDayForSelfTest(peakRatio);
        RenderExpandedSample(outputDir, settings, feed, MetricTileId.Power, false, fileName);
    }

    // The same fixed figures the PNG harness draws, shared with the expanded-panel text-collision
    // self-test so the test and the reviewed images describe one picture.
    internal static MetricTileFeed CreateSampleFeedForSelfTest()
    {
        return BuildSampleFeed();
    }

    // Mostly idle watts with one isolated spike at peakRatio along the 24h window, and a flat battery
    // line near the current percent: the shape of a plugged-in laptop that briefly worked hard.
    internal static SystemDayBoardSnapshot CreatePeakPowerDayForSelfTest(double peakRatio)
    {
        SystemDayBoardSnapshot day = BuildSamplePowerDay();
        int count = day.Points.Count;
        int peakIndex = Math.Max(0, Math.Min(count - 1, (int)Math.Round(peakRatio * (count - 1))));
        for (int i = 0; i < count; i++)
        {
            SystemDayBoardPoint point = day.Points[i];
            point.BatteryPercent = 79 + (i % 7 == 0 ? 1 : 0);
            point.Watts = i == peakIndex ? 30.4 : (Math.Abs(i - peakIndex) == 1 ? 14.0 : 1.5 + (i % 5) * 0.4);
        }

        return day;
    }

    private static void RenderColumn(
        string outputDir,
        WidgetSettings settings,
        MetricTileFeed feed,
        string fileName,
        int hoveredIndex,
        BurnInVisualLevel burnInVisualLevel,
        bool restoreRightGroupBrightness)
    {
        int px = settings.MainWidgetTileLargeModeEnabled ? TileLargePixels : TileCompactPixels;
        int gapCount = MetricTileModel.AllTileCount - 1;
        int distributedWhitespace;
        if (settings.RightTileAutoArrangeEnabled)
        {
            Rectangle workArea = settings.GetWorkAreaForModule(WidgetSettings.ModuleMain);
            distributedWhitespace = EdgeColumnSpacing.ResolveDistributedWhitespacePixels(
                settings.RightTileButtonGapPixels,
                workArea.Height - px * MetricTileModel.AllTileCount);
        }
        else
        {
            distributedWhitespace = GetTileGapPixels(settings) * gapCount;
        }

        int height = px * MetricTileModel.AllTileCount + distributedWhitespace;

        using (Bitmap bitmap = new Bitmap(px, height, PixelFormat.Format32bppPArgb))
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.Clear(DesignTokens.Colors.AppBackground);
            int top = 0;
            for (int i = 0; i < MetricTileModel.AllTileCount; i++)
            {
                using (MetricTileForm tile = new MetricTileForm(settings, i))
                {
                    tile.MaximumSize = new Size(4000, 4000);
                    tile.Size = tile.GetDesiredSize();
                    tile.UpdateFeedForRenderSample(feed);
                    tile.SetHoveredForRenderSample(i == hoveredIndex);
                    tile.SetBurnInVisualStateForRenderSample(burnInVisualLevel, restoreRightGroupBrightness);
                    using (Bitmap one = new Bitmap(px, px, PixelFormat.Format32bppPArgb))
                    using (Graphics tg = Graphics.FromImage(one))
                    {
                        tg.Clear(Color.Transparent);
                        tile.DrawTileContent(tg);
                        if (burnInVisualLevel != BurnInVisualLevel.Normal && !restoreRightGroupBrightness)
                        {
                            BurnInProtection.ApplyLuminance(one, BurnInProtection.LevelOneLuminancePercent);
                        }

                        g.DrawImage(one, 0, top);
                    }
                }

                top += px;
                if (i < MetricTileModel.AllTileCount - 1)
                {
                    top += EdgeColumnSpacing.ResolveGapAfterIndex(distributedWhitespace, i, gapCount);
                }
            }

            string path = Path.Combine(outputDir, fileName);
            bitmap.Save(path, ImageFormat.Png);
            Console.WriteLine(fileName + " -> " + path + " (" + px + "x" + height + ")");
        }
    }

    // Same figures the design proposal used, so the rendered PNGs can be compared against it
    // directly. Deliberately fixed rather than sampled: a harness that reads live hardware produces
    // a different picture on every run.
    private static MetricTileFeed BuildSampleFeed()
    {
        MetricTileFeed feed = new MetricTileFeed();
        feed.AntigravityQuota = AntigravityQuotaSelfTest.Sample();
        PerfSnapshot s = feed.Snapshot;
        s.CpuName = "Snapdragon(R) X2 Elite Extreme - X2E94100";
        s.CpuPercent = 32.0;
        s.CpuFrequencyGhz = 4.15;
        s.CpuBaseFrequencyGhz = 4.45;
        s.CpuCorePercents = new double[] { 34, 12, 88, 21, 45, 9, 62, 17, 28, 71, 15, 39, 8, 52, 24, 11, 100, 19 };
        s.MemoryManufacturer = "SAMSUNG";
        s.MemorySpeedMtps = 9523;
        s.MemoryUsedGb = 30.2;
        s.MemoryTotalGb = 47.6;
        s.MemoryPercent = 63.0;
        s.MemoryAvailableGb = 17.4;
        s.MemoryCommittedGb = 46.7;
        s.MemoryCommitLimitGb = 55.7;
        s.MemoryCommitPercent = 83.8;
        s.MemoryPageOutMegabytesPerSecond = 0.0;
        s.MemoryPressurePercent = 8.0;
        s.MemoryPressureLevel = MemoryPressureLevel.Normal;
        s.MemoryHardwareReservedGb = 3.8;
        s.MemoryHardwareReservedPercent = 8.0;
        s.PageFileUsedGb = 0.09;
        s.PageFileTotalGb = 3.0;
        s.DiskVolumeLabel = "C/D";
        s.DiskUsedGb = 283.0;
        s.DiskTotalGb = 954.0;
        s.DiskPercent = 29.7;
        s.DiskWriteBytesPerSecond = 5.0 * 1000.0 * 1000.0 / 8.0;
        s.DiskReadBytesPerSecond = 1.0 * 1000.0 / 8.0;
        s.NetworkConnected = true;
        s.NetworkIsWifi = true;
        s.NetworkName = "SSID-9A9449";
        s.NetworkSentBytesPerSecond = 17.0 * 1000.0 / 8.0;
        s.NetworkReceivedBytesPerSecond = 58.0 * 1000.0 / 8.0;
        s.NetworkRssiKnown = true;
        s.NetworkRssiDbm = -39;
        s.GpuName = "Qualcomm(R) Adreno(TM) X2-90 GPU";
        s.GpuPercent = 11.0;
        s.GpuMemoryUsedGb = 1.3;
        s.GpuMemoryTotalGb = 47.6;
        s.GpuMemoryPercent = 2.7;
        s.NpuName = "Snapdragon(R) X2 Elite Extreme NPU";
        s.NpuPercent = 0.0;
        s.NpuMemoryUsedGb = 0.7;
        s.NpuMemoryTotalGb = 47.6;
        s.NpuMemoryPercent = 1.5;

        feed.CpuHistory = Hist(18, 24, 46, 38, 52, 61, 44, 33, 29, 41, 55, 48, 36, 30, 44, 58, 51, 39, 33, 32);
        feed.MemoryHistory = Hist(58, 59, 61, 60, 62, 63, 63, 62, 64, 63, 63, 63, 62, 63, 64, 63, 63, 62, 63, 63);
        feed.MemoryHardwareReservedHistory = Hist(7.8, 7.9, 7.8, 7.7, 8.0, 7.9, 7.9, 8.0, 8.1, 8.0, 7.9, 8.0, 8.0, 8.1, 8.0, 7.9, 8.0, 8.0, 8.1, 8.0);
        feed.MemoryPressureHistory = BuildMemoryPressureHistory();
        feed.DiskWriteHistory = Hist(200, 4400, 1200, 500, 6100, 8800, 2300, 900, 400, 3100, 1700, 700, 2600, 1200, 900, 3300, 2100, 800, 1100, 5000);
        feed.DiskReadHistory = Hist(5, 10, 5, 5, 20, 30, 10, 5, 5, 10, 5, 5, 10, 5, 5, 10, 5, 5, 5, 1);
        feed.NetworkReceivedHistory = Hist(12, 38, 91, 64, 22, 15, 47, 83, 55, 28, 19, 36, 42, 58, 49, 61, 44, 37, 52, 58);
        feed.NetworkSentHistory = Hist(4, 8, 22, 15, 6, 3, 11, 25, 14, 7, 5, 9, 12, 17, 13, 19, 11, 8, 14, 17);
        feed.GpuHistory = Hist(6, 9, 14, 11, 22, 18, 13, 9, 7, 16, 12, 11, 10, 13, 12, 15, 11, 9, 12, 11);
        feed.GpuMemoryHistory = Hist(2.7, 2.7, 2.8, 2.7, 2.9, 2.8, 2.7, 2.7, 2.6, 2.8, 2.7, 2.7, 2.7, 2.8, 2.7, 2.7, 2.7, 2.6, 2.7, 2.7);
        feed.NpuHistory = Hist(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        feed.NpuMemoryHistory = Hist(1.5, 1.5, 1.5, 1.5, 1.5, 1.5, 1.5, 1.5, 1.5, 1.5, 1.5, 1.5, 1.5, 1.5, 1.5, 1.5, 1.5, 1.5, 1.5, 1.5);

        PowerStripSnapshot power = new PowerStripSnapshot();
        power.PowerKnown = true;
        power.WattsKnown = true;
        power.Watts = 12.4;
        power.BatteryPercentKnown = true;
        power.BatteryPercent = 79;
        power.RuntimeSecondsKnown = true;
        power.RuntimeSeconds = 3 * 3600 + 42 * 60;
        power.PowerModeText = "平衡";
        power.EnergySaverActive = true;
        power.ZoneCount = 14;
        power.AlertCount = 0;
        power.MaxCelsius = 33.0;
        power.AvgCelsius = 32.0;
        power.HotZones = new List<PowerStripZone>();
        double[] zoneTemps = { 33, 32, 31, 33, 32, 31, 30, 32, 33, 32, 31, 32, 31, 32 };
        for (int i = 0; i < zoneTemps.Length; i++)
        {
            power.HotZones.Add(new PowerStripZone
            {
                Name = "Zone" + i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Celsius = zoneTemps[i]
            });
        }

        feed.Power = power;
        feed.PowerDay = BuildSamplePowerDay();

        // Two guards armed, matching the proposal's "something is held open" state.
        GuardRuntime runtime = new GuardRuntime(delegate { return (bool?)true; });
        runtime.BackdateSleepGuardForRenderSample(DateTime.UtcNow.AddMinutes(-134));
        runtime.StartDisplayGuard(DateTime.UtcNow);
        feed.Guards = MetricTileModel.BuildGuardEntries(runtime, DateTime.UtcNow);
        feed.CodexRadar = BuildSampleRadar(CodexRadarSoftwareMode.Codex);
        feed.ClaudeRadar = BuildSampleRadar(CodexRadarSoftwareMode.Claude);
        DeepSeekBalanceSnapshot deepSeek = DeepSeekBalanceSnapshot.CreateEmpty();
        deepSeek.ApiKeyConfigured = true;
        deepSeek.Known = true;
        deepSeek.IsAvailable = true;
        deepSeek.Currency = "CNY";
        deepSeek.Balance = 88.5;
        deepSeek.ReferenceBalance = 112.0;
        deepSeek.Last24HourUsageKnown = true;
        deepSeek.Last24HourUsage = 11.5;
        deepSeek.RunwayKnown = true;
        deepSeek.RunwayHours = 184.7;
        deepSeek.CheckedAtLocal = DateTime.Now;
        deepSeek.History = new List<DeepSeekBalancePoint>();
        double[] balanceHistory = { 112, 110, 108, 105, 103, 101, 98, 96, 92, 88.5 };
        for (int i = 0; i < balanceHistory.Length; i++)
        {
            deepSeek.History.Add(new DeepSeekBalancePoint
            {
                TimestampUtc = DateTime.UtcNow.AddHours(-48 + i * 5),
                Currency = "CNY",
                Balance = balanceHistory[i]
            });
        }

        feed.DeepSeekBalance = deepSeek;
        return feed;
    }

    private static SystemDayBoardSnapshot BuildSamplePowerDay()
    {
        DateTime now = DateTime.Now;
        SystemDayBoardSnapshot snapshot = SystemDayBoardSnapshot.CreateEmpty(
            SystemDayRange.Last24Hours,
            now);
        snapshot.CurrentBatteryKnown = true;
        snapshot.CurrentBatteryPercent = 79;
        snapshot.CurrentWattsKnown = true;
        snapshot.CurrentWatts = 12.4;
        snapshot.CurrentPowerModeText = "平衡";
        snapshot.BatteryEtaKnown = true;
        snapshot.BatteryEtaMinutes = 222;
        snapshot.BatteryEtaTargetPercent = 0;
        snapshot.BatteryEtaText = "约 3 小时 42 分";
        snapshot.RawSampleCount = 48;
        for (int i = 0; i < 48; i++)
        {
            double ratio = i / 47.0;
            double wave = (Math.Sin(i * 0.63) + 1.0) * 0.5;
            snapshot.Points.Add(new SystemDayBoardPoint
            {
                TimestampLocal = now.AddMinutes(-30.0 * (47 - i)),
                BatteryKnown = true,
                BatteryPercent = Math.Max(0, Math.Min(100, 96 - (int)Math.Round(ratio * 17.0))),
                BatteryDirection = i == 0
                    ? SystemDayBatteryDirection.Unknown
                    : SystemDayBatteryDirection.Falling,
                Charging = false,
                PluggedIn = false,
                WattsKnown = true,
                Watts = 8.2 + wave * 9.6
            });
        }

        return snapshot;
    }

    private static void RenderQuotaEasterEggSamples(
        string outputDir,
        WidgetSettings settings,
        MetricTileFeed feed)
    {
        RadarTileSnapshot codex = feed.CodexRadar;
        RadarTileSnapshot claude = feed.ClaudeRadar;
        QuotaEasterEggSnapshot easterEgg = feed.QuotaEasterEgg;
        try
        {
            RadarTileSnapshot emptyCodex = RadarTileSnapshot.CreateEmpty(CodexRadarSoftwareMode.Codex);
            RadarTileSnapshot emptyClaude = RadarTileSnapshot.CreateEmpty(CodexRadarSoftwareMode.Claude);
            feed.CodexRadar = emptyCodex;
            feed.ClaudeRadar = claude;
            feed.QuotaEasterEgg = new QuotaEasterEggSnapshot { Enabled = true, CodexEmpty = true, ClaudeEmpty = false };
            RenderColumn(outputDir, settings, feed, "tilecolumn-codex-fallen.png", -1, BurnInVisualLevel.Normal, false);
            RenderExpandedSample(outputDir, settings, feed, MetricTileId.CodexQuota, false, "tileexpand-codexquota-fallen.png");

            feed.ClaudeRadar = emptyClaude;
            feed.QuotaEasterEgg = new QuotaEasterEggSnapshot { Enabled = true, CodexEmpty = true, ClaudeEmpty = true };
            RenderColumn(outputDir, settings, feed, "tilecolumn-both-fallen.png", -1, BurnInVisualLevel.Normal, false);
            RenderExpandedSample(outputDir, settings, feed, MetricTileId.ClaudeQuota, false, "tileexpand-bothquota-fallen.png");

            feed.CodexRadar = codex;
            feed.ClaudeRadar = claude;
            feed.QuotaEasterEgg = new QuotaEasterEggSnapshot { Enabled = true, CodexEmpty = false, ClaudeEmpty = false };
            RenderExpandedSample(outputDir, settings, feed, MetricTileId.CodexQuota, true, "tileexpand-codexquota-revived.png");
        }
        finally
        {
            feed.CodexRadar = codex;
            feed.ClaudeRadar = claude;
            feed.QuotaEasterEgg = easterEgg;
        }
    }

    private static void RenderExpandedSample(
        string outputDir,
        WidgetSettings settings,
        MetricTileFeed feed,
        MetricTileId id,
        bool revival,
        string fileName)
    {
        using (MetricTileExpandForm panel = new MetricTileExpandForm(settings))
        {
            panel.MaximumSize = new Size(4000, 4000);
            panel.Size = panel.GetDesiredSize();
            panel.PrepareForRenderSample(id, feed, revival);
            using (Bitmap bitmap = new Bitmap(panel.Width, panel.Height, PixelFormat.Format32bppPArgb))
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                g.Clear(DesignTokens.Colors.AppBackground);
                panel.DrawPanel(g);
                string path = Path.Combine(outputDir, fileName);
                bitmap.Save(path, ImageFormat.Png);
                Console.WriteLine(id + " easter egg -> " + path + " (" + panel.Width + "x" + panel.Height + ")");
            }
        }
    }

    private static RadarTileSnapshot BuildSampleRadar(CodexRadarSoftwareMode family)
    {
        bool claude = family == CodexRadarSoftwareMode.Claude;
        RadarTileSnapshot r = RadarTileSnapshot.CreateEmpty(family);
        r.ModelName = claude ? "Claude" : "GPT-5.6";
        r.QuotaKnown = true;
        r.FiveHourPercent = claude ? 41 : 88;
        r.FiveHourResetKnown = true;
        r.FiveHourResetLocal = DateTime.Now.AddHours(claude ? 1.4 : 3.2);
        r.WeeklyPercent = claude ? 77 : 62;
        r.WeeklyResetKnown = true;
        r.WeeklyResetLocal = DateTime.Now.AddHours(claude ? 54 : 31);
        double[] burn = claude
            ? new double[] { 100, 99, 97, 95, 94, 92, 90, 88, 86, 85, 83, 81, 80, 79, 78, 77 }
            : new double[] { 100, 96, 92, 89, 85, 81, 78, 74, 71, 69, 68, 66, 65, 64, 63, 62 };
        for (int i = 0; i < burn.Length; i++)
        {
            r.WeeklyBurnRemaining.Add(burn[i]);
        }

        r.BurnRateKnown = true;
        r.BurnPercentPerHour = claude ? 1.4 : 2.4;
        r.RunwayHours = claude ? 55 : 26;
        r.HoursToReset = claude ? 54 : 31;
        r.BurnObservedHours = claude ? 4.2 : 6.0;
        r.BurnConfidence = claude ? QuotaForecastConfidence.High : QuotaForecastConfidence.Medium;
        r.CalendarRunwayKnown = true;
        r.CalendarBurnPercentPerHour = claude ? 1.1 : 1.48;
        r.CalendarRunwayHours = claude ? 70 : 42;
        r.CalendarConfidence = QuotaForecastConfidence.Medium;
        r.FiveHourBurnRateKnown = true;
        r.FiveHourBurnPercentPerHour = claude ? 45.0 : 9.0;
        r.FiveHourRunwayHours = claude ? 0.91 : 9.78;
        r.FiveHourHoursToReset = claude ? 1.4 : 3.2;
        r.FiveHourBurnConfidence = QuotaForecastConfidence.Medium;
        if (!claude)
        {
            // The Codex tile always names the account these numbers belong to; Claude has no switch.
            r.AccountKnown = true;
            r.AccountKey = "acct-a";
            r.AccountLabel = "sa****@example.com";
            r.AccountLetter = "A";
            r.IqKnown = true;
            r.Iq = 141;
            r.IqUpdatedKnown = true;
            r.IqUpdatedLocal = DateTime.Now.AddMinutes(-42);
            r.EfficiencyKnown = true;
            r.TokenEfficiencyPercent = 78;
            r.TimeEfficiencyPercent = 64;
        }
        return r;
    }

    private static List<double> Hist(params double[] values)
    {
        return new List<double>(values);
    }

    private static List<MemoryPressureHistoryPoint> BuildMemoryPressureHistory()
    {
        List<MemoryPressureHistoryPoint> history = new List<MemoryPressureHistoryPoint>();
        DateTime endUtc = DateTime.UtcNow;
        for (int i = 0; i <= 30; i++)
        {
            MemoryPressureLevel level;
            double percent;
            if (i >= 10 && i < 16)
            {
                level = MemoryPressureLevel.Warning;
                percent = 58.0;
            }
            else if (i >= 16 && i < 19)
            {
                level = MemoryPressureLevel.Critical;
                percent = 86.0;
            }
            else if (i >= 19 && i < 23)
            {
                level = MemoryPressureLevel.Warning;
                percent = 54.0;
            }
            else
            {
                level = MemoryPressureLevel.Normal;
                percent = 8.0;
            }

            history.Add(new MemoryPressureHistoryPoint
            {
                TimestampUtc = endUtc.AddSeconds(-60.0 + i * 2.0),
                Percent = percent,
                Level = level
            });
        }

        return history;
    }
}
