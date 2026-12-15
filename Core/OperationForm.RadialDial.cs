using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

// Each visible tree level owns a concentric ring. Drawing and pointer routing consume the same
// layout, including the short outward movement when the keyboard chord opens the root ring.
internal sealed partial class OperationForm
{
    private readonly Stopwatch radialOpening = new Stopwatch();
    private float radialSpread = 1.0f;
    private const int RadialOpeningMs = 180;
    private const float RadialInitialSpread = 0.87f;
    private const float RadialGapScale = 0.24f;
    private const float RadialMinItemSpacingScale = 1.22f;
    private static readonly Color RadialSettingsColor = Color.FromArgb(123, 195, 255);
    private static readonly Color RadialSystemColor = Color.FromArgb(120, 214, 189);
    private static readonly Color RadialPowerColor = Color.FromArgb(255, 176, 89);
    private static readonly Color RadialAssistColor = Color.FromArgb(214, 150, 214);
    private static readonly Color RadialBatteryColor = Color.FromArgb(140, 214, 150);
    private static readonly Color RadialAdvancedColor = Color.FromArgb(224, 120, 120);
    private static readonly Color RadialSelectedColor = Color.FromArgb(120, 178, 255);

    private bool radialMenuOpen;
    private int radialSession;
    private List<string> radialSelectionPathIds = new List<string>();
    private List<RadialNode> cachedRadialRoots;
    private bool cachedRadialRootsHasBattery;
    private int radialHoveredLevel = -1;
    private int radialHoveredIndex = -1;
    private int radialPressedLevel = -1;
    private int radialPressedIndex = -1;
    private bool radialCoreHovered;
    private bool radialCorePressed;
    private bool sideSurfacesHiddenByOperationToggle;
    private DateTime radialLastInteractionUtc = DateTime.MinValue;
    private int radialCtfRestartRunning;
    private bool cachedRadialRootsSettingsLogicExtension;

    // A node with Children.Count > 0 is a branch (expands one more ring when clicked); a node with
    // no children is a leaf (Execute fires immediately). GetToggleState non-null marks a leaf whose
    // switch shows the live on/off state below the label.
    private sealed class RadialNode
    {
        public string Id;
        public string Label;
        public Color BaseColor;
        public Action<Graphics, RectangleF> DrawIcon;
        public List<RadialNode> Children = new List<RadialNode>();
        public Action Execute;
        public Func<bool> GetToggleState;
        public Func<bool> IsUnavailable;
        public Func<bool> IsBusy;
        public Func<string> GetTooltip;

        public bool IsBranch
        {
            get { return this.Children.Count > 0; }
        }
    }

    private sealed class RadialSettingToggleDescriptor
    {
        public string PropertyName;
        public string Id;
        public string Label;
        public Color Color;
        public Action<Graphics, RectangleF> DrawIcon;
        public Func<WidgetSettings, bool> GetState;
        public bool RequiresConfirmation;
        public string ConfirmationText;
    }

    private enum RadialHitKind
    {
        None,
        Core,
        Item
    }

    private struct RadialHitResult
    {
        public RadialHitKind Kind;
        public int Level;
        public int Index;
        public RadialNode Node;
    }

    private sealed class RadialLevelLayout
    {
        public List<RadialNode> Nodes;
        public RectangleF[] Rects;
    }

    private sealed class RadialLayout
    {
        public Size WindowSize;
        public RectangleF Core;
        public List<RadialLevelLayout> Levels = new List<RadialLevelLayout>();
    }

    private bool IsRadialDialActive()
    {
        return this.CurrentSettings.OperationRenderVariant == OperationRenderVariant.RadialDial;
    }

    // Test/render-harness only: jumps to the root ring (open, nothing drilled) since that is the
    // most illustrative single frame of the tiered design.
    internal void SetRadialDialExpandedForSample(bool expanded)
    {
        this.radialMenuOpen = expanded;
        this.radialSelectionPathIds = new List<string>();
    }

    private void ClearRadialTransientState()
    {
        this.radialHoveredLevel = -1;
        this.radialHoveredIndex = -1;
        this.radialPressedLevel = -1;
        this.radialPressedIndex = -1;
        this.radialCoreHovered = false;
        this.radialCorePressed = false;
    }

    // ---------------------------------------------------------------------------------------------
    // Tree data -- the only place that needs editing to add a button, a toggle, or a whole new
    // nesting level. Geometry/hit-testing/drawing/click-dispatch below are generic over this tree.
    // ---------------------------------------------------------------------------------------------

    private static RadialNode NewBranch(string id, string label, Color color, Action<Graphics, RectangleF> drawIcon)
    {
        return new RadialNode { Id = id, Label = label, BaseColor = color, DrawIcon = drawIcon };
    }

    private static RadialNode NewLeaf(
        string id,
        string label,
        Color color,
        Action<Graphics, RectangleF> drawIcon,
        Action execute,
        Func<string> tooltip,
        Func<bool> isUnavailable = null,
        Func<bool> isBusy = null)
    {
        return new RadialNode
        {
            Id = id,
            Label = label,
            BaseColor = color,
            DrawIcon = drawIcon,
            Execute = execute,
            GetTooltip = tooltip,
            IsUnavailable = isUnavailable,
            IsBusy = isBusy
        };
    }

    private static RadialNode NewToggle(
        string id,
        string label,
        Color color,
        Action<Graphics, RectangleF> drawIcon,
        Func<bool> getState,
        Action execute,
        Func<string> tooltip)
    {
        return new RadialNode
        {
            Id = id,
            Label = label,
            BaseColor = color,
            DrawIcon = drawIcon,
            Execute = execute,
            GetToggleState = getState,
            GetTooltip = tooltip
        };
    }

    private List<RadialNode> GetRadialRoots()
    {
        bool hasBattery = ShouldShowBatteryCareButtons();
        bool settingsLogicExtension =
            this.CurrentSettings != null &&
            this.CurrentSettings.OperationSettingsLogicExtensionEnabled;
        if (this.cachedRadialRoots == null ||
            hasBattery != this.cachedRadialRootsHasBattery ||
            settingsLogicExtension != this.cachedRadialRootsSettingsLogicExtension)
        {
            this.cachedRadialRoots = BuildRadialRoots(hasBattery);
            this.cachedRadialRootsHasBattery = hasBattery;
            this.cachedRadialRootsSettingsLogicExtension = settingsLogicExtension;
        }

        return this.cachedRadialRoots;
    }

    // Keep every action in a single place. The extension adds categories and toggles, never
    // another drill-down level. The callbacks still own confirmation and availability checks.
    private List<RadialNode> BuildRadialRoots(bool includeBattery)
    {
        RadialNode settings = NewLeaf(
            "normal_settings",
            "程序设置",
            RadialSettingsColor,
            this.DrawHexNutGlyph,
            ExecuteAppSettingsButtonDoubleClick,
            () => "程序设置");

        RadialNode system = NewBranch("system", "系统工具", RadialSystemColor, this.DrawWrenchGlyph);
        system.Children.Add(NewLeaf(
            "windows_settings",
            "系统设置",
            RadialSettingsColor,
            (g, r) => DrawTileGridGlyph(g, r, 2),
            () => ExecuteButton(WindowsSettingsButtonIndex, MouseButtons.Left),
            () => "打开 Windows 设置"));
        system.Children.Add(NewLeaf(
            "quick_settings",
            "快速设置",
            RadialSystemColor,
            this.DrawTogglesGlyph,
            () => ExecuteButton(WindowsQuickSettingsButtonIndex, MouseButtons.Left),
            () => "打开快速设置\r\n使用快捷键 Win+A"));
        system.Children.Add(NewLeaf(
            "task_manager",
            "任务管理器",
            RadialSystemColor,
            this.DrawBarsGlyph,
            () => ExecuteButton(TaskManagerButtonIndex, MouseButtons.Left),
            () => "打开任务管理器"));
        system.Children.Add(NewLeaf("common_system_tools", "Win + X", RadialSystemColor, (g, r) => DrawTileGridGlyph(g, r, 3),
            ExecuteRadialSystemToolsMenu, () => "Windows 系统工具菜单\r\n设备管理器、磁盘管理等"));

        RadialNode power = NewBranch("power", "电源管理", RadialPowerColor, this.DrawPowerRingGlyph);
        power.Children.Add(NewLeaf(
            "power_menu",
            "电源菜单",
            RadialPowerColor,
            this.DrawGaugeGlyph,
            () => ExecuteButton(WindowsPowerMenuButtonIndex, MouseButtons.Left),
            () => "打开 SeelenUI 电源界面\r\n不可用时尝试 Windows 安全菜单",
            isBusy: () => Interlocked.CompareExchange(ref this.seelenPowerMenuRequestRunning, 0, 0) != 0));
        if (includeBattery)
        {
            power.Children.Add(NewLeaf(
                "battery_care_pause",
                "暂停保护",
                RadialBatteryColor,
                this.DrawBatteryPauseGlyph,
                () => ExecuteButton(BatteryCarePauseButtonIndex, MouseButtons.Left),
                () => "关闭电池保护 24 小时",
                isBusy: () => this.batteryCarePauseRunning));
            power.Children.Add(NewLeaf(
                "battery_limit_restore",
                "恢复保护",
                RadialBatteryColor,
                this.DrawBatteryCheckGlyph,
                () => ExecuteButton(BatteryLimitRestoreButtonIndex, MouseButtons.Left),
                () => "开启电池保护",
                isBusy: () => this.batteryLimitRestoreRunning));
        }

        RadialNode assist = NewBranch("assist", "辅助功能", RadialAssistColor, this.DrawSparkleGlyphSix);
        assist.Children.Add(NewLeaf(
            "ai_studio",
            "AI Studio",
            RadialAssistColor,
            (g, r) => DrawSparkleGlyph(g, r, 4),
            () => ExecuteButton(WindowsAiStudioButtonIndex, MouseButtons.Left),
            () => this.windowsAiStudioAvailable
                ? "打开 AI Studio"
                : "AI Studio 当前不可用\r\n未检测到 ms-clicktodo 协议或 CoreAI 包",
            isUnavailable: () => !this.windowsAiStudioAvailable));
        assist.Children.Add(NewLeaf(
            "live_captions",
            "实时字幕",
            RadialAssistColor,
            this.DrawCaptionBubbleGlyph,
            () => ExecuteButton(LiveCaptionsButtonIndex, MouseButtons.Left),
            () => this.liveCaptionsAvailable
                ? "打开实时字幕"
                : "实时字幕当前不可用\r\n未检测到系统实时字幕入口",
            isUnavailable: () => !this.liveCaptionsAvailable));

        RadialNode maintenance = NewBranch("maintenance", "桌面维护", RadialPowerColor, this.DrawRestartLoopGlyph);
        maintenance.Children.Add(NewLeaf(
            "refresh",
            "全部刷新",
            RadialSystemColor,
            this.DrawRefreshLoopGlyph,
            () => ExecuteButton(RefreshButtonIndex, MouseButtons.Left),
            () => "刷新所有模块"));
        maintenance.Children.Add(NewLeaf(
            "pulse_dock",
            "置顶 Dock",
            RadialPowerColor,
            this.DrawDockChevronGlyph,
            PulseSeelenDockFromOperationPanel,
            () => "拉到前 Seelen Dock"));
        maintenance.Children.Add(NewLeaf(
            "ctf_restart",
            "CTF 重启",
            RadialAdvancedColor,
            this.DrawKeyboardGlyph,
            BeginRadialCtfRestart,
            () => IsRadialCtfRestartBusy() ? "正在提权重启 ctfmon.exe..." : "提权重启当前会话的 ctfmon.exe",
            isBusy: IsRadialCtfRestartBusy));
        maintenance.Children.Add(NewLeaf(
            "restart_app",
            "重启程序",
            RadialPowerColor,
            this.DrawRestartLoopGlyph,
            ExecuteRestartButtonDoubleClick,
            () => "重启 SeelenUI 和本程序"));

        RadialNode ai = NewBranch("ai", "AI 与额度", RadialAdvancedColor, this.DrawPieWedgeGlyph);
        ai.Children.Add(NewToggle(
            "link_block",
            "链接阻断",
            RadialAdvancedColor,
            this.DrawChainLinkGlyph,
            () => this.CurrentSettings.AiRequestProtectionManualBlockEnabled,
            ExecuteRadialLinkBlockToggle,
            () => this.CurrentSettings.AiRequestProtectionManualBlockEnabled
                ? "点击关闭链接阻断"
                : "点击开启链接阻断\r\n阻断本程序的 OpenAI / ChatGPT / Claude 请求"));
        ai.Children.Add(NewToggle(
            "quota_plan",
            "额度计划",
            RadialAdvancedColor,
            this.DrawPieWedgeGlyph,
            () => this.CurrentSettings.CodexQuotaPlanEnabled,
            ExecuteRadialQuotaPlanToggle,
            () => this.CurrentSettings.CodexQuotaPlanEnabled
                ? "点击关闭额度计划"
                : "点击开启额度计划\r\n阈值和 goal 列表在程序设置中调整"));

        List<RadialNode> roots = new List<RadialNode> { settings, system, includeBattery ? power : power.Children[0], assist, maintenance, ai };
        if (this.CurrentSettings.OperationSettingsLogicExtensionEnabled)
        {
            ai.Children.Add(NewSettingToggle("AiRequestProtectionAutoEnabled", "all_ai_auto_block", "自动阻断", RadialAdvancedColor, this.DrawChainLinkGlyph, s => s.AiRequestProtectionAutoEnabled));
            ai.Children.Add(NewSettingToggle("CodexQuotaPlanAutoResumePausedGoals", "all_quota_auto_resume", "自动恢复", RadialAdvancedColor, this.DrawRestartLoopGlyph, s => s.CodexQuotaPlanAutoResumePausedGoals));
            AddRadialSettingsGroups(roots);
        }
        return roots;
    }

