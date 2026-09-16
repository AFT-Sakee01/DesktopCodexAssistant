using System;
using System.Collections.Generic;
using System.Drawing;

// Shared by both edge columns so 0/100 and integer remainder handling have one definition.
// The persisted setting names retain their historical "Pixels" suffix for compatibility, but
// their values now represent the percentage of currently available vertical whitespace to use.
internal static class EdgeColumnSpacing
{
    internal static int ResolveDistributedWhitespacePixels(int spacingPercent, int availableWhitespacePixels)
    {
        int percent = Math.Max(
            WidgetSettings.MinColumnButtonGapPixels,
            Math.Min(WidgetSettings.MaxColumnButtonGapPixels, spacingPercent));
        int available = Math.Max(0, availableWhitespacePixels);
        return (int)(((long)available * percent + 50L) / 100L);
    }

    internal static int ResolveGapAfterIndex(int distributedWhitespacePixels, int gapIndex, int gapCount)
    {
        if (distributedWhitespacePixels <= 0 || gapCount <= 0 || gapIndex < 0 || gapIndex >= gapCount)
        {
            return 0;
        }

        // Cumulative division guarantees an exact total and keeps all gaps within one pixel.
        long before = (long)distributedWhitespacePixels * gapIndex / gapCount;
        long after = (long)distributedWhitespacePixels * (gapIndex + 1) / gapCount;
        return (int)(after - before);
    }

    internal static void RunSelfTest()
    {
        if (ResolveDistributedWhitespacePixels(0, 731) != 0 ||
            ResolveDistributedWhitespacePixels(100, 731) != 731 ||
            ResolveDistributedWhitespacePixels(50, 731) != 366)
        {
            throw new InvalidOperationException("Edge column spacing percentage self-test failed.");
        }

        int total = 50;
        int count = 9;
        int sum = 0;
        int minimum = int.MaxValue;
        int maximum = int.MinValue;
        for (int i = 0; i < count; i++)
        {
            int gap = ResolveGapAfterIndex(total, i, count);
            sum += gap;
            minimum = Math.Min(minimum, gap);
            maximum = Math.Max(maximum, gap);
        }

        if (sum != total || maximum - minimum > 1)
        {
            throw new InvalidOperationException("Edge column spacing remainder distribution self-test failed.");
        }
    }
}

internal static class LeftDockLayout
{
    private const int LogicalGap = 10;
    private static readonly EdgeDockTabRole[] DefaultQueueOrder =
    {
        EdgeDockTabRole.Network,
        EdgeDockTabRole.SpecBoard,
        EdgeDockTabRole.Guard,
        EdgeDockTabRole.CodexIq,
        EdgeDockTabRole.ResetSpeed,
        EdgeDockTabRole.SystemDay,
        EdgeDockTabRole.Captions,
        EdgeDockTabRole.Errors,
        EdgeDockTabRole.Calendar
    };

    public static Rectangle ResolveWorkArea(WidgetSettings settings)
    {
        return settings.GetWorkAreaForModule(WidgetSettings.ModuleOperation);
    }

    public static int ResolveTransparencyOverride(WidgetSettings settings, EdgeDockTabRole role)
    {
        switch (role)
        {
            case EdgeDockTabRole.Network:
                return settings.NetworkMonitorTransparencyOverridePercent;
            case EdgeDockTabRole.Guard:
                return settings.GuardBoardTransparencyOverridePercent;
            case EdgeDockTabRole.CodexIq:
                return settings.CodexIqBoardTransparencyOverridePercent;
            case EdgeDockTabRole.Errors:
                return settings.ErrorsBoardTransparencyOverridePercent;
            case EdgeDockTabRole.ResetSpeed:
                return settings.ResetSpeedBoardTransparencyOverridePercent;
            case EdgeDockTabRole.SystemDay:
                return settings.SystemDayBoardTransparencyOverridePercent;
            case EdgeDockTabRole.Captions:
                return settings.CaptionsBoardTransparencyOverridePercent;
            case EdgeDockTabRole.Calendar:
                return settings.CalendarBoardTransparencyOverridePercent;
            default:
                return settings.SpecBoardTransparencyOverridePercent;
        }
    }

    public static int ResolveScaleOverride(WidgetSettings settings, EdgeDockTabRole role)
    {
        switch (role)
        {
            case EdgeDockTabRole.Network:
                return settings.NetworkMonitorScaleOverridePercent;
            case EdgeDockTabRole.Guard:
                return settings.GuardBoardScaleOverridePercent;
            case EdgeDockTabRole.CodexIq:
                return settings.CodexIqBoardScaleOverridePercent;
            case EdgeDockTabRole.Errors:
                return settings.ErrorsBoardScaleOverridePercent;
            case EdgeDockTabRole.ResetSpeed:
                return settings.ResetSpeedBoardScaleOverridePercent;
            case EdgeDockTabRole.SystemDay:
                return settings.SystemDayBoardScaleOverridePercent;
            case EdgeDockTabRole.Captions:
                return settings.CaptionsBoardScaleOverridePercent;
            case EdgeDockTabRole.Calendar:
                return settings.CalendarBoardScaleOverridePercent;
            default:
                return settings.SpecBoardScaleOverridePercent;
        }
    }

