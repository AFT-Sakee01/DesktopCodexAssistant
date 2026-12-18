using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

// One 60x60 metric tile — its own top-level layered window (1.0.6.13).
//
// The metric tiles used to be drawn into a single column window. That made them one hover target and
// one opacity surface: pointing at any tile faded the whole column, and none could be positioned
// independently. Each tile is now its own window, so hover and hidden-mode opacity remain per-tile.
// Manual placement is per-tile too; automatic placement deliberately shares one burn-in phase and
// one clamped group delta so a column cannot become ragged at a screen edge.
//
// Hover is polled against the cursor rather than taken from mouse messages, matching EdgeDockTabForm:
// layered WS_EX_NOACTIVATE tool windows do not receive a reliable enter/leave stream.
internal sealed partial class MetricTileForm : LayeredWidgetFormBase
{
    // Real screen pixels, not DPI-scaled logical units, matching every other user-facing size in
    // this app (the main panel's 522x448, the Radar module's 522x120). The drawing is authored
    // against a 60-unit tile and the content scale maps those units onto whichever pixel size is in
    // effect, so large mode is an exact 2x of the same picture.
    internal const int TileDesignUnits = 60;
    internal const int TileCompactPixels = 60;
    internal const int TileLargePixels = 120;
    internal const int TileGapDesignUnits = 8;
    internal const int TileLogicalRadius = 10;
    // A normal work area that can provide this many pixels per enabled tile never degrades below a
    // comfortably clickable target. Smaller values are only possible when fitting every enabled
    // tile is mathematically impossible at 24 px (for example thirteen tiles in a 200 px work area).
    internal const int MinimumComfortableAutoTilePixels = 24;

    private const int HoverPollIntervalMs = 120;
    private const int BatteryDrainAlertHalfPeriodMs = 600;
    // Entering expands on the first poll; leaving waits three, so the pointer can cross the gap to
    // the expand panel without it collapsing underneath.
    private const int HoverEnterTicks = 1;
    private const int HoverExitTicks = 3;

    private readonly System.Windows.Forms.Timer hoverTimer;
    private readonly int tileIndex;
    private Func<Point> cursorPositionProvider;
    private MetricTileData tile;
    private int batteryDrainAlertStartTick;
    private bool batteryDrainAlertFlashOn;
    private bool pointerInside;
    private int pendingInside;
    private int pendingTicks;
    private bool displaySuspended;
    private bool hiddenForFullscreen;
    private bool renderSampleHoverOverride;
    private BurnInVisualLevel burnInVisualLevel;
    // A right-group hover restores both luminance and original accent colours while leaving the
    // actual level-two state latched, so neutral/white text remains suppressed until activity exits
    // burn-in protection.
    private bool burnInPresentationRestored;

    private struct AutoTileLayoutMetrics
    {
        public int TilePixels;
        public int DistributedWhitespacePixels;
    }

    // Raised when the pointer enters or leaves this tile. The host turns it into expand/collapse.
    public event EventHandler<MetricTileHoverEventArgs> TileHoverChanged;

    public MetricTileForm(WidgetSettings settings, int tileIndex)
    {
        this.tileIndex = tileIndex;
        this.CurrentSettings = settings.Clone();
        this.CurrentSettings.Normalize();
        this.cursorPositionProvider = delegate { return Cursor.Position; };
        ApplicationIcon.ApplyTo(this);
        SetLayerScale(GetTileContentScale());
        this.FormBorderStyle = FormBorderStyle.None;
        this.ShowInTaskbar = false;
        this.TopMost = false;
        this.StartPosition = FormStartPosition.Manual;
        this.BackColor = Color.Black;
        // Distinguishes the otherwise identical tool windows for accessibility and tests.
        this.Text = "MetricTile" + MetricTileModel.AllOrder[tileIndex];
        this.AccessibleName = this.Text;
        this.Size = GetDesiredSize();
        this.tile = MetricTileModel.BuildTile(MetricTileModel.AllOrder[tileIndex], new MetricTileFeed());
        this.hoverTimer = new System.Windows.Forms.Timer();
        this.hoverTimer.Interval = HoverPollIntervalMs;
        this.hoverTimer.Tick += OnHoverTick;
    }

    internal int TileIndex
    {
        get { return this.tileIndex; }
    }

    internal MetricTileId MetricId
    {
        get { return MetricTileModel.AllOrder[this.tileIndex]; }
    }

    protected override string LayeredWindowLogName
    {
        get { return this.Text; }
    }

    protected override string LayeredRenderTimingName
    {
        get { return "metrictile.render"; }
    }

    protected override int WindowTransparencyOverridePercent
    {
        get { return this.CurrentSettings.MainWidgetTransparencyOverridePercent; }
    }

    protected override bool CanRenderLayeredWindow()
    {
        return !this.displaySuspended && !this.hiddenForFullscreen;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyMouseClickThroughStyle(this.CurrentSettings.RightTileMouseClickThroughEnabled);
    }

    internal int GetTilePixels()
    {
        Rectangle workArea = this.CurrentSettings.GetWorkAreaForModule(WidgetSettings.ModuleMain);
        return ResolveTilePixels(this.CurrentSettings, this.tileIndex, workArea);
    }

    private float GetTileContentScale()
    {
        return GetTilePixels() / (float)TileDesignUnits;
    }

    internal Size GetDesiredSize()
    {
        int px = GetTilePixels();
        return new Size(px, px);
    }

    internal static int GetTileGapPixels(WidgetSettings settings)
    {
        if (settings != null && settings.RightTileAutoArrangeEnabled)
        {
            Rectangle workArea = settings.GetWorkAreaForModule(WidgetSettings.ModuleMain);
            int count = ResolveEnabledTileOrder(settings).Length;
            AutoTileLayoutMetrics metrics = ResolveAutoTileLayoutMetrics(settings, workArea, count);
            return EdgeColumnSpacing.ResolveGapAfterIndex(
                metrics.DistributedWhitespacePixels,
                0,
                Math.Max(0, count - 1));
        }

        int px = settings != null && settings.MainWidgetTileLargeModeEnabled ? TileLargePixels : TileCompactPixels;
        return (int)Math.Round(TileGapDesignUnits * (px / (float)TileDesignUnits));
    }

    private static int GetRequestedTilePixels(WidgetSettings settings)
    {
        return settings != null && settings.MainWidgetTileLargeModeEnabled
            ? TileLargePixels
            : TileCompactPixels;
    }

    private static int ResolveTilePixels(WidgetSettings settings, int index, Rectangle workArea)
    {
        if (settings != null && settings.RightTileAutoArrangeEnabled && IsTileEnabled(settings, index))
        {
            return ResolveAutoTileLayoutMetrics(
                settings,
                workArea,
                ResolveEnabledTileOrder(settings).Length).TilePixels;
        }

        return GetRequestedTilePixels(settings);
    }

    // Automatic mode retains the requested tile size whenever the bodies fit, then uses 0-100% of
    // the remaining work-area height as distributed whitespace. Only when the bodies themselves do
    // not fit do we shrink them. Manual layout never calls this resolver.
    private static AutoTileLayoutMetrics ResolveAutoTileLayoutMetrics(
        WidgetSettings settings,
        Rectangle workArea,
        int enabledCount)
    {
        AutoTileLayoutMetrics metrics = new AutoTileLayoutMetrics();
        int requestedPixels = GetRequestedTilePixels(settings);
        if (enabledCount <= 0)
        {
            metrics.TilePixels = requestedPixels;
            metrics.DistributedWhitespacePixels = 0;
            return metrics;
        }

        int availableWidth = Math.Max(1, workArea.Width);
        int availableHeight = Math.Max(enabledCount, workArea.Height);
        int tilePixels = Math.Min(requestedPixels, availableWidth);
        if ((long)tilePixels * enabledCount > availableHeight)
        {
            // Even touching tiles cannot retain the requested (possibly 120 px) mode. Use the largest
            // common square that fits every enabled tile. On any work area with N*24 px available,
            // this remains at least MinimumComfortableAutoTilePixels.
            tilePixels = Math.Max(1, Math.Min(tilePixels, availableHeight / enabledCount));
        }

        int distributedWhitespace = 0;
        if (enabledCount == 1)
        {
            tilePixels = Math.Max(1, Math.Min(tilePixels, availableHeight));
        }
        else
        {
            int spacingPercent = Math.Max(
                WidgetSettings.MinColumnButtonGapPixels,
                Math.Min(WidgetSettings.MaxColumnButtonGapPixels, settings.RightTileButtonGapPixels));
            int availableWhitespace = availableHeight - tilePixels * enabledCount;
            distributedWhitespace = EdgeColumnSpacing.ResolveDistributedWhitespacePixels(
                spacingPercent,
                availableWhitespace);

            // 同左列：统一间距模式解算出来的像素级空白优先于百分比。
            if (settings.UnifiedRightTileWhitespaceOverride >= 0)
            {
                distributedWhitespace = Math.Max(
                    0,
                    Math.Min(settings.UnifiedRightTileWhitespaceOverride, availableWhitespace));
            }
        }

        metrics.TilePixels = tilePixels;
        metrics.DistributedWhitespacePixels = distributedWhitespace;
        return metrics;
    }