    private void AddRadialSettingsGroups(List<RadialNode> roots)
    {
        RadialNode protection = NewBranch("all_codex_quota_protection", "额度保护", RadialBatteryColor, this.DrawBatterySparkGlyph);
        protection.Children.Add(NewSettingToggle("CodexQuotaDueResetProtectionEnabled", "all_quota_due_reset", "到期重置", RadialAdvancedColor, this.DrawRefreshLoopGlyph, s => s.CodexQuotaDueResetProtectionEnabled));
        protection.Children.Add(NewSettingToggle("CodexQuotaRssResetProtectionEnabled", "all_quota_rss_reset", "RSS 重置", RadialAdvancedColor, this.DrawRefreshLoopGlyph, s => s.CodexQuotaRssResetProtectionEnabled));
        protection.Children.Add(NewSettingToggle("CodexQuotaProviderZeroDropProtectionEnabled", "all_quota_zero_drop", "零值保护", RadialAdvancedColor, this.DrawBatterySparkGlyph, s => s.CodexQuotaProviderZeroDropProtectionEnabled));
        protection.Children.Add(NewSettingToggle("CodexQuotaDuplicateSameBalanceRingProtectionEnabled", "all_quota_same_ring", "保留用量环", RadialAdvancedColor, this.DrawPieWedgeGlyph, s => s.CodexQuotaDuplicateSameBalanceRingProtectionEnabled));
        protection.Children.Add(NewSettingToggle("CodexQuotaProviderFiveHourEarlyResetSpikeProtectionEnabled", "all_quota_five_spike", "5h 防突增", RadialAdvancedColor, this.DrawGaugeGlyph, s => s.CodexQuotaProviderFiveHourEarlyResetSpikeProtectionEnabled));
        protection.Children.Add(NewSettingToggle("CodexQuotaProviderWeeklySpikeProtectionEnabled", "all_quota_week_spike", "周突增保护", RadialAdvancedColor, this.DrawGaugeGlyph, s => s.CodexQuotaProviderWeeklySpikeProtectionEnabled));
        protection.Children.Add(NewSettingToggle("CodexQuotaStrictFiveHourResetBoundaryEnabled", "all_quota_strict_5h", "严格 5h", RadialAdvancedColor, this.DrawWrenchGlyph, s => s.CodexQuotaStrictFiveHourResetBoundaryEnabled));
        protection.Children.Add(NewSettingToggle("CodexQuotaWeeklyBaselineAutoRepairEnabled", "all_quota_week_repair", "周基线修复", RadialAdvancedColor, this.DrawWrenchGlyph, s => s.CodexQuotaWeeklyBaselineAutoRepairEnabled));
        roots.Add(protection);

        RadialNode radar = NewBranch("all_radar_common", "数据探测", RadialAssistColor, this.DrawSparkleGlyphFour);
        radar.Children.Add(NewSettingToggle("RadarClockAutoSwitchModelEnabled", "all_radar_auto_model", "自动模型", RadialAssistColor, this.DrawRefreshLoopGlyph, s => s.RadarClockAutoSwitchModelEnabled));
        radar.Children.Add(NewSettingToggle("CodexRadarPublicJsonEnabled", "all_codex_public_json", "公开 JSON", RadialAdvancedColor, this.DrawChainLinkGlyph, s => s.CodexRadarPublicJsonEnabled));
        radar.Children.Add(NewSettingToggle("CodexRadarHtmlFallbackEnabled", "all_codex_html", "HTML 回退", RadialAdvancedColor, this.DrawAppWindowGlyph, s => s.CodexRadarHtmlFallbackEnabled));
        radar.Children.Add(NewSettingToggle("CodexRadarRssFallbackEnabled", "all_codex_rss", "RSS 提醒", RadialAdvancedColor, this.DrawRefreshLoopGlyph, s => s.CodexRadarRssFallbackEnabled));
        radar.Children.Add(NewSettingToggle("CodexRadarRandomTestEnabled", "all_codex_random", "随机健康", RadialAdvancedColor, this.DrawSparkleGlyphFour, s => s.CodexRadarRandomTestEnabled));
        radar.Children.Add(NewSettingToggle("CodexRadarRandomTestAutoRefresh", "all_codex_random_auto", "自动轮换", RadialAdvancedColor, this.DrawRefreshLoopGlyph, s => s.CodexRadarRandomTestAutoRefresh));
        radar.Children.Add(NewSettingToggle("GfwProbeEnabled", "all_gfw_probe", "GFW 检测", RadialSystemColor, this.DrawChainLinkGlyph, s => s.GfwProbeEnabled));
        roots.Add(radar);

        RadialNode startup = NewBranch("all_system", "启动显示", RadialSystemColor, this.DrawAppWindowGlyph);
        startup.Children.Add(NewSettingToggle("StartupEnabled", "all_startup", "开机启动", RadialSystemColor, this.DrawPowerRingGlyph, s => s.StartupEnabled, true, "此操作会修改当前用户的 Windows 开机启动项。确定继续？"));
        startup.Children.Add(NewSettingToggle("VisibilityOverlapIgnoresOperationPanelEnabled", "all_overlap_ignore", "忽略遮挡", RadialSystemColor, this.DrawAppWindowGlyph, s => s.VisibilityOverlapIgnoresOperationPanelEnabled));
        startup.Children.Add(NewSettingToggle("FallbackDisconnectedDisplaysEnabled", "all_display_fallback", "显示器回退", RadialSystemColor, this.DrawAppWindowGlyph, s => s.FallbackDisconnectedDisplaysEnabled));
        startup.Children.Add(NewSettingToggle("ResolutionCompatibilityModeEnabled", "all_resolution_compat", "分辨率兼容", RadialSystemColor, (g, r) => DrawTileGridGlyph(g, r, 2), s => s.ResolutionCompatibilityModeEnabled));
        startup.Children.Add(NewSettingToggle("SeelenDockForegroundPulseEnabled", "all_seelen_pulse", "Dock 拉前", RadialPowerColor, this.DrawDockChevronGlyph, s => s.SeelenDockForegroundPulseEnabled));
        startup.Children.Add(NewSettingToggle("WinDRecoveryPulseEnabled", "all_wind_recovery", "Win+D 恢复", RadialPowerColor, this.DrawRestartLoopGlyph, s => s.WinDRecoveryPulseEnabled));
        startup.Children.Add(NewSettingToggle("PowerResumeRestartEnabled", "all_resume_restart", "唤醒重启", RadialPowerColor, this.DrawRestartLoopGlyph, s => s.PowerResumeRestartEnabled));
        roots.Add(startup);

        RadialNode radial = NewBranch("all_radial", "星盘调试", RadialSettingsColor, this.DrawTogglesGlyph);
        radial.Children.Add(NewSettingToggle("OperationRadialKeepOpenAfterLeafClickEnabled", "all_radial_leaf_keepopen", "保持展开", RadialSettingsColor, this.DrawTogglesGlyph, s => s.OperationRadialKeepOpenAfterLeafClickEnabled));
        radial.Children.Add(NewSettingToggle("OperationSettingsLogicExtensionEnabled", "all_settings_logic_extension", "扩展菜单", RadialSettingsColor, this.DrawTogglesGlyph, s => s.OperationSettingsLogicExtensionEnabled));
        radial.Children.Add(NewSettingToggle("AlertTestEnabled", "all_alert_test", "告警测试", RadialAdvancedColor, this.DrawBeakerGlyph, s => s.AlertTestEnabled));
        radial.Children.Add(NewSettingToggle("ForceShowForegroundFpsEnabled", "all_fps", "显示 FPS", RadialAdvancedColor, this.DrawGaugeGlyph, s => s.ForceShowForegroundFpsEnabled));
        roots.Add(radial);
    }

    private RadialNode NewSettingToggle(
        string propertyName,
        string id,
        string label,
        Color color,
        Action<Graphics, RectangleF> drawIcon,
        Func<WidgetSettings, bool> getState,
        bool requiresConfirmation = false,
        string confirmationText = null)
    {
        RadialSettingToggleDescriptor descriptor = new RadialSettingToggleDescriptor
        {
            PropertyName = propertyName,
            Id = id,
            Label = label,
            Color = color,
            DrawIcon = drawIcon,
            GetState = getState,
            RequiresConfirmation = requiresConfirmation,
            ConfirmationText = confirmationText
        };
        return NewToggle(
            descriptor.Id,
            descriptor.Label,
            descriptor.Color,
            descriptor.DrawIcon,
            () => GetRadialSettingState(descriptor),
            () => ExecuteRadialSettingToggle(descriptor),
            () => GetRadialSettingToggleTooltip(descriptor));
    }