    public static Size ResolveTabSize(WidgetSettings settings, EdgeDockTabRole role, float roleLayerScale)
    {
        if (settings != null && settings.LeftDockAutoArrangeEnabled && IsRoleEnabled(settings, role))
        {
            Rectangle workArea = ResolveWorkArea(settings);
            EdgeDockTabRole[] roles = ResolveEnabledQueue(settings);
            float dpiScale = ResolveDpiScale(settings, role, roleLayerScale);
            Size[] sizes = ResolveAutoTabSizes(settings, roles, workArea, dpiScale);
            for (int i = 0; i < roles.Length && i < sizes.Length; i++)
            {
                if (roles[i] == role)
                {
                    return sizes[i];
                }
            }
        }

        return new Size(
            Math.Max(1, (int)Math.Round(EdgeDockTabForm.LogicalWidth * roleLayerScale)),
            Math.Max(1, (int)Math.Round(EdgeDockTabForm.LogicalHeight * roleLayerScale)));
    }

    public static int ResolveTabCenterY(WidgetSettings settings, EdgeDockTabRole role, float roleLayerScale)
    {
        if (!settings.LeftDockAutoArrangeEnabled)
        {
            int configured = ResolveConfiguredCenterY(settings, role);
            if (configured != WidgetSettings.AutoLeftDockTabCenterY)
            {
                return configured;
            }

            return ResolveLegacyAutoTabCenterY(settings, role, roleLayerScale);
        }

        Rectangle workArea = ResolveWorkArea(settings);
        float dpiScale = ResolveDpiScale(settings, role, roleLayerScale);
        Rectangle[] bounds = ResolveAutoTabBounds(settings, workArea, dpiScale);
        EdgeDockTabRole[] roles = ResolveEnabledQueue(settings);
        for (int i = 0; i < roles.Length && i < bounds.Length; i++)
        {
            if (roles[i] == role)
            {
                return bounds[i].Top + bounds[i].Height / 2;
            }
        }

        // Disabled roles do not own a visible tab, but returning a bounded value keeps callers safe
        // while a settings preview is switching the role off.
        return workArea.Top + workArea.Height / 2;
    }

    public static Point ResolveBoardBaseLocation(
        WidgetSettings settings,
        EdgeDockTabRole role,
        float roleLayerScale,
        Size boardSize)
    {
        Rectangle workArea = ResolveWorkArea(settings);
        Size tabSize = ResolveTabSize(settings, role, roleLayerScale);
        int left = workArea.Left + tabSize.Width;
        int top = ResolveTabCenterY(settings, role, roleLayerScale) - boardSize.Height / 2;
        left = Math.Max(workArea.Left, Math.Min(left, Math.Max(workArea.Left, workArea.Right - boardSize.Width)));
        top = Math.Max(workArea.Top, Math.Min(top, Math.Max(workArea.Top, workArea.Bottom - boardSize.Height)));
        return new Point(left, top);
    }

    internal static Point ResolveTabRuntimeLocation(
        WidgetSettings settings,
        EdgeDockTabRole role,
        float roleLayerScale,
        int requestedCenterY,
        Size tabSize,
        int legacyBurnInSalt)
    {
        Rectangle workArea = ResolveWorkArea(settings);
        if (!settings.LeftDockAutoArrangeEnabled)
        {
            int manualTop = requestedCenterY - tabSize.Height / 2;
            manualTop = Math.Max(
                workArea.Top,
                Math.Min(manualTop, Math.Max(workArea.Top, workArea.Bottom - tabSize.Height)));
            Point manualBaseLocation = new Point(workArea.Left, manualTop);
            // Manual mode intentionally preserves the historic per-tab salt. Users who placed tabs
            // independently therefore keep the same independent burn-in motion they had before the
            // automatic column was introduced.
            return BurnInProtection.ApplyRuntimeOffsetWithPinnedX(
                manualBaseLocation,
                tabSize,
                workArea,
                legacyBurnInSalt);
        }

        float dpiScale = ResolveDpiScale(settings, role, roleLayerScale);
        Rectangle[] bounds = ResolveAutoTabBounds(settings, workArea, dpiScale);
        EdgeDockTabRole[] roles = ResolveEnabledQueue(settings);
        Rectangle groupBounds = ResolveGroupBounds(bounds);
        for (int i = 0; i < roles.Length && i < bounds.Length; i++)
        {
            if (roles[i] != role)
            {
                continue;
            }

            Point runtimeGroupLocation = BurnInProtection.ApplyRuntimeOffsetWithPinnedX(
                groupBounds.Location,
                groupBounds.Size,
                workArea,
                BurnInProtection.ResolveEdgeColumnSalt(
                    settings.UnifiedColumnSpacingEnabled,
                    BurnInProtection.LeftDockButtonColumnSalt));
            return ApplySharedColumnVerticalOffset(bounds[i].Location, groupBounds, runtimeGroupLocation, workArea.Left);
        }

        // A disabled role can briefly receive a position request while live settings are being
        // applied. It is not a member of the automatic column, so keep that transition bounded and
        // retain its legacy salt until its form is hidden.
        int fallbackTop = requestedCenterY - tabSize.Height / 2;
        fallbackTop = Math.Max(
            workArea.Top,
            Math.Min(fallbackTop, Math.Max(workArea.Top, workArea.Bottom - tabSize.Height)));
        return BurnInProtection.ApplyRuntimeOffsetWithPinnedX(
            new Point(workArea.Left, fallbackTop),
            tabSize,
            workArea,
            legacyBurnInSalt);
    }