    // Default placement when a tile has no stored position: the right-edge column, derived from the
    // live work area so a fresh install is tidy at any resolution. Saved per-module visibility
    // filters the automatic column independently of temporary fullscreen/suspend state.
    internal static bool IsTileEnabled(WidgetSettings settings, int index)
    {
        if (settings == null || index < 0 || index >= MetricTileModel.AllOrder.Length)
        {
            return false;
        }

        return !settings.IsColumnModuleHidden(false, MetricTileModel.AllOrder[index].ToString());
    }

    // Automatic placement and settings ordering share the same visible-ID filter.
    internal static Point GetAutoTileLocation(WidgetSettings settings, int index)
    {
        if (settings != null && settings.RightTileAutoArrangeEnabled && IsTileEnabled(settings, index))
        {
            int[] order = ResolveEnabledTileOrder(settings);
            Rectangle[] bounds = ResolveAutoTileBounds(settings);
            for (int i = 0; i < order.Length && i < bounds.Length; i++)
            {
                if (order[i] == index)
                {
                    return bounds[i].Location;
                }
            }
        }

        return GetLegacyAutoTileLocation(settings, index);
    }

    // Automatic arrangement treats every enabled metric/Radar tile as one right-edge column. The
    // stable form index remains tied to MetricTileIds; only the visual slot follows the custom order,
    // so saved per-tile coordinates remain intact and become active again when auto arrange is off.
    internal static Rectangle[] ResolveAutoTileBounds(WidgetSettings settings)
    {
        return ResolveAutoTileBounds(settings, settings.GetWorkAreaForModule(WidgetSettings.ModuleMain));
    }

    internal static Rectangle[] ResolveAutoTileBounds(WidgetSettings settings, Rectangle workArea)
    {
        int[] order = ResolveEnabledTileOrder(settings);
        if (order.Length == 0)
        {
            return new Rectangle[0];
        }

        AutoTileLayoutMetrics metrics = ResolveAutoTileLayoutMetrics(settings, workArea, order.Length);
        int px = metrics.TilePixels;
        int distributedWhitespace = metrics.DistributedWhitespacePixels;
        int gapCount = Math.Max(0, order.Length - 1);
        int totalHeight = px * order.Length + distributedWhitespace;
        int offsetY = Math.Max(
            WidgetSettings.MinColumnGroupOffsetY,
            Math.Min(WidgetSettings.MaxColumnGroupOffsetY, settings.RightTileGroupOffsetY));
        int top = workArea.Top + (workArea.Height - totalHeight) / 2 + offsetY;
        top = Math.Max(workArea.Top, Math.Min(top, Math.Max(workArea.Top, workArea.Bottom - totalHeight)));
        int left = Math.Max(workArea.Left, workArea.Right - px);

        Rectangle[] bounds = new Rectangle[order.Length];
        for (int i = 0; i < order.Length; i++)
        {
            bounds[i] = new Rectangle(left, top, px, px);
            top += px;
            if (i < order.Length - 1)
            {
                top += EdgeColumnSpacing.ResolveGapAfterIndex(distributedWhitespace, i, gapCount);
            }
        }

        return bounds;
    }

    internal static Rectangle ResolveAutoTileGroupBounds(WidgetSettings settings)
    {
        return ResolveAutoTileGroupBounds(settings, settings.GetWorkAreaForModule(WidgetSettings.ModuleMain));
    }

    internal static Rectangle ResolveAutoTileGroupBounds(WidgetSettings settings, Rectangle workArea)
    {
        Rectangle[] bounds = ResolveAutoTileBounds(settings, workArea);
        if (bounds.Length == 0)
        {
            return Rectangle.Empty;
        }

        return Rectangle.FromLTRB(
            bounds[0].Left,
            bounds[0].Top,
            bounds[0].Right,
            bounds[bounds.Length - 1].Bottom);
    }

    internal static int[] ResolveEnabledTileOrder(WidgetSettings settings)
    {
        List<int> order = new List<int>(MetricTileModel.AllTileCount);
        HashSet<int> seen = new HashSet<int>();
        string[] configured = settings == null ? null : settings.RightTileButtonOrder;
        if (configured != null)
        {
            for (int i = 0; i < configured.Length; i++)
            {
                int index = WidgetSettings.IndexOfMetricTile(configured[i]);
                if (index >= 0 && seen.Add(index) && IsTileEnabled(settings, index))
                {
                    order.Add(index);
                }
            }
        }

        for (int i = 0; i < WidgetSettings.MetricTileIds.Length; i++)
        {
            if (seen.Add(i) && IsTileEnabled(settings, i))
            {
                order.Add(i);
            }
        }

        return order.ToArray();
    }

    private static Point GetLegacyAutoTileLocation(WidgetSettings settings, int index)
    {
        Rectangle workArea = settings.GetWorkAreaForModule(WidgetSettings.ModuleMain);
        int px = settings != null && settings.MainWidgetTileLargeModeEnabled ? TileLargePixels : TileCompactPixels;
        int gap = (int)Math.Round(TileGapDesignUnits * (px / (float)TileDesignUnits));
        int stride = px + gap;

        int enabledCount = 0;
        int slot = 0;
        for (int i = 0; i < MetricTileModel.AllOrder.Length; i++)
        {
            if (!IsTileEnabled(settings, i))
            {
                continue;
            }

            if (i == index)
            {
                slot = enabledCount;
            }

            enabledCount++;
        }

        if (!IsTileEnabled(settings, index))
        {
            // Disabled tiles still need distinct fallback bounds for diagnostics and legacy manual
            // editing even though they do not participate in the visible automatic column.
            slot = index;
            enabledCount = MetricTileModel.AllOrder.Length;
        }

        if (enabledCount == 0)
        {
            enabledCount = 1;
        }

        int columnHeight = px * enabledCount + gap * (enabledCount - 1);
        int top = workArea.Top + Math.Max(0, (workArea.Height - columnHeight) / 2) + slot * stride;
        return new Point(Math.Max(workArea.Left, workArea.Right - px), top);
    }

    internal static Rectangle GetTileBounds(WidgetSettings settings, int index)
    {
        return GetTileBounds(
            settings,
            index,
            settings.GetWorkAreaForModule(WidgetSettings.ModuleMain));
    }

    private static Rectangle GetTileBounds(WidgetSettings settings, int index, Rectangle workArea)
    {
        int px = GetRequestedTilePixels(settings);
        if (settings != null && settings.RightTileAutoArrangeEnabled && IsTileEnabled(settings, index))
        {
            int[] order = ResolveEnabledTileOrder(settings);
            Rectangle[] bounds = ResolveAutoTileBounds(settings, workArea);
            for (int i = 0; i < order.Length && i < bounds.Length; i++)
            {
                if (order[i] == index)
                {
                    return bounds[i];
                }
            }
        }

        int left = settings.GetMetricTileLeftX(index);
        int bottom = settings.GetMetricTileBottomY(index);
        if (left == WidgetSettings.AutoTilePosition || bottom == WidgetSettings.AutoTilePosition)
        {
            Point auto = GetAutoTileLocation(settings, index);
            return new Rectangle(auto.X, auto.Y, px, px);
        }

        return new Rectangle(left, bottom - px + 1, px, px);
    }