    private bool GetRadialSettingState(RadialSettingToggleDescriptor descriptor)
    {
        return this.CurrentSettings != null &&
            descriptor.GetState != null &&
            descriptor.GetState(this.CurrentSettings);
    }

    private string GetRadialSettingToggleTooltip(RadialSettingToggleDescriptor descriptor)
    {
        bool enabled = GetRadialSettingState(descriptor);
        return (enabled ? "点击关闭" : "点击开启") + descriptor.Label + "\r\n" + descriptor.PropertyName;
    }

    private void ExecuteRadialSettingToggle(RadialSettingToggleDescriptor descriptor)
    {
        bool next = !GetRadialSettingState(descriptor);
        if (descriptor.RequiresConfirmation)
        {
            DialogResult result = MessageBox.Show(
                this,
                descriptor.ConfirmationText ?? ("确定要切换“" + descriptor.Label + "”？"),
                descriptor.Label,
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (result != DialogResult.Yes)
            {
                return;
            }
        }

        if (this.setBooleanSettingAction == null)
        {
            ShowOperationNotification("设置切换", "当前宿主不支持此设置。", ToolTipIcon.Warning);
            return;
        }

        try
        {
            if (!this.setBooleanSettingAction(descriptor.PropertyName, next, true))
            {
                ShowOperationNotification("设置切换", descriptor.Label + " 切换失败。", ToolTipIcon.Warning);
            }
        }
        catch (Exception ex)
        {
            Program.LogException(ex);
            ShowOperationNotification("设置切换", descriptor.Label + " 切换失败。", ToolTipIcon.Warning);
        }
    }

    private void DrawSparkleGlyphFour(Graphics g, RectangleF rect)
    {
        DrawSparkleGlyph(g, rect, 4);
    }

    private void DrawSparkleGlyphSix(Graphics g, RectangleF rect)
    {
        DrawSparkleGlyph(g, rect, 6);
    }

    private bool IsRadialCtfRestartBusy()
    {
        return Interlocked.CompareExchange(ref this.radialCtfRestartRunning, 0, 0) != 0;
    }

    // Re-resolves the stored id chain against the live tree every time (rather than holding node
    // references) so a tree rebuild (e.g. battery visibility flips) or a since-removed node can never
    // leave a dangling reference; a stale id silently truncates the path instead of throwing.
    private List<RadialNode> ResolveSelectionPath()
    {
        List<RadialNode> resolved = new List<RadialNode>();
        List<RadialNode> siblings = GetRadialRoots();
        foreach (string id in this.radialSelectionPathIds)
        {
            RadialNode found = siblings.Find(n => n.Id == id);
            if (found == null || !found.IsBranch)
            {
                break;
            }

            resolved.Add(found);
            siblings = found.Children;
        }

        if (resolved.Count != this.radialSelectionPathIds.Count)
        {
            List<string> trimmed = new List<string>();
            for (int i = 0; i < resolved.Count; i++)
            {
                trimmed.Add(resolved[i].Id);
            }

            this.radialSelectionPathIds = trimmed;
        }

        return resolved;
    }

    // ---------------------------------------------------------------------------------------------
    // Geometry -- one ring per currently-open level (root always, plus one more per drilled node),
    // rendered simultaneously so drilling deeper never hides the rings above it.
    // ---------------------------------------------------------------------------------------------

    private RadialLayout ComputeRadialLayout()
    {
        int margin = S(3);
        int coreSize = GetStartButtonSize();
        RadialLayout layout = new RadialLayout();

        if (!this.radialMenuOpen)
        {
            layout.WindowSize = new Size(margin * 2 + coreSize, margin * 2 + coreSize);
            layout.Core = new RectangleF(margin, margin, coreSize, coreSize);
            return layout;
        }

        List<RadialNode> resolvedPath = ResolveSelectionPath();
        List<List<RadialNode>> levelNodeLists = new List<List<RadialNode>>();
        levelNodeLists.Add(GetRadialRoots());
        for (int i = 0; i < resolvedPath.Count; i++)
        {
            levelNodeLists.Add(resolvedPath[i].Children);
        }

        // Reserve the outer ring even before it opens when fitting to the display. This keeps
        // the first ring under the pointer on smaller screens and at high DPI.
        // Four-character labels and a switch need room even at the smallest scale override.
        float itemSize = Math.Max(72, S(48 + this.CurrentSettings.OperationButtonSize * 0.45f));
        float coreDiameter = itemSize * 1.10f;
        float rootRadius = Math.Max((coreDiameter + itemSize) / 2f + itemSize * RadialGapScale,
            (float)(itemSize * RadialMinItemSpacingScale / (2 * Math.Sin(Math.PI / levelNodeLists[0].Count))));
        float step = itemSize * (1f + RadialGapScale);
        float padding = itemSize * 0.68f + margin;
        int limit = Math.Min(4000, Math.Min(this.radialScreenBounds.Width, this.radialScreenBounds.Height));
        float fit = Math.Min(1f, limit / (2 * (rootRadius + step + padding)));
        int side = Math.Min(limit, (int)Math.Ceiling(2 * (rootRadius + step * (levelNodeLists.Count - 1) + padding) * fit));
        float center = side / 2f;
        float core = coreDiameter * fit;
        float item = itemSize * fit;
        layout.WindowSize = new Size(side, side);
        layout.Core = new RectangleF(center - core / 2f, center - core / 2f, core, core);
        for (int level = 0; level < levelNodeLists.Count; level++)
        {
            List<RadialNode> nodes = levelNodeLists[level];
            RectangleF[] rects = new RectangleF[nodes.Count];
            float distance = (rootRadius + step * level) * fit * this.radialSpread;
            for (int i = 0; i < nodes.Count; i++)
            {
                double angle = 2 * Math.PI * i / nodes.Count - Math.PI / 2;
                float x = center + distance * (float)Math.Cos(angle);
                float y = center + distance * (float)Math.Sin(angle);
                rects[i] = new RectangleF(x - item / 2f, y - item / 2f, item, item);
            }
            layout.Levels.Add(new RadialLevelLayout { Nodes = nodes, Rects = rects });
        }
        return layout;
    }

    // Hit-testing / mouse routing (branched into from OperationForm.cs's OnMouseDown/Up/Move/Leave)
    // ---------------------------------------------------------------------------------------------

    private RadialHitResult RadialHitTest(Point point)
    {
        RadialLayout layout = ComputeRadialLayout();
        if (IsPointInRadialCore(layout, point))
        {
            return new RadialHitResult { Kind = RadialHitKind.Core, Level = -1, Index = -1 };
        }

        for (int levelIdx = 0; levelIdx < layout.Levels.Count; levelIdx++)
        {
            RadialLevelLayout ll = layout.Levels[levelIdx];
            for (int i = 0; i < ll.Rects.Length; i++)
            {
                if (ContainsRadialPoint(ll.Rects[i], point))
                {
                    return new RadialHitResult { Kind = RadialHitKind.Item, Level = levelIdx, Index = i, Node = ll.Nodes[i] };
                }
            }
        }

        return new RadialHitResult { Kind = RadialHitKind.None, Level = -1, Index = -1 };
    }

    private static bool IsPointInRadialCore(RadialLayout layout, Point point)
    {
        return layout != null && ContainsRadialPoint(layout.Core, point);
    }

    private static bool ContainsRadialPoint(RectangleF rect, Point point)
    {
        float dx = point.X - (rect.Left + rect.Width / 2f);
        float dy = point.Y - (rect.Top + rect.Height / 2f);
        return dx * dx + dy * dy <= rect.Width * rect.Width / 4f;
    }

    private void HandleRadialMouseMove(MouseEventArgs e)
    {
        ResetRadialIdleCollapseTimerForInteraction();

        RadialHitResult hit = RadialHitTest(e.Location);
        bool coreHover = hit.Kind == RadialHitKind.Core;
        int hoverLevel = hit.Kind == RadialHitKind.Item ? hit.Level : -1;
        int hoverIndex = hit.Kind == RadialHitKind.Item ? hit.Index : -1;
        if (coreHover == this.radialCoreHovered &&
            hoverLevel == this.radialHoveredLevel &&
            hoverIndex == this.radialHoveredIndex)
        {
            return;
        }

        this.radialCoreHovered = coreHover;
        this.radialHoveredLevel = hoverLevel;
        this.radialHoveredIndex = hoverIndex;
        UpdateRadialHoverToolTip(hit, e.Location);
        RenderLayeredWindow();
    }

    private void HandleRadialMouseLeave()
    {
        if (!this.radialCoreHovered && this.radialHoveredIndex < 0)
        {
            return;
        }

        this.radialCoreHovered = false;
        this.radialHoveredLevel = -1;
        this.radialHoveredIndex = -1;
        HideHoverToolTip();
        RenderLayeredWindow();
    }

    private void HandleRadialMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left && e.Button != MouseButtons.Right)
        {
            return;
        }

        if (this.radialMenuOpen)
        {
            ResetRadialIdleCollapseTimerForInteraction();
        }