    internal static string GetRoleLabel(EdgeDockTabRole role)
    {
        switch (role)
        {
            case EdgeDockTabRole.Network: return "Network 网络面板";
            case EdgeDockTabRole.SpecBoard: return "Workbench 工作台";
            case EdgeDockTabRole.Guard: return "GUARD";
            case EdgeDockTabRole.CodexIq: return "Codex IQ";
            case EdgeDockTabRole.ResetSpeed: return "重置与速蹬";
            case EdgeDockTabRole.SystemDay: return "系统日记";
            case EdgeDockTabRole.Errors: return "ERRORS 故障";
            case EdgeDockTabRole.Captions: return "字幕 Captions";
            case EdgeDockTabRole.Calendar: return "日历 Calendar";
            default: return role.ToString();
        }
    }

    internal static bool IsPresentationBlocked(WidgetSettings settings, EdgeDockTabRole role, bool displaySuspended, bool hiddenForFullscreen)
    {
        // Persistent per-module visibility composes with temporary fullscreen/suspend state.
        // Neither restoring a display nor toggling the whole column may unhide a saved module.
        return !IsRoleEnabled(settings, role) || IsPresentationBlocked(displaySuspended, hiddenForFullscreen);
    }

    public static bool IsPresentationBlocked(bool displaySuspended, bool hiddenForFullscreen)
    {
        return displaySuspended || hiddenForFullscreen;
    }