    public void ApplyRuntimeSettings(WidgetSettings settings)
    {
        this.CurrentSettings = settings.Clone();
        this.CurrentSettings.Normalize();
        ApplyMouseClickThroughStyle(this.CurrentSettings.RightTileMouseClickThroughEnabled);
        SetLayerScale(GetTileContentScale());
        Size desired = GetDesiredSize();
        if (this.Size != desired)
        {
            this.Size = desired;
        }

        if (this.Visible && CanRenderLayeredWindow())
        {
            PositionTile();
            RenderLayeredWindow();
        }
        else
        {
            InvalidateLayeredRenderBuffer();
        }
    }

    public void UpdateFeed(MetricTileFeed feed)
    {
        MetricTileData next = MetricTileModel.BuildTile(this.MetricId, feed);
        if (next.BatteryDrainAlertActive != this.tile.BatteryDrainAlertActive)
        {
            this.batteryDrainAlertStartTick = Environment.TickCount;
            this.batteryDrainAlertFlashOn = next.BatteryDrainAlertActive;
        }

        if (!HasVisibleChange(this.tile, next))
        {
            this.tile = next;
            return;
        }

        this.tile = next;
        InvalidateLayeredRenderBuffer();
        if (this.Visible && CanRenderLayeredWindow())
        {
            RenderLayeredWindow();
        }
    }

    private static bool HasVisibleChange(MetricTileData a, MetricTileData b)
    {
        if (a == null || b == null)
        {
            return true;
        }

        if (a.CenterValue != b.CenterValue ||
            a.CenterSuffix != b.CenterSuffix ||
            a.NetworkConnected != b.NetworkConnected ||
            a.NetworkDownValue != b.NetworkDownValue ||
            a.NetworkDownUnit != b.NetworkDownUnit ||
            a.NetworkUpValue != b.NetworkUpValue ||
            a.NetworkUpUnit != b.NetworkUpUnit ||
            a.EasterEggVisual != b.EasterEggVisual ||
            a.EasterEggSecondLine != b.EasterEggSecondLine ||
            a.AlertIconVisible != b.AlertIconVisible ||
            a.BatteryDrainAlertActive != b.BatteryDrainAlertActive ||
            a.Accent.ToArgb() != b.Accent.ToArgb() ||
            a.CenterAccent.ToArgb() != b.CenterAccent.ToArgb() ||
            Math.Abs(a.OuterPercent - b.OuterPercent) >= 0.5 ||
            Math.Abs(a.InnerPercent - b.InnerPercent) >= 0.5 ||
            (a.AlertPercent >= 80.0) != (b.AlertPercent >= 80.0))
        {
            return true;
        }

        return !PulseLevelsEqual(a.NetworkDownPulses, b.NetworkDownPulses) ||
            !PulseLevelsEqual(a.NetworkUpPulses, b.NetworkUpPulses) ||
            !GuardsEqual(a.Guards, b.Guards);
    }