        HideHoverToolTip();
        RadialHitResult hit = RadialHitTest(e.Location);
        this.radialCorePressed = hit.Kind == RadialHitKind.Core;
        this.radialPressedLevel = e.Button == MouseButtons.Left && hit.Kind == RadialHitKind.Item ? hit.Level : -1;
        this.radialPressedIndex = e.Button == MouseButtons.Left && hit.Kind == RadialHitKind.Item ? hit.Index : -1;
        RenderLayeredWindow();
    }

    private void HandleRadialMouseUp(MouseEventArgs e)
    {
        RadialHitResult hit = RadialHitTest(e.Location);
        bool corePressed = this.radialCorePressed;
        int pressedLevel = this.radialPressedLevel;
        int pressedIndex = this.radialPressedIndex;
        this.radialCorePressed = false;
        this.radialPressedLevel = -1;
        this.radialPressedIndex = -1;
        RenderLayeredWindow();

        if (e.Button == MouseButtons.Right)
        {
            if (hit.Kind == RadialHitKind.Core && corePressed)
            {
                OpenWindowsSystemToolsMenu();
                ResetRadialIdleCollapseTimerForInteraction();
            }

            return;
        }

        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        if (hit.Kind == RadialHitKind.Core && corePressed)
        {
            HandleOperationEntryMouseUp(OperationEntryClickTarget.RadialCore);
            return;
        }

        if (hit.Kind != RadialHitKind.Item || hit.Level != pressedLevel || hit.Index != pressedIndex)
        {
            return;
        }

        RadialNode node = hit.Node;
        if (node.IsBranch)
        {
            List<RadialNode> resolvedPath = ResolveSelectionPath();
            bool alreadyActive = hit.Level < resolvedPath.Count && resolvedPath[hit.Level].Id == node.Id;
            int keepCount = Math.Min(hit.Level, this.radialSelectionPathIds.Count);
            List<string> newPathIds = this.radialSelectionPathIds.GetRange(0, keepCount);
            if (!alreadyActive)
            {
                newPathIds.Add(node.Id);
            }

            this.radialSelectionPathIds = newPathIds;
            ResetRadialIdleCollapseTimerForInteraction();
            ClearRadialTransientState();
            ApplyRadialSizeAndPosition();
            return;
        }

        if (node.IsUnavailable != null && node.IsUnavailable())
        {
            return;
        }

        if (node.IsBusy != null && node.IsBusy())
        {
            return;
        }

        if (node.Execute != null)
        {
            node.Execute();
        }

        if (ShouldKeepRadialMenuOpenAfterLeafClick())
        {
            ResetRadialIdleCollapseTimerForInteraction();
            ClearRadialTransientState();
            RenderLayeredWindow();
            return;
        }

        CloseRadialMenu();
    }

    private bool ShouldKeepRadialMenuOpenAfterLeafClick()
    {
        return this.CurrentSettings == null ||
            this.CurrentSettings.OperationRadialKeepOpenAfterLeafClickEnabled;
    }

    internal void OpenRadialMenu()
    {
        if (this.radialMenuOpen || this.displaySuspended || this.hiddenForFullscreen || this.hiddenForBurnIn || this.formClosing) return;
        this.radialSpread = RadialInitialSpread;
        this.radialOpening.Restart();
        PrepareForRadialOverlayShow();
        this.radialSession++;
        this.radialMenuOpen = true;
        this.radialSelectionPathIds = new List<string>();
        this.radialLastInteractionUtc = DateTime.UtcNow;
        ClearRadialTransientState();
        ApplyRadialSizeAndPosition();
        ApplyOperationWindowVisibility();
        EnsureAnimationTimer();
    }

    internal Action<bool> CaptureRadialEscape()
    {
        if (!this.radialMenuOpen || this.formClosing || this.IsDisposed || !this.Visible || !this.IsHandleCreated) return null;
        // Native confirmation dialogs disable their owner. Leave Escape to the dialog in that case.
        const int WsDisabled = 0x08000000;
        if ((NativeMethods.GetWindowLong(this.Handle, NativeMethods.GWL_STYLE) & WsDisabled) != 0) return null;
        int session = this.radialSession;
        ResetRadialIdleCollapseTimerForInteraction();
        return delegate(bool held)
        {
            // Never resize or render in the keyboard hook. A queued release belongs only to
            // the dial that accepted the key-down, even if the user has reopened it meanwhile.
            if (this.IsDisposed || !this.IsHandleCreated || this.formClosing) return;
            this.BeginInvoke((MethodInvoker)delegate { ApplyRadialEscape(session, held); });
        };
    }

    private void ApplyRadialEscape(int session, bool held)
    {
        if (!this.radialMenuOpen || this.formClosing || this.IsDisposed || this.radialSession != session) return;
        if (held || this.radialSelectionPathIds.Count == 0)
        {
            CloseRadialMenu();
            return;
        }

        CancelOperationEntryClick();
        HideHoverToolTip();
        ClearRadialTransientState();
        this.radialSelectionPathIds.RemoveAt(this.radialSelectionPathIds.Count - 1);
        ResetRadialIdleCollapseTimerForInteraction();
        ApplyRadialSizeAndPosition();
    }

    private void ResetRadialMenu()
    {
        this.radialOpening.Reset();
        this.radialSpread = 1f;
        this.radialMenuOpen = false;
        this.radialSelectionPathIds.Clear();
        CancelOperationEntryClick();
        ClearRadialTransientState();
        HideHoverToolTip();
    }

    private void CloseRadialMenu()
    {
        ResetRadialMenu();
        ApplyOperationWindowVisibility();
    }

    // Mirrors the resize+reposition+redraw the periodic tick already does (OperationForm.cs's timer
    // handler), fired immediately on every navigation change instead of waiting up to one tick.
    private void ApplyRadialSizeAndPosition()
    {
        Size desired = GetDesiredSize();
        if (this.Size != desired)
        {
            this.Size = desired;
        }

        PositionOperationWindow();
        RenderLayeredWindow();
    }

    // Idle dismissal shares the host tick, independently of explicit mouse and keyboard actions.
    private bool TickRadialIdleCollapse()
    {
        if (!ShouldRadialIdleCollapse(DateTime.UtcNow))
        {
            return false;
        }

        CloseRadialMenu();
        return true;
    }

    private bool ShouldRadialIdleCollapse(DateTime nowUtc)
    {
        int collapseSeconds = GetRadialIdleCollapseSeconds();
        return this.radialMenuOpen &&
            collapseSeconds > WidgetSettings.NeverOperationRadialIdleCollapseSeconds &&
            (nowUtc - this.radialLastInteractionUtc).TotalSeconds >= collapseSeconds;
    }

    private int GetRadialIdleCollapseSeconds()
    {
        if (this.CurrentSettings == null)
        {
            return WidgetSettings.DefaultOperationRadialIdleCollapseSeconds;
        }

        int seconds = this.CurrentSettings.OperationRadialIdleCollapseSeconds;
        if (seconds <= WidgetSettings.NeverOperationRadialIdleCollapseSeconds)
        {
            return WidgetSettings.NeverOperationRadialIdleCollapseSeconds;
        }

        if (seconds < WidgetSettings.MinOperationRadialIdleCollapseSeconds)
        {
            return WidgetSettings.MinOperationRadialIdleCollapseSeconds;
        }

        if (seconds > WidgetSettings.MaxOperationRadialIdleCollapseSeconds)
        {
            return WidgetSettings.MaxOperationRadialIdleCollapseSeconds;
        }

        return seconds;
    }

    private void ResetRadialIdleCollapseTimerForInteraction()
    {
        if (this.radialMenuOpen &&
            this.CurrentSettings != null &&
            this.CurrentSettings.OperationRadialIdleResetOnInteractionEnabled)
        {
            this.radialLastInteractionUtc = DateTime.UtcNow;
        }
    }

    private void UpdateRadialHoverToolTip(RadialHitResult hit, Point location)
    {
        string text = GetRadialTooltipText(hit);
        if (string.IsNullOrEmpty(text))
        {
            HideHoverToolTip();
            return;
        }

        this.toolTipButton = 0;
        this.hoverToolTip.Hide(this);
        this.hoverToolTip.Show(text, this, new Point(location.X + S(12), location.Y + S(18)), 5000);
    }

    private string GetRadialTooltipText(RadialHitResult hit)
    {
        if (hit.Kind == RadialHitKind.Core)
        {
            string primary = this.radialMenuOpen ? "收起操作面板" : "展开操作面板";
            return primary + "\r\n双击：隐藏或恢复两侧窗格\r\nEsc 返回上一级，长按收起星盘";
        }

        if (hit.Kind != RadialHitKind.Item || hit.Node == null)
        {
            return string.Empty;
        }

        if (hit.Node.GetTooltip != null)
        {
            return hit.Node.GetTooltip();
        }

        return hit.Node.Label;
    }

    // ---------------------------------------------------------------------------------------------
    // Action dispatch for the handful of leaves that need more than a plain ExecuteButton call
    // ---------------------------------------------------------------------------------------------

    private void ExecuteRadialSystemToolsMenu()
    {
        OpenWindowsSystemToolsMenu();
    }

    private void ExecuteRadialLinkBlockToggle()
    {
        if (this.setAiBlockAction == null)
        {
            return;
        }

        try
        {
            this.setAiBlockAction(!this.CurrentSettings.AiRequestProtectionManualBlockEnabled);
        }
        catch (Exception ex)
        {
            Program.LogException(ex);
            ShowOperationNotification("链接阻断", "切换失败。", ToolTipIcon.Warning);
        }
    }

    private void ExecuteRadialQuotaPlanToggle()
    {
        if (this.setQuotaPlanAction == null)
        {
            return;
        }

        try
        {
            this.setQuotaPlanAction(!this.CurrentSettings.CodexQuotaPlanEnabled);
        }
        catch (Exception ex)
        {
            Program.LogException(ex);
            ShowOperationNotification("额度计划", "切换失败。", ToolTipIcon.Warning);
        }
    }

    private void BeginRadialCtfRestart()
    {
        if (Interlocked.CompareExchange(ref this.radialCtfRestartRunning, 1, 0) != 0)
        {
            return;
        }

        string correlationId = Guid.NewGuid().ToString("N");
        Stopwatch stopwatch = Stopwatch.StartNew();
        Program.LogInfo("radial_dial_ctfmon_restart_requested correlation_id=" + correlationId);

        Task.Run(delegate
        {
            bool success = false;
            string detail = string.Empty;
            try
            {
                success = Program.RunElevatedCtfmonRestartHelper(correlationId, out detail);
            }
            catch (Exception ex)
            {
                Program.LogException(ex);
                detail = ex.GetType().Name + ": " + ex.Message;
            }
            finally
            {
                stopwatch.Stop();
                Program.LogInfo(
                    "radial_dial_ctfmon_restart_completed correlation_id=" +
                    correlationId +
                    ", success=" +
                    success.ToString() +
                    ", elapsed_ms=" +
                    stopwatch.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture) +
                    ", detail=" +
                    detail);
                Interlocked.Exchange(ref this.radialCtfRestartRunning, 0);
            }

            string resultDetail = detail;
            bool resultSuccess = success;
            try
            {
                if (!this.IsDisposed && this.IsHandleCreated)
                {
                    this.BeginInvoke((MethodInvoker)delegate
                    {
                        if (this.IsDisposed)
                        {
                            return;
                        }

                        ShowOperationNotification(
                            "CTF 重启",
                            resultSuccess ? "已提权重启 ctfmon.exe。" : ("重启失败：" + resultDetail),
                            resultSuccess ? ToolTipIcon.Info : ToolTipIcon.Warning);
                        RenderLayeredWindow();
                    });
                }
            }
            catch (InvalidOperationException)
            {
            }
        });

        RenderLayeredWindow();
    }

    // ---------------------------------------------------------------------------------------------
    // Drawing
    // ---------------------------------------------------------------------------------------------

    private void DrawOperationWindowRadialDial(Graphics g)
    {
        ConfigureGraphics(g);
        RadialLayout layout = ComputeRadialLayout();
        if (!this.radialMenuOpen) return;

        // Grayscale anti-aliasing works on an alpha-composited surface, including bright desktops.
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        int alpha = GetBackgroundOpacityAlpha();
        float edge = Math.Max(2f, this.LayerScale * 2);
        float d = layout.WindowSize.Width - 2 * edge;
        RectangleF disc = new RectangleF(edge, edge, d, d);
        using (SolidBrush surface = new SolidBrush(Color.FromArgb(ScaleAlpha(243, alpha), 11, 18, 30)))
        using (Pen rim = new Pen(Color.FromArgb(ScaleAlpha(190, alpha), 93, 119, 148), Math.Max(1f, this.LayerScale)))
        {
            g.FillEllipse(surface, disc);
            g.DrawEllipse(rim, disc);
        }

        List<RadialNode> resolvedPath = ResolveSelectionPath();

        for (int levelIdx = 0; levelIdx < layout.Levels.Count; levelIdx++)
        {
            DrawRadialSameLevelRail(g, layout.Core, layout.Levels[levelIdx].Rects);
        }

        DrawRadialPathConnectors(g, layout, resolvedPath);

        for (int levelIdx = 0; levelIdx < layout.Levels.Count; levelIdx++)
        {
            RadialLevelLayout ll = layout.Levels[levelIdx];
            for (int i = 0; i < ll.Rects.Length; i++)
            {
                bool selected = levelIdx < resolvedPath.Count && resolvedPath[levelIdx].Id == ll.Nodes[i].Id;
                bool hovered = levelIdx == this.radialHoveredLevel && i == this.radialHoveredIndex;
                bool pressed = levelIdx == this.radialPressedLevel && i == this.radialPressedIndex;
                DrawRadialNode(g, ll.Rects[i], ll.Nodes[i], selected, hovered, pressed);
            }
        }

        DrawRadialCore(g, layout.Core);
    }

    // Gray "rail" connecting every sibling within one level, in the same angular order they're
    // drawn -- a visual backbone so a ring of buttons reads as one group.
    private void DrawRadialSameLevelRail(Graphics g, RectangleF core, RectangleF[] rects)
    {
        if (rects.Length == 0) return;
        float cx = core.Left + core.Width / 2f;
        float cy = core.Top + core.Height / 2f;
        float radius = cy - (rects[0].Top + rects[0].Height / 2f);
        using (Pen pen = new Pen(DesignTokens.WithAlpha(Color.White, ScaleAlpha(46, GetBackgroundOpacityAlpha())), Math.Max(1f, this.LayerScale)))
            g.DrawEllipse(pen, cx - radius, cy - radius, 2 * radius, 2 * radius);
    }

    // The active spoke links the close button to the current group.
    private void DrawRadialPathConnectors(Graphics g, RadialLayout layout, List<RadialNode> resolvedPath)
    {
        if (resolvedPath.Count == 0)
        {
            return;
        }

        PointF previous = new PointF(layout.Core.X + layout.Core.Width / 2.0f, layout.Core.Y + layout.Core.Height / 2.0f);
        Color lineColor = DesignTokens.WithAlpha(RadialSelectedColor, ScaleAlpha(190, GetBackgroundOpacityAlpha()));
        using (Pen pen = new Pen(lineColor, Math.Max(1.3f, 1.8f * this.LayerScale)))
        {
            for (int levelIdx = 0; levelIdx < resolvedPath.Count; levelIdx++)
            {
                RadialLevelLayout ll = layout.Levels[levelIdx];
                int index = ll.Nodes.FindIndex(n => n.Id == resolvedPath[levelIdx].Id);
                if (index < 0)
                {
                    break;
                }

                RectangleF r = ll.Rects[index];
                PointF center = new PointF(r.X + r.Width / 2.0f, r.Y + r.Height / 2.0f);
                g.DrawLine(pen, previous, center);
                previous = center;
            }
        }
    }

    private void DrawRadialNode(Graphics g, RectangleF rect, RadialNode node, bool selected, bool hovered, bool pressed)
    {
        bool unavailable = node.IsUnavailable != null && node.IsUnavailable();
        bool busy = node.IsBusy != null && node.IsBusy();
        bool? state = node.GetToggleState == null ? (bool?)null : node.GetToggleState();
        Color accent = unavailable ? DesignTokens.Colors.GlyphMuted : busy ? DesignTokens.Colors.Warning :
            state.HasValue ? (state.Value ? DesignTokens.Colors.Success : DesignTokens.Colors.Danger) :
            selected ? RadialSelectedColor : node.BaseColor;
        Color fill = unavailable ? Color.FromArgb(26, 32, 42) : pressed ? Color.FromArgb(19, 40, 63) :
            hovered ? Color.FromArgb(49, 76, 104) : selected ? Color.FromArgb(23, 66, 111) : Color.FromArgb(29, 42, 60);
        float stroke = Math.Max(1f, rect.Width * (selected || hovered ? 0.032f : 0.016f));
        using (SolidBrush surface = new SolidBrush(DesignTokens.WithAlpha(fill, GetBackgroundOpacityAlpha())))
        using (Pen border = new Pen(DesignTokens.WithAlpha(accent, hovered || selected ? 255 : 164), stroke))
        {
            g.FillEllipse(surface, rect);
            g.DrawEllipse(border, rect);
            if (node.IsBranch)
            {
                // The short cap marks buttons that open a group. Direct actions have no cap.
                border.Color = accent;
                border.Width = rect.Width * 0.045f;
                border.StartCap = border.EndCap = LineCap.Round;
                g.DrawArc(border, rect, 248f, 44f);
            }
        }

        DrawRadialContent(g, rect, busy ? "处理中" : node.Label, node.DrawIcon, state, accent, unavailable);
    }

    private void DrawRadialContent(Graphics g, RectangleF rect, string label, Action<Graphics, RectangleF> drawIcon,
        bool? state, Color accent, bool unavailable)
    {
        float d = rect.Width;
        float cx = rect.Left + d / 2f;
        float gap = d * 0.035f;
        float iconSize = d * (state.HasValue ? 0.26f : 0.34f);
        float trackHeight = state.HasValue ? d * 0.145f : 0;
        using (StringFormat format = new StringFormat(StringFormat.GenericTypographic))
        using (SolidBrush text = new SolidBrush(unavailable ? Color.FromArgb(169, 180, 194) : Color.FromArgb(247, 250, 255)))
        {
            format.FormatFlags |= StringFormatFlags.NoWrap;
            format.Alignment = StringAlignment.Center;
            Font font = this.fontCache.GetUi((float)Math.Round(d * 0.185f), FontStyle.Bold);
            SizeF size = g.MeasureString(label, font, PointF.Empty, format);
            float width = d * (state.HasValue ? 0.87f : 0.82f);
            if (size.Width > width)
            {
                font = this.fontCache.GetUi((float)Math.Floor(font.Size * width / size.Width), FontStyle.Bold);
                size = g.MeasureString(label, font, PointF.Empty, format);
            }

            float height = iconSize + gap + size.Height + (state.HasValue ? gap + trackHeight : 0);
            float top = rect.Top + (d - height) / 2f;
            drawIcon(g, new RectangleF(cx - iconSize / 2f, top, iconSize, iconSize));
            top += iconSize + gap;
            g.DrawString(label, font, text, new PointF(cx, top), format);

            if (!state.HasValue) return;
            top += size.Height + gap;
            RectangleF track = new RectangleF(cx - trackHeight, top, 2 * trackHeight, trackHeight);
            using (GraphicsPath path = RoundedRectangle(track, trackHeight / 2f))
            using (SolidBrush brush = new SolidBrush(accent))
            {
                g.FillPath(brush, path);
                float x = state.Value ? cx : track.Left;
                float inset = trackHeight * 0.12f;
                brush.Color = Color.FromArgb(10, 20, 32);
                g.FillEllipse(brush, x + inset, top + inset, trackHeight - 2 * inset, trackHeight - 2 * inset);
            }
        }
    }

    private void DrawRadialCore(Graphics g, RectangleF rect)
    {
        Color seed = this.radialCorePressed ? Color.FromArgb(21, 39, 62) :
            this.radialCoreHovered ? Color.FromArgb(58, 82, 112) : Color.FromArgb(37, 55, 80);
        Color fill = ResolveRadialCoreSurfaceColor(seed, this.sideSurfacesHiddenByOperationToggle);
        using (SolidBrush surface = new SolidBrush(DesignTokens.WithAlpha(fill, GetBackgroundOpacityAlpha())))
        using (Pen pen = new Pen(DesignTokens.Colors.AccentBorder, Math.Max(1f, rect.Width * 0.018f)))
        {
            g.FillEllipse(surface, rect);
            g.DrawEllipse(pen, rect);
        }
        DrawRadialContent(g, rect, "收起", DrawRadialCloseGlyph, null, Color.Empty, false);
    }

    private static void DrawRadialCloseGlyph(Graphics g, RectangleF rect)
    {
        float inset = rect.Width * 0.19f;
        rect.Inflate(-inset, -inset);
        using (Pen pen = NewGlyphPen(Math.Max(1.5f, rect.Width * 0.14f)))
        {
            g.DrawLine(pen, rect.Left, rect.Top, rect.Right, rect.Bottom);
            g.DrawLine(pen, rect.Left, rect.Bottom, rect.Right, rect.Top);
        }
    }

    private static Color Darken(Color c, double amount)
    {
        int r = (int)Math.Round(c.R * (1.0 - amount));
        int g = (int)Math.Round(c.G * (1.0 - amount));
        int b = (int)Math.Round(c.B * (1.0 - amount));
        return Color.FromArgb(ClampByte(r), ClampByte(g), ClampByte(b));
    }

    private static Color ResolveRadialCoreSurfaceColor(Color color, bool sideSurfacesHidden)
    {
        // This is only a visual acknowledgement of the host-owned hide mode. Keeping the state out
        // of layout, hit-testing and click routing ensures the radial expansion remains available as
        // the sole control surface while both edge groups are physically hidden.
        return sideSurfacesHidden ? Darken(color, 0.48) : color;
    }

    // ---------------------------------------------------------------------------------------------
    // Icon glyphs -- all fresh drawings for this variant; none reuse the flat grid's Draw*Glyph set.
    // ---------------------------------------------------------------------------------------------

    private static Pen NewGlyphPen(float width)
    {
        Pen pen = new Pen(DesignTokens.Glyph(240), width);
        pen.StartCap = LineCap.Round;
        pen.EndCap = LineCap.Round;
        pen.LineJoin = LineJoin.Round;
        return pen;
    }

    private void DrawHexNutGlyph(Graphics g, RectangleF rect)
    {
        float cx = rect.Left + rect.Width / 2.0f;
        float cy = rect.Top + rect.Height / 2.0f;
        float r = Math.Min(rect.Width, rect.Height) / 2.0f;
        PointF[] hex = new PointF[6];
        for (int i = 0; i < 6; i++)
        {
            double angle = Math.PI / 3.0 * i - Math.PI / 2.0;
            hex[i] = new PointF(cx + (float)Math.Cos(angle) * r * 0.96f, cy + (float)Math.Sin(angle) * r * 0.96f);
        }

        using (Pen pen = NewGlyphPen(Math.Max(1.2f, 1.5f * this.LayerScale)))
        {
            g.DrawPolygon(pen, hex);
            g.DrawEllipse(pen, cx - r * 0.32f, cy - r * 0.32f, r * 0.64f, r * 0.64f);
        }
    }

    private void DrawPowerRingGlyph(Graphics g, RectangleF rect)
    {
        float cx = rect.Left + rect.Width / 2.0f;
        float cy = rect.Top + rect.Height / 2.0f;
        float r = Math.Min(rect.Width, rect.Height) / 2.0f;
        using (Pen pen = NewGlyphPen(Math.Max(1.6f, 2.1f * this.LayerScale)))
        {
            g.DrawArc(pen, cx - r * 0.78f, cy - r * 0.78f, r * 1.56f, r * 1.56f, -60, 300);
            g.DrawLine(pen, cx, cy - r * 0.98f, cx, cy - r * 0.24f);
        }
    }

    private void DrawWrenchGlyph(Graphics g, RectangleF rect)
    {
        float cx = rect.Left + rect.Width / 2.0f;
        float cy = rect.Top + rect.Height / 2.0f;
        float r = Math.Min(rect.Width, rect.Height) / 2.0f;
        using (Pen pen = NewGlyphPen(Math.Max(1.5f, 2.0f * this.LayerScale)))
        {
            g.DrawLine(pen, cx - r * 0.62f, cy + r * 0.62f, cx + r * 0.30f, cy - r * 0.30f);
            g.DrawArc(pen, cx + r * 0.06f, cy - r * 0.94f, r * 0.62f, r * 0.62f, 30, 260);
            g.DrawArc(pen, cx - r * 0.94f, cy + r * 0.06f, r * 0.62f, r * 0.62f, 210, 260);
        }
    }

    private void DrawBatterySparkGlyph(Graphics g, RectangleF rect)
    {
        RectangleF body = new RectangleF(rect.Left + rect.Width * 0.10f, rect.Top + rect.Height * 0.22f, rect.Width * 0.72f, rect.Height * 0.56f);
        using (Pen pen = NewGlyphPen(Math.Max(1.2f, 1.5f * this.LayerScale)))
        {
            using (GraphicsPath path = RoundedRectangle(body, Math.Max(1.2f, body.Height * 0.20f)))
            {
                g.DrawPath(pen, path);
            }

            g.DrawLine(pen, body.Right, body.Top + body.Height * 0.28f, body.Right + rect.Width * 0.10f, body.Top + body.Height * 0.28f);
            g.DrawLine(pen, body.Right, body.Bottom - body.Height * 0.28f, body.Right + rect.Width * 0.10f, body.Bottom - body.Height * 0.28f);

            PointF cx1 = new PointF(body.Left + body.Width * 0.58f, body.Top + body.Height * 0.12f);
            PointF cx2 = new PointF(body.Left + body.Width * 0.34f, body.Top + body.Height * 0.55f);
            PointF cx3 = new PointF(body.Left + body.Width * 0.62f, body.Top + body.Height * 0.55f);
            PointF cx4 = new PointF(body.Left + body.Width * 0.40f, body.Top + body.Height * 0.98f);
            g.DrawLines(pen, new PointF[] { cx1, cx2, cx3, cx4 });
        }
    }

    private void DrawSparkleGlyph(Graphics g, RectangleF rect, int points)
    {
        float cx = rect.Left + rect.Width / 2.0f;
        float cy = rect.Top + rect.Height / 2.0f;
        float r = Math.Min(rect.Width, rect.Height) / 2.0f;
        using (Pen pen = NewGlyphPen(Math.Max(1.3f, 1.7f * this.LayerScale)))
        {
            for (int i = 0; i < points; i++)
            {
                double angle = (Math.PI * 2.0 / points) * i;
                float x1 = cx + (float)Math.Cos(angle) * r * 0.30f;
                float y1 = cy + (float)Math.Sin(angle) * r * 0.30f;
                float x2 = cx + (float)Math.Cos(angle) * r * 0.98f;
                float y2 = cy + (float)Math.Sin(angle) * r * 0.98f;
                g.DrawLine(pen, x1, y1, x2, y2);
            }
        }

        using (SolidBrush brush = new SolidBrush(DesignTokens.Glyph(255)))
        {
            float dotR = r * 0.14f;
            g.FillEllipse(brush, cx - dotR, cy - dotR, dotR * 2.0f, dotR * 2.0f);
        }
    }

    private void DrawAppWindowGlyph(Graphics g, RectangleF rect)
    {
        RectangleF body = new RectangleF(rect.Left + rect.Width * 0.08f, rect.Top + rect.Height * 0.14f, rect.Width * 0.84f, rect.Height * 0.72f);
        using (Pen pen = NewGlyphPen(Math.Max(1.2f, 1.5f * this.LayerScale)))
        {
            using (GraphicsPath path = RoundedRectangle(body, Math.Max(1.2f, body.Height * 0.16f)))
            {
                g.DrawPath(pen, path);
            }

            float barY = body.Top + body.Height * 0.30f;
            g.DrawLine(pen, body.Left, barY, body.Right, barY);
        }

        using (SolidBrush dotBrush = new SolidBrush(DesignTokens.Glyph(230)))
        {
            float dotR = body.Height * 0.075f;
            float dotY = body.Top + body.Height * 0.62f;
            g.FillEllipse(dotBrush, body.Left + body.Width * 0.24f - dotR, dotY - dotR, dotR * 2.0f, dotR * 2.0f);
            g.FillEllipse(dotBrush, body.Left + body.Width * 0.50f - dotR, dotY - dotR, dotR * 2.0f, dotR * 2.0f);
        }
    }

    private void DrawTileGridGlyph(Graphics g, RectangleF rect, int gridSize)
    {
        using (SolidBrush brush = new SolidBrush(DesignTokens.Glyph(240)))
        {
            float pad = rect.Width * (gridSize == 2 ? 0.16f : 0.16f);
            float span = rect.Width - pad * 2.0f;
            float cell = span / gridSize;
            float tile = cell * (gridSize == 2 ? 0.66f : 0.54f);
            for (int row = 0; row < gridSize; row++)
            {
                for (int col = 0; col < gridSize; col++)
                {
                    float x = rect.Left + pad + cell * col + (cell - tile) / 2.0f;
                    float y = rect.Top + pad + cell * row + (cell - tile) / 2.0f;
                    using (GraphicsPath path = RoundedRectangle(new RectangleF(x, y, tile, tile), Math.Max(0.8f, tile * 0.22f)))
                    {
                        g.FillPath(brush, path);
                    }
                }
            }
        }
    }

    private void DrawBeakerGlyph(Graphics g, RectangleF rect)
    {
        float cx = rect.Left + rect.Width / 2.0f;
        float top = rect.Top + rect.Height * 0.14f;
        float neckBottom = rect.Top + rect.Height * 0.42f;
        float bottom = rect.Top + rect.Height * 0.90f;
        float halfTop = rect.Width * 0.10f;
        float halfBottom = rect.Width * 0.34f;
        using (Pen pen = NewGlyphPen(Math.Max(1.2f, 1.5f * this.LayerScale)))
        {
            g.DrawLine(pen, cx - halfTop, top, cx - halfTop, neckBottom);
            g.DrawLine(pen, cx + halfTop, top, cx + halfTop, neckBottom);
            g.DrawLine(pen, cx - halfTop, neckBottom, cx - halfBottom, bottom);
            g.DrawLine(pen, cx + halfTop, neckBottom, cx + halfBottom, bottom);
            g.DrawArc(pen, cx - halfBottom, bottom - rect.Height * 0.10f, halfBottom * 2.0f, rect.Height * 0.20f, 0, 180);
            g.DrawLine(pen, cx - halfTop * 1.6f, top, cx + halfTop * 1.6f, top);
        }

        using (SolidBrush dot = new SolidBrush(DesignTokens.Glyph(220)))
        {
            float dotR = rect.Width * 0.045f;
            g.FillEllipse(dot, cx - rect.Width * 0.08f - dotR, bottom - rect.Height * 0.22f - dotR, dotR * 2.0f, dotR * 2.0f);
            g.FillEllipse(dot, cx + rect.Width * 0.10f - dotR, bottom - rect.Height * 0.30f - dotR, dotR * 2.0f, dotR * 2.0f);
        }
    }

    private void DrawGaugeGlyph(Graphics g, RectangleF rect)
    {
        float cx = rect.Left + rect.Width / 2.0f;
        float cy = rect.Top + rect.Height * 0.62f;
        float r = Math.Min(rect.Width, rect.Height) * 0.46f;
        using (Pen pen = NewGlyphPen(Math.Max(1.3f, 1.7f * this.LayerScale)))
        {
            g.DrawArc(pen, cx - r, cy - r, r * 2.0f, r * 2.0f, 180, 180);
            double needleAngle = Math.PI * 0.72;
            g.DrawLine(pen, cx, cy, cx + (float)Math.Cos(needleAngle) * r * 0.7f, cy - (float)Math.Sin(needleAngle) * r * 0.7f);
        }

        using (SolidBrush dot = new SolidBrush(DesignTokens.Glyph(240)))
        {
            float dotR = r * 0.16f;
            g.FillEllipse(dot, cx - dotR, cy - dotR, dotR * 2.0f, dotR * 2.0f);
        }
    }

    private void DrawRestartLoopGlyph(Graphics g, RectangleF rect)
    {
        float cx = rect.Left + rect.Width / 2.0f;
        float cy = rect.Top + rect.Height / 2.0f;
        float r = Math.Min(rect.Width, rect.Height) * 0.42f;
        using (Pen pen = NewGlyphPen(Math.Max(1.3f, 1.7f * this.LayerScale)))
        {
            g.DrawArc(pen, cx - r, cy - r, r * 2.0f, r * 2.0f, -40, 300);
            double headAngle = (-40) * Math.PI / 180.0;
            float hx = cx + (float)Math.Cos(headAngle) * r;
            float hy = cy + (float)Math.Sin(headAngle) * r;
            g.DrawLines(pen, new PointF[]
            {
                new PointF(hx - r * 0.36f, hy - r * 0.06f),
                new PointF(hx, hy),
                new PointF(hx - r * 0.06f, hy - r * 0.42f)
            });
        }
    }

    private void DrawDockChevronGlyph(Graphics g, RectangleF rect)
    {
        float cx = rect.Left + rect.Width / 2.0f;
        float top = rect.Top + rect.Height * 0.18f;
        float mid = rect.Top + rect.Height * 0.52f;
        float baseY = rect.Top + rect.Height * 0.84f;
        float halfW = rect.Width * 0.28f;
        using (Pen pen = NewGlyphPen(Math.Max(1.3f, 1.7f * this.LayerScale)))
        {
            g.DrawLines(pen, new PointF[]
            {
                new PointF(cx - halfW, mid),
                new PointF(cx, top),
                new PointF(cx + halfW, mid)
            });
            g.DrawLine(pen, rect.Left + rect.Width * 0.18f, baseY, rect.Right - rect.Width * 0.18f, baseY);
        }
    }

    private void DrawBarsGlyph(Graphics g, RectangleF rect)
    {
        using (SolidBrush brush = new SolidBrush(DesignTokens.Glyph(240)))
        {
            float baseY = rect.Bottom - rect.Height * 0.14f;
            float barW = rect.Width * 0.18f;
            float gap = rect.Width * 0.10f;
            float[] heights = { 0.40f, 0.72f, 0.56f };
            float x = rect.Left + rect.Width * 0.10f;
            for (int i = 0; i < 3; i++)
            {
                float h = rect.Height * heights[i];
                using (GraphicsPath path = RoundedRectangle(new RectangleF(x, baseY - h, barW, h), Math.Max(0.8f, barW * 0.28f)))
                {
                    g.FillPath(brush, path);
                }

                x += barW + gap;
            }
        }
    }

    private void DrawTogglesGlyph(Graphics g, RectangleF rect)
    {
        using (SolidBrush track = new SolidBrush(DesignTokens.Glyph(120)))
        using (SolidBrush knob = new SolidBrush(DesignTokens.Glyph(245)))
        {
            float rowH = rect.Height * 0.26f;
            float w = rect.Width * 0.72f;
            float x = rect.Left + (rect.Width - w) / 2.0f;
            float[] rowsY = { rect.Top + rect.Height * 0.30f, rect.Top + rect.Height * 0.66f };
            float[] knobT = { 0.72f, 0.28f };
            for (int i = 0; i < 2; i++)
            {
                RectangleF trackRect = new RectangleF(x, rowsY[i] - rowH / 2.0f, w, rowH);
                using (GraphicsPath path = RoundedRectangle(trackRect, rowH / 2.0f))
                {
                    g.FillPath(track, path);
                }

                float knobR = rowH * 0.42f;
                float knobX = trackRect.Left + trackRect.Width * knobT[i];
                g.FillEllipse(knob, knobX - knobR, rowsY[i] - knobR, knobR * 2.0f, knobR * 2.0f);
            }
        }
    }

    private void DrawRefreshLoopGlyph(Graphics g, RectangleF rect)
    {
        float cx = rect.Left + rect.Width / 2.0f;
        float cy = rect.Top + rect.Height / 2.0f;
        float r = Math.Min(rect.Width, rect.Height) * 0.42f;
        using (Pen pen = NewGlyphPen(Math.Max(1.3f, 1.7f * this.LayerScale)))
        {
            g.DrawArc(pen, cx - r, cy - r, r * 2.0f, r * 2.0f, 20, 320);
            double headAngle = 20.0 * Math.PI / 180.0;
            float hx = cx + (float)Math.Cos(headAngle) * r;
            float hy = cy + (float)Math.Sin(headAngle) * r;
            g.DrawLines(pen, new PointF[]
            {
                new PointF(hx + r * 0.10f, hy - r * 0.40f),
                new PointF(hx, hy),
                new PointF(hx + r * 0.42f, hy + r * 0.06f)
            });
        }
    }

    private void DrawBatteryPauseGlyph(Graphics g, RectangleF rect)
    {
        RectangleF body = DrawBatteryOutline(g, rect);
        using (Pen pen = NewGlyphPen(Math.Max(1.4f, 1.8f * this.LayerScale)))
        {
            float barTop = body.Top + body.Height * 0.24f;
            float barBottom = body.Bottom - body.Height * 0.24f;
            float x1 = body.Left + body.Width * 0.40f;
            float x2 = body.Left + body.Width * 0.58f;
            g.DrawLine(pen, x1, barTop, x1, barBottom);
            g.DrawLine(pen, x2, barTop, x2, barBottom);
        }
    }

    private void DrawBatteryCheckGlyph(Graphics g, RectangleF rect)
    {
        RectangleF body = DrawBatteryOutline(g, rect);
        using (Pen pen = NewGlyphPen(Math.Max(1.4f, 1.8f * this.LayerScale)))
        {
            g.DrawLines(pen, new PointF[]
            {
                new PointF(body.Left + body.Width * 0.30f, body.Top + body.Height * 0.52f),
                new PointF(body.Left + body.Width * 0.46f, body.Bottom - body.Height * 0.24f),
                new PointF(body.Left + body.Width * 0.74f, body.Top + body.Height * 0.24f)
            });
        }
    }

    private RectangleF DrawBatteryOutline(Graphics g, RectangleF rect)
    {
        RectangleF body = new RectangleF(rect.Left + rect.Width * 0.10f, rect.Top + rect.Height * 0.24f, rect.Width * 0.70f, rect.Height * 0.52f);
        using (Pen pen = NewGlyphPen(Math.Max(1.2f, 1.5f * this.LayerScale)))
        {
            using (GraphicsPath path = RoundedRectangle(body, Math.Max(1.0f, body.Height * 0.20f)))
            {
                g.DrawPath(pen, path);
            }

            float capH = body.Height * 0.40f;
            g.DrawLine(pen, body.Right, body.Top + (body.Height - capH) / 2.0f, body.Right + rect.Width * 0.10f, body.Top + (body.Height - capH) / 2.0f);
            g.DrawLine(pen, body.Right, body.Bottom - (body.Height - capH) / 2.0f, body.Right + rect.Width * 0.10f, body.Bottom - (body.Height - capH) / 2.0f);
        }

        return body;
    }

    private void DrawCaptionBubbleGlyph(Graphics g, RectangleF rect)
    {
        RectangleF body = new RectangleF(rect.Left + rect.Width * 0.08f, rect.Top + rect.Height * 0.14f, rect.Width * 0.84f, rect.Height * 0.62f);
        using (Pen pen = NewGlyphPen(Math.Max(1.2f, 1.5f * this.LayerScale)))
        {
            using (GraphicsPath path = RoundedRectangle(body, Math.Max(1.2f, body.Height * 0.30f)))
            {
                g.DrawPath(pen, path);
            }

            g.DrawLines(pen, new PointF[]
            {
                new PointF(body.Left + body.Width * 0.30f, body.Bottom),
                new PointF(body.Left + body.Width * 0.22f, body.Bottom + rect.Height * 0.14f),
                new PointF(body.Left + body.Width * 0.48f, body.Bottom)
            });

            float lineY1 = body.Top + body.Height * 0.38f;
            float lineY2 = body.Top + body.Height * 0.64f;
            g.DrawLine(pen, body.Left + body.Width * 0.18f, lineY1, body.Right - body.Width * 0.18f, lineY1);
            g.DrawLine(pen, body.Left + body.Width * 0.18f, lineY2, body.Right - body.Width * 0.40f, lineY2);
        }
    }

    private void DrawHalfMoonGlyph(Graphics g, RectangleF rect)
    {
        float cx = rect.Left + rect.Width / 2.0f;
        float cy = rect.Top + rect.Height / 2.0f;
        float r = Math.Min(rect.Width, rect.Height) * 0.44f;
        RectangleF circle = new RectangleF(cx - r, cy - r, r * 2.0f, r * 2.0f);
        using (SolidBrush brush = new SolidBrush(DesignTokens.Glyph(235)))
        {
            using (GraphicsPath half = new GraphicsPath())
            {
                half.AddPie(circle.X, circle.Y, circle.Width, circle.Height, 90, 180);
                g.FillPath(brush, half);
            }
        }

        using (Pen pen = NewGlyphPen(Math.Max(1.2f, 1.5f * this.LayerScale)))
        {
            g.DrawEllipse(pen, circle);
        }
    }

    private void DrawChainLinkGlyph(Graphics g, RectangleF rect)
    {
        float cx = rect.Left + rect.Width / 2.0f;
        float cy = rect.Top + rect.Height / 2.0f;
        float w = rect.Width * 0.22f;
        float h = rect.Height * 0.16f;
        bool blocked = this.CurrentSettings.AiRequestProtectionManualBlockEnabled;
        using (Pen pen = NewGlyphPen(Math.Max(1.3f, 1.7f * this.LayerScale)))
        {
            g.DrawArc(pen, cx - w * 1.7f, cy - h, w * 1.5f, h * 2.0f, 90, 180);
            g.DrawArc(pen, cx + w * 0.2f, cy - h, w * 1.5f, h * 2.0f, 270, 180);
            if (blocked)
            {
                g.DrawLine(pen, cx - w * 1.1f, cy - h * 1.5f, cx + w * 1.1f, cy + h * 1.5f);
            }
            else
            {
                g.DrawLine(pen, cx - w * 0.55f, cy, cx + w * 0.55f, cy);
            }
        }
    }

    private void DrawPieWedgeGlyph(Graphics g, RectangleF rect)
    {
        float cx = rect.Left + rect.Width / 2.0f;
        float cy = rect.Top + rect.Height / 2.0f;
        float r = Math.Min(rect.Width, rect.Height) * 0.46f;
        RectangleF circle = new RectangleF(cx - r, cy - r, r * 2.0f, r * 2.0f);
        bool enabled = this.CurrentSettings.CodexQuotaPlanEnabled;
        using (SolidBrush wedge = new SolidBrush(DesignTokens.Glyph(enabled ? 235 : 150)))
        {
            g.FillPie(wedge, circle.X, circle.Y, circle.Width, circle.Height, -90, 110);
        }

        using (Pen pen = NewGlyphPen(Math.Max(1.2f, 1.5f * this.LayerScale)))
        {
            g.DrawEllipse(pen, circle);
        }
    }

    private void DrawKeyboardGlyph(Graphics g, RectangleF rect)
    {
        RectangleF body = new RectangleF(rect.Left + rect.Width * 0.10f, rect.Top + rect.Height * 0.22f, rect.Width * 0.80f, rect.Height * 0.56f);
        using (Pen pen = NewGlyphPen(Math.Max(1.2f, 1.5f * this.LayerScale)))
        {
            using (GraphicsPath path = RoundedRectangle(body, Math.Max(1.2f, body.Height * 0.22f)))
            {
                g.DrawPath(pen, path);
            }

            float rowY = body.Top + body.Height * 0.34f;
            float step = body.Width / 4.0f;
            for (int i = 0; i < 3; i++)
            {
                float x = body.Left + step * (i + 1);
                g.DrawLine(pen, x - step * 0.20f, rowY, x + step * 0.20f, rowY);
            }

            g.DrawLine(
                pen,
                body.Left + body.Width * 0.22f,
                body.Bottom - body.Height * 0.26f,
                body.Right - body.Width * 0.22f,
                body.Bottom - body.Height * 0.26f);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Self-test (called from OperationForm.RunSelfTest via --test-operation-panel)
    // ---------------------------------------------------------------------------------------------

    private static void RunRadialDialSelfTest()
    {
        OperationForm form = CreateRadialDialSelfTestForm();
        try
        {
            List<RadialNode> roots = form.GetRadialRoots();
            AssertSelfTest(roots.Count == 6 && roots[0].Id == "normal_settings" && !roots[0].IsBranch,
                "program settings opens directly from the top of the basic ring");
            AssertSelfTest(FindRadialNode(roots, "ai").Children.Count == 2, "basic AI controls stay available");
            AssertSelfTest(FindRadialNode(FindRadialNode(roots, "maintenance").Children, "ctf_restart") != null,
                "maintenance includes input service restart");
            AssertSelfTest(FindRadialNode(form.BuildRadialRoots(false), "power_menu") != null &&
                FindRadialNode(form.BuildRadialRoots(true), "power").Children.Count == 3,
                "battery controls are grouped only on supported devices");

            form.radialMenuOpen = true;
            form.radialSelectionPathIds = new List<string>();
            RadialLayout rootLayout = form.ComputeRadialLayout();
            AssertSelfTest(rootLayout.Levels.Count == 1, "only the root ring is visible before any category is selected");
            Point coreCenter = new Point(
                (int)Math.Round(rootLayout.Core.Left + rootLayout.Core.Width / 2.0f),
                (int)Math.Round(rootLayout.Core.Top + rootLayout.Core.Height / 2.0f));
            Point outsideCore = new Point((int)Math.Ceiling(rootLayout.Core.Right + 8.0f), coreCenter.Y);
            AssertSelfTest(IsPointInRadialCore(rootLayout, coreCenter), "radial core hit test should include the core center");
            AssertSelfTest(!IsPointInRadialCore(rootLayout, outsideCore), "radial core hit test should reject points outside the core");
            AssertRadialRings(rootLayout);

            form.CurrentSettings.OperationSettingsLogicExtensionEnabled = true;
            roots = form.GetRadialRoots();
            AssertSelfTest(roots.Count == 10 && FindRadialNode(roots, "all_codex_quota_protection").Children.Count == 8,
                "extended ring exposes quota protection directly");
            AssertRadialSettingToggleCatalog(roots);
            form.radialScreenBounds = new Rectangle(0, 0, 1280, 720);
            form.CurrentSettings.OperationButtonSize = WidgetSettings.MaxOperationButtonSize;
            form.SetLayerScale(2f);
            RadialLayout first = form.ComputeRadialLayout();
            AssertRadialRings(first);
            form.radialSpread = RadialInitialSpread;
            AssertRadialRings(form.ComputeRadialLayout());
            form.radialSpread = 1f;
            foreach (RadialNode group in roots)
            {
                if (!group.IsBranch) continue;
                form.radialSelectionPathIds = new List<string> { group.Id };
                RadialLayout expanded = form.ComputeRadialLayout();
                AssertSelfTest(expanded.Levels.Count == 2 && expanded.WindowSize.Height <= 720 &&
                    Math.Abs(expanded.Levels[0].Rects[0].Width - first.Levels[0].Rects[0].Width) < 0.01f,
                    "opening " + group.Id + " fits the display without resizing the first ring");
                AssertRadialRings(expanded);
                foreach (RadialLevelLayout ring in expanded.Levels)
                {
                    for (int i = 0; i < ring.Rects.Length; i++)
                    {
                        RectangleF r = ring.Rects[i];
                        Point p = Point.Round(new PointF(r.Left + r.Width / 2f, r.Top + r.Height / 2f));
                        AssertSelfTest(form.RadialHitTest(p).Node == ring.Nodes[i] &&
                            !ContainsRadialPoint(r, Point.Round(r.Location)), "hit area matches round button " + ring.Nodes[i].Id);
                    }
                }
            }
            form.radialSelectionPathIds = new List<string> { "all_radial" };
            form.CurrentSettings.OperationSettingsLogicExtensionEnabled = false;
            AssertSelfTest(form.ComputeRadialLayout().Levels.Count == 1 && form.radialSelectionPathIds.Count == 0,
                "disabling extended settings removes the stale active group");
            form.radialSelectionPathIds = new List<string> { "system", "does_not_exist" };
            AssertSelfTest(form.ResolveSelectionPath().Count == 1 && form.radialSelectionPathIds.Count == 1,
                "resolving a stale path also trims the stored id list");

            form.CurrentSettings.OperationRadialIdleCollapseSeconds = WidgetSettings.DefaultOperationRadialIdleCollapseSeconds;
            form.radialLastInteractionUtc = DateTime.UtcNow.AddSeconds(-100);
            AssertSelfTest(form.ShouldRadialIdleCollapse(DateTime.UtcNow), "idle timeout elapsed should request a collapse");
            form.radialLastInteractionUtc = DateTime.UtcNow;
            AssertSelfTest(!form.ShouldRadialIdleCollapse(DateTime.UtcNow), "recent interaction should not request a collapse");
            form.CurrentSettings.OperationRadialIdleCollapseSeconds = WidgetSettings.NeverOperationRadialIdleCollapseSeconds;
            form.radialLastInteractionUtc = DateTime.UtcNow.AddSeconds(-1000);
            AssertSelfTest(!form.ShouldRadialIdleCollapse(DateTime.UtcNow), "idle timeout set to never should not request a collapse");
            form.CurrentSettings.OperationRadialIdleCollapseSeconds = 10;
            form.CurrentSettings.OperationRadialIdleResetOnInteractionEnabled = false;
            DateTime noResetInteractionUtc = DateTime.UtcNow.AddSeconds(-5);
            form.radialLastInteractionUtc = noResetInteractionUtc;
            form.ResetRadialIdleCollapseTimerForInteraction();
            AssertSelfTest(form.radialLastInteractionUtc == noResetInteractionUtc, "disabled interaction reset leaves the idle collapse timer unchanged");
            form.CurrentSettings.OperationRadialIdleResetOnInteractionEnabled = true;
            form.ResetRadialIdleCollapseTimerForInteraction();
            AssertSelfTest(form.radialLastInteractionUtc > noResetInteractionUtc, "enabled interaction reset refreshes the idle collapse timer");
            form.CurrentSettings.OperationRadialKeepOpenAfterLeafClickEnabled = true;
            AssertSelfTest(form.ShouldKeepRadialMenuOpenAfterLeafClick(), "default leaf click setting keeps the radial menu open");
            form.CurrentSettings.OperationRadialKeepOpenAfterLeafClickEnabled = false;
            AssertSelfTest(!form.ShouldKeepRadialMenuOpenAfterLeafClick(), "disabled leaf click setting closes the radial menu");
        }
        finally
        {
            form.Dispose();
        }
    }

    private static RadialNode FindRadialNode(List<RadialNode> nodes, string id)
    {
        for (int i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].Id == id)
            {
                return nodes[i];
            }
        }

        return null;
    }

    private static void AssertRadialSettingToggleCatalog(List<RadialNode> roots)
    {
        HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
        int switches = 0;
        foreach (RadialNode root in roots)
        {
            AssertSelfTest(ids.Add(root.Id), "unique group " + root.Id);
            foreach (RadialNode child in root.Children)
            {
                AssertSelfTest(!child.IsBranch && child.Execute != null && ids.Add(child.Id), "unique second-ring action " + child.Id);
                if (child.GetToggleState != null) switches++;
            }
        }
        HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
        string[] names = new string[]
        {
            "StartupEnabled",
            "VisibilityOverlapIgnoresOperationPanelEnabled",
            "AiRequestProtectionAutoEnabled",
            "AiRequestProtectionManualBlockEnabled",
            "CodexQuotaPlanEnabled",
            "CodexQuotaPlanAutoResumePausedGoals",
            "SeelenDockForegroundPulseEnabled",
            "WinDRecoveryPulseEnabled",
            "PowerResumeRestartEnabled",
            "ForceShowForegroundFpsEnabled",
            "ResolutionCompatibilityModeEnabled",
            "FallbackDisconnectedDisplaysEnabled",
            "OperationRadialKeepOpenAfterLeafClickEnabled",
            "OperationSettingsLogicExtensionEnabled",
            "RadarClockAutoSwitchModelEnabled",
            "CodexRadarPublicJsonEnabled",
            "CodexRadarHtmlFallbackEnabled",
            "CodexRadarRssFallbackEnabled",
            "CodexQuotaDueResetProtectionEnabled",
            "CodexQuotaRssResetProtectionEnabled",
            "CodexQuotaProviderZeroDropProtectionEnabled",
            "CodexQuotaDuplicateSameBalanceRingProtectionEnabled",
            "CodexQuotaProviderFiveHourEarlyResetSpikeProtectionEnabled",
            "CodexQuotaProviderWeeklySpikeProtectionEnabled",
            "CodexQuotaStrictFiveHourResetBoundaryEnabled",
            "CodexQuotaWeeklyBaselineAutoRepairEnabled",
            "CodexRadarRandomTestEnabled",
            "CodexRadarRandomTestAutoRefresh",
            "GfwProbeEnabled",
            "AlertTestEnabled"
        };

        AssertSelfTest(switches == names.Length, "all setting toggles are reachable within two rings");
        for (int i = 0; i < names.Length; i++)
        {
            AssertSelfTest(seen.Add(names[i]), "radial setting toggle catalog has no duplicate property " + names[i]);
            System.Reflection.PropertyInfo property = typeof(WidgetSettings).GetProperty(names[i]);
            AssertSelfTest(property != null && property.PropertyType == typeof(bool), "radial setting toggle property is a WidgetSettings bool: " + names[i]);
        }

        AssertSelfTest(seen.Contains("AiRequestProtectionManualBlockEnabled"), "radial setting catalog includes manual AI block special-case toggle");
        AssertSelfTest(seen.Contains("CodexQuotaPlanEnabled"), "radial setting catalog includes quota plan special-case toggle");
        AssertSelfTest(seen.Contains("StartupEnabled"), "radial setting catalog includes startup confirmation toggle");
    }

    private static void AssertRadialRings(RadialLayout layout)
    {
        float center = layout.WindowSize.Width / 2f;
        AssertSelfTest(layout.WindowSize.Width == layout.WindowSize.Height && layout.Core.Left + layout.Core.Width / 2f == center &&
            layout.Core.Top + layout.Core.Height / 2f == center, "core remains at the center at every depth");
        RectangleF bounds = new RectangleF(PointF.Empty, layout.WindowSize);
        float previousEdge = layout.Core.Width / 2f;
        foreach (RadialLevelLayout level in layout.Levels)
        {
            float radius = center - level.Rects[0].Top - level.Rects[0].Height / 2f;
            float itemSize = level.Rects[0].Width;
            AssertSelfTest(radius - itemSize / 2f > previousEdge && 2 * radius * Math.Sin(Math.PI / level.Rects.Length) > itemSize,
                "adjacent buttons and rings do not overlap");
            previousEdge = radius + itemSize / 2f;
            for (int i = 0; i < level.Rects.Length; i++)
            {
                RectangleF rect = level.Rects[i];
                double angle = 2 * Math.PI * i / level.Rects.Length;
                AssertSelfTest(bounds.Contains(rect) && Math.Abs(rect.Left + rect.Width / 2f - center - radius * Math.Sin(angle)) < 0.01 &&
                    Math.Abs(rect.Top + rect.Height / 2f - center + radius * Math.Cos(angle)) < 0.01, "siblings occupy evenly spaced points around the full ring");
            }
        }
    }

    private static OperationForm CreateRadialDialSelfTestForm(Func<bool> toggleSideSurfacesAction = null)
    {
        WidgetSettings settings = WidgetSettings.CreateDefaults();
        settings.OperationRenderVariant = OperationRenderVariant.RadialDial;
        settings.Normalize();
        return new OperationForm(
            settings,
            delegate { },
            delegate { },
            delegate { },
            delegate(string title, string message, ToolTipIcon icon) { },
            toggleSideSurfacesAction ?? delegate { return true; },
            delegate { return true; },
            delegate { return true; },
            delegate(bool enabled) { return enabled; },
            delegate(bool enabled) { return enabled; },
            delegate(string propertyName, bool enabled, bool notify) { return enabled; });
    }
}