    internal static void RunSelfTest()
    {
        EdgeColumnSpacing.RunSelfTest();

        WidgetSettings settings = WidgetSettings.CreateDefaults();
        settings.ResolutionCompatibilityModeEnabled = true;
        settings.ResolutionCompatibilityScalePercent = 100;
        Rectangle workArea = new Rectangle(-1920, 40, 1920, 1040);
        int[] scales = { 40, 100, 200 };
        for (int a = 0; a < scales.Length; a++)
        for (int b = 0; b < scales.Length; b++)
        for (int c = 0; c < scales.Length; c++)
        for (int d = 0; d < scales.Length; d++)
        for (int e = 0; e < scales.Length; e++)
        for (int f = 0; f < scales.Length; f++)
        for (int g = 0; g < scales.Length; g++)
        for (int h = 0; h < scales.Length; h++)
        for (int i9 = 0; i9 < scales.Length; i9++)
        {
            settings.NetworkMonitorScaleOverridePercent = scales[a];
            settings.SpecBoardScaleOverridePercent = scales[b];
            settings.ErrorsBoardScaleOverridePercent = scales[c];
            settings.GuardBoardScaleOverridePercent = scales[d];
            settings.CodexIqBoardScaleOverridePercent = scales[e];
            settings.ResetSpeedBoardScaleOverridePercent = scales[f];
            settings.CaptionsBoardScaleOverridePercent = scales[g];
            settings.SystemDayBoardScaleOverridePercent = scales[h];
            settings.CalendarBoardScaleOverridePercent = scales[i9];
            Rectangle[] bounds = ResolveAutoTabBounds(settings, workArea, 1.0f);
            for (int i = 0; i < bounds.Length; i++)
            {
                if (!workArea.Contains(bounds[i]) ||
                    i > 0 && (bounds[i - 1].Bottom > bounds[i].Top || bounds[i - 1].Top >= bounds[i].Top))
                {
                    throw new InvalidOperationException("Left dock mixed-scale queue self-test failed.");
                }
            }
        }

        WidgetSettings constrained = WidgetSettings.CreateDefaults();
        constrained.LeftDockAutoArrangeEnabled = true;
        constrained.LeftDockButtonGapPixels = WidgetSettings.MaxColumnButtonGapPixels;
        constrained.NetworkMonitorScaleOverridePercent = 200;
        constrained.SpecBoardScaleOverridePercent = 200;
        constrained.GuardBoardScaleOverridePercent = 200;
        constrained.CodexIqBoardScaleOverridePercent = 200;
        constrained.ResetSpeedBoardScaleOverridePercent = 200;
        constrained.SystemDayBoardScaleOverridePercent = 200;
        constrained.CaptionsBoardScaleOverridePercent = 200;
        constrained.ErrorsBoardScaleOverridePercent = 200;
        constrained.CalendarBoardScaleOverridePercent = 200;
        // Height chosen so the nine 200%-scaled 30-logical-tall tabs (60px each = 540px body) leave
        // exactly 80px of whitespace across the eight gaps between them (10px/gap at 100% spacing).
        Rectangle gapLimitedWorkArea = new Rectangle(0, 0, 800, 620);
        Rectangle[] gapLimited = ResolveAutoTabBounds(constrained, gapLimitedWorkArea, 1.0f);
        if (gapLimited.Length != 9 || gapLimited[0].Top != gapLimitedWorkArea.Top ||
            gapLimited[gapLimited.Length - 1].Bottom != gapLimitedWorkArea.Bottom ||
            gapLimited[1].Top - gapLimited[0].Bottom != 10)
        {
            throw new InvalidOperationException("Left dock 100 spacing must distribute the queue across the full work area.");
        }

        Rectangle bodyLimitedWorkArea = new Rectangle(0, 0, 800, 240);
        Rectangle[] bodyLimited = ResolveAutoTabBounds(constrained, bodyLimitedWorkArea, 1.0f);
        EdgeDockTabRole[] bodyLimitedRoles = ResolveEnabledQueue(constrained);
        Size[] bodyLimitedSizes = ResolveAutoTabSizes(constrained, bodyLimitedRoles, bodyLimitedWorkArea, 1.0f);
        for (int i = 0; i < bodyLimited.Length; i++)
        {
            if (!bodyLimitedWorkArea.Contains(bodyLimited[i]) || bodyLimited[i].Size != bodyLimitedSizes[i] ||
                i > 0 && bodyLimited[i - 1].Bottom > bodyLimited[i].Top)
            {
                throw new InvalidOperationException("Left dock automatic layout must compact over-height tab bodies consistently with runtime window sizes.");
            }
        }

        WidgetSettings arranged = WidgetSettings.CreateDefaults();
        arranged.ResolutionCompatibilityModeEnabled = true;
        arranged.ResolutionCompatibilityScalePercent = 100;
        arranged.LeftDockAutoArrangeEnabled = true;
        arranged.LeftDockButtonGapPixels = 27;
        arranged.LeftDockGroupOffsetY = 0;
        arranged.LeftDockButtonOrder = new string[] { "SystemDay", "ResetSpeed", "CodexIq", "Network", "Guard", "SpecBoard" };
        arranged.SpecBoardLeftDockEnabled = false;
        arranged.GuardBoardLeftDockEnabled = false;
        Rectangle[] compact = ResolveAutoTabBounds(arranged, workArea, 1.0f);
        EdgeDockTabRole[] compactRoles = ResolveEnabledQueue(arranged);
        int compactBodyHeight = 0;
        for (int i = 0; i < compact.Length; i++) compactBodyHeight += compact[i].Height;
        int compactWhitespace = EdgeColumnSpacing.ResolveDistributedWhitespacePixels(
            arranged.LeftDockButtonGapPixels,
            workArea.Height - compactBodyHeight);
        // arranged.LeftDockButtonOrder only lists six roles; Captions/Errors/Calendar are not in that
        // explicit order but remain enabled, so ResolveEnabledQueue appends them after it -- the same
        // fallback that silently drops the retired CodexTask id from a pre-merge saved order.
        if (compact.Length != 9 || compactRoles.Length != 9 ||
            compactRoles[0] != EdgeDockTabRole.SystemDay ||
            compactRoles[1] != EdgeDockTabRole.ResetSpeed ||
            compactRoles[2] != EdgeDockTabRole.CodexIq ||
            compactRoles[3] != EdgeDockTabRole.Network ||
            compactRoles[4] != EdgeDockTabRole.Guard ||
            compactRoles[5] != EdgeDockTabRole.SpecBoard ||
            compactRoles[6] != EdgeDockTabRole.Captions ||
            compactRoles[7] != EdgeDockTabRole.Errors ||
            compactRoles[8] != EdgeDockTabRole.Calendar ||
            compact[1].Top - compact[0].Bottom != EdgeColumnSpacing.ResolveGapAfterIndex(compactWhitespace, 0, 8) ||
            compact[2].Top - compact[1].Bottom != EdgeColumnSpacing.ResolveGapAfterIndex(compactWhitespace, 1, 8) ||
            compact[3].Top - compact[2].Bottom != EdgeColumnSpacing.ResolveGapAfterIndex(compactWhitespace, 2, 8) ||
            compact[4].Top - compact[3].Bottom != EdgeColumnSpacing.ResolveGapAfterIndex(compactWhitespace, 3, 8) ||
            compact[5].Top - compact[4].Bottom != EdgeColumnSpacing.ResolveGapAfterIndex(compactWhitespace, 4, 8) ||
            compact[6].Top - compact[5].Bottom != EdgeColumnSpacing.ResolveGapAfterIndex(compactWhitespace, 5, 8) ||
            compact[7].Top - compact[6].Bottom != EdgeColumnSpacing.ResolveGapAfterIndex(compactWhitespace, 6, 8) ||
            compact[8].Top - compact[7].Bottom != EdgeColumnSpacing.ResolveGapAfterIndex(compactWhitespace, 7, 8))
        {
            throw new InvalidOperationException("Left dock nine-role custom order or percentage spacing self-test failed.");
        }

        arranged.LeftDockButtonGapPixels = 0;
        Rectangle[] adjacent = ResolveAutoTabBounds(arranged, workArea, 1.0f);
        for (int i = 1; i < adjacent.Length; i++)
        {
            if (adjacent[i].Top != adjacent[i - 1].Bottom)
            {
                throw new InvalidOperationException("Left dock zero spacing must keep adjacent buttons touching.");
            }
        }

        arranged.LeftDockButtonGapPixels = 100;
        Rectangle[] fullyDistributed = ResolveAutoTabBounds(arranged, workArea, 1.0f);
        if (fullyDistributed[0].Top != workArea.Top ||
            fullyDistributed[fullyDistributed.Length - 1].Bottom != workArea.Bottom)
        {
            throw new InvalidOperationException("Left dock 100 spacing must cover the full work-area height.");
        }

        arranged.LeftDockButtonGapPixels = 27;

        Rectangle centeredGroup = ResolveAutoTabGroupBounds(arranged, workArea, 1.0f);
        arranged.LeftDockGroupOffsetY = 100;
        Rectangle shiftedGroup = ResolveAutoTabGroupBounds(arranged, workArea, 1.0f);
        if (shiftedGroup.Top - centeredGroup.Top != 100 ||
            shiftedGroup.Top < workArea.Top || shiftedGroup.Bottom > workArea.Bottom)
        {
            throw new InvalidOperationException("Left dock whole-group vertical offset self-test failed.");
        }

        arranged.LeftDockGroupOffsetY = WidgetSettings.MaxColumnGroupOffsetY;
        Rectangle bottomClamped = ResolveAutoTabGroupBounds(arranged, workArea, 1.0f);
        arranged.LeftDockGroupOffsetY = WidgetSettings.MinColumnGroupOffsetY;
        Rectangle topClamped = ResolveAutoTabGroupBounds(arranged, workArea, 1.0f);
        if (bottomClamped.Bottom != workArea.Bottom || topClamped.Top != workArea.Top)
        {
            throw new InvalidOperationException("Left dock group offset must clamp the whole queue inside the work area.");
        }

        arranged.LeftDockGroupOffsetY = 0;
        Rectangle[] sharedOffsetBase = ResolveAutoTabBounds(arranged, workArea, 1.0f);
        Rectangle sharedOffsetGroup = ResolveGroupBounds(sharedOffsetBase);
        Point simulatedRuntimeGroup = new Point(sharedOffsetGroup.Left, sharedOffsetGroup.Top + 2);
        Point[] sharedOffsetRuntime = new Point[sharedOffsetBase.Length];
        for (int i = 0; i < sharedOffsetBase.Length; i++)
        {
            sharedOffsetRuntime[i] = ApplySharedColumnVerticalOffset(
                sharedOffsetBase[i].Location,
                sharedOffsetGroup,
                simulatedRuntimeGroup,
                workArea.Left);
            if (sharedOffsetRuntime[i].Y - sharedOffsetBase[i].Top != 2)
            {
                throw new InvalidOperationException("Left dock automatic column members must share one burn-in Y delta.");
            }

            if (i > 0 &&
                sharedOffsetRuntime[i].Y - (sharedOffsetRuntime[i - 1].Y + sharedOffsetBase[i - 1].Height) !=
                sharedOffsetBase[i].Top - sharedOffsetBase[i - 1].Bottom)
            {
                throw new InvalidOperationException("Left dock shared burn-in movement must preserve resolved button gaps.");
            }
        }

        WidgetSettings manual = WidgetSettings.CreateDefaults();
        manual.LeftDockAutoArrangeEnabled = false;
        manual.NetworkMonitorLeftDockTabCenterY = 777;
        if (ResolveTabCenterY(manual, EdgeDockTabRole.Network, 1.0f) != 777)
        {
            throw new InvalidOperationException("Disabling left dock auto arrange must preserve per-tab coordinates.");
        }

        settings.NetworkMonitorTransparencyOverridePercent = 41;
        settings.SpecBoardTransparencyOverridePercent = 52;
        settings.CodexTaskBoardTransparencyOverridePercent = 63;
        settings.GuardBoardTransparencyOverridePercent = 74;
        settings.CodexIqBoardTransparencyOverridePercent = 85;
        settings.ResetSpeedBoardTransparencyOverridePercent = 86;
        settings.SystemDayBoardTransparencyOverridePercent = 87;
        settings.CaptionsBoardTransparencyOverridePercent = 88;
        settings.CalendarBoardTransparencyOverridePercent = 89;
        settings.NetworkMonitorScaleOverridePercent = 45;
        settings.SpecBoardScaleOverridePercent = 85;
        settings.CodexTaskBoardScaleOverridePercent = 125;
        settings.GuardBoardScaleOverridePercent = 175;
        settings.CodexIqBoardScaleOverridePercent = 195;
        settings.ResetSpeedBoardScaleOverridePercent = 196;
        settings.SystemDayBoardScaleOverridePercent = 197;
        settings.CaptionsBoardScaleOverridePercent = 198;
        settings.CalendarBoardScaleOverridePercent = 199;
        if (ResolveTransparencyOverride(settings, EdgeDockTabRole.Network) != 41 ||
            ResolveTransparencyOverride(settings, EdgeDockTabRole.SpecBoard) != 52 ||
            ResolveTransparencyOverride(settings, EdgeDockTabRole.Guard) != 74 ||
            ResolveTransparencyOverride(settings, EdgeDockTabRole.CodexIq) != 85 ||
            ResolveTransparencyOverride(settings, EdgeDockTabRole.ResetSpeed) != 86 ||
            ResolveTransparencyOverride(settings, EdgeDockTabRole.SystemDay) != 87 ||
            ResolveTransparencyOverride(settings, EdgeDockTabRole.Captions) != 88 ||
            ResolveTransparencyOverride(settings, EdgeDockTabRole.Calendar) != 89 ||
            ResolveScaleOverride(settings, EdgeDockTabRole.Network) != 45 ||
            ResolveScaleOverride(settings, EdgeDockTabRole.SpecBoard) != 85 ||
            ResolveScaleOverride(settings, EdgeDockTabRole.Guard) != 175 ||
            ResolveScaleOverride(settings, EdgeDockTabRole.CodexIq) != 195 ||
            ResolveScaleOverride(settings, EdgeDockTabRole.ResetSpeed) != 196 ||
            ResolveScaleOverride(settings, EdgeDockTabRole.SystemDay) != 197 ||
            ResolveScaleOverride(settings, EdgeDockTabRole.Captions) != 198 ||
            ResolveScaleOverride(settings, EdgeDockTabRole.Calendar) != 199 ||
            !IsPresentationBlocked(true, false) ||
            !IsPresentationBlocked(false, true) ||
            IsPresentationBlocked(false, false))
        {
            throw new InvalidOperationException("Left dock role-slot or presentation policy self-test failed.");
        }
    }