    private static bool PulseLevelsEqual(int[] a, int[] b)
    {
        if (a == null || b == null)
        {
            return a == b;
        }

        if (a.Length != b.Length)
        {
            return false;
        }

        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] != b[i])
            {
                return false;
            }
        }

        return true;
    }

    private static bool GuardsEqual(List<MetricTileGuardEntry> a, List<MetricTileGuardEntry> b)
    {
        if (a == null || b == null)
        {
            return a == b;
        }

        if (a.Count != b.Count)
        {
            return false;
        }

        for (int i = 0; i < a.Count; i++)
        {
            if (a[i].Active != b[i].Active || a[i].Label != b[i].Label)
            {
                return false;
            }
        }

        return true;
    }

    public void ShowTile()
    {
        SetLayerScale(GetTileContentScale());
        this.Size = GetDesiredSize();
        PositionTile();
        if (!CanRenderLayeredWindow())
        {
            HideTile();
            return;
        }

        if (!this.Visible)
        {
            Show();
        }

        NativeMethods.SetWindowPos(
            this.Handle,
            GetLayeredWidgetInsertAfter(true, this.CurrentSettings.CodexPetZOrderProtectionEnabled),
            this.Left,
            this.Top,
            this.Width,
            this.Height,
            NativeMethods.SWP_NOACTIVATE |
            NativeMethods.SWP_NOOWNERZORDER |
            NativeMethods.SWP_FRAMECHANGED |
            NativeMethods.SWP_SHOWWINDOW);
        this.hoverTimer.Start();
        RenderLayeredWindow();
    }

    public void HideTile()
    {
        this.hoverTimer.Stop();
        if (this.pointerInside)
        {
            this.pointerInside = false;
            RaiseHover(false);
        }

        this.pendingInside = -1;
        this.pendingTicks = 0;
        if (this.Visible)
        {
            Hide();
        }
    }

    public void SetDisplaySuspended(bool suspended)
    {
        if (this.displaySuspended == suspended)
        {
            return;
        }

        this.displaySuspended = suspended;
        if (suspended)
        {
            HideTile();
        }

        ResetDisplayRenderResources();
    }

    public void SetHiddenForFullscreen(bool hidden)
    {
        if (this.hiddenForFullscreen == hidden)
        {
            return;
        }

        this.hiddenForFullscreen = hidden;
        if (hidden)
        {
            HideTile();
            return;
        }

        // Visibility policy transitions must be symmetric. HideTile() clears WinForms Visible and
        // stops hover polling, so clearing only the policy flag would leave the tile permanently
        // absent until a settings reload or display-recovery pass rebuilt the presentation.
        ShowTile();
    }

    public void RefreshBurnInPosition()
    {
        if (this.Visible && CanRenderLayeredWindow() && ShouldRefreshBurnInPosition())
        {
            PositionTile();
            RenderLayeredWindow(false);
        }
    }

    public void RecoverAfterDisplayResume()
    {
        ResetDisplayRenderResources();
        if (this.Visible)
        {
            PositionTile();
            InvalidateLayeredRenderBuffer();
            RenderLayeredWindow();
        }
    }

    private void PositionTile()
    {
        Rectangle workArea = this.CurrentSettings.GetWorkAreaForModule(WidgetSettings.ModuleMain);
        Rectangle bounds = GetTileBounds(this.CurrentSettings, this.tileIndex, workArea);
        if (this.Size != bounds.Size)
        {
            // Display changes can alter the auto-fit size without a settings mutation. Keep the HWND,
            // content scale and authored drawing canvas on the exact same resolved square.
            SetLayerScale(bounds.Width / (float)TileDesignUnits);
            this.Size = bounds.Size;
            InvalidateLayeredRenderBuffer();
        }

        this.Location = ApplySelfTestOffscreenOffset(
            ResolveRuntimeTileLocation(this.CurrentSettings, this.tileIndex, workArea, bounds));
    }

    internal static Point ResolveRuntimeTileLocation(
        WidgetSettings settings,
        int index,
        Rectangle workArea,
        Rectangle tileBounds)
    {
        Point baseLocation = tileBounds.Location;
        if (settings != null && settings.RightTileAutoArrangeEnabled && IsTileEnabled(settings, index))
        {
            int[] order = ResolveEnabledTileOrder(settings);
            Rectangle[] runtimeBounds = ResolveAutoRuntimeTileBounds(settings, workArea);
            for (int i = 0; i < order.Length && i < runtimeBounds.Length; i++)
            {
                if (order[i] == index)
                {
                    return runtimeBounds[i].Location;
                }
            }
        }

        // Manual mode intentionally retains the historical per-window clamp semantics: a stored tile
        // is an independent surface and must not be moved merely because another tile reaches an edge.
        return BurnInProtection.ApplyRuntimeOffset(
            baseLocation,
            tileBounds.Size,
            workArea,
            BurnInProtection.MetricTileColumnSalt);
    }

    internal static Rectangle[] ResolveAutoRuntimeTileBounds(WidgetSettings settings, Rectangle workArea)
    {
        Rectangle[] baseBounds = ResolveAutoTileBounds(settings, workArea);
        if (baseBounds.Length == 0)
        {
            return baseBounds;
        }

        // Clamp the envelope exactly once, then distribute that one delta. Applying the same salt to
        // ten child rectangles is not sufficient: per-child edge clamps can turn the same raw offset
        // into different deltas and make the column overlap or go ragged at the top/bottom.
        Rectangle groupBounds = Rectangle.FromLTRB(
            baseBounds[0].Left,
            baseBounds[0].Top,
            baseBounds[0].Right,
            baseBounds[baseBounds.Length - 1].Bottom);
        Point runtimeGroupLocation = BurnInProtection.ApplyRuntimeOffset(
            groupBounds.Location,
            groupBounds.Size,
            workArea,
            BurnInProtection.ResolveEdgeColumnSalt(
                settings != null && settings.UnifiedColumnSpacingEnabled,
                BurnInProtection.MetricTileColumnSalt));
        Rectangle[] runtimeBounds = new Rectangle[baseBounds.Length];
        for (int i = 0; i < baseBounds.Length; i++)
        {
            runtimeBounds[i] = new Rectangle(
                ApplyRuntimeGroupDelta(baseBounds[i], groupBounds, runtimeGroupLocation),
                baseBounds[i].Size);
        }

        return runtimeBounds;
    }

    // Pure distribution seam used by the layout self-test. runtimeGroupLocation is already clamped
    // against the group envelope, so every tile receives the exact same X/Y delta.
    private static Point ApplyRuntimeGroupDelta(
        Rectangle tileBounds,
        Rectangle groupBounds,
        Point runtimeGroupLocation)
    {
        return new Point(
            tileBounds.Left + runtimeGroupLocation.X - groupBounds.Left,
            tileBounds.Top + runtimeGroupLocation.Y - groupBounds.Top);
    }

    protected override int PresentationLuminancePercent
    {
        get
        {
            return this.burnInVisualLevel != BurnInVisualLevel.Normal && !this.burnInPresentationRestored
                ? BurnInProtection.LevelOneLuminancePercent
                : 100;
        }
    }

    public bool SetBurnInVisualState(BurnInVisualLevel level, bool restoreRightGroupPresentation)
    {
        BurnInVisualLevel normalized = BurnInProtection.NormalizeVisualLevel(level);
        bool restored = normalized != BurnInVisualLevel.Normal && restoreRightGroupPresentation;
        // burnInVisualLevel 存的是「呈现级别」：悬停揭示时为 Normal，中心文字、原色、亮度一起恢复。
        BurnInVisualLevel presented = BurnInProtection.ResolvePresentedVisualLevel(normalized, restored);
        if (this.burnInVisualLevel == presented && this.burnInPresentationRestored == restored)
        {
            return false;
        }

        this.burnInVisualLevel = presented;
        this.burnInPresentationRestored = restored;
        InvalidateLayeredRenderBuffer();
        if (this.Visible && CanRenderLayeredWindow())
        {
            RenderLayeredWindow();
        }

        return true;
    }

    internal BurnInVisualLevel PresentedBurnInVisualLevel
    {
        get { return this.burnInVisualLevel; }
    }

    // The expand panel counts as part of this tile: moving the pointer onto it must not collapse it.
    internal Rectangle ExpandKeepAliveBounds { get; set; }

    private void OnHoverTick(object sender, EventArgs e)
    {
        if (!this.Visible || !CanRenderLayeredWindow())
        {
            return;
        }

        // Use the visible tile's existing timer and repaint only on phase changes. Anchoring
        // the phase to elapsed time avoids drift when a UI tick is delayed.
        if (this.tile.BatteryDrainAlertActive)
        {
            uint elapsed = unchecked((uint)(Environment.TickCount - this.batteryDrainAlertStartTick));
            bool flashOn = (elapsed / BatteryDrainAlertHalfPeriodMs) % 2 == 0;
            if (this.batteryDrainAlertFlashOn != flashOn)
            {
                this.batteryDrainAlertFlashOn = flashOn;
                InvalidateLayeredRenderBuffer();
                RenderLayeredWindow();
            }
        }

        Point cursor = this.cursorPositionProvider();
        bool inside = new Rectangle(this.Location, this.Size).Contains(cursor);
        if (!inside && this.pointerInside)
        {
            Rectangle keepAlive = this.ExpandKeepAliveBounds;
            if (keepAlive.Width > 0 && keepAlive.Height > 0 && keepAlive.Contains(cursor))
            {
                inside = true;
            }
        }

        if (inside == this.pointerInside)
        {
            this.pendingInside = -1;
            this.pendingTicks = 0;
            return;
        }

        int desired = inside ? 1 : 0;
        if (desired != this.pendingInside)
        {
            this.pendingInside = desired;
            this.pendingTicks = 0;
        }

        this.pendingTicks++;
        if (this.pendingTicks < (inside ? HoverEnterTicks : HoverExitTicks))
        {
            return;
        }

        this.pendingInside = -1;
        this.pendingTicks = 0;
        this.pointerInside = inside;
        InvalidateLayeredRenderBuffer();
        RenderLayeredWindow();
        RaiseHover(inside);
    }

    private void RaiseHover(bool entered)
    {
        EventHandler<MetricTileHoverEventArgs> handler = this.TileHoverChanged;
        if (handler != null)
        {
            handler(this, new MetricTileHoverEventArgs(entered ? this.tileIndex : -1));
        }
    }

    // ── Drawing ──────────────────────────────────────────────────────────
    protected override void DrawWindowContent(Graphics g)
    {
        DrawTileContent(g);
    }

    internal void DrawTileContent(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;

        int px = GetTilePixels();
        DrawTile(g, new RectangleF(0, 0, px, px), this.tile, this.pointerInside || this.renderSampleHoverOverride);
    }

    private void DrawTile(Graphics g, RectangleF bounds, MetricTileData data, bool hovered)
    {
        if (data == null)
        {
            return;
        }

        float radius = S(TileLogicalRadius);
        bool batteryDrainFlash = data.BatteryDrainAlertActive && this.batteryDrainAlertFlashOn;
        bool alert = data.AlertPercent >= 80.0 || batteryDrainFlash;
        Color accent = alert ? DesignTokens.Colors.DangerStrong : data.Accent;

        using (GraphicsPath path = RoundedRectangle(new RectangleF(bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1), radius))
        using (SolidBrush fill = new SolidBrush(DesignTokens.WithAlpha(DesignTokens.Colors.Surface, 214)))
        {
            g.FillPath(fill, path);
            using (Pen border = new Pen(
                hovered ? DesignTokens.WithAlpha(accent, 240) : DesignTokens.White(38),
                hovered ? Math.Max(1.0f, S(1.5f)) : 1.0f))
            {
                g.DrawPath(border, path);
            }
        }

        float labelHeight = bounds.Height * 0.20f;
        RectangleF labelRect = new RectangleF(bounds.X, bounds.Y + bounds.Height * 0.055f, bounds.Width, labelHeight);
        using (Font labelFont = new Font("Segoe UI", Math.Max(6.0f, labelHeight * 0.74f), FontStyle.Bold, GraphicsUnit.Pixel))
        using (SolidBrush labelBrush = new SolidBrush(DesignTokens.WithAlpha(accent, 255)))
        using (StringFormat format = CenterFormat())
        {
            g.DrawString(data.Label, labelFont, labelBrush, labelRect, format);
        }

        if (data.Id == MetricTileId.Network)
        {
            DrawNetworkTrafficTile(g, bounds, data);
            return;
        }

        float ringTop = bounds.Y + bounds.Height * 0.235f;
        float ringSize = Math.Min(bounds.Width * 0.78f, bounds.Height - (ringTop - bounds.Y) - bounds.Height * 0.045f);
        RectangleF ringBox = new RectangleF(
            bounds.X + (bounds.Width - ringSize) / 2.0f,
            ringTop,
            ringSize,
            ringSize);

        if (data.Guards != null && data.OuterPercent < 0.0 && data.InnerPercent < 0.0)
        {
            DrawGuardDots(g, ringBox, data.Guards);
            return;
        }

        float outerStroke = Math.Max(1.5f, ringSize * 0.115f);
        bool strongInnerRing = MetricTileModel.IsAntigravityTile(data.Id);
        float innerStroke = Math.Max(1.2f, ringSize * (strongInnerRing ? 0.085f : 0.090f));
        float innerInset = outerStroke + Math.Max(1.0f, ringSize * 0.045f);

        DrawRing(
            g,
            ringBox,
            outerStroke,
            data.OuterPercent,
            ResolveBurnInRingColor(accent, this.burnInVisualLevel, this.burnInPresentationRestored),
            255);
        if (data.InnerPercent >= 0.0)
        {
            RectangleF innerBox = RectangleF.Inflate(ringBox, -innerInset, -innerInset);
            // MEM's inner ring is itself the severity signal, so preserve its green/yellow/red
            // state even when the outer ring and centre enter the shared alert treatment.
            Color innerAccent = alert && data.Id != MetricTileId.Memory
                ? DesignTokens.Colors.Warning
                : data.InnerAccent;
            DrawRing(
                g,
                innerBox,
                innerStroke,
                data.InnerPercent,
                ResolveBurnInRingColor(innerAccent, this.burnInVisualLevel, this.burnInPresentationRestored),
                strongInnerRing ? 255 : 190);
        }

        if (ShouldDrawCenterText(this.burnInVisualLevel))
        {
            DrawCenterValue(g, ringBox, data, alert);
        }

        if (batteryDrainFlash || data.AlertIconVisible)
        {
            DrawAlertDot(g, bounds, batteryDrainFlash ? DesignTokens.Colors.DangerStrong : DesignTokens.Colors.Warning);
        }
    }

    private void DrawNetworkTrafficTile(Graphics g, RectangleF bounds, MetricTileData data)
    {
        Color down = data.NetworkConnected ? DesignTokens.Colors.NetworkDown : DesignTokens.Colors.GlyphMuted;
        Color up = data.NetworkConnected ? DesignTokens.Colors.NetworkUp : DesignTokens.Colors.GlyphMuted;
        down = ResolveBurnInRingColor(down, this.burnInVisualLevel, this.burnInPresentationRestored);
        up = ResolveBurnInRingColor(up, this.burnInVisualLevel, this.burnInPresentationRestored);

        float left = bounds.X + S(4.0f);
        float top = bounds.Y + S(16.0f);
        float bottom = bounds.Bottom - S(4.0f);
        float width = bounds.Width - S(8.0f);
        float gap = S(2.0f);
        float laneHeight = (bottom - top - gap) / 2.0f;
        RectangleF downLane = new RectangleF(left, top, width, laneHeight);
        RectangleF upLane = new RectangleF(left, top + laneHeight + gap, width, laneHeight);

        // Two horizontal rows make direction + value the primary reading order at 60 px.
        // The split line encodes the down/up boundary without implying a percentage scale.
        float dividerY = downLane.Bottom + gap / 2.0f;
        float dividerMid = left + width / 2.0f;
        using (Pen downDivider = new Pen(DesignTokens.WithAlpha(down, 105), Math.Max(1.0f, S(1.0f))))
        using (Pen upDivider = new Pen(DesignTokens.WithAlpha(up, 90), Math.Max(1.0f, S(1.0f))))
        {
            g.DrawLine(downDivider, left + S(1.0f), dividerY, dividerMid, dividerY);
            g.DrawLine(upDivider, dividerMid, dividerY, left + width - S(1.0f), dividerY);
        }

        DrawNetworkLane(
            g,
            downLane,
            "↓",
            data.NetworkDownValue,
            data.NetworkDownUnit,
            data.NetworkDownPulses,
            down);
        DrawNetworkLane(
            g,
            upLane,
            "↑",
            data.NetworkUpValue,
            data.NetworkUpUnit,
            data.NetworkUpPulses,
            up);

        float dot = Math.Max(2.0f, S(3.0f));
        RectangleF statusDot = new RectangleF(
            bounds.X + bounds.Width * 0.65f,
            bounds.Y + bounds.Height * 0.095f,
            dot,
            dot);
        Color status = data.NetworkConnected ? data.Accent : DesignTokens.Colors.DangerStrong;
        using (SolidBrush brush = new SolidBrush(DesignTokens.WithAlpha(status, 240)))
        {
            g.FillEllipse(brush, statusDot);
        }
    }

    private void DrawNetworkLane(
        Graphics g,
        RectangleF lane,
        string direction,
        string value,
        string unit,
        int[] pulses,
        Color color)
    {
        float directionWidth = S(9.0f);
        RectangleF directionRect = new RectangleF(lane.X, lane.Y, directionWidth, lane.Height);
        using (Font directionFont = new Font(
            DesignTokens.MonoFontFamily,
            Math.Max(7.0f, S(10.0f)),
            FontStyle.Bold,
            GraphicsUnit.Pixel))
        using (SolidBrush directionBrush = new SolidBrush(DesignTokens.WithAlpha(color, 255)))
        using (StringFormat format = CenterFormat())
        {
            g.DrawString(direction, directionFont, directionBrush, directionRect, format);
        }

        if (ShouldDrawCenterText(this.burnInVisualLevel))
        {
            float pulseReserve = S(15.0f);
            RectangleF rateArea = new RectangleF(
                lane.X + directionWidth,
                lane.Y,
                Math.Max(S(20.0f), lane.Width - directionWidth - pulseReserve),
                lane.Height);
            DrawNetworkRate(g, rateArea, value, unit, color);
        }

        int pulseCount = 5;
        float barWidth = Math.Max(1.0f, S(1.5f));
        float barGap = Math.Max(1.0f, S(1.0f));
        float pulseWidth = pulseCount * barWidth + (pulseCount - 1) * barGap;
        float pulseLeft = lane.Right - pulseWidth - S(1.0f);
        float baseline = lane.Bottom - S(2.0f);
        float maxHeight = Math.Max(5.0f, lane.Height - S(5.0f));
        using (Pen baselinePen = new Pen(DesignTokens.WithAlpha(color, 80), Math.Max(1.0f, S(1.0f))))
        {
            g.DrawLine(baselinePen, pulseLeft, baseline, pulseLeft + pulseWidth, baseline);
        }

        for (int i = 0; i < pulseCount; i++)
        {
            int level = pulses != null && i < pulses.Length
                ? (int)MetricTileModel.Clamp(pulses[i], 1.0, 9.0)
                : 1;
            float height = Math.Max(1.0f, maxHeight * level / 9.0f);
            RectangleF bar = new RectangleF(
                pulseLeft + i * (barWidth + barGap),
                baseline - height,
                barWidth,
                height);
            int alpha = 90 + level * 17;
            using (SolidBrush brush = new SolidBrush(DesignTokens.WithAlpha(color, Math.Min(243, alpha))))
            {
                g.FillRectangle(brush, bar);
            }
        }
    }

    // The magnitude, not the value, is what a glance at a 60 px tile needs first: 900 K and 900 M
    // are three orders apart but render almost identically. Colouring the number by unit makes that
    // jump readable without reading the one-letter suffix. The suffix itself keeps the lane's
    // down/up colour, so direction stays encoded too.
    internal static Color ResolveNetworkRateValueColor(string unit)
    {
        if (string.Equals(unit, "M", StringComparison.Ordinal))
        {
            return DesignTokens.Colors.Warning;
        }

        if (string.Equals(unit, "G", StringComparison.Ordinal))
        {
            return DesignTokens.Colors.AccentAlt;
        }

        // "K" and the disconnected "--" (empty unit) keep the neutral reading colour.
        return DesignTokens.Colors.TextStrong;
    }

    private void DrawNetworkRate(Graphics g, RectangleF rateArea, string value, string unit, Color unitColor)
    {
        value = string.IsNullOrEmpty(value) ? "--" : value;
        unit = unit ?? string.Empty;
        float valueSize = value.Length >= 4
            ? S(9.5f)
            : (value.Length >= 3 ? S(11.0f) : S(13.0f));
        using (Font valueFont = new Font(
            DesignTokens.MonoFontFamily,
            Math.Max(7.0f, valueSize),
            FontStyle.Bold,
            GraphicsUnit.Pixel))
        using (Font unitFont = new Font(
            DesignTokens.MonoFontFamily,
            Math.Max(5.5f, S(6.5f)),
            FontStyle.Bold,
            GraphicsUnit.Pixel))
        using (SolidBrush valueBrush = new SolidBrush(ResolveNetworkRateValueColor(unit)))
        using (SolidBrush unitBrush = new SolidBrush(DesignTokens.WithAlpha(unitColor, 255)))
        using (StringFormat near = new StringFormat(StringFormatFlags.NoWrap))
        {
            near.Alignment = StringAlignment.Near;
            near.LineAlignment = StringAlignment.Center;
            SizeF valueMeasure = g.MeasureString(value, valueFont, PointF.Empty, StringFormat.GenericTypographic);
            SizeF unitMeasure = unit.Length == 0
                ? SizeF.Empty
                : g.MeasureString(unit, unitFont, PointF.Empty, StringFormat.GenericTypographic);
            float total = valueMeasure.Width + unitMeasure.Width;
            float start = rateArea.X + Math.Max(0.0f, (rateArea.Width - total) / 2.0f);
            RectangleF rateRect = new RectangleF(start, rateArea.Y, rateArea.Width, rateArea.Height);
            g.DrawString(value, valueFont, valueBrush, rateRect, near);
            if (unit.Length > 0)
            {
                RectangleF unitRect = new RectangleF(
                    start + valueMeasure.Width,
                    rateArea.Y + S(0.5f),
                    unitMeasure.Width + S(1.0f),
                    rateArea.Height);
                g.DrawString(unit, unitFont, unitBrush, unitRect, near);
            }
        }
    }

    private void DrawRing(Graphics g, RectangleF box, float stroke, double percent, Color color, int alpha)
    {
        if (box.Width <= stroke * 2.0f || box.Height <= stroke * 2.0f)
        {
            return;
        }

        RectangleF arcBox = new RectangleF(
            box.X + stroke / 2.0f,
            box.Y + stroke / 2.0f,
            box.Width - stroke,
            box.Height - stroke);

        using (Pen track = new Pen(DesignTokens.White(26), stroke))
        {
            g.DrawEllipse(track, arcBox);
        }

        if (percent <= 0.0)
        {
            return;
        }

        float sweep = (float)(MetricTileModel.Clamp(percent, 0.0, 100.0) / 100.0 * 360.0);
        sweep = Math.Max(1.5f, sweep);
        using (Pen arc = new Pen(DesignTokens.WithAlpha(color, alpha), stroke))
        {
            arc.StartCap = LineCap.Round;
            arc.EndCap = LineCap.Round;
            g.DrawArc(arc, arcBox, -90.0f, sweep);
        }
    }

    internal static Color ResolveBurnInRingColor(Color color, BurnInVisualLevel level)
    {
        return ResolveBurnInRingColor(color, level, false);
    }

    internal static Color ResolveBurnInRingColor(
        Color color,
        BurnInVisualLevel level,
        bool restoreOriginalColor)
    {
        return BurnInProtection.NormalizeVisualLevel(level) == BurnInVisualLevel.LevelTwo &&
            !restoreOriginalColor
            ? BurnInProtection.InvertColor(color)
            : color;
    }

    internal static bool ShouldDrawCenterText(BurnInVisualLevel level)
    {
        return BurnInProtection.NormalizeVisualLevel(level) != BurnInVisualLevel.LevelTwo;
    }

    private void DrawCenterValue(Graphics g, RectangleF ringBox, MetricTileData data, bool alert)
    {
        string text = string.IsNullOrEmpty(data.CenterValue) ? "--" : data.CenterValue;
        string suffix = data.CenterSuffix ?? string.Empty;
        Color color = alert
            ? DesignTokens.Colors.DangerText
            : (data.CenterAccent.IsEmpty ? DesignTokens.Colors.TextStrong : data.CenterAccent);
        float basis = ringBox.Height * (suffix.Length > 0
            ? (text.Length >= 3 ? 0.31f : 0.36f)
            : (text.Length >= 3 ? 0.31f : 0.42f));
        if (MetricTileModel.IsAntigravityTile(data.Id))
            basis = ringBox.Height * (text.Length >= 3 ? 0.27f : 0.34f);
        using (Font font = new Font("Segoe UI", Math.Max(7.0f, basis), FontStyle.Bold, GraphicsUnit.Pixel))
        using (SolidBrush brush = new SolidBrush(color))
        using (StringFormat format = CenterFormat())
        {
            if (suffix.Length == 0)
            {
                g.DrawString(text, font, brush, ringBox, format);
                return;
            }

            // A suffix must not move the primary reading away from the physical centre of the
            // ring. The unit uses the otherwise empty lower interior, with enough inset to avoid
            // touching the battery arc at the fixed 60 px tile size.
            RectangleF valueRect = ringBox;
            RectangleF suffixRect = new RectangleF(
                ringBox.X,
                ringBox.Y + ringBox.Height * 0.70f,
                ringBox.Width,
                ringBox.Height * 0.20f);
            g.DrawString(text, font, brush, valueRect, format);
            using (Font suffixFont = new Font(
                "Segoe UI",
                Math.Max(5.0f, ringBox.Height * 0.14f),
                FontStyle.Bold,
                GraphicsUnit.Pixel))
            {
                g.DrawString(suffix, suffixFont, brush, suffixRect, format);
            }
        }
    }

    private void DrawGuardDots(Graphics g, RectangleF box, List<MetricTileGuardEntry> guards)
    {
        float pad = box.Width * 0.16f;
        float cell = (box.Width - pad) / 2.0f;
        float dot = Math.Max(3.0f, cell * 0.56f);
        for (int i = 0; i < 4; i++)
        {
            int row = i / 2;
            int col = i % 2;
            float cx = box.X + col * (cell + pad) + cell / 2.0f;
            float cy = box.Y + row * (cell + pad) + cell / 2.0f;
            bool active = guards != null && i < guards.Count && guards[i].Active;
            Color accent = guards != null && i < guards.Count ? guards[i].Accent : DesignTokens.Colors.GlyphMuted;
            RectangleF dotBox = new RectangleF(cx - dot / 2.0f, cy - dot / 2.0f, dot, dot);
            if (active)
            {
                using (SolidBrush glow = new SolidBrush(DesignTokens.WithAlpha(accent, 70)))
                {
                    g.FillEllipse(glow, RectangleF.Inflate(dotBox, dot * 0.32f, dot * 0.32f));
                }
            }

            using (SolidBrush brush = new SolidBrush(active
                ? DesignTokens.WithAlpha(accent, 255)
                : DesignTokens.White(40)))
            {
                g.FillEllipse(brush, dotBox);
            }
        }
    }

    private void DrawAlertDot(Graphics g, RectangleF bounds, Color color)
    {
        float size = bounds.Width * 0.14f;
        RectangleF dot = new RectangleF(
            bounds.Right - size - bounds.Width * 0.10f,
            bounds.Y + bounds.Height * 0.075f,
            size,
            size);
        using (SolidBrush brush = new SolidBrush(DesignTokens.WithAlpha(color, 235)))
        {
            g.FillEllipse(brush, dot);
        }
    }

    private static StringFormat CenterFormat()
    {
        StringFormat format = new StringFormat(StringFormatFlags.NoWrap);
        format.Alignment = StringAlignment.Center;
        format.LineAlignment = StringAlignment.Center;
        format.Trimming = StringTrimming.None;
        return format;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && this.hoverTimer != null)
        {
            this.hoverTimer.Stop();
            this.hoverTimer.Dispose();
        }

        base.Dispose(disposing);
    }

    // ── Test / harness seams ─────────────────────────────────────────────
    internal Func<Point> CursorPositionProviderForTest
    {
        set { this.cursorPositionProvider = value ?? (delegate { return Cursor.Position; }); }
    }

    internal void UpdateFeedForRenderSample(MetricTileFeed feed)
    {
        this.tile = MetricTileModel.BuildTile(this.MetricId, feed);
    }

    internal void SetHoveredForRenderSample(bool hovered)
    {
        this.renderSampleHoverOverride = hovered;
    }

    internal void SetBurnInVisualStateForRenderSample(BurnInVisualLevel level, bool restoreRightGroupPresentation)
    {
        BurnInVisualLevel normalized = BurnInProtection.NormalizeVisualLevel(level);
        this.burnInPresentationRestored =
            normalized != BurnInVisualLevel.Normal && restoreRightGroupPresentation;
        this.burnInVisualLevel = BurnInProtection.ResolvePresentedVisualLevel(
            normalized,
            this.burnInPresentationRestored);
    }

    private static void AssertAutoColumnReachable(
        WidgetSettings settings,
        Rectangle workArea,
        string scenario)
    {
        int[] order = ResolveEnabledTileOrder(settings);
        Rectangle[] bounds = ResolveAutoTileBounds(settings, workArea);
        if (bounds.Length != order.Length || bounds.Length == 0)
        {
            throw new InvalidOperationException(scenario + ": enabled order and auto bounds must match.");
        }

        int resolvedPixels = ResolveTilePixels(settings, order[0], workArea);
        for (int i = 0; i < bounds.Length; i++)
        {
            Rectangle current = bounds[i];
            if (current.Width != resolvedPixels || current.Height != resolvedPixels ||
                current.Width <= 0 || !workArea.Contains(current))
            {
                throw new InvalidOperationException(
                    scenario + ": every enabled tile must use the resolved square and remain reachable inside the work area.");
            }

            if (i > 0 && current.Top < bounds[i - 1].Bottom)
            {
                throw new InvalidOperationException(scenario + ": automatic tiles must never overlap.");
            }

            if (GetTileBounds(settings, order[i], workArea) != current)
            {
                throw new InvalidOperationException(
                    scenario + ": GetTileBounds must use the same size and slot as the automatic layout resolver.");
            }
        }
    }

    internal static void RunSelfTest()
    {
        WidgetSettings settings = WidgetSettings.CreateDefaults();
        settings.Normalize();

        int powerIndex = Array.IndexOf(MetricTileModel.AllOrder, MetricTileId.Power);
        using (MetricTileForm powerTile = new MetricTileForm(settings, powerIndex))
        using (Bitmap frame = new Bitmap(TileCompactPixels, TileCompactPixels))
        using (Graphics graphics = Graphics.FromImage(frame))
        {
            MetricTileFeed powerFeed = new MetricTileFeed
            {
                Power = new PowerStripSnapshot { BatteryPercentKnown = true, BatteryPercent = 78, PluggedIn = true }
            };
            powerTile.UpdateFeed(powerFeed);
            powerTile.DrawTileContent(graphics);
            int normalDotPixel = frame.GetPixel(50, 8).ToArgb();

            powerFeed.Power.BatteryDrainAlertActive = true;
            powerTile.UpdateFeed(powerFeed);
            graphics.Clear(Color.Transparent);
            powerTile.DrawTileContent(graphics);
            int alertDotPixel = frame.GetPixel(50, 8).ToArgb();

            powerTile.batteryDrainAlertFlashOn = false;
            graphics.Clear(Color.Transparent);
            powerTile.DrawTileContent(graphics);
            if (alertDotPixel == normalDotPixel || frame.GetPixel(50, 8).ToArgb() != normalDotPixel)
            {
                throw new InvalidOperationException("PWR must show the battery drain marker only in the on phase.");
            }
        }

        Color burnInSample = Color.FromArgb(255, 14, 62, 201);
        if (ResolveBurnInRingColor(burnInSample, BurnInVisualLevel.LevelOne).ToArgb() != burnInSample.ToArgb() ||
            ResolveBurnInRingColor(burnInSample, BurnInVisualLevel.LevelTwo).ToArgb() != BurnInProtection.InvertColor(burnInSample).ToArgb() ||
            ResolveBurnInRingColor(burnInSample, BurnInVisualLevel.LevelTwo, true).ToArgb() != burnInSample.ToArgb() ||
            !ShouldDrawCenterText(BurnInVisualLevel.LevelOne) ||
            ShouldDrawCenterText(BurnInVisualLevel.LevelTwo))
        {
            throw new InvalidOperationException(
                "Metric tile level-two protection must restore original ring colours on hover without restoring center text.");
        }

        MetricTileData networkBefore = new MetricTileData
        {
            Id = MetricTileId.Network,
            NetworkConnected = true,
            NetworkDownValue = "58",
            NetworkDownUnit = "K",
            NetworkUpValue = "17",
            NetworkUpUnit = "K",
            NetworkDownPulses = new int[] { 2, 4, 3, 9, 7 },
            NetworkUpPulses = new int[] { 2, 3, 2, 9, 7 }
        };
        MetricTileData networkAfter = new MetricTileData
        {
            Id = MetricTileId.Network,
            NetworkConnected = true,
            NetworkDownValue = "58",
            NetworkDownUnit = "K",
            NetworkUpValue = "18",
            NetworkUpUnit = "K",
            NetworkDownPulses = new int[] { 2, 4, 3, 9, 7 },
            NetworkUpPulses = new int[] { 2, 3, 2, 9, 8 }
        };
        if (!HasVisibleChange(networkBefore, networkAfter))
        {
            throw new InvalidOperationException(
                "Network upload rate or pulse changes must invalidate the independent tile render buffer.");
        }

        // Spec: 60x60 real screen pixels, independent of display DPI.
        using (MetricTileForm tile = new MetricTileForm(settings, 0))
        {
            Size desired = tile.GetDesiredSize();
            if (desired.Width != TileCompactPixels || desired.Height != TileCompactPixels)
            {
                throw new InvalidOperationException(
                    "Compact tile must be " + TileCompactPixels + "x" + TileCompactPixels +
                    " px regardless of display DPI; got " + desired.Width + "x" + desired.Height + ".");
            }
        }

        // Unplaced tiles fall back to the right-edge column, each in its own slot.
        int gap = GetTileGapPixels(settings);
        Rectangle first = GetTileBounds(settings, 0);
        Rectangle second = GetTileBounds(settings, 1);
        if (second.Top - first.Top != TileCompactPixels + gap)
        {
            throw new InvalidOperationException("Auto-placed tiles must stack one stride apart.");
        }

        Rectangle workArea = settings.GetWorkAreaForModule(WidgetSettings.ModuleMain);
        if (first.Right != workArea.Right)
        {
            throw new InvalidOperationException("Auto-placed tiles must sit flush against the right work-area edge.");
        }

        // A stored position must win over the auto column, per tile, which is what makes each tile
        // independently placeable in the layout editor.
        WidgetSettings placed = WidgetSettings.CreateDefaults();
        placed.RightTileAutoArrangeEnabled = false;
        placed.SetMetricTilePosition(3, 100, 400);
        placed.Normalize();
        Rectangle moved = GetTileBounds(placed, 3);
        if (moved.Left != 100 || moved.Bottom - 1 != 400)
        {
            throw new InvalidOperationException("A stored tile position must override the auto column placement.");
        }

        if (GetTileBounds(placed, 4).Left != GetTileBounds(settings, 4).Left)
        {
            throw new InvalidOperationException("Moving one tile must not move its neighbours.");
        }

        WidgetSettings arranged = WidgetSettings.CreateDefaults();
        arranged.RightTileAutoArrangeEnabled = true;
        arranged.RightTileButtonGapPixels = 21;
        arranged.RightTileGroupOffsetY = 0;
        arranged.RightTileButtonOrder = new string[]
        {
            "ClaudeQuota", "Cpu", "CodexQuota", "Memory", "Disk",
            "Network", "Gpu", "Npu", "Power", "Guard", "DeepSeekQuota"
        };
        Rectangle testWorkArea = new Rectangle(-1920, 40, 1920, 1760);
        int[] arrangedOrder = ResolveEnabledTileOrder(arranged);
        Rectangle[] arrangedBounds = ResolveAutoTileBounds(arranged, testWorkArea);
        int arrangedWhitespace = EdgeColumnSpacing.ResolveDistributedWhitespacePixels(
            arranged.RightTileButtonGapPixels,
            testWorkArea.Height - arrangedBounds.Length * arrangedBounds[0].Height);
        if (arrangedOrder.Length != MetricTileModel.AllTileCount ||
            arrangedOrder[0] != WidgetSettings.IndexOfMetricTile("ClaudeQuota") ||
            arrangedOrder[1] != WidgetSettings.IndexOfMetricTile("Cpu") ||
            arrangedBounds[1].Top - arrangedBounds[0].Bottom !=
                EdgeColumnSpacing.ResolveGapAfterIndex(arrangedWhitespace, 0, arrangedBounds.Length - 1))
        {
            throw new InvalidOperationException("Right tile custom order, enabled filtering, or percentage spacing self-test failed.");
        }

        Rectangle centeredGroup = ResolveAutoTileGroupBounds(arranged, testWorkArea);
        arranged.RightTileGroupOffsetY = 100;
        Rectangle shiftedGroup = ResolveAutoTileGroupBounds(arranged, testWorkArea);
        if (shiftedGroup.Top - centeredGroup.Top != 100)
        {
            throw new InvalidOperationException("Right tile whole-group vertical offset self-test failed.");
        }

        Rectangle arrangedCpu = GetTileBounds(arranged, 0);
        arranged.SetMetricTilePosition(0, 100, 400);
        if (GetTileBounds(arranged, 0) != arrangedCpu)
        {
            throw new InvalidOperationException("Automatic right tile layout must not consume legacy per-tile coordinates.");
        }

        arranged.RightTileGroupOffsetY = WidgetSettings.MaxColumnGroupOffsetY;
        Rectangle bottomClamped = ResolveAutoTileGroupBounds(arranged, testWorkArea);
        arranged.RightTileGroupOffsetY = WidgetSettings.MinColumnGroupOffsetY;
        Rectangle topClamped = ResolveAutoTileGroupBounds(arranged, testWorkArea);
        if (bottomClamped.Bottom != testWorkArea.Bottom || topClamped.Top != testWorkArea.Top)
        {
            throw new InvalidOperationException("Right tile group offset must clamp the whole column inside the work area.");
        }

        // At 100, all remaining height becomes evenly distributed whitespace while the requested
        // 120 px tile bodies remain intact whenever those bodies fit.
        WidgetSettings extremeGap = arranged.Clone();
        extremeGap.MainWidgetTileLargeModeEnabled = true;
        extremeGap.RightTileButtonGapPixels = WidgetSettings.MaxColumnButtonGapPixels;
        extremeGap.RightTileGroupOffsetY = 0;
        Rectangle gapLimitedWorkArea = new Rectangle(100, 50, 320, MetricTileModel.AllTileCount * TileLargePixels + (MetricTileModel.AllTileCount - 1) * 5);
        Rectangle[] gapLimitedBounds = ResolveAutoTileBounds(extremeGap, gapLimitedWorkArea);
        AssertAutoColumnReachable(extremeGap, gapLimitedWorkArea, "large/extreme-gap auto column");
        if (gapLimitedBounds[0].Width != TileLargePixels ||
            gapLimitedBounds[0].Top != gapLimitedWorkArea.Top ||
            gapLimitedBounds[gapLimitedBounds.Length - 1].Bottom != gapLimitedWorkArea.Bottom ||
            gapLimitedBounds[1].Top - gapLimitedBounds[0].Bottom != 5)
        {
            throw new InvalidOperationException(
                "Right tile 100 spacing must cover the full work area without resizing fitting tile bodies.");
        }

        // On a genuinely short work area even zero gap cannot fit 120 px. The resolver therefore
        // picks the largest common square (26 px here), which is still a practical pointer target.
        Rectangle shortWorkArea = new Rectangle(-640, 30, 320, MetricTileModel.AllTileCount * 26);
        Rectangle[] shortBounds = ResolveAutoTileBounds(extremeGap, shortWorkArea);
        AssertAutoColumnReachable(extremeGap, shortWorkArea, "short-screen large-mode auto column");
        if (shortBounds[0].Width != 26 ||
            shortBounds[0].Width < MinimumComfortableAutoTilePixels ||
            shortBounds[1].Top != shortBounds[0].Bottom)
        {
            throw new InvalidOperationException(
                "A short screen must deterministically shrink large tiles only after reducing the gap to zero.");
        }

        // GetDesiredSize and drawing both consume ResolveTilePixels; GetTileBounds consumes the same
        // metrics. Manual large mode intentionally remains exactly 120 px and retains stored geometry.
        WidgetSettings manualLarge = extremeGap.Clone();
        manualLarge.RightTileAutoArrangeEnabled = false;
        manualLarge.SetMetricTilePosition(0, 140, 500);
        Rectangle manualLargeBounds = GetTileBounds(manualLarge, 0);
        if (ResolveTilePixels(manualLarge, 0, shortWorkArea) != TileLargePixels ||
            manualLargeBounds.Size != new Size(TileLargePixels, TileLargePixels))
        {
            throw new InvalidOperationException("Automatic reachability fallback must not change manual large-mode sizing.");
        }

        // Pure group-delta test at the bottom/right edge. A simulated inward burn-in step is applied
        // to the envelope once; every child must receive the identical delta and remain disjoint.
        extremeGap.RightTileButtonGapPixels = 0;
        extremeGap.RightTileGroupOffsetY = WidgetSettings.MaxColumnGroupOffsetY;
        Rectangle burnInWorkArea = new Rectangle(20, 40, 500, 1400);
        Rectangle[] edgeBounds = ResolveAutoTileBounds(extremeGap, burnInWorkArea);
        Rectangle edgeGroup = ResolveAutoTileGroupBounds(extremeGap, burnInWorkArea);
        if (edgeGroup.Bottom != burnInWorkArea.Bottom || edgeGroup.Right != burnInWorkArea.Right)
        {
            throw new InvalidOperationException("Burn-in edge fixture must start flush with the bottom/right work-area edge.");
        }

        Point simulatedClampedGroup = new Point(edgeGroup.Left - 2, edgeGroup.Top - 3);
        int expectedDeltaX = simulatedClampedGroup.X - edgeGroup.Left;
        int expectedDeltaY = simulatedClampedGroup.Y - edgeGroup.Top;
        Rectangle previousRuntimeBounds = Rectangle.Empty;
        for (int i = 0; i < edgeBounds.Length; i++)
        {
            Point runtime = ApplyRuntimeGroupDelta(edgeBounds[i], edgeGroup, simulatedClampedGroup);
            Rectangle runtimeBounds = new Rectangle(runtime, edgeBounds[i].Size);
            if (runtime.X - edgeBounds[i].Left != expectedDeltaX ||
                runtime.Y - edgeBounds[i].Top != expectedDeltaY ||
                !burnInWorkArea.Contains(runtimeBounds) ||
                (i > 0 && runtimeBounds.Top < previousRuntimeBounds.Bottom))
            {
                throw new InvalidOperationException(
                    "Automatic burn-in must clamp the group envelope once and distribute one common delta.");
            }

            previousRuntimeBounds = runtimeBounds;
        }

        Rectangle[] productionRuntimeBounds = ResolveAutoRuntimeTileBounds(extremeGap, burnInWorkArea);
        int productionDeltaY = productionRuntimeBounds[0].Top - edgeBounds[0].Top;
        for (int i = 0; i < productionRuntimeBounds.Length; i++)
        {
            if (productionRuntimeBounds[i].Top - edgeBounds[i].Top != productionDeltaY ||
                !burnInWorkArea.Contains(productionRuntimeBounds[i]) ||
                (i > 0 && productionRuntimeBounds[i].Top < productionRuntimeBounds[i - 1].Bottom))
            {
                throw new InvalidOperationException(
                    "The production burn-in resolver must distribute one envelope-clamped Y delta to every tile.");
            }
        }

        // Presentation modes were retired: every metric and Radar tile is now part of the single
        // canonical thirteen-tile column.
        WidgetSettings canonical = WidgetSettings.CreateDefaults();
        canonical.Normalize();
        for (int i = 0; i < MetricTileModel.AllTileCount; i++)
        {
            if (!IsTileEnabled(canonical, i))
            {
                throw new InvalidOperationException("All thirteen canonical metric tiles must remain enabled.");
            }
        }

        Console.WriteLine("Metric tile window: PASS consistent sizing, short-screen fallback, group burn-in, two-level ring/text protection, custom auto column, per-tile placement, hover isolation, fixed thirteen-tile surface");
    }
}

internal sealed class MetricTileHoverEventArgs : EventArgs
{
    public MetricTileHoverEventArgs(int index)
    {
        this.Index = index;
    }

    public int Index { get; private set; }
}