    // Returns visible tab bounds in the same order as ResolveEnabledQueue. Automatic layout is an
    // all-or-nothing column: disabled roles consume no slot, and order/spacing/offset move the active
    // buttons without rewriting their legacy per-role centre coordinates.
    internal static Rectangle[] ResolveAutoTabBounds(WidgetSettings settings, Rectangle workArea, float dpiScale)
    {
        EdgeDockTabRole[] roles = ResolveEnabledQueue(settings);
        int spacingPercent = Math.Max(
            WidgetSettings.MinColumnButtonGapPixels,
            Math.Min(WidgetSettings.MaxColumnButtonGapPixels, settings.LeftDockButtonGapPixels));
        int offsetY = Math.Max(
            WidgetSettings.MinColumnGroupOffsetY,
            Math.Min(WidgetSettings.MaxColumnGroupOffsetY, settings.LeftDockGroupOffsetY));
        return ResolveTabBoundsForRoles(settings, roles, workArea, dpiScale, spacingPercent, offsetY, true);
    }

    internal static Rectangle ResolveAutoTabGroupBounds(WidgetSettings settings, Rectangle workArea, float dpiScale)
    {
        return ResolveGroupBounds(ResolveAutoTabBounds(settings, workArea, dpiScale));
    }

    private static Rectangle ResolveGroupBounds(Rectangle[] bounds)
    {
        if (bounds.Length == 0)
        {
            return Rectangle.Empty;
        }

        Rectangle group = bounds[0];
        for (int i = 1; i < bounds.Length; i++)
        {
            group = Rectangle.Union(group, bounds[i]);
        }

        return group;
    }

    // Pure geometry helper: automatic mode moves the column envelope once, then every member reuses
    // that exact vertical delta. Keeping this separate makes the order/gap invariant testable without
    // depending on the wall-clock slot used by BurnInProtection.
    private static Point ApplySharedColumnVerticalOffset(
        Point memberBaseLocation,
        Rectangle groupBaseBounds,
        Point runtimeGroupLocation,
        int pinnedLeft)
    {
        int sharedDeltaY = runtimeGroupLocation.Y - groupBaseBounds.Top;
        return new Point(pinnedLeft, memberBaseLocation.Y + sharedDeltaY);
    }

    internal static EdgeDockTabRole[] ResolveEnabledQueue(WidgetSettings settings)
    {
        List<EdgeDockTabRole> ordered = new List<EdgeDockTabRole>(DefaultQueueOrder.Length);
        HashSet<EdgeDockTabRole> seen = new HashSet<EdgeDockTabRole>();
        string[] configured = settings == null ? null : settings.LeftDockButtonOrder;
        if (configured != null)
        {
            for (int i = 0; i < configured.Length; i++)
            {
                EdgeDockTabRole role;
                if (TryParseRoleId(configured[i], out role) && seen.Add(role) && IsRoleEnabled(settings, role))
                {
                    ordered.Add(role);
                }
            }
        }

        for (int i = 0; i < DefaultQueueOrder.Length; i++)
        {
            EdgeDockTabRole role = DefaultQueueOrder[i];
            if (seen.Add(role) && IsRoleEnabled(settings, role))
            {
                ordered.Add(role);
            }
        }

        return ordered.ToArray();
    }

    internal static bool IsRoleEnabled(WidgetSettings settings, EdgeDockTabRole role)
    {
        if (settings == null)
        {
            return false;
        }

        if (settings.IsColumnModuleHidden(true, role.ToString())) return false;

        if (role == EdgeDockTabRole.Errors) return settings.ErrorsBoardLeftDockEnabled;
        if (role == EdgeDockTabRole.Calendar) return settings.CalendarBoardLeftDockEnabled;
        return role == EdgeDockTabRole.Network ||
            role == EdgeDockTabRole.SpecBoard ||
            role == EdgeDockTabRole.Guard ||
            role == EdgeDockTabRole.CodexIq ||
            role == EdgeDockTabRole.ResetSpeed ||
            role == EdgeDockTabRole.SystemDay ||
            role == EdgeDockTabRole.Captions;
    }

    private static Rectangle[] ResolveTabBoundsForRoles(
        WidgetSettings settings,
        EdgeDockTabRole[] roles,
        Rectangle workArea,
        float dpiScale,
        int spacingValue,
        int offsetY,
        bool spacingUsesAvailableWhitespacePercent)
    {
        if (roles == null || roles.Length == 0)
        {
            return new Rectangle[0];
        }

        Rectangle[] bounds = new Rectangle[roles.Length];
        Size[] sizes = ResolveAutoTabSizes(settings, roles, workArea, dpiScale);
        int memberHeight = 0;
        for (int i = 0; i < sizes.Length; i++) memberHeight += sizes[i].Height;
        int gapCount = Math.Max(0, roles.Length - 1);
        int availableWhitespace = Math.Max(0, workArea.Height - memberHeight);
        int distributedWhitespace = 0;
        if (gapCount > 0)
        {
            distributedWhitespace = spacingUsesAvailableWhitespacePercent
                ? EdgeColumnSpacing.ResolveDistributedWhitespacePixels(spacingValue, availableWhitespace)
                : Math.Min(Math.Max(0, spacingValue), availableWhitespace / gapCount) * gapCount;

            // 统一间距模式解算出来的像素级空白优先于百分比：百分比一档十几像素，落不到和对侧
            // 刚好等高。只在百分比模式下生效，手动的「每个间隔多少像素」那条路不受影响。
            if (spacingUsesAvailableWhitespacePercent &&
                settings != null &&
                settings.UnifiedLeftDockWhitespaceOverride >= 0)
            {
                distributedWhitespace = Math.Min(settings.UnifiedLeftDockWhitespaceOverride, availableWhitespace);
            }
        }

        int totalHeight = memberHeight + distributedWhitespace;

        int top = workArea.Top + (workArea.Height - totalHeight) / 2 + offsetY;
        top = Math.Max(workArea.Top, Math.Min(top, Math.Max(workArea.Top, workArea.Bottom - totalHeight)));
        for (int i = 0; i < roles.Length; i++)
        {
            bounds[i] = new Rectangle(workArea.Left, top, sizes[i].Width, sizes[i].Height);
            top += sizes[i].Height;
            if (i < roles.Length - 1)
            {
                top += EdgeColumnSpacing.ResolveGapAfterIndex(distributedWhitespace, i, gapCount);
            }
        }

        return bounds;
    }

    private static Size[] ResolveAutoTabSizes(
        WidgetSettings settings,
        EdgeDockTabRole[] roles,
        Rectangle workArea,
        float dpiScale)
    {
        Size[] sizes = new Size[roles.Length];
        int nominalHeight = 0;
        for (int i = 0; i < roles.Length; i++)
        {
            float scale = dpiScale * ResolveRoleScaleFactor(settings, roles[i]);
            sizes[i] = new Size(
                Math.Max(1, (int)Math.Round(EdgeDockTabForm.LogicalWidth * scale)),
                Math.Max(1, (int)Math.Round(EdgeDockTabForm.LogicalHeight * scale)));
            nominalHeight += sizes[i].Height;
        }

        if (nominalHeight <= Math.Max(1, workArea.Height))
        {
            return sizes;
        }

        // Optional whitespace naturally collapses to zero first. If the tab bodies alone still
        // exceed a very short work area, proportionally compact every member so none becomes
        // unreachable. This is an emergency responsive fallback; normal 40-200% role scales retain
        // their requested size on supported desktop work areas.
        double fitScale = Math.Max(1, workArea.Height) / (double)nominalHeight;
        for (int i = 0; i < sizes.Length; i++)
        {
            sizes[i] = new Size(
                Math.Max(1, (int)Math.Floor(sizes[i].Width * fitScale)),
                Math.Max(1, (int)Math.Floor(sizes[i].Height * fitScale)));
        }

        return sizes;
    }

    private static int ResolveLegacyAutoTabCenterY(WidgetSettings settings, EdgeDockTabRole role, float roleLayerScale)
    {
        Rectangle workArea = ResolveWorkArea(settings);
        float dpiScale = ResolveDpiScale(settings, role, roleLayerScale);
        int gap = Math.Max(1, (int)Math.Round(LogicalGap * dpiScale));
        Rectangle[] bounds = ResolveTabBoundsForRoles(
            settings,
            DefaultQueueOrder,
            workArea,
            dpiScale,
            gap,
            0,
            false);
        int index = DefaultRoleIndex(role);
        return bounds[index].Top + bounds[index].Height / 2;
    }

    internal static bool TryParseRoleId(string value, out EdgeDockTabRole role)
    {
        role = EdgeDockTabRole.Network;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string id = value.Trim();
        for (int i = 0; i < DefaultQueueOrder.Length; i++)
        {
            if (string.Equals(id, DefaultQueueOrder[i].ToString(), StringComparison.OrdinalIgnoreCase))
            {
                role = DefaultQueueOrder[i];
                return true;
            }
        }

        return false;
    }

    private static float ResolveDpiScale(WidgetSettings settings, EdgeDockTabRole role, float roleLayerScale)
    {
        return Math.Max(0.25f, roleLayerScale / Math.Max(0.01f, ResolveRoleScaleFactor(settings, role)));
    }

    private static float ResolveRoleScaleFactor(WidgetSettings settings, EdgeDockTabRole role)
    {
        int value = ResolveScaleOverride(settings, role);
        if (value >= WidgetSettings.MinResolutionCompatibilityScalePercent)
        {
            return Math.Min(WidgetSettings.MaxWindowScaleOverridePercent, value) / 100.0f;
        }

        return settings.GetResolutionCompatibilityScaleFactor();
    }

    private static int ResolveConfiguredCenterY(WidgetSettings settings, EdgeDockTabRole role)
    {
        switch (role)
        {
            case EdgeDockTabRole.Network:
                return settings.NetworkMonitorLeftDockTabCenterY;
            case EdgeDockTabRole.Guard:
                return settings.GuardBoardLeftDockTabCenterY;
            case EdgeDockTabRole.CodexIq:
                return settings.CodexIqBoardLeftDockTabCenterY;
            case EdgeDockTabRole.Errors:
                return settings.ErrorsBoardLeftDockTabCenterY;
            case EdgeDockTabRole.ResetSpeed:
                return settings.ResetSpeedBoardLeftDockTabCenterY;
            case EdgeDockTabRole.SystemDay:
                return settings.SystemDayBoardLeftDockTabCenterY;
            case EdgeDockTabRole.Captions:
                return settings.CaptionsBoardLeftDockTabCenterY;
            case EdgeDockTabRole.Calendar:
                return settings.CalendarBoardLeftDockTabCenterY;
            default:
                return settings.SpecBoardLeftDockTabCenterY;
        }
    }

    private static int DefaultRoleIndex(EdgeDockTabRole role)
    {
        for (int i = 0; i < DefaultQueueOrder.Length; i++)
        {
            if (DefaultQueueOrder[i] == role)
            {
                return i;
            }
        }

        return 0;
    }
}
