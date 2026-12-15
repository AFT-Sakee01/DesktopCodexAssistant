using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Management;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

internal sealed partial class WidgetForm : LayeredWidgetFormBase
{
    private const int DisplayRecoveryDelayMs = 350;
    private const int DisplayRecoveryRetryDelayMs = 1500;
    private const int DisplayRecoveryMaxAttempts = 3;
    private const int SampleDiagnosticIntervalMinutes = 15;
    // 30s is fast enough that a post-sleep outage is repaired before the user finishes opening the
    // video they want captioned, and slow enough that the WMI query behind the proxy check stays a
    // rounding error on the tick budget.
    private const int TranslatorKeepAliveIntervalSeconds = 30;
    // Far shorter than the keep-alive sweep because this one is about something the user is
    // looking at: a topmost caption bar sitting across the video. The work behind it is one
    // EnumWindows pass and, at most, one ShowWindow -- cheap enough to ask this often, and only
    // ever acted on once per caption-host instance.
    private const int SeelenDockPulseFallbackIntervalMs = 30 * 60 * 1000;
    private const int WinDRecoveryDelayMs = 2000;
    private const int PowerResumeRestartGuardSeconds = 30;
    private const int ApplicationWindowEventBatchIntervalMs = 125;
    private const int ApplicationWindowEventBatchLimit = 64;
    private const int ApplicationWindowEventQueueLimit = 256;
    private const int HotkeyToggleAllWindowsId = 0x51A1;
    private const int HotkeyOpenSettingsId = 0x51A3;
    private const int ChinaEgressWarningCooldownSeconds = 60;
    private readonly PdhSampler sampler;
    private readonly EventWaitHandle stopEvent;
    private readonly bool useDesktopParent;
    private readonly System.Windows.Forms.Timer timer;
    private readonly System.Windows.Forms.Timer interactionTimer;
    private readonly System.Windows.Forms.Timer displayRecoveryTimer;
    private readonly System.Windows.Forms.Timer seelenDockPulseTimer;
    private readonly System.Windows.Forms.Timer winDRecoveryTimer;
    private readonly System.Windows.Forms.Timer applicationWindowEventTimer;
    private readonly GlobalWinDWatcher winDWatcher;
    private readonly List<double> cpuHistory;
    private readonly List<double> memoryHistory;
    private readonly List<double> memoryHardwareReservedHistory;
    private readonly List<MemoryPressureHistoryPoint> memoryPressureHistory;
    private readonly List<double> diskWriteHistory;
    private readonly List<double> diskReadHistory;
    private readonly List<double> networkSentHistory;
    private readonly List<double> networkReceivedHistory;
    private readonly List<double> networkHistory;
    private readonly List<double> gpuHistory;
    private readonly List<double> gpuMemoryHistory;
    private readonly List<double> npuHistory;
    private readonly List<double> npuMemoryHistory;
    private NotifyIcon notifyIcon;
    private Icon notifyIconImage;
    private Form settingsForm;
    private Form aiQuickMenuForm;
    private ChinaEgressWarningForm chinaEgressWarningForm;
    private DateTime chinaEgressWarningSuppressedUntilUtc;
    private bool chinaEgressOutsideConfirmed;
    private WidgetSettings savedSettings;
    private readonly ErrorsBoardCollector errorsCollector = new ErrorsBoardCollector();
    private readonly WslGitCollector wslGitCollector = new WslGitCollector();
    private readonly CalendarAgendaCollector calendarCollector = new CalendarAgendaCollector();
    private PerfSnapshot snapshot;
    private int tickCount;
    private DateTime memoryCriticalSinceUtc;
    private DateTime diskCriticalSinceUtc;
    private DateTime gpuCriticalSinceUtc;
    private DateTime npuCriticalSinceUtc;
    private bool memoryAlertIconActive;
    private bool diskAlertIconActive;
    private bool gpuAlertIconActive;
    private bool npuAlertIconActive;
    private bool hiddenForFullscreen;
    private bool globalLayoutEditActive;
    private bool manualAllWindowsHidden;
    private bool operationSideSurfacesHidden;
    private bool childWindowLifecycleStarted;
    private CodexRadarForm codexRadarForm;
    private PowerThermalForm powerThermalForm;
    private TranslatorControlReader translatorControlReader;
    private NetworkMonitorForm networkMonitorForm;
    private OperationForm operationForm;
    private ApplicationWindowStateTracker applicationWindowStateTracker;
    private RegisteredWaitHandle stopEventRegistration;
    private IntPtr stopEventTargetHandle;
    private int applicationWindowEventTimerStartPosted;
    private Point lastBurnInActivityPosition;
    private bool lastBurnInMouseButtonDown;
    private DateTime lastBurnInActivityUtc;
    private BurnInVisualLevel burnInVisualLevel;
    private uint lastBurnInInputTick;
    private DateTime lastSettingsWriteUtc;
    private DateTime lastSampleDiagnosticUtc;
    private FileSystemWatcher settingsWatcher;
    private int settingsReloadRequested = 1;
    private readonly CodexQuotaGoalPlanner codexQuotaGoalPlanner;
    private bool formClosing;
    private IntPtr displayPowerNotificationHandle;
    private IntPtr acDcPowerNotificationHandle;
    private IntPtr batteryPowerNotificationHandle;
    private IntPtr powerSchemeNotificationHandle;
    private IntPtr energySaverNotificationHandle;
    private IntPtr effectivePowerModeNotificationHandle;
    private NativeMethods.EffectivePowerModeCallback effectivePowerModeCallback;
    private string pendingDisplayRecoveryReason = string.Empty;
    private int pendingDisplayRecoveryAttempt;
    private DateTime nextSeelenDockPulseLocal;
    private bool winDWatcherStartFailureLogged;
    private bool pendingPowerResumeRestart;
    private bool seelenUiWasRunningBeforePowerSuspend;
    private string seelenUiExecutablePathBeforePowerSuspend = string.Empty;
    private DateTime lastPowerResumeRestartUtc;
    // Translation-stack keep-alive guard. The check itself runs off the UI thread (a WMI query plus
    // up to three Process.Start calls), so a single-flight flag keeps a slow or hung pass from
    // stacking further passes behind it while it is still running.
    private DateTime lastTranslatorKeepAliveUtc;
    private bool translatorKeepAliveRunning;
    private readonly TranslatorCaptionReader captionReader = new TranslatorCaptionReader();
    private CaptionOverlayForm captionOverlay;
    // Centre widget section (the third module kind, beside the right tiles and the left dock).
    // Created on first need by ApplyCenterClockPresentation and kept for the session.
    private CenterClockWidgetForm centerClock;
    private bool centerClockDisplaySuspended;
    // The caption strip is the one surface whose usefulness is measured in fractions of a second,
    // so it gets the only refresh clock in this host that PerformanceMode does not slow down. It
    // runs only while the translator is actually producing captions; when it is not, the main
    // control tick keeps polling at its own pace, which is all that is needed to notice it come up.
    private readonly System.Windows.Forms.Timer captionTimer = new System.Windows.Forms.Timer();
    // Gates the fast clock across a display suspend. Without it an in-flight poll completing just
    // after the suspend would restart the timer and leave it reading a blanked screen four times a
    // second until resume.
    private bool captionDisplaySuspended;
    // Interlocked, not a plain bool: at four polls a second the UI thread and the pool thread race
    // for this often enough to matter, and losing the race means two overlapping pipe reads.
    private int captionPollRunning;
    private readonly Dictionary<int, string> registeredGlobalHotkeys = new Dictionary<int, string>();
    private readonly Dictionary<string, string> globalHotkeyRegistrationFailures =
        new Dictionary<string, string>(StringComparer.Ordinal);
    private string globalHotkeyConfigurationSignature = string.Empty;
    private bool globalHotkeyConfigurationApplied;
    private bool aiBalanceShareServerEnabled;
    private AiBalanceShareServer aiBalanceShareServer;
    private bool guardControlServerEnabled;
    private GuardControlServer guardControlServer;

    public WidgetForm(PdhSampler sampler, EventWaitHandle stopEvent, WidgetSettings settings, bool useDesktopParent)
    {
        this.sampler = sampler;
        this.stopEvent = stopEvent;
        this.useDesktopParent = useDesktopParent;
        this.savedSettings = settings.Clone();
        this.CurrentSettings = settings.Clone();
        this.codexQuotaGoalPlanner = new CodexQuotaGoalPlanner();
        this.lastBurnInActivityPosition = Cursor.Position;
        this.lastBurnInActivityUtc = DateTime.UtcNow;
        NativeMethods.TryGetLastInputTickCount(out this.lastBurnInInputTick);
        BurnInProtection.SetCurrentVisualLevel(BurnInVisualLevel.Normal);
        this.lastSettingsWriteUtc = GetSettingsWriteUtc();
        this.effectivePowerModeCallback = OnEffectivePowerModeChanged;
        InitializeSettingsWatcher();
        this.cpuHistory = new List<double>();
        this.memoryHistory = new List<double>();
        this.memoryHardwareReservedHistory = new List<double>();
        this.memoryPressureHistory = new List<MemoryPressureHistoryPoint>();
        this.diskWriteHistory = new List<double>();
        this.diskReadHistory = new List<double>();
        this.networkSentHistory = new List<double>();
        this.networkReceivedHistory = new List<double>();
        this.networkHistory = new List<double>();
        this.gpuHistory = new List<double>();
        this.gpuMemoryHistory = new List<double>();
        this.npuHistory = new List<double>();
        this.npuMemoryHistory = new List<double>();
        this.snapshot = new PerfSnapshot();
        this.displayRecoveryTimer = new System.Windows.Forms.Timer();
        this.displayRecoveryTimer.Interval = DisplayRecoveryDelayMs;
        this.displayRecoveryTimer.Tick += OnDisplayRecoveryTimerTick;
        this.seelenDockPulseTimer = new System.Windows.Forms.Timer();
        this.seelenDockPulseTimer.Interval = SeelenDockPulseFallbackIntervalMs;
        this.seelenDockPulseTimer.Tick += OnSeelenDockPulseTimerTick;
        this.winDRecoveryTimer = new System.Windows.Forms.Timer();
        this.winDRecoveryTimer.Interval = WinDRecoveryDelayMs;
        this.winDRecoveryTimer.Tick += OnWinDRecoveryTimerTick;
        this.applicationWindowEventTimer = new System.Windows.Forms.Timer();
        this.applicationWindowEventTimer.Interval = ApplicationWindowEventBatchIntervalMs;
        this.applicationWindowEventTimer.Tick += OnApplicationWindowEventTimerTick;
        this.winDWatcher = new GlobalWinDWatcher();
        this.winDWatcher.CaptureDialEscape = CaptureDialEscape;
        this.winDWatcher.DcaHeld += OnDcaHeld;
        this.winDWatcher.WinDPressed += OnGlobalWinDPressed;

        this.SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint,
            true);

        InitializeLayerScaleFromCurrentDpi();
        ApplyLayerScaleFromSettings(this.CurrentSettings);

        this.FormBorderStyle = FormBorderStyle.None;
        this.ShowInTaskbar = false;
        this.TopMost = false;
        this.StartPosition = FormStartPosition.Manual;
        this.BackColor = DesignTokens.Colors.AppBackground;
        this.Opacity = 1.0;
        this.MinimumSize = new Size(1, 1);
        this.MaximumSize = new Size(1, 1);
        this.Size = new Size(1, 1);
        ApplicationIcon.ApplyTo(this);
        this.ContextMenuStrip = BuildContextMenu();
        BuildNotifyIcon();

        this.timer = new System.Windows.Forms.Timer();
        this.timer.Interval = WidgetSettings.GetWidgetSampleIntervalMs(this.CurrentSettings.PerformanceMode);
        this.timer.Tick += OnTimerTick;
        this.captionTimer.Interval = TranslatorCaptionReader.RefreshIntervalMs;
        this.captionTimer.Tick += OnCaptionTimerTick;
        this.interactionTimer = new System.Windows.Forms.Timer();
        this.interactionTimer.Interval = WidgetSettings.GetInteractionIdlePollingIntervalMs(this.CurrentSettings.PerformanceMode);
        this.interactionTimer.Tick += OnInteractionTimerTick;
        SystemEvents.SessionSwitch += OnSystemSessionSwitch;
    }

    internal void EnableLocalControlServers()
    {
        this.aiBalanceShareServerEnabled = true;
        this.guardControlServerEnabled = true;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        StartChildWindowLifecycle();
    }

    private void StartChildWindowLifecycle()
    {
        // Form.Shown can be queued behind the first message-pump turn. Keep startup idempotent so
        // bounded cold-start tests can invoke the exact production path without pumping timers.
        if (this.childWindowLifecycleStarted || this.formClosing)
        {
            return;
        }

        RegisterStopEventWait();
        Program.LogInfo("Widget shown. Handle=0x" + this.Handle.ToInt64().ToString("X"));
        StartApplicationWindowStateTracking();
        ApplyRuntimeSettings(this.CurrentSettings);
        PositionWidget();

        // The form is now a hidden message-loop, sampling and child-lifecycle host. Attaching its
        // HWND to the desktop would add WS_VISIBLE/SWP_SHOWWINDOW and resurrect the retired panel.
        Program.LogInfo("Main widget host remains hidden; desktop-parent presentation is retired.");

        this.childWindowLifecycleStarted = true;
        System.Diagnostics.Stopwatch childWatch = System.Diagnostics.Stopwatch.StartNew();
        EnsureRadarChildWindows();
        long radarMs = childWatch.ElapsedMilliseconds;
        StartAiBalanceShareServer();
        this.powerThermalForm = new PowerThermalForm(this.CurrentSettings);
        this.powerThermalForm.StartHeadlessDataOwner();
        long powerMs = childWatch.ElapsedMilliseconds;
        // Eighth left-dock board's headless data owner: monitors the external LiveCaptions-Translator
        // app's setting.json/translation_history.db and the three processes involved (never allocates
        // a presentation buffer or shows a window -- see TranslatorControlReader.cs).
        this.translatorControlReader = new TranslatorControlReader(ShowWindowsNotification);
        this.translatorControlReader.StartHeadlessDataOwner();
        long translatorMs = childWatch.ElapsedMilliseconds;
        InitializeSystemDayHistory();
        long systemDayMs = childWatch.ElapsedMilliseconds;
        this.networkMonitorForm = new NetworkMonitorForm(this.CurrentSettings);
        this.networkMonitorForm.StartDockedOwner(this);
        long networkMs = childWatch.ElapsedMilliseconds;
        this.operationForm = new OperationForm(
            this.CurrentSettings,
            delegate { OpenSettings(); },
            delegate { ForceRefreshAllModules(); },
            delegate { RestartCurrentProcess(); },
            ShowWindowsNotification,
            delegate { return ToggleSideSurfacesFromOperationPanel(); },
            delegate { return PulseSeelenDockToFront("operation panel", false, false); },
            delegate { return PromptToggleAiRequestBlockingFromOperationPanel(); },
            delegate(bool enabled) { return SetAiRequestBlockingFromOperationPanel(enabled); },
            delegate(bool enabled) { return SetCodexQuotaPlanFromOperationPanel(enabled); },
            delegate(string propertyName, bool enabled, bool notify) { return SetBooleanSettingFromOperationPanel(propertyName, enabled, notify); },
            PersistGuardStateFromOperationPanel);
        this.operationForm.Owner = this;
        this.operationForm.ApplyRuntimeSettings(this.CurrentSettings);
        Program.LogInfo("Child lifecycle profile. Radar=" + radarMs +
            "ms, PowerThermal=" + (powerMs - radarMs) +
            "ms, Translator=" + (translatorMs - powerMs) +
            "ms, SystemDayHistory=" + (systemDayMs - translatorMs) +
            "ms, NetworkMonitor=" + (networkMs - systemDayMs) +
            "ms, OperationPanel=" + (childWatch.ElapsedMilliseconds - networkMs) +
            "ms, Total=" + childWatch.ElapsedMilliseconds + "ms");
        // Left-dock mutual exclusion: the network panel and the two operation-owned boards live in
        // different forms, so WidgetForm (the coordination owner) ties the two directions together.
        this.operationForm.HideNetworkDockedPanelForOverlay = delegate
        {
            if (this.networkMonitorForm != null && !this.networkMonitorForm.IsDisposed)
            {
                this.networkMonitorForm.HideDockedPanelIfVisible();
            }
        };
        this.networkMonitorForm.CollapseOtherLeftDockOverlays = delegate
        {
            if (this.operationForm != null && !this.operationForm.IsDisposed)
            {
                this.operationForm.HideLeftDockBoardsForPeerOverlay();
            }
        };
        // The guard board's offline auto-sleep reads connectivity from the network window rather
        // than probing on its own, so the two never disagree about whether the link is down.
        this.operationForm.GuardNetworkOnlineProvider = delegate
        {
            if (this.networkMonitorForm == null || this.networkMonitorForm.IsDisposed)
            {
                return null;
            }

            return this.networkMonitorForm.GetGuardOnlineState();
        };
        // The IQ board consumes the existing Codex Radar cache. Keeping this provider read-only
        // prevents a fifth dock surface from starting a second refresh cadence or bypassing Radar's
        // validation/fallback chain.
        this.operationForm.ErrorsSnapshotProvider = this.errorsCollector.GetSnapshot;
        this.operationForm.ErrorsScanRequested = this.errorsCollector.RequestScan;
        this.operationForm.ErrorsCollectionVisibilityChanged = this.errorsCollector.SetVisible;
        // Same contract for the calendar feeds: this hidden host owns the fetch cadence, and the
        // board only ever receives an already-published clone.
        this.operationForm.CalendarSnapshotProvider = this.calendarCollector.GetSnapshot;
        this.operationForm.CalendarRefreshRequested = this.calendarCollector.RequestRefresh;
        this.operationForm.CalendarCollectionVisibilityChanged = this.calendarCollector.SetVisible;
        this.operationForm.CalendarSettingsWriter = PersistBoardPreference;
        this.operationForm.WslGitSource = this.wslGitCollector;
        this.operationForm.ConfigureWslGit = delegate
        {
            OpenSettings();
            var form = this.settingsForm as Win11SettingsForm;
            if (form != null) form.FocusWslRepositories();
        };
        this.operationForm.SelectWslRepository = delegate(int number)
        {
            // Only switch among saved paths. Never commit an unrelated settings preview.
            if (this.savedSettings == null || this.savedSettings.WslGitRepositories != this.CurrentSettings.WslGitRepositories)
                return false;
            return PersistBoardPreference(s => s.WslGitRepositoryNumber = number);
        };
        this.operationForm.CodexIqSnapshotProvider = delegate
        {
            if (this.codexRadarForm == null || this.codexRadarForm.IsDisposed)
            {
                return CodexIqBoardSnapshot.CreateEmpty();
            }

            return this.codexRadarForm.BuildCodexIqBoardSnapshot();
        };
        // The sixth dock board reuses the same headless Radar owner. Its seven-day history store is
        // loaded and updated by the owner; expanding the board performs only this cache projection.
        this.operationForm.ResetSpeedSnapshotProvider = delegate
        {
            if (this.codexRadarForm == null || this.codexRadarForm.IsDisposed)
            {
                return ResetSpeedBoardSnapshot.CreateEmpty();
            }

            return this.codexRadarForm.BuildResetSpeedBoardSnapshot();
        };
        // Account switching rewrites the Codex CLI's auth.json, so it stays with the headless data
        // owner: the board only forwards the user's explicit click and renders the returned message.
        this.operationForm.CodexAccountSwitchHandler = delegate(string accountKey)
        {
            if (this.codexRadarForm == null || this.codexRadarForm.IsDisposed)
            {
                return CodexAccountSwitchResult.CreateFailure("Codex 数据源未运行。");
            }

            string message;
            bool switched = this.codexRadarForm.TrySwitchCodexAccount(accountKey, out message);
            return switched
                ? CodexAccountSwitchResult.CreateSuccess(message)
                : CodexAccountSwitchResult.CreateFailure(message);
        };
        // The seventh board reads only the in-memory projection. Minute samples and suspend/resume
        // markers are owned by this hidden host and persisted independently of board visibility.
        this.operationForm.SystemDaySnapshotProvider = delegate(SystemDayRange range)
        {
            return BuildSystemDayBoardSnapshot(range);
        };
        // The eighth board's own headless owner (constructed above, alongside PowerThermalForm).
        // Unlike the snapshot providers above this hands over the reader itself, not a projection:
        // CaptionsBoardForm needs both read (GetSnapshot) and write (TryApplySettingChange /
        // TryToggleTranslatorRunning) access through the same instance.
        this.operationForm.TranslatorControlReaderProvider = delegate
        {
            return this.translatorControlReader;
        };
        // The caption strip's reader (which owns the article) and the strip itself. The strip is
        // created on demand here rather than only by MaintainCaptionOverlay: pressing 编辑 on the board
        // has to produce something to drag even before the translator has said anything.
        this.operationForm.TranslatorCaptionReaderProvider = delegate
        {
            return this.captionReader;
        };
        this.operationForm.CaptionOverlayProvider = delegate
        {
            return EnsureCaptionOverlaySurface();
        };
        this.operationForm.CaptionTranslationStarted = OnCaptionTranslationStarted;
        // ApplyRuntimeSettings runs before childWindowLifecycleStarted so the hidden host can
        // establish its own HWND safely. Build the canonical tile set only after every data owner
        // and board provider is connected; otherwise a cold start has no later creation path.
        ApplyMetricTilePresentation();
        ApplyCenterClockPresentation();
        // 入场必须在磁贴与中央时钟都已定位之后起步：此时它们已定位、已渲染，
        // 动画只需要改呈现落点与 alpha，不会再触发内容重绘。
        StartStartupIntro();
    }

    // 入场期间这条线程必须让出来。主采样定时器一旦启动，它每一拍都要采样并重绘全部表面，
    // 16ms 的入场帧根本抢不到，动画会被饿死在起始帧上。这几步因此推迟到入场收尾后执行；
    // 反正 PDH 计数器要到几秒后才就绪，首次采样早跑也只是拿到空快照。
    private void CompleteStartupAfterIntro()
    {
        if (this.startupCompleted || this.formClosing || this.IsDisposed)
        {
            return;
        }

        this.startupCompleted = true;
        StartGuardControlServer();
        this.timer.Start();
        UpdateSeelenDockPulseTimer();
        UpdateWinDRecoveryWatcher();
    }

    private void StartApplicationWindowStateTracking()
    {
        if (this.applicationWindowStateTracker != null || !this.IsHandleCreated)
        {
            return;
        }

        this.applicationWindowStateTracker =
            new ApplicationWindowStateTracker(
                this.Handle,
                OnApplicationWindowStateEvent,
                RequiresApplicationWindowObjectEvents(this.CurrentSettings));
    }

    private void StopApplicationWindowStateTracking()
    {
        this.applicationWindowEventTimer.Stop();
        ApplicationWindowStateTracker tracker = this.applicationWindowStateTracker;
        this.applicationWindowStateTracker = null;
        if (tracker != null)
        {
            tracker.ClearPendingWindowEvents();
            tracker.Dispose();
        }
    }

    private void RegisterStopEventWait()
    {
        if (this.stopEventRegistration != null || this.stopEvent == null || !this.IsHandleCreated)
        {
            return;
        }

        this.stopEventTargetHandle = this.Handle;
        try
        {
            // The named stop event must not depend on WM_TIMER: Windows only synthesizes timer
            // messages while the queue is idle, so a message storm could previously block exit.
            this.stopEventRegistration = ThreadPool.RegisterWaitForSingleObject(
                this.stopEvent,
                OnStopEventSignaled,
                null,
                Timeout.Infinite,
                true);
        }
        catch (Exception ex)
        {
            Program.LogException(ex);
        }
    }

    private void OnStopEventSignaled(object state, bool timedOut)
    {
        if (!timedOut && this.stopEventTargetHandle != IntPtr.Zero)
        {
            Program.LogInfo("Runtime stop event received.");
            Logger.Flush();
            NativeMethods.RequestCloseWindow(this.stopEventTargetHandle);
        }
    }

    private void UnregisterStopEventWait()
    {
        RegisteredWaitHandle registration = this.stopEventRegistration;
        this.stopEventRegistration = null;
        this.stopEventTargetHandle = IntPtr.Zero;
        if (registration == null)
        {
            return;
        }

        try
        {
            registration.Unregister(null);
        }
        catch
        {
        }
    }

    private void OnApplicationWindowStateEvent(uint eventId, IntPtr windowHandle)
    {
        if (this.formClosing || this.IsDisposed || !this.IsHandleCreated)
        {
            return;
        }

        ApplicationWindowStateTracker tracker = this.applicationWindowStateTracker;
        if (tracker == null)
        {
            return;
        }

        int pendingCount;
        ApplicationWindowStateTracker.WindowEventQueueResult result = tracker.QueueWindowEvent(
            eventId,
            windowHandle,
            ApplicationWindowEventQueueLimit,
            out pendingCount);
        bool ignored = result == ApplicationWindowStateTracker.WindowEventQueueResult.Ignored;
        UiHangWatchdog.RecordWindowEventQueued(
            pendingCount,
            result == ApplicationWindowStateTracker.WindowEventQueueResult.Coalesced,
            ignored,
            result == ApplicationWindowStateTracker.WindowEventQueueResult.Overflowed);
        if (!ignored)
        {
            ScheduleApplicationWindowEventDrain();
        }
    }

    private void ProcessApplicationWindowStateEvent(uint eventId, IntPtr windowHandle)
    {
        if (this.applicationWindowStateTracker == null)
        {
            return;
        }

        this.applicationWindowStateTracker.ProcessWindowEvent(eventId, windowHandle);
    }

    private void ScheduleApplicationWindowEventDrain()
    {
        if (!this.InvokeRequired)
        {
            if (!this.applicationWindowEventTimer.Enabled)
            {
                this.applicationWindowEventTimer.Start();
            }

            return;
        }

        if (Interlocked.CompareExchange(ref this.applicationWindowEventTimerStartPosted, 1, 0) != 0)
        {
            return;
        }

        try
        {
            this.BeginInvoke((MethodInvoker)delegate
            {
                Interlocked.Exchange(ref this.applicationWindowEventTimerStartPosted, 0);
                if (!this.formClosing && !this.applicationWindowEventTimer.Enabled)
                {
                    this.applicationWindowEventTimer.Start();
                }
            });
        }
        catch (InvalidOperationException)
        {
            Interlocked.Exchange(ref this.applicationWindowEventTimerStartPosted, 0);
        }
    }

    private void OnApplicationWindowEventTimerTick(object sender, EventArgs e)
    {
        this.applicationWindowEventTimer.Stop();
        ApplicationWindowStateTracker tracker = this.applicationWindowStateTracker;
        if (this.formClosing || tracker == null)
        {
            return;
        }

        ApplicationWindowStateTracker.PendingWindowEventBatch batch =
            tracker.DrainPendingWindowEvents(ApplicationWindowEventBatchLimit);
        bool detailedTracking = tracker.ObjectEventsEnabled;
        int processedCount = 0;

        if (detailedTracking && batch.FullRefresh)
        {
            tracker.RefreshAll();
        }
        else if (detailedTracking)
        {
            for (int i = 0; i < batch.Events.Count; i++)
            {
                ApplicationWindowStateTracker.PendingWindowEvent pending = batch.Events[i];
                ProcessApplicationWindowStateEvent(pending.EventId, pending.WindowHandle);
                processedCount++;
            }
        }

        if (detailedTracking && batch.HasForegroundEvent)
        {
            ProcessApplicationWindowStateEvent(
                NativeMethods.EVENT_SYSTEM_FOREGROUND,
                batch.ForegroundWindowHandle);
            processedCount++;
        }

        if (detailedTracking && (batch.FullRefresh || processedCount > 0))
        {
            UpdateVisibilityForMode();
        }

        if (batch.HasForegroundEvent)
        {
            // The desktop-layer clock follows the shell: placed directly above a raised desktop,
            // sent back to the bottom for any other foreground window. It never joins the
            // topmost band, so the restack below does not touch it.
            NotifyCenterClockForegroundChanged(batch.ForegroundWindowHandle);
        }

        if (batch.HasForegroundEvent &&
            !this.globalLayoutEditActive &&
            this.CurrentSettings != null &&
            this.CurrentSettings.VisibilityMode == WidgetVisibilityMode.AlwaysVisible)
        {
            RestoreApplicationTopMostPriority();
        }

        UiHangWatchdog.RecordWindowEventBatchProcessed(
            batch.RemainingCount,
            processedCount,
            batch.FullRefresh);
        if (batch.RemainingCount > 0)
        {
            this.applicationWindowEventTimer.Start();
        }
    }

    private void UpdateApplicationWindowEventTrackingPolicy()
    {
        ApplicationWindowStateTracker tracker = this.applicationWindowStateTracker;
        if (tracker != null)
        {
            tracker.SetObjectEventsEnabled(RequiresApplicationWindowObjectEvents(this.CurrentSettings));
        }
    }

    private static bool RequiresApplicationWindowObjectEvents(WidgetSettings settings)
    {
        if (settings == null)
        {
            return false;
        }

        return settings.VisibilityMode == WidgetVisibilityMode.HideWhenFullscreen ||
            settings.VisibilityMode == WidgetVisibilityMode.HideWhenMaximized ||
            settings.VisibilityMode == WidgetVisibilityMode.HideWhenOverlapped;
    }

    private void RefreshApplicationWindowState()
    {
        ApplicationWindowStateTracker tracker = this.applicationWindowStateTracker;
        if (tracker != null && tracker.ObjectEventsEnabled)
        {
            // AlwaysVisible only consumes foreground events for topmost restoration. A full
            // cross-process enumeration is useful only when a geometry-based policy is active.
            tracker.RefreshAll();
        }
    }

    private void EnsureRadarChildWindows()
    {
        if (!this.childWindowLifecycleStarted || this.formClosing || this.CurrentSettings == null)
        {
            return;
        }

        EnsureCodexRadarWindow();
    }

    private void EnsureCodexRadarWindow()
    {
        if (this.codexRadarForm != null && !this.codexRadarForm.IsDisposed)
        {
            return;
        }

        this.codexRadarForm = new CodexRadarForm(this.CurrentSettings, ShowWindowsNotification);
        this.codexRadarForm.StartHeadlessDataOwner();

        Program.LogInfo("Codex/Claude Radar headless data owner started.");
    }

    private void CloseCodexRadarWindow()
    {
        if (this.codexRadarForm == null)
        {
            return;
        }

        CodexRadarForm form = this.codexRadarForm;
        this.codexRadarForm = null;
        if (!form.IsDisposed)
        {
            form.StopHeadlessDataOwner();
            form.Dispose();
        }

        Program.LogInfo("Codex/Claude Radar headless data owner stopped.");
    }

    private void StartAiBalanceShareServer()
    {
        if (!this.aiBalanceShareServerEnabled || this.aiBalanceShareServer != null)
        {
            return;
        }

        this.aiBalanceShareServer = new AiBalanceShareServer(
            AiBalanceShareProtocol.CurrentUserPipeName,
            BuildAiBalanceShareSnapshot);
        this.aiBalanceShareServer.Start();
        Program.LogInfo("AI balance share pipe started.");
    }

    private void StopAiBalanceShareServer()
    {
        AiBalanceShareServer server = this.aiBalanceShareServer;
        this.aiBalanceShareServer = null;
        if (server == null)
        {
            return;
        }

        server.Dispose();
        Program.LogInfo("AI balance share pipe stopped.");
    }

    private AiBalanceShareSnapshot BuildAiBalanceShareSnapshot()
    {
        RadarTileSnapshot codex = RadarTileSnapshot.CreateEmpty(CodexRadarSoftwareMode.Codex);
        RadarTileSnapshot claude = RadarTileSnapshot.CreateEmpty(CodexRadarSoftwareMode.Claude);
        CodexRadarForm owner = this.codexRadarForm;
        if (owner != null && !owner.IsDisposed)
        {
            codex = owner.BuildRadarTileSnapshot(CodexRadarSoftwareMode.Codex);
            claude = owner.BuildRadarTileSnapshot(CodexRadarSoftwareMode.Claude);
        }

        return new AiBalanceShareSnapshot
        {
            GeneratedAtUtc = DateTime.UtcNow,
            Codex = codex,
            Claude = claude,
            DeepSeek = DeepSeekBalanceMonitor.GetSnapshot(),
            Antigravity = AntigravityQuotaMonitor.GetSnapshot()
        };
    }

    private void StartGuardControlServer()
    {
        if (!this.guardControlServerEnabled || this.guardControlServer != null)
        {
            return;
        }

        // The pipe worker only transports validated messages. All GUARD mutations are marshalled
        // back to this long-lived UI thread because SetThreadExecutionState is thread-affine.
        this.guardControlServer = new GuardControlServer(
            GuardControlProtocol.CurrentUserPipeName,
            HandleGuardControlRequest);
        this.guardControlServer.Start();
        Program.LogInfo("GUARD control pipe started.");
    }

    private void StopGuardControlServer()
    {
        GuardControlServer server = this.guardControlServer;
        this.guardControlServer = null;
        if (server == null)
        {
            return;
        }

        server.Dispose();
        Program.LogInfo("GUARD control pipe stopped.");
    }

    private GuardControlResponse HandleGuardControlRequest(GuardControlRequest request)
    {
        if (this.formClosing || this.IsDisposed)
        {
            return GuardControlProtocol.Error("HOST_SHUTTING_DOWN", "The GUARD host is shutting down.");
        }

        if (!this.InvokeRequired)
        {
            return ExecuteGuardControlOnUiThread(request);
        }

        TaskCompletionSource<GuardControlResponse> completion =
            new TaskCompletionSource<GuardControlResponse>();
        try
        {
            this.BeginInvoke(new MethodInvoker(delegate
            {
                completion.TrySetResult(ExecuteGuardControlOnUiThread(request));
            }));
        }
        catch (Exception ex)
        {
            Program.LogException(ex);
            return GuardControlProtocol.Error("UI_DISPATCH_FAILED", "The GUARD host could not dispatch the command.");
        }

        if (!completion.Task.Wait(5000))
        {
            return GuardControlProtocol.Error("UI_TIMEOUT", "The GUARD host did not process the command in time.");
        }

        return completion.Task.Result;
    }

    private GuardControlResponse ExecuteGuardControlOnUiThread(GuardControlRequest request)
    {
        try
        {
            OperationForm owner = this.operationForm;
            if (this.formClosing || owner == null || owner.IsDisposed)
            {
                return GuardControlProtocol.Error("HOST_NOT_READY", "The GUARD runtime is not ready.");
            }

            return owner.ExecuteGuardControl(request);
        }
        catch (Exception ex)
        {
            Program.LogException(ex);
            return GuardControlProtocol.Error("EXECUTION_FAILED", "The GUARD command could not be applied.");
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (this.displayPowerNotificationHandle == IntPtr.Zero)
        {
            this.displayPowerNotificationHandle = NativeMethods.RegisterConsoleDisplayStateNotification(this.Handle);
        }

        if (this.acDcPowerNotificationHandle == IntPtr.Zero)
        {
            this.acDcPowerNotificationHandle = NativeMethods.RegisterPowerSettingNotificationForWindow(
                this.Handle,
                NativeMethods.GUID_ACDC_POWER_SOURCE);
        }

        if (this.batteryPowerNotificationHandle == IntPtr.Zero)
        {
            this.batteryPowerNotificationHandle = NativeMethods.RegisterPowerSettingNotificationForWindow(
                this.Handle,
                NativeMethods.GUID_BATTERY_PERCENTAGE_REMAINING);
        }

        if (this.powerSchemeNotificationHandle == IntPtr.Zero)
        {
            this.powerSchemeNotificationHandle = NativeMethods.RegisterPowerSettingNotificationForWindow(
                this.Handle,
                NativeMethods.GUID_POWERSCHEME_PERSONALITY);
        }

        if (this.energySaverNotificationHandle == IntPtr.Zero)
        {
            this.energySaverNotificationHandle = NativeMethods.RegisterPowerSettingNotificationForWindow(
                this.Handle,
                NativeMethods.GUID_POWER_SAVING_STATUS);
        }

        if (this.effectivePowerModeNotificationHandle == IntPtr.Zero)
        {
            NativeMethods.TryRegisterEffectivePowerModeNotification(
                this.effectivePowerModeCallback,
                out this.effectivePowerModeNotificationHandle);
        }

        ApplyGlobalHotkeyConfiguration();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        UnregisterAllGlobalHotkeys();
        this.globalHotkeyConfigurationApplied = false;
        this.globalHotkeyConfigurationSignature = string.Empty;

        if (this.displayPowerNotificationHandle != IntPtr.Zero)
        {
            NativeMethods.UnregisterPowerNotification(this.displayPowerNotificationHandle);
            this.displayPowerNotificationHandle = IntPtr.Zero;
        }

        NativeMethods.UnregisterPowerNotification(this.acDcPowerNotificationHandle);
        NativeMethods.UnregisterPowerNotification(this.batteryPowerNotificationHandle);
        NativeMethods.UnregisterPowerNotification(this.powerSchemeNotificationHandle);
        NativeMethods.UnregisterPowerNotification(this.energySaverNotificationHandle);
        NativeMethods.UnregisterEffectivePowerModeNotification(this.effectivePowerModeNotificationHandle);
        this.acDcPowerNotificationHandle = IntPtr.Zero;
        this.batteryPowerNotificationHandle = IntPtr.Zero;
        this.powerSchemeNotificationHandle = IntPtr.Zero;
        this.energySaverNotificationHandle = IntPtr.Zero;
        this.effectivePowerModeNotificationHandle = IntPtr.Zero;

        base.OnHandleDestroyed(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        // Record before disposing readers: cleanup failure must not erase the close reason.
        Program.LogInfo("Runtime host closing. Reason=" + e.CloseReason.ToString());
        Logger.Flush();
        this.formClosing = true;
        StopGuardControlServer();
        StopAiBalanceShareServer();
        BurnInProtection.SetCurrentVisualLevel(BurnInVisualLevel.Normal);
        this.childWindowLifecycleStarted = false;
        UnregisterStopEventWait();
        SystemEvents.SessionSwitch -= OnSystemSessionSwitch;
        this.applicationWindowEventTimer.Stop();
        this.applicationWindowEventTimer.Tick -= OnApplicationWindowEventTimerTick;
        this.applicationWindowEventTimer.Dispose();
        this.displayRecoveryTimer.Stop();
        this.displayRecoveryTimer.Tick -= OnDisplayRecoveryTimerTick;
        this.displayRecoveryTimer.Dispose();
        this.seelenDockPulseTimer.Stop();
        this.seelenDockPulseTimer.Tick -= OnSeelenDockPulseTimerTick;
        this.seelenDockPulseTimer.Dispose();
        this.winDRecoveryTimer.Stop();
        this.winDRecoveryTimer.Tick -= OnWinDRecoveryTimerTick;
        this.winDRecoveryTimer.Dispose();
        this.winDWatcher.DcaHeld -= OnDcaHeld;
        this.winDWatcher.WinDPressed -= OnGlobalWinDPressed;
        this.winDWatcher.Dispose();
        this.timer.Stop();
        this.timer.Tick -= OnTimerTick;
        this.captionTimer.Stop();
        this.captionTimer.Tick -= OnCaptionTimerTick;
        this.captionTimer.Dispose();
        this.timer.Dispose();
        this.interactionTimer.Stop();
        this.interactionTimer.Tick -= OnInteractionTimerTick;
        this.interactionTimer.Dispose();
        StopApplicationWindowStateTracking();
        DisposeSettingsWatcher();
        if (this.settingsForm != null)
        {
            ISettingsWindow settingsWindow = this.settingsForm as ISettingsWindow;
            if (settingsWindow != null)
            {
                settingsWindow.OwnerFormClosing = true;
            }

            this.settingsForm.Close();
            this.settingsForm = null;
        }

        if (this.aiQuickMenuForm != null)
        {
            this.aiQuickMenuForm.Close();
            this.aiQuickMenuForm = null;
        }

        CloseChinaEgressWarningForm();

        if (this.codexRadarForm != null)
        {
            this.codexRadarForm.StopHeadlessDataOwner();
            this.codexRadarForm.Dispose();
            this.codexRadarForm = null;
        }

        if (this.powerThermalForm != null)
        {
            this.powerThermalForm.StopHeadlessDataOwner();
            this.powerThermalForm.Dispose();
            this.powerThermalForm = null;
        }

        if (this.translatorControlReader != null)
        {
            this.translatorControlReader.StopHeadlessDataOwner();
            this.translatorControlReader.Dispose();
            this.translatorControlReader = null;
        }

        this.errorsCollector.Dispose();
        this.wslGitCollector.Dispose();
        this.calendarCollector.Dispose();
        DisposeSystemDayHistory();

        if (this.networkMonitorForm != null)
        {
            this.networkMonitorForm.Close();
            this.networkMonitorForm = null;
        }

        if (this.operationForm != null)
        {
            this.operationForm.CloseFromHost();
            this.operationForm = null;
        }

        CloseMetricTileWindows();
        CloseCenterClock();

        if (this.notifyIcon != null)
        {
            this.notifyIcon.Visible = false;
            this.notifyIcon.Dispose();
            this.notifyIcon = null;
        }

        if (this.notifyIconImage != null)
        {
            this.notifyIconImage.Dispose();
            this.notifyIconImage = null;
        }

        DisposeRenderBuffer();
        base.OnFormClosed(e);
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        // The root form is a hidden lifetime/data host. Retained surfaces own their own geometry
        // and rendering, so a host resize must not allocate a layered buffer or window region.
        DisposeRenderBuffer();
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_DISPLAYCHANGE = 0x007E;
        const int WM_SETTINGCHANGE = 0x001A;

        if (m.Msg == NativeMethods.WM_HOTKEY)
        {
            HandleGlobalHotkey(m.WParam.ToInt32());
            m.Result = IntPtr.Zero;
            return;
        }

        base.WndProc(ref m);

        if (m.Msg == NativeMethods.WM_POWERBROADCAST)
        {
            HandlePowerBroadcast(m.WParam, m.LParam);
        }

        if (m.Msg == WM_DISPLAYCHANGE || m.Msg == WM_SETTINGCHANGE)
        {
            ApplyDisplayLayoutForCurrentWorkArea();
            PositionWidget();
            ScheduleDisplayRecovery(m.Msg == WM_DISPLAYCHANGE ? "display change" : "settings change");
        }
    }

    private void HandlePowerBroadcast(IntPtr eventTypePtr, IntPtr dataPtr)
    {
        int eventType = eventTypePtr.ToInt32();
        if (eventType == NativeMethods.PBT_APMSUSPEND)
        {
            RecordSystemDaySuspend();
            this.displayRecoveryTimer.Stop();
            this.pendingDisplayRecoveryAttempt = 0;
            CapturePowerResumeRestartState();
            PrepareForDisplayInactive("power suspend");
            return;
        }

        if (IsPowerResumeEventType(eventType))
        {
            this.errorsCollector.Resume();
            this.calendarCollector.Resume();
            RecordSystemDayResume();
            if (this.operationForm != null && !this.operationForm.IsDisposed)
            {
                this.operationForm.NotifyGuardBoardSystemResume();
            }

            this.pendingPowerResumeRestart = this.CurrentSettings.PowerResumeRestartEnabled;
            ScheduleDisplayRecovery("power resume 0x" + eventType.ToString("X"));
            return;
        }

        if (eventType != NativeMethods.PBT_POWERSETTINGCHANGE || dataPtr == IntPtr.Zero)
        {
            return;
        }

        NativeMethods.POWERBROADCAST_SETTING setting =
            (NativeMethods.POWERBROADCAST_SETTING)Marshal.PtrToStructure(
                dataPtr,
                typeof(NativeMethods.POWERBROADCAST_SETTING));
        if (setting.PowerSetting == NativeMethods.GUID_ACDC_POWER_SOURCE ||
            setting.PowerSetting == NativeMethods.GUID_BATTERY_PERCENTAGE_REMAINING ||
            setting.PowerSetting == NativeMethods.GUID_POWERSCHEME_PERSONALITY ||
            setting.PowerSetting == NativeMethods.GUID_POWER_SAVING_STATUS)
        {
            RefreshAutomaticPerformanceMode("power setting change");
            return;
        }

        if (setting.PowerSetting != NativeMethods.GUID_CONSOLE_DISPLAY_STATE)
        {
            return;
        }

        if (setting.Data == 1)
        {
            ScheduleDisplayRecovery("display powered on");
            return;
        }

        PrepareForDisplayInactive("display powered off");
    }

    private void OnEffectivePowerModeChanged(int mode, IntPtr context)
    {
        try
        {
            WidgetSettings.InvalidateEffectivePerformanceModeCache();
            RefreshAutomaticPerformanceModeFromAnyThread("effective power mode");
        }
        catch (Exception ex)
        {
            // Exceptions escaping a native callback are process-fatal (0xc000041d).
            try { Program.LogException(ex); }
            catch { }
        }
    }

    private void RefreshAutomaticPerformanceModeFromAnyThread(string reason)
    {
        if (this.formClosing || this.IsDisposed || !this.IsHandleCreated)
        {
            return;
        }

        if (this.InvokeRequired)
        {
            try
            {
                this.BeginInvoke((MethodInvoker)delegate
                {
                    RefreshAutomaticPerformanceMode(reason);
                });
            }
            catch (InvalidOperationException)
            {
            }

            return;
        }

        RefreshAutomaticPerformanceMode(reason);
    }

    private void RefreshAutomaticPerformanceMode(string reason)
    {
        WidgetSettings.InvalidateEffectivePerformanceModeCache();
        if (this.CurrentSettings.PerformanceMode != WidgetPerformanceMode.WindowsPowerMode)
        {
            return;
        }

        Program.LogInfo("Automatic performance mode refresh. Reason=" + reason);
        ApplyRuntimeSettings(this.CurrentSettings);
    }

    private void OnSystemSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason != SessionSwitchReason.SessionUnlock || this.formClosing || this.IsDisposed)
        {
            return;
        }

        if (this.InvokeRequired)
        {
            try
            {
                this.BeginInvoke((MethodInvoker)delegate
                {
                    ScheduleDisplayRecovery("session unlock");
                });
            }
            catch (InvalidOperationException)
            {
            }

            return;
        }

        ScheduleDisplayRecovery("session unlock");
    }

    private void ScheduleDisplayRecovery(string reason)
    {
        if (this.formClosing || this.IsDisposed || !this.IsHandleCreated)
        {
            return;
        }

        this.pendingDisplayRecoveryReason = reason ?? string.Empty;
        this.pendingDisplayRecoveryAttempt = 0;
        this.displayRecoveryTimer.Interval = DisplayRecoveryDelayMs;
        this.displayRecoveryTimer.Stop();
        this.displayRecoveryTimer.Start();
    }

    private void OnDisplayRecoveryTimerTick(object sender, EventArgs e)
    {
        this.displayRecoveryTimer.Stop();
        this.pendingDisplayRecoveryAttempt++;
        int attempt = this.pendingDisplayRecoveryAttempt;
        RecoverAfterDisplayResume(attempt);

        if (!this.formClosing &&
            !this.IsDisposed &&
            this.IsHandleCreated &&
            attempt < DisplayRecoveryMaxAttempts)
        {
            this.displayRecoveryTimer.Interval = DisplayRecoveryRetryDelayMs;
            this.displayRecoveryTimer.Start();
            return;
        }

        Program.LogInfo(
            "Display recovery completed. Reason=" +
            this.pendingDisplayRecoveryReason +
            ", Attempts=" +
            attempt.ToString(CultureInfo.InvariantCulture));
        if (!this.pendingPowerResumeRestart &&
            ShouldPulseSeelenDockAfterDisplayRecovery(this.pendingDisplayRecoveryReason))
        {
            PulseSeelenDockToFront("display recovery: " + this.pendingDisplayRecoveryReason, false, true);
        }

        RestartApplicationAfterPowerResumeIfNeeded(this.pendingDisplayRecoveryReason);

        this.pendingDisplayRecoveryReason = string.Empty;
        this.pendingDisplayRecoveryAttempt = 0;
    }

    internal static bool IsPowerResumeEventType(int eventType)
    {
        return eventType == NativeMethods.PBT_APMRESUMEAUTOMATIC ||
            eventType == NativeMethods.PBT_APMRESUMESUSPEND ||
            eventType == NativeMethods.PBT_APMRESUMECRITICAL;
    }

    private void RecoverAfterDisplayResume(int attempt)
    {
        if (this.formClosing || this.IsDisposed || !this.IsHandleCreated)
        {
            return;
        }

        UpdateVisibilityForMode();
        ApplyClickThroughStyle();
        ApplyDisplayLayoutForCurrentWorkArea();
        PositionWidget();
        ResetDisplayRenderResources();

        if (this.codexRadarForm != null && !this.codexRadarForm.IsDisposed)
        {
            this.codexRadarForm.RecoverAfterDisplayResume();
        }

        if (this.powerThermalForm != null && !this.powerThermalForm.IsDisposed)
        {
            this.powerThermalForm.RecoverAfterDisplayResume();
        }

        if (this.networkMonitorForm != null && !this.networkMonitorForm.IsDisposed)
        {
            this.networkMonitorForm.RecoverAfterDisplayResume();
        }

        if (this.operationForm != null && !this.operationForm.IsDisposed)
        {
            this.operationForm.RecoverAfterDisplayResume();
        }

        RecoverMetricTilesAfterDisplayResume();
        // The strip was missing from this pass entirely: PrepareForDisplaySuspend suspended it and
        // nothing ever cleared that, so after one display sleep the caption strip stayed dark for
        // the rest of the process lifetime (UpdateSnapshot returns early while suspended).
        this.captionDisplaySuspended = false;
        if (this.captionOverlay != null && !this.captionOverlay.IsDisposed)
        {
            this.captionOverlay.SetDisplaySuspended(false);
        }

        PresentCaptionSnapshot();
        // Same trap as the caption strip above: a surface suspended for display sleep stays dark
        // forever unless this pass clears it. Resuming also re-aims the clock's timer, which has
        // been pointing at a boundary from before the sleep.
        SetCenterClockDisplaySuspended(false);

        Program.LogInfo(
            "Display recovery pass completed. Reason=" +
            this.pendingDisplayRecoveryReason +
            ", Attempt=" +
            attempt.ToString(CultureInfo.InvariantCulture) +
            "/" +
            DisplayRecoveryMaxAttempts.ToString(CultureInfo.InvariantCulture));
    }

    private void PrepareForDisplayInactive(string reason)
    {
        this.winDWatcher.ResetGestures();
        ResetBurnInProtectionActivity(DateTime.UtcNow);
        ResetDisplayRenderResources();

        if (this.codexRadarForm != null && !this.codexRadarForm.IsDisposed)
        {
            this.codexRadarForm.PrepareForDisplaySuspend();
        }

        if (this.powerThermalForm != null && !this.powerThermalForm.IsDisposed)
        {
            this.powerThermalForm.PrepareForDisplaySuspend();
        }

        if (this.networkMonitorForm != null && !this.networkMonitorForm.IsDisposed)
        {
            this.networkMonitorForm.PrepareForDisplaySuspend();
        }

        SetMetricTileDisplaySuspended(true);
        // Nothing can read the strip with the display off, so stop paying for the pipe reads too.
        this.captionDisplaySuspended = true;
        this.captionTimer.Stop();
        if (this.captionOverlay != null && !this.captionOverlay.IsDisposed)
        {
            this.captionOverlay.SetDisplaySuspended(true);
        }

        // Nobody can read a clock on a dark panel: stop its one-second timer for the duration.
        SetCenterClockDisplaySuspended(true);


        if (this.operationForm != null && !this.operationForm.IsDisposed)
        {
            this.operationForm.PrepareForDisplaySuspend();
        }

        Program.LogInfo("Display resources released. Reason=" + reason);
    }

    private void CapturePowerResumeRestartState()
    {
        this.seelenUiWasRunningBeforePowerSuspend = false;
        this.seelenUiExecutablePathBeforePowerSuspend = string.Empty;
        this.pendingPowerResumeRestart = false;
        if (this.CurrentSettings == null || !this.CurrentSettings.PowerResumeRestartEnabled)
        {
            return;
        }

        string exePath;
        this.seelenUiWasRunningBeforePowerSuspend =
            OperationForm.TryCaptureRunningSeelenUiExecutablePath(out exePath);
        this.seelenUiExecutablePathBeforePowerSuspend = exePath ?? string.Empty;
        Program.LogInfo(
            "Power resume restart state captured. SeelenWasRunning=" +
            this.seelenUiWasRunningBeforePowerSuspend.ToString() +
            ", SeelenPathKnown=" +
            (!string.IsNullOrEmpty(this.seelenUiExecutablePathBeforePowerSuspend)).ToString());
    }

    private void RestartApplicationAfterPowerResumeIfNeeded(string reason)
    {
        if (!this.pendingPowerResumeRestart)
        {
            return;
        }

        this.pendingPowerResumeRestart = false;
        if (this.formClosing || this.IsDisposed || !this.CurrentSettings.PowerResumeRestartEnabled)
        {
            Program.LogInfo("Power resume application restart skipped because setting is disabled or form is closing.");
            return;
        }

        DateTime nowUtc = DateTime.UtcNow;
        if (this.lastPowerResumeRestartUtc != DateTime.MinValue &&
            (nowUtc - this.lastPowerResumeRestartUtc).TotalSeconds < PowerResumeRestartGuardSeconds)
        {
            Program.LogInfo("Power resume application restart skipped by duplicate guard. Reason=" + reason);
            return;
        }

        this.lastPowerResumeRestartUtc = nowUtc;
        OperationForm.RestartSeelenUiForApplicationRestart(
            "power resume: " + reason,
            this.seelenUiExecutablePathBeforePowerSuspend,
            this.seelenUiWasRunningBeforePowerSuspend);
        Program.LogInfo("Application restart requested after power resume. Reason=" + reason);
        Program.RestartApplication(this.useDesktopParent);
        this.Close();
    }

    private static bool ShouldPulseSeelenDockAfterDisplayRecovery(string reason)
    {
        if (string.IsNullOrEmpty(reason))
        {
            return false;
        }

        return reason.IndexOf("display", StringComparison.OrdinalIgnoreCase) >= 0 ||
            reason.IndexOf("power resume", StringComparison.OrdinalIgnoreCase) >= 0 ||
            reason.IndexOf("session unlock", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private void UpdateSeelenDockPulseTimer()
    {
        if (this.formClosing || this.IsDisposed)
        {
            return;
        }

        if (!this.CurrentSettings.SeelenDockForegroundPulseEnabled)
        {
            this.seelenDockPulseTimer.Stop();
            this.nextSeelenDockPulseLocal = DateTime.MinValue;
            return;
        }

        ScheduleNextSeelenDockPulse(DateTime.Now);
    }

    private void ScheduleNextSeelenDockPulse(DateTime nowLocal)
    {
        DateTime nextLocal = GetNextSeelenDockPulseLocalTime(nowLocal);
        this.nextSeelenDockPulseLocal = nextLocal;
        int interval = (int)Math.Max(
            1000.0,
            Math.Min(
                int.MaxValue,
                Math.Ceiling((nextLocal - nowLocal).TotalMilliseconds)));
        this.seelenDockPulseTimer.Interval = interval;
        this.seelenDockPulseTimer.Stop();
        this.seelenDockPulseTimer.Start();
    }

    private static DateTime GetNextSeelenDockPulseLocalTime(DateTime nowLocal)
    {
        DateTime hour = new DateTime(
            nowLocal.Year,
            nowLocal.Month,
            nowLocal.Day,
            nowLocal.Hour,
            0,
            0,
            nowLocal.Kind);
        DateTime nextLocal = nowLocal.Minute < 30
            ? hour.AddMinutes(30)
            : hour.AddHours(1);
        if (nextLocal <= nowLocal.AddSeconds(1))
        {
            nextLocal = nextLocal.Minute == 0
                ? nextLocal.AddMinutes(30)
                : nextLocal.AddMinutes(30);
        }

        return nextLocal;
    }

    private void OnSeelenDockPulseTimerTick(object sender, EventArgs e)
    {
        this.seelenDockPulseTimer.Stop();
        if (this.formClosing || this.IsDisposed)
        {
            return;
        }

        if (!this.CurrentSettings.SeelenDockForegroundPulseEnabled)
        {
            this.nextSeelenDockPulseLocal = DateTime.MinValue;
            return;
        }

        DateTime nowLocal = DateTime.Now;
        if (this.nextSeelenDockPulseLocal == DateTime.MinValue ||
            nowLocal < this.nextSeelenDockPulseLocal.AddSeconds(-1))
        {
            ScheduleNextSeelenDockPulse(nowLocal);
            return;
        }

        PulseSeelenDockToFront(
            "scheduled " + this.nextSeelenDockPulseLocal.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            true,
            true);
        ScheduleNextSeelenDockPulse(nowLocal.AddSeconds(1));
    }

    private void UpdateWinDRecoveryWatcher()
    {
        if (this.formClosing || this.IsDisposed)
        {
            return;
        }

        this.winDRecoveryTimer.Stop();
        // The same hook serves D+C+A and dial-only Escape even when Win+D recovery is disabled.

        int errorCode;
        if (!this.winDWatcher.Start(out errorCode) && !this.winDWatcherStartFailureLogged)
        {
            this.winDWatcherStartFailureLogged = true;
            Program.LogInfo("Global DCA / Win+D watcher failed to start. Win32Error=" + errorCode.ToString(CultureInfo.InvariantCulture));
        }
    }

    private Action<bool> CaptureDialEscape()
    {
        if (this.formClosing || this.globalLayoutEditActive || this.operationForm == null ||
            (this.settingsForm != null && this.settingsForm.ContainsFocus)) return null;
        return this.operationForm.CaptureRadialEscape();
    }

    private void OnDcaHeld(object sender, EventArgs e)
    {
        if (!this.formClosing && !this.globalLayoutEditActive && this.operationForm != null && !this.operationForm.IsDisposed)
        {
            ResetBurnInProtectionActivity(DateTime.UtcNow);
            this.operationForm.OpenRadialMenu();
        }
    }

    private void OnGlobalWinDPressed(object sender, EventArgs e)
    {
        if (this.formClosing || this.IsDisposed)
        {
            return;
        }

        if (this.InvokeRequired)
        {
            try
            {
                this.BeginInvoke((MethodInvoker)delegate { OnGlobalWinDPressed(sender, e); });
            }
            catch
            {
            }

            return;
        }

        if (!this.CurrentSettings.WinDRecoveryPulseEnabled)
        {
            return;
        }

        this.winDRecoveryTimer.Stop();
        this.winDRecoveryTimer.Interval = WinDRecoveryDelayMs;
        this.winDRecoveryTimer.Start();
        Program.LogInfo("Win+D recovery pulse scheduled after " + WinDRecoveryDelayMs.ToString(CultureInfo.InvariantCulture) + " ms.");
    }

    private void OnWinDRecoveryTimerTick(object sender, EventArgs e)
    {
        this.winDRecoveryTimer.Stop();
        if (this.formClosing || this.IsDisposed || !this.CurrentSettings.WinDRecoveryPulseEnabled)
        {
            return;
        }

        bool seelenSuccess = PulseSeelenDockToFront("Win+D delayed recovery", false, false);
        RestoreApplicationTopMostPriority();
        // Second chance for the desktop-layer clock: if the foreground event for the raised
        // desktop was coalesced away, re-evaluate against whatever is foreground now.
        NotifyCenterClockForegroundChanged(NativeMethods.GetForegroundWindowHandle());
        Program.LogInfo("Win+D recovery pulse completed. SeelenSuccess=" + seelenSuccess.ToString());
    }

    private bool PulseSeelenDockToFront(string reason, bool skipWhenForegroundMaximizedOrFullscreen, bool respectSetting)
    {
        if (respectSetting && !this.CurrentSettings.SeelenDockForegroundPulseEnabled)
        {
            return false;
        }

        if (skipWhenForegroundMaximizedOrFullscreen &&
            IsAnyApplicationWindowMaximizedOrFullscreen())
        {
            Program.LogInfo("Seelen dock foreground pulse skipped because foreground window is maximized or fullscreen. Reason=" + reason);
            return false;
        }

        string detail;
        bool success = NativeMethods.TryPulseSeelenDockWindowToFront(out detail);
        Program.LogInfo(
            "Seelen dock foreground pulse. Reason=" +
            reason +
            ", Success=" +
            success.ToString() +
            ", Detail=" +
            detail);
        if (success)
        {
            RestoreApplicationTopMostPriority();
        }

        return success;
    }

    private void RestoreApplicationTopMostPriority()
    {
        if (this.CurrentSettings.VisibilityMode == WidgetVisibilityMode.DesktopOnly)
        {
            return;
        }

        // Enumerating the process covers independently owned overlays such as dock tabs and task
        // boards, which a fixed Form field list cannot keep complete as new surfaces are added.
        NativeMethods.RestoreCurrentProcessTopMostWindows(
            this.CurrentSettings.CodexPetZOrderProtectionEnabled);
    }

    private bool ApplyDisplayLayoutForCurrentWorkArea()
    {
        WidgetSettings adjustedSettings = this.CurrentSettings.Clone();
        if (!adjustedSettings.AdaptToCurrentWorkArea())
        {
            return false;
        }

        Rectangle workArea = Screen.PrimaryScreen.WorkingArea;
        Program.LogInfo(string.Format(
            "Display layout adapted to work area {0},{1},{2},{3}.",
            workArea.Left,
            workArea.Top,
            workArea.Width,
            workArea.Height));
        ApplyRuntimeSettings(adjustedSettings);
        return true;
    }

    private ContextMenuStrip BuildContextMenu()
    {
        ContextMenuStrip menu = new ContextMenuStrip();
        menu.Items.Add("设置...", null, delegate { OpenSettings(); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, delegate { this.Close(); });
        return menu;
    }

    private void BuildNotifyIcon()
    {
        this.notifyIconImage = ApplicationIcon.CreateIcon();
        this.notifyIcon = new NotifyIcon();
        this.notifyIcon.Icon = this.notifyIconImage;
        this.notifyIcon.Text = ProductIdentity.DisplayName;
        this.notifyIcon.ContextMenuStrip = BuildNotifyIconMenu();
        this.notifyIcon.Visible = true;
        this.notifyIcon.MouseClick += delegate(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                OpenSettings();
            }
        };
    }

    private ContextMenuStrip BuildNotifyIconMenu()
    {
        ContextMenuStrip menu = new ContextMenuStrip();
        menu.Items.Add("设置...", null, delegate { OpenSettings(); });
        menu.Items.Add("退出", null, delegate { this.Close(); });
        return menu;
    }

    private void OnTimerTick(object sender, EventArgs e)
    {
        RefreshNightScheduleAtExistingTick();
        if (this.operationForm != null && !this.operationForm.IsDisposed)
        {
            this.operationForm.RefreshNightScheduleFromOwnerTick();
        }

        long tickStart = TimingStats.StartTimestamp();
        UiHangWatchdog.MarkUiCheckpoint("widget.main_tick:start");
        if (this.stopEvent.WaitOne(0))
        {
            TimingStats.RecordElapsed("widget.main_tick", tickStart);
            UiHangWatchdog.MarkUiHeartbeat("widget.main_tick:stop_requested");
            this.Close();
            return;
        }

        try
        {
            UiHangWatchdog.MarkUiCheckpoint("widget.main_tick:reload_settings");
            ReloadSettingsIfChanged();
            UiHangWatchdog.MarkUiCheckpoint("widget.main_tick:china_egress_guard");
            UpdateChinaEgressProtection();
            UiHangWatchdog.MarkUiCheckpoint("widget.main_tick:refresh_window_state");
            RefreshApplicationWindowState();
            UiHangWatchdog.MarkUiCheckpoint("widget.main_tick:update_visibility");
            UpdateVisibilityForMode();
            if (!this.hiddenForFullscreen &&
                ShouldRefreshBurnInPosition())
            {
                UiHangWatchdog.MarkUiCheckpoint("widget.main_tick:position_burn_in_shift");
                PositionWidget();
                RefreshMetricTileBurnInPosition();
            }

            if (this.operationForm != null && !this.operationForm.IsDisposed)
            {
                UiHangWatchdog.MarkUiCheckpoint("widget.main_tick:operation_maintenance");
                this.operationForm.ProcessSharedMaintenanceTick();
            }

            if (this.codexQuotaGoalPlanner != null)
            {
                UiHangWatchdog.MarkUiCheckpoint("widget.main_tick:codex_quota_goal_plan");
                Action<string, string, ToolTipIcon> quotaNotification =
                    AlertPresentationPolicy.ShouldPresent(this.CurrentSettings, AlertPresentationCategory.Quota)
                        ? (Action<string, string, ToolTipIcon>)ShowWindowsNotification
                        : null;
                this.codexQuotaGoalPlanner.ProcessMaintenanceTick(this.CurrentSettings, quotaNotification);
            }

            UiHangWatchdog.MarkUiCheckpoint("widget.main_tick:program_keep_alive");
            MaintainProgramKeepAlive();
            UiHangWatchdog.MarkUiCheckpoint("widget.main_tick:caption_overlay");
            MaintainCaptionOverlay();

            if (this.hiddenForFullscreen &&
                WidgetSettings.GetEffectivePerformanceMode(this.CurrentSettings.PerformanceMode) == WidgetPerformanceMode.BatterySaver)
            {
                // Keep the control tick alive for settings, stop, and visibility checks, but skip PDH sampling.
                return;
            }

            long sampleStart = TimingStats.StartTimestamp();
            try
            {
                UiHangWatchdog.MarkUiCheckpoint("widget.main_tick:pdh_sample");
                this.snapshot = this.sampler.Sample(
                    WidgetSettings.GetExpensiveHardwareSampleIntervalMs(this.CurrentSettings.PerformanceMode));
            }
            finally
            {
                TimingStats.RecordElapsed("widget.pdh_sample", sampleStart);
            }

            AddHistory(this.cpuHistory, this.snapshot.CpuPercent);
            AddHistory(this.memoryHistory, this.snapshot.MemoryPercent);
            AddHistory(this.memoryHardwareReservedHistory, this.snapshot.MemoryHardwareReservedPercent);
            AddMemoryPressureHistory(this.memoryPressureHistory, this.snapshot, DateTime.UtcNow);
            // Rate histories use Kbps so disk and network graphs share the same scaling convention.
            AddHistory(this.diskWriteHistory, this.snapshot.DiskWriteBytesPerSecond * 8.0 / 1000.0);
            AddHistory(this.diskReadHistory, this.snapshot.DiskReadBytesPerSecond * 8.0 / 1000.0);
            AddHistory(this.networkSentHistory, this.snapshot.NetworkSentBytesPerSecond * 8.0 / 1000.0);
            AddHistory(this.networkReceivedHistory, this.snapshot.NetworkReceivedBytesPerSecond * 8.0 / 1000.0);
            AddHistory(
                this.networkHistory,
                (this.snapshot.NetworkSentBytesPerSecond + this.snapshot.NetworkReceivedBytesPerSecond) * 8.0 / 1000.0);
            AddHistory(this.gpuHistory, this.snapshot.GpuPercent);
            AddHistory(this.gpuMemoryHistory, this.snapshot.GpuMemoryPercent);
            AddHistory(this.npuHistory, this.snapshot.NpuPercent);
            AddHistory(this.npuMemoryHistory, this.snapshot.NpuMemoryPercent);
            UiHangWatchdog.MarkUiCheckpoint("widget.main_tick:update_alerts");
            UpdateAlertIconStates();
            UiHangWatchdog.MarkUiCheckpoint("widget.main_tick:system_day_history");
            RecordSystemDaySample();
            this.errorsCollector.Tick(this.CurrentSettings, delegate
            {
                ErrorsSelfCheckInput input = this.codexRadarForm == null ? new ErrorsSelfCheckInput() : this.codexRadarForm.BuildErrorsSelfCheckInput();
                input.DeviceKnown = ErrorsRuntimeHealth.DeviceKnown;
                input.DeviceSupported = ErrorsRuntimeHealth.DeviceSupported;
                GuardRuntime guard = this.operationForm == null ? null : this.operationForm.PeekGuardRuntime();
                input.GuardFailed = guard != null && (guard.LastActionDetail ?? string.Empty).Contains("失败");
                return input;
            });
            this.calendarCollector.Tick(this.CurrentSettings);
            this.wslGitCollector.Tick(this.CurrentSettings);
            UiHangWatchdog.MarkUiCheckpoint("widget.main_tick:metric_tiles");
            PushMetricTileFeed();

            DateTime nowUtc = DateTime.UtcNow;
            if (this.lastSampleDiagnosticUtc == DateTime.MinValue ||
                (nowUtc - this.lastSampleDiagnosticUtc).TotalMinutes >= SampleDiagnosticIntervalMinutes)
            {
                this.lastSampleDiagnosticUtc = nowUtc;
                Program.LogInfo(string.Format(
                    "Sample CPU={0:0}% Memory={1:0}% MemoryPressure={2:0}% Commit={3:0}% PageOut={4:0.0}MBps Disk={5:0}% GPU={6:0}% GPUMem={7:0}% NPU={8:0}% NPUMem={9:0}% NetConnected={10} NetSent={11:0.0}Bps NetRecv={12:0.0}Bps",
                    this.snapshot.CpuPercent,
                    this.snapshot.MemoryPercent,
                    this.snapshot.MemoryPressurePercent,
                    this.snapshot.MemoryCommitPercent,
                    this.snapshot.MemoryPageOutMegabytesPerSecond,
                    this.snapshot.DiskPercent,
                    this.snapshot.GpuPercent,
                    this.snapshot.GpuMemoryPercent,
                    this.snapshot.NpuPercent,
                    this.snapshot.NpuMemoryPercent,
                    this.snapshot.NetworkConnected,
                    this.snapshot.NetworkSentBytesPerSecond,
                    this.snapshot.NetworkReceivedBytesPerSecond));
            }

        }
        catch (Exception ex)
        {
            Program.LogException(ex);
        }
        finally
        {
            TimingStats.RecordElapsed("widget.main_tick", tickStart);
            UiHangWatchdog.MarkUiHeartbeat("widget.main_tick:complete");
        }

        try
        {
            UiHangWatchdog.MarkUiCheckpoint("widget.main_tick:timing_summary");
            TimingStats.TryLogSummary(DateTime.UtcNow);
        }
        catch (Exception ex)
        {
            Program.LogException(ex);
        }
        finally
        {
            UiHangWatchdog.MarkUiHeartbeat("widget.main_tick:post_summary_complete");
        }

        this.tickCount++;
        if (this.tickCount % 10 == 0)
        {
            PositionWidget();
            UpdateVisibilityForMode();
        }
    }

    private static void AddHistory(List<double> history, double value)
    {
        const int MaxPoints = 34;
        history.Add(value);
        while (history.Count > MaxPoints)
        {
            history.RemoveAt(0);
        }
    }

    private static void AddMemoryPressureHistory(
        List<MemoryPressureHistoryPoint> history,
        PerfSnapshot snapshot,
        DateTime timestampUtc)
    {
        history.Add(new MemoryPressureHistoryPoint
        {
            TimestampUtc = timestampUtc,
            Percent = snapshot == null ? 0.0 : snapshot.MemoryPressurePercent,
            Level = snapshot == null ? MemoryPressureLevel.Normal : snapshot.MemoryPressureLevel
        });

        // The pressure strip is a real time axis rather than a fixed number of samples because the
        // main PDH interval changes with performance mode. The hard cap only protects a future mode
        // from retaining an unbounded number of sub-second points.
        DateTime cutoffUtc = timestampUtc.AddSeconds(-60.0);
        while (history.Count > 0 && history[0].TimestampUtc < cutoffUtc)
        {
            history.RemoveAt(0);
        }

        while (history.Count > 120)
        {
            history.RemoveAt(0);
        }
    }

    private void UpdateAlertIconStates()
    {
        DateTime now = DateTime.UtcNow;
        UpdateAlertIconState(this.snapshot.MemoryPressurePercent, now, ref this.memoryCriticalSinceUtc, ref this.memoryAlertIconActive);
        UpdateAlertIconState(GetDiskCombinedAlertPercent(), now, ref this.diskCriticalSinceUtc, ref this.diskAlertIconActive);
        UpdateAlertIconState(
            Math.Max(this.snapshot.GpuPercent, this.snapshot.GpuMemoryPercent),
            now,
            ref this.gpuCriticalSinceUtc,
            ref this.gpuAlertIconActive);
        UpdateAlertIconState(
            Math.Max(this.snapshot.NpuPercent, this.snapshot.NpuMemoryPercent),
            now,
            ref this.npuCriticalSinceUtc,
            ref this.npuAlertIconActive);
    }

    private static void UpdateAlertIconState(double value, DateTime now, ref DateTime criticalSinceUtc, ref bool active)
    {
        if (value >= 98.0)
        {
            if (criticalSinceUtc == DateTime.MinValue)
            {
                criticalSinceUtc = now;
            }

            active = (now - criticalSinceUtc).TotalSeconds >= 3.0;
            return;
        }

        criticalSinceUtc = DateTime.MinValue;
        active = false;
    }

    private double GetDiskCombinedAlertPercent()
    {
        // Using the lower busy-time value means read and write must both cross an alert threshold.
        return Math.Min(this.snapshot.DiskWritePercent, this.snapshot.DiskReadPercent);
    }

    private void PositionWidget()
    {
        // The root form is a one-pixel hidden HWND used only for message-loop coordination.
    }

    internal void PreviewSettings(WidgetSettings settings)
    {
        ApplyRuntimeSettings(settings);
    }

    internal void SaveSettings(WidgetSettings settings)
    {
        WidgetSettings nextSettings = settings.Clone();
        nextSettings.Normalize();
        SideColumnBalance.ApplyUnifiedColumnSpacing(nextSettings);
        nextSettings.Save();
        Program.SetStartupEnabled(nextSettings.StartupEnabled, false);
        this.savedSettings = nextSettings.Clone();
        ApplyRuntimeSettings(this.savedSettings);
        this.lastSettingsWriteUtc = GetSettingsWriteUtc();
        Program.LogInfo("Settings saved.");
    }

    // Route calendar view and WSL repository selection through
    // the committed settings the same way the guard panel does, so a board click cannot overwrite
    // fields the settings window changed since this host last applied them.
    private bool PersistBoardPreference(Action<WidgetSettings> mutate)
    {
        if (mutate == null)
        {
            return false;
        }

        try
        {
            WidgetSettings baseline = this.savedSettings == null
                ? (this.CurrentSettings == null ? WidgetSettings.CreateDefaults() : this.CurrentSettings.Clone())
                : this.savedSettings.Clone();
            mutate(baseline);
            SaveSettings(baseline);
            return true;
        }
        catch (Exception ex)
        {
            Program.LogException(ex);
            return false;
        }
    }

    private void PersistGuardStateFromOperationPanel(WidgetSettings guardState)
    {
        WidgetSettings baseline = this.savedSettings == null
            ? (this.CurrentSettings == null ? WidgetSettings.CreateDefaults() : this.CurrentSettings.Clone())
            : this.savedSettings.Clone();
        SaveSettings(MergeGuardRuntimeFields(baseline, guardState));
    }

    internal static WidgetSettings MergeGuardRuntimeFields(WidgetSettings committed, WidgetSettings guardState)
    {
        WidgetSettings merged = committed == null ? WidgetSettings.CreateDefaults() : committed.Clone();
        if (guardState == null)
        {
            return merged;
        }

        merged.GuardSleepEnabled = guardState.GuardSleepEnabled;
        merged.GuardSleepSinceUtcTicks = guardState.GuardSleepSinceUtcTicks;
        merged.GuardDisplayMinutes = guardState.GuardDisplayMinutes;
        merged.GuardOfflineThresholdMinutes = guardState.GuardOfflineThresholdMinutes;
        merged.GuardDisplayUntilUtcTicks = guardState.GuardDisplayUntilUtcTicks;
        merged.GuardBatteryCarePauseUntilUtcTicks = guardState.GuardBatteryCarePauseUntilUtcTicks;
        merged.GuardPowerModeOverrideHours = guardState.GuardPowerModeOverrideHours;
        merged.GuardPowerModeOverrideUntilUtcTicks = guardState.GuardPowerModeOverrideUntilUtcTicks;
        merged.GuardEnergySaverForcedOn = guardState.GuardEnergySaverForcedOn;
        merged.GuardEnergySaverRestoreThresholdPercent = guardState.GuardEnergySaverRestoreThresholdPercent;
        merged.Normalize();
        return merged;
    }

    internal bool TryEditGlobalLayout(WidgetSettings settings, out WidgetSettings editedSettings)
    {
        editedSettings = null;
        WidgetSettings editingBaseline = settings.Clone();
        editingBaseline.Normalize();
        bool previousGlobalLayoutEditActive = this.globalLayoutEditActive;
        Program.LogInfo("Global layout edit requested from settings.");

        this.globalLayoutEditActive = true;
        try
        {
            ApplyRuntimeSettings(CreateGlobalLayoutEditRuntimeSettings(editingBaseline));
            RestoreApplicationTopMostPriority();

            using (GlobalLayoutEditorForm editor = new GlobalLayoutEditorForm(
                editingBaseline,
                delegate(WidgetSettings previewSettings)
                {
                    PreviewSettings(CreateGlobalLayoutEditRuntimeSettings(previewSettings));
                    RestoreApplicationTopMostPriority();
                },
                delegate { RestoreApplicationTopMostPriority(); }))
            {
                DialogResult result = editor.ShowDialog();
                if (result == DialogResult.OK && editor.EditedSettings != null)
                {
                    this.globalLayoutEditActive = previousGlobalLayoutEditActive;
                    SaveSettings(editor.EditedSettings);
                    editedSettings = this.savedSettings.Clone();
                    Program.LogInfo("Global layout edit saved.");
                    return true;
                }
            }
        }
        finally
        {
            this.globalLayoutEditActive = previousGlobalLayoutEditActive;
        }

        ApplyRuntimeSettings(editingBaseline);
        Program.LogInfo("Global layout edit canceled.");
        return false;
    }

    private WidgetSettings CreateGlobalLayoutEditRuntimeSettings(WidgetSettings settings)
    {
        WidgetSettings runtimeSettings = settings.Clone();
        runtimeSettings.Normalize();
        runtimeSettings.VisibilityMode = WidgetVisibilityMode.AlwaysVisible;
        runtimeSettings.ResolutionCompatibilityModeEnabled = false;
        return runtimeSettings;
    }

    internal void ExitCurrentProcess()
    {
        Program.LogInfo("Exit requested from settings.");
        this.Close();
    }

    internal void FullyExitApplication()
    {
        Program.LogInfo("Full exit requested from settings.");
        KillOtherAssistantWindowProcesses();
        this.Close();
    }

    internal void ForceRefreshAllModules()
    {
        Program.LogInfo("Forced refresh requested from operation panel.");
        this.sampler.RequestDiskUsageRefresh();
        OnTimerTick(this, EventArgs.Empty);

        if (this.codexRadarForm != null && !this.codexRadarForm.IsDisposed)
        {
            this.codexRadarForm.ForceRefresh();
        }

        if (this.powerThermalForm != null && !this.powerThermalForm.IsDisposed)
        {
            this.powerThermalForm.ForceRefresh();
        }

        if (this.networkMonitorForm != null && !this.networkMonitorForm.IsDisposed)
        {
            this.networkMonitorForm.ForceRefresh();
        }

    }

    internal bool TryGetGlobalHotkeyRegistrationFailure(string settingName, out string failure)
    {
        return this.globalHotkeyRegistrationFailures.TryGetValue(settingName ?? string.Empty, out failure);
    }

    private void ApplyGlobalHotkeyConfiguration()
    {
        if (!this.IsHandleCreated || this.CurrentSettings == null)
        {
            return;
        }

        string signature = string.Join(
            "\n",
            this.CurrentSettings.HotkeyToggleAllWindows ?? string.Empty,
            this.CurrentSettings.HotkeyOpenSettings ?? string.Empty);
        if (this.globalHotkeyConfigurationApplied &&
            string.Equals(signature, this.globalHotkeyConfigurationSignature, StringComparison.Ordinal))
        {
            return;
        }

        // Registration is replaced atomically per normalized settings snapshot. Remembering the
        // signature prevents preview ticks and settings-window reopen cycles from retrying a
        // conflicting binding without an actual setting change.
        UnregisterAllGlobalHotkeys();
        this.globalHotkeyRegistrationFailures.Clear();
        RegisterGlobalHotkey(
            HotkeyToggleAllWindowsId,
            "HotkeyToggleAllWindows",
            this.CurrentSettings.HotkeyToggleAllWindows);
        RegisterGlobalHotkey(
            HotkeyOpenSettingsId,
            "HotkeyOpenSettings",
            this.CurrentSettings.HotkeyOpenSettings);
        this.globalHotkeyConfigurationSignature = signature;
        this.globalHotkeyConfigurationApplied = true;
    }

    private void RegisterGlobalHotkey(int id, string settingName, string text)
    {
        GlobalHotkeyBinding binding;
        if (!GlobalHotkeyParser.TryParse(text, out binding))
        {
            return;
        }

        int win32Error;
        if (NativeMethods.TryRegisterGlobalHotkey(
            this.Handle,
            id,
            binding.Modifiers,
            binding.VirtualKey,
            out win32Error))
        {
            this.registeredGlobalHotkeys[id] = settingName;
            Program.LogInfo(
                "Global hotkey registered. Setting=" + settingName +
                " Binding=" + binding.NormalizedText);
            return;
        }

        string failure = "注册失败（Win32 " + win32Error.ToString(CultureInfo.InvariantCulture) + "）";
        this.globalHotkeyRegistrationFailures[settingName] = failure;
        Program.LogInfo(
            "Global hotkey registration failed. Setting=" + settingName +
            " Binding=" + binding.NormalizedText +
            " Win32Error=" + win32Error.ToString(CultureInfo.InvariantCulture));
    }

    private void UnregisterAllGlobalHotkeys()
    {
        if (!this.IsHandleCreated)
        {
            this.registeredGlobalHotkeys.Clear();
            return;
        }

        foreach (int id in this.registeredGlobalHotkeys.Keys)
        {
            NativeMethods.UnregisterGlobalHotkey(this.Handle, id);
        }

        this.registeredGlobalHotkeys.Clear();
    }

    private void HandleGlobalHotkey(int id)
    {
        if (!this.registeredGlobalHotkeys.ContainsKey(id))
        {
            return;
        }

        if (id == HotkeyToggleAllWindowsId)
        {
            this.manualAllWindowsHidden = !this.manualAllWindowsHidden;
            Program.LogInfo(
                "Global hotkey action. Action=toggle_all_windows Hidden=" +
                this.manualAllWindowsHidden.ToString());
            UpdateVisibilityForMode();
            return;
        }

        if (id == HotkeyOpenSettingsId)
        {
            Program.LogInfo("Global hotkey action. Action=open_settings");
            OpenSettings();
        }
    }

    internal bool PromptToggleAiRequestBlockingFromOperationPanel()
    {
        ShowAiQuickMenuFromOperationPanel();
        return true;
    }

    internal bool ToggleSideSurfacesFromOperationPanel()
    {
        if (this.globalLayoutEditActive)
        {
            Program.LogInfo("Operation side-surface toggle ignored while global layout editing is active.");
            return this.operationSideSurfacesHidden;
        }

        this.operationSideSurfacesHidden = !this.operationSideSurfacesHidden;
        Program.LogInfo(
            "Operation side-surface visibility changed. Hidden=" +
            this.operationSideSurfacesHidden.ToString());
        ApplyChildWindowsVisibilityMode();
        return this.operationSideSurfacesHidden;
    }

    internal bool SetAiRequestBlockingFromOperationPanel(bool enabled)
    {
        bool currentlyBlocked = this.CurrentSettings != null &&
            this.CurrentSettings.AiRequestProtectionManualBlockEnabled;
        if (currentlyBlocked == enabled)
        {
            return true;
        }

        WidgetSettings nextSettings = this.savedSettings == null
            ? (this.CurrentSettings == null ? WidgetSettings.CreateDefaults() : this.CurrentSettings.Clone())
            : this.savedSettings.Clone();
        nextSettings.AiRequestProtectionManualBlockEnabled = enabled;
        SaveSettings(nextSettings);

        if (enabled)
        {
            AiExternalToolBlockResult blockResult = AiExternalToolBlocker.TryStopKnownTools();
            ShowWindowsNotification(
                "AI 阻断已启用",
                blockResult == null ? "手动阻断已开启。" : blockResult.Summary,
                blockResult != null && blockResult.FailedCount > 0 ? ToolTipIcon.Warning : ToolTipIcon.Info);
        }
        else
        {
            ShowWindowsNotification(
                "AI 阻断已关闭",
                "手动阻断已关闭，自动模式仍按设置工作。",
                ToolTipIcon.Info);
        }

        return true;
    }

    internal bool SetCodexQuotaPlanFromOperationPanel(bool enabled)
    {
        bool currentlyEnabled = this.CurrentSettings != null &&
            this.CurrentSettings.CodexQuotaPlanEnabled;
        if (currentlyEnabled == enabled)
        {
            return true;
        }

        WidgetSettings nextSettings = this.savedSettings == null
            ? (this.CurrentSettings == null ? WidgetSettings.CreateDefaults() : this.CurrentSettings.Clone())
            : this.savedSettings.Clone();
        nextSettings.CodexQuotaPlanEnabled = enabled;
        SaveSettings(nextSettings);

        ShowWindowsNotification(
            enabled ? "Codex 额度计划已启用" : "Codex 额度计划已关闭",
            enabled
                ? "具体阈值和 goal 列表在普通设置中调整。"
                : "额度计划不会再自动暂停或恢复 goal。",
            ToolTipIcon.Info);
        return true;
    }

    // GUARD program guards: restart whatever the user armed once it goes missing -- the translation
    // stack, the Codex desktop app, the Claude desktop app. Runs on the main tick rather than the
    // Captions board's timer on purpose: the failure these repair is system sleep tearing processes
    // down, which is precisely when no board is on screen to drive a visibility-gated refresh.
    // All three share one pass so an armed set costs one 30s background sweep, not three.
    private void MaintainProgramKeepAlive()
    {
        if (this.CurrentSettings == null || this.translatorKeepAliveRunning)
        {
            return;
        }

        bool translatorArmed = this.CurrentSettings.TranslatorKeepAliveEnabled;
        bool codexArmed = this.CurrentSettings.CodexAppKeepAliveEnabled;
        bool claudeArmed = this.CurrentSettings.ClaudeAppKeepAliveEnabled;
        if (!translatorArmed && !codexArmed && !claudeArmed)
        {
            return;
        }

        DateTime nowUtc = DateTime.UtcNow;
        if (this.lastTranslatorKeepAliveUtc != DateTime.MinValue &&
            (nowUtc - this.lastTranslatorKeepAliveUtc).TotalSeconds < TranslatorKeepAliveIntervalSeconds)
        {
            return;
        }

        this.lastTranslatorKeepAliveUtc = nowUtc;
        this.translatorKeepAliveRunning = true;
        bool announce = AlertPresentationPolicy.ShouldPresent(this.CurrentSettings, AlertPresentationCategory.ServiceHealth);
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                if (translatorArmed)
                {
                    string detail;
                    bool translatorStarted;
                    bool started = TranslatorControlReader.TryEnsureStackAlive(out detail, out translatorStarted);
                    if (!string.IsNullOrEmpty(detail))
                    {
                        // Log every repair attempt, success or failure. The toast is gated on the
                        // service-health alert policy and only fires when something actually came
                        // up, so a member that keeps failing to start (2026-09-12: GenieX, whose
                        // install directory the resident process could not see) left no trace at
                        // all -- the guard looked like it had never run.
                        Program.LogInfo("Translation keep-alive: " + detail);
                    }

                    if (started && announce)
                    {
                        // ShowWindowsNotification marshals itself back to the UI thread.
                        ShowWindowsNotification("翻译保活", detail, ToolTipIcon.Info);
                    }
                }

                if (codexArmed)
                {
                    EnsureKeepAliveTarget(ProgramKeepAliveGuard.KeepAliveTarget.CodexApp, announce);
                }

                if (claudeArmed)
                {
                    EnsureKeepAliveTarget(ProgramKeepAliveGuard.KeepAliveTarget.ClaudeApp, announce);
                }
            }
            catch (Exception ex)
            {
                Program.LogException(ex);
            }
            finally
            {
                this.translatorKeepAliveRunning = false;
            }
        });
    }

    // Lifetime and gating for this app's own caption strip, on the main control tick. The reads and
    // the repaints do not happen here -- they happen on captionTimer, because this tick is as slow
    // as PerformanceMode says (2500 ms in BatterySaver) and a caption that arrives 2.5 s late has
    // already been spoken over.
    //
    // This tick still kicks a poll: while the translator is down the fast clock is stopped, and
    // this is what notices it come back up.
    private void OnCaptionTranslationStarted(WidgetSettings settings)
    {
        if (this.IsDisposed || this.CurrentSettings == null) return;
        // Start must not wait for the settings watcher or the slower host maintenance tick. Apply
        // only the two persisted display flags, prepare the existing surface and kick a normal
        // single-flight poll; suspend/readiness rules remain owned by the existing presentation path.
        this.CurrentSettings.CaptionOverlayEnabled = settings.CaptionOverlayEnabled;
        this.CurrentSettings.CaptionOverlayDisplayEnabled = settings.CaptionOverlayDisplayEnabled;
        CaptionOverlayForm overlay = EnsureCaptionOverlaySurface();
        if (overlay != null)
        {
            overlay.ApplySettings(this.CurrentSettings);
            overlay.SetDisplaySuspended(this.captionDisplaySuspended);
        }
        BridgeSnapshot reply = CaptionBridgeClient.Cached();
        if (reply != null && reply.running) this.captionReader.ApplyRemote(reply);
        MaintainCaptionOverlay();
    }

    private void MaintainCaptionOverlay()
    {
        if (this.CurrentSettings == null)
        {
            return;
        }

        if (!this.CurrentSettings.CaptionOverlayEnabled)
        {
            this.captionTimer.Stop();
            if (this.captionOverlay != null && !this.captionOverlay.IsDisposed)
            {
                this.captionOverlay.UpdateSnapshot(TranslatorCaptionSnapshot.CreateEmpty());
            }

            return;
        }

        KickCaptionPoll();
        PresentCaptionSnapshot();
    }

    private void OnCaptionTimerTick(object sender, EventArgs e)
    {
        // Only the read is started here. The repaint follows the read rather than the clock, so a
        // slow UIA call delays the frame it belongs to instead of showing stale text on time.
        KickCaptionPoll();
    }

    // The local pipe read crosses a process boundary and can block, so it never runs on the UI thread.
    // Single-flight: a read still in progress means the next tick has nothing useful to add.
    private void KickCaptionPoll()
    {
        if (Interlocked.CompareExchange(ref this.captionPollRunning, 1, 0) != 0)
        {
            return;
        }

        // Only a live UI tick grants display readiness. A paused/frozen UI cannot renew the
        // translator's short lease; automatic mode then returns to its independent strip.
        this.captionReader.SendDisplayHeartbeat = true;
        this.captionReader.CanDisplay = !this.captionDisplaySuspended && this.CurrentSettings != null &&
            this.CurrentSettings.CaptionOverlayEnabled && this.CurrentSettings.CaptionOverlayDisplayEnabled &&
            this.captionOverlay != null && !this.captionOverlay.IsDisposed;
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                this.captionReader.RefreshIfDue();
            }
            catch (Exception ex)
            {
                Program.LogException(ex);
            }
            finally
            {
                Interlocked.Exchange(ref this.captionPollRunning, 0);
            }

            RequestCaptionPresentation();
        });
    }

    // Marshals the freshly read snapshot onto the UI thread as soon as it lands. The previous
    // version presented whatever the last poll had left behind and then started a new read, so the
    // strip was always showing one poll-interval-old text on top of the tick interval.
    private void RequestCaptionPresentation()
    {
        try
        {
            if (this.IsDisposed || !this.IsHandleCreated)
            {
                return;
            }

            this.BeginInvoke((MethodInvoker)delegate
            {
                if (this.IsDisposed)
                {
                    return;
                }

                PresentCaptionSnapshot();
            });
        }
        catch (ObjectDisposedException)
        {
            // ObjectDisposedException derives from InvalidOperationException, so it has to be
            // caught first even though both mean the same thing here: the handle went away between
            // the check and the call, and the next tick recovers.
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void PresentCaptionSnapshot()
    {
        if (this.IsDisposed || this.CurrentSettings == null || !this.CurrentSettings.CaptionOverlayEnabled)
        {
            return;
        }

        if (this.captionDisplaySuspended)
        {
            this.captionTimer.Stop();
            return;
        }

        TranslatorCaptionSnapshot snapshot = this.captionReader.GetSnapshot();
        // The fast clock costs four cross-process reads a second, so it runs only while there is
        // something to read. Stopping it when the translator goes away is what keeps that cost off
        // an idle machine -- including a machine in BatterySaver that never runs the translator.
        if (snapshot.TranslatorRunning)
        {
            if (!this.captionTimer.Enabled)
            {
                this.captionTimer.Start();
            }
        }
        else if (this.captionTimer.Enabled)
        {
            this.captionTimer.Stop();
        }

        if (this.captionOverlay == null || this.captionOverlay.IsDisposed)
        {
            // Created lazily: a user who never runs the translator, or who has hidden the strip,
            // never pays for the surface. Note what is NOT skipped here -- the poll above still ran
            // and the reader still records, which is the whole point of hiding rather than disabling.
            if (!snapshot.TranslatorRunning || !this.CurrentSettings.CaptionOverlayDisplayEnabled)
            {
                return;
            }

            this.captionOverlay = new CaptionOverlayForm(this.CurrentSettings);
        }

        this.captionOverlay.UpdateSnapshot(snapshot);
    }

    // Same surface MaintainCaptionOverlay uses, created on demand. The captions board calls this when
    // the user asks to place the strip, which can happen long before the first caption arrives;
    // returns null while the feature is switched off, so the board can say so instead of handing back
    // an edit mode that would never become visible.
    private CaptionOverlayForm EnsureCaptionOverlaySurface()
    {
        if (this.CurrentSettings == null || !this.CurrentSettings.CaptionOverlayEnabled)
        {
            return null;
        }

        if (this.captionOverlay == null || this.captionOverlay.IsDisposed)
        {
            this.captionOverlay = new CaptionOverlayForm(this.CurrentSettings);
        }

        return this.captionOverlay;
    }

    private void EnsureKeepAliveTarget(ProgramKeepAliveGuard.KeepAliveTarget target, bool announce)
    {
        string detail;
        string name = ProgramKeepAliveGuard.DescribeTarget(target);
        if (ProgramKeepAliveGuard.TryEnsureRunning(target, out detail))
        {
            Program.LogInfo(name + " keep-alive: relaunched");
            if (announce)
            {
                ShowWindowsNotification(name + "保活", "已拉起 " + name, ToolTipIcon.Info);
            }
        }
        else if (!string.IsNullOrEmpty(detail))
        {
            // Same reason as the translation stack above: a repeatedly failing relaunch must leave
            // evidence even when alerts are muted.
            Program.LogInfo(name + " keep-alive failed: " + detail);
            if (announce)
            {
                ShowWindowsNotification(name + "保活", "拉起失败：" + detail, ToolTipIcon.Warning);
            }
        }
    }

    // notify=false 给的是看板上的视图开关：那类开关切换频繁，每次弹一条带英文属性名的
    // 通知只会变成噪声；保护类与启动外部程序的开关仍然保持默认的有声反馈。
    internal bool SetBooleanSettingFromOperationPanel(string propertyName, bool enabled, bool notify = true)
    {
        if (string.Equals(propertyName, "AiRequestProtectionManualBlockEnabled", StringComparison.Ordinal))
        {
            return SetAiRequestBlockingFromOperationPanel(enabled);
        }

        if (string.Equals(propertyName, "CodexQuotaPlanEnabled", StringComparison.Ordinal))
        {
            return SetCodexQuotaPlanFromOperationPanel(enabled);
        }

        try
        {
            PropertyInfo property = typeof(WidgetSettings).GetProperty(
                propertyName,
                BindingFlags.Instance | BindingFlags.Public);
            if (property == null || property.PropertyType != typeof(bool) || !property.CanRead || !property.CanWrite)
            {
                ShowWindowsNotification(
                    "设置切换失败",
                    "未找到可切换的布尔设置：" + propertyName,
                    ToolTipIcon.Warning);
                return false;
            }

            WidgetSettings nextSettings = this.savedSettings == null
                ? (this.CurrentSettings == null ? WidgetSettings.CreateDefaults() : this.CurrentSettings.Clone())
                : this.savedSettings.Clone();
            bool currentValue = (bool)property.GetValue(nextSettings, null);
            if (currentValue == enabled)
            {
                return true;
            }

            property.SetValue(nextSettings, enabled, null);
            SaveSettings(nextSettings);
            if (notify)
            {
                ShowWindowsNotification(
                    enabled ? "设置已开启" : "设置已关闭",
                    propertyName,
                    ToolTipIcon.Info);
            }

            return true;
        }
        catch (Exception ex)
        {
            Program.LogException(ex);
            ShowWindowsNotification(
                "设置切换失败",
                propertyName + " 保存失败。",
                ToolTipIcon.Warning);
            return false;
        }
    }

    private void ShowAiQuickMenuFromOperationPanel()
    {
        if (IsReusableSettingsWindow(this.aiQuickMenuForm))
        {
            ShowSettingsWindow(this.aiQuickMenuForm, "existing special function menu");
            return;
        }

        CleanupAiQuickMenuReference(this.aiQuickMenuForm, "stale special function menu before open");
        WidgetSettings baseline = this.savedSettings == null
            ? (this.CurrentSettings == null ? WidgetSettings.CreateDefaults() : this.CurrentSettings.Clone())
            : this.savedSettings.Clone();
        baseline.Normalize();
        Form quickMenu = new AiQuickMenuForm(this, baseline);
        this.aiQuickMenuForm = quickMenu;
        quickMenu.FormClosed += OnAiQuickMenuFormClosed;
        quickMenu.Disposed += OnAiQuickMenuFormDisposed;
        PositionAiQuickMenu(quickMenu);
        try
        {
            quickMenu.Show(this);
            ShowSettingsWindow(quickMenu, "new special function menu");
        }
        catch
        {
            CleanupAiQuickMenuReference(quickMenu, "special function menu open failed");
            throw;
        }
    }

    private void PositionAiQuickMenu(Form quickMenu)
    {
        if (quickMenu == null)
        {
            return;
        }

        Rectangle workArea = Screen.PrimaryScreen.WorkingArea;
        if (this.operationForm != null && !this.operationForm.IsDisposed)
        {
            workArea = Screen.FromControl(this.operationForm).WorkingArea;
            Point operationTopLeft = this.operationForm.PointToScreen(Point.Empty);
            int left = operationTopLeft.X;
            int top = operationTopLeft.Y - quickMenu.Height - 10;
            if (top < workArea.Top)
            {
                top = operationTopLeft.Y + this.operationForm.Height + 10;
            }

            left = Math.Max(workArea.Left, Math.Min(left, workArea.Right - quickMenu.Width));
            top = Math.Max(workArea.Top, Math.Min(top, workArea.Bottom - quickMenu.Height));
            quickMenu.Location = new Point(left, top);
            return;
        }

        quickMenu.Location = new Point(
            Math.Max(workArea.Left, Math.Min(this.Left, workArea.Right - quickMenu.Width)),
            Math.Max(workArea.Top, Math.Min(this.Top, workArea.Bottom - quickMenu.Height)));
    }

    private void OnAiQuickMenuFormClosed(object sender, FormClosedEventArgs e)
    {
        CleanupAiQuickMenuReference(sender as Form, "special function menu closed");
    }

    private void OnAiQuickMenuFormDisposed(object sender, EventArgs e)
    {
        CleanupAiQuickMenuReference(sender as Form, "special function menu disposed");
    }

    private void CleanupAiQuickMenuReference(Form form, string reason)
    {
        if (form == null || !object.ReferenceEquals(form, this.aiQuickMenuForm))
        {
            return;
        }

        form.FormClosed -= OnAiQuickMenuFormClosed;
        form.Disposed -= OnAiQuickMenuFormDisposed;
        this.aiQuickMenuForm = null;
        Program.LogInfo("Special function menu reference cleared. Reason=" + reason + ".");
    }

    private void ShowWindowsNotification(string title, string message, ToolTipIcon icon)
    {
        if (this.IsDisposed)
        {
            return;
        }

        if (this.InvokeRequired)
        {
            this.BeginInvoke((MethodInvoker)delegate { ShowWindowsNotification(title, message, icon); });
            return;
        }

        if (this.notifyIcon == null)
        {
            return;
        }

        this.notifyIcon.ShowBalloonTip(10000, title, message, icon);
        Program.LogInfo("Windows notification shown. Title=" + title);
    }

    internal void RestartCurrentProcess()
    {
        Program.LogInfo("Restart requested from operation panel.");
        Program.RestartApplication(this.useDesktopParent);
        this.Close();
    }

    private static void KillOtherAssistantWindowProcesses()
    {
        int currentId = Process.GetCurrentProcess().Id;
        string currentPath = Application.ExecutablePath;
        Process[] processes = null;
        try
        {
            processes = Process.GetProcessesByName(Process.GetCurrentProcess().ProcessName);
            for (int i = 0; i < processes.Length; i++)
            {
                Process process = processes[i];
                if (process == null || process.Id == currentId)
                {
                    continue;
                }

                string path = string.Empty;
                try
                {
                    path = process.MainModule == null ? string.Empty : process.MainModule.FileName;
                }
                catch
                {
                }

                if (!string.IsNullOrEmpty(path) &&
                    !string.Equals(path, currentPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    process.Kill();
                    process.WaitForExit(1500);
                    Program.LogInfo("Killed duplicate process " + process.Id.ToString(CultureInfo.InvariantCulture));
                }
                catch (Exception ex)
                {
                    Program.LogException(ex);
                }
            }
        }
        catch (Exception ex)
        {
            Program.LogException(ex);
        }
        finally
        {
            if (processes != null)
            {
                for (int i = 0; i < processes.Length; i++)
                {
                    if (processes[i] != null)
                    {
                        processes[i].Dispose();
                    }
                }
            }
        }
    }

    internal void RevertSettings(WidgetSettings settings)
    {
        ApplyRuntimeSettings(settings);
        Program.LogInfo("Settings reverted.");
    }

    private void ApplyRuntimeSettings(WidgetSettings settings)
    {
        UiHangWatchdog.MarkUiCheckpoint("apply_runtime_settings:start");
        bool chinaGuardWasEnabled = this.CurrentSettings != null &&
            this.CurrentSettings.AiChinaEgressGuardEnabled;
        bool burnInWasEnabled = this.CurrentSettings != null &&
            this.CurrentSettings.BurnInProtectionEnabled;
        WidgetSettings nextSettings = settings.Clone();
        nextSettings.Normalize();
        SideColumnBalance.ApplyUnifiedColumnSpacing(nextSettings);
        this.CurrentSettings = nextSettings;
        if (!this.CurrentSettings.BurnInProtectionEnabled || !burnInWasEnabled)
        {
            ResetBurnInProtectionActivity(DateTime.UtcNow);
        }
        UpdateApplicationWindowEventTrackingPolicy();
        if (this.captionOverlay != null && !this.captionOverlay.IsDisposed)
        {
            this.captionOverlay.ApplySettings(this.CurrentSettings);
        }

        if (chinaGuardWasEnabled && !this.CurrentSettings.AiChinaEgressGuardEnabled)
        {
            this.chinaEgressOutsideConfirmed = false;
            RequestSensitiveAiRefreshAfterEgressAuthorization("大陆出口保护已关闭");
        }
        ApplyGlobalHotkeyConfiguration();
        ApplyLayerScaleFromSettings(this.CurrentSettings);
        this.MinimumSize = new Size(1, 1);
        this.MaximumSize = new Size(1, 1);
        Program.ApplyPerformanceMode(this.CurrentSettings.PerformanceMode);
        UiHangWatchdog.MarkUiCheckpoint("apply_runtime_settings:timers");
        ApplyPerformanceTimerIntervals();
        UpdateSeelenDockPulseTimer();
        UpdateWinDRecoveryWatcher();

        Size desiredSize = new Size(1, 1);
        if (this.Size != desiredSize)
        {
            this.Size = desiredSize;
        }

        bool shouldBeTopMost = this.CurrentSettings.VisibilityMode != WidgetVisibilityMode.DesktopOnly;
        if (this.TopMost != shouldBeTopMost)
        {
            this.TopMost = shouldBeTopMost;
        }

        UiHangWatchdog.MarkUiCheckpoint("apply_runtime_settings:click_through");
        ApplyClickThroughStyle();
        UiHangWatchdog.MarkUiCheckpoint("apply_runtime_settings:interaction_timer");
        UpdateInteractionTimer();

        UiHangWatchdog.MarkUiCheckpoint("apply_runtime_settings:set_window_pos");
        NativeMethods.SetWindowPos(
            this.Handle,
            GetLayeredWidgetInsertAfter(shouldBeTopMost, this.CurrentSettings.CodexPetZOrderProtectionEnabled),
            0,
            0,
            0,
            0,
            NativeMethods.SWP_NOACTIVATE |
            NativeMethods.SWP_NOMOVE |
            NativeMethods.SWP_NOSIZE);

        UiHangWatchdog.MarkUiCheckpoint("apply_runtime_settings:position_widget");
        PositionWidget();
        UiHangWatchdog.MarkUiCheckpoint("apply_runtime_settings:update_visibility");
        UpdateVisibilityForMode();
        UiHangWatchdog.MarkUiCheckpoint("apply_runtime_settings:radar_lifecycle");
        EnsureRadarChildWindows();
        if (this.codexRadarForm != null && !this.codexRadarForm.IsDisposed)
        {
            UiHangWatchdog.MarkUiCheckpoint("apply_runtime_settings:child_codex_radar");
            this.codexRadarForm.ApplyRuntimeSettings(this.CurrentSettings);
        }

        if (this.powerThermalForm != null && !this.powerThermalForm.IsDisposed)
        {
            UiHangWatchdog.MarkUiCheckpoint("apply_runtime_settings:child_power_thermal");
            this.powerThermalForm.ApplyRuntimeSettings(this.CurrentSettings);
        }

        if (this.networkMonitorForm != null && !this.networkMonitorForm.IsDisposed)
        {
            UiHangWatchdog.MarkUiCheckpoint("apply_runtime_settings:child_network");
            this.networkMonitorForm.ApplyRuntimeSettings(this.CurrentSettings);
        }

        if (this.operationForm != null && !this.operationForm.IsDisposed)
        {
            UiHangWatchdog.MarkUiCheckpoint("apply_runtime_settings:child_operation");
            this.operationForm.ApplyRuntimeSettings(this.CurrentSettings);
        }

        UiHangWatchdog.MarkUiCheckpoint("apply_runtime_settings:metric_tiles");
        ApplyMetricTilePresentation();
        UiHangWatchdog.MarkUiCheckpoint("apply_runtime_settings:center_clock");
        ApplyCenterClockPresentation();
        if (this.globalLayoutEditActive)
        {
            // Child ApplyRuntimeSettings calls occur after the first visibility pass and some child
            // forms intentionally know nothing about their replacement presentation. Reapply the
            // structural plan here so a just-switched classic Radar/network board cannot flash back
            // above the editor mask.
            ApplyGlobalLayoutEditStructuralVisibility();
        }
        UiHangWatchdog.MarkUiHeartbeat("apply_runtime_settings:complete");
    }

    private void ApplyPerformanceTimerIntervals()
    {
        int sampleInterval = GetCurrentWidgetTimerIntervalMs();
        if (this.timer.Interval != sampleInterval)
        {
            this.timer.Interval = sampleInterval;
        }

        int interactionInterval = WidgetSettings.GetInteractionIdlePollingIntervalMs(this.CurrentSettings.PerformanceMode);
        if (this.interactionTimer.Interval != interactionInterval)
        {
            this.interactionTimer.Interval = interactionInterval;
        }
    }

    private void UpdateChinaEgressProtection()
    {
        if (this.CurrentSettings == null || !this.CurrentSettings.AiChinaEgressGuardEnabled)
        {
            this.chinaEgressOutsideConfirmed = false;
            ClearChinaEgressWarning("guard disabled");
            return;
        }

        CleanIpConnectionSnapshot snapshot = CleanIpConnectionReader.Shared.GetSnapshot(this.CurrentSettings);
        string country = snapshot == null ? string.Empty : (snapshot.CountryRaw ?? string.Empty).Trim();
        bool egressKnown = snapshot != null &&
            snapshot.CheckedAtKnown &&
            snapshot.Success &&
            snapshot.EgressIdentityCurrent &&
            !snapshot.TestMode &&
            country.Length != 0;
        bool mainlandChina = egressKnown && AiRequestProtection.IsMainlandChinaEgress(country);
        DateTime observedUtc = snapshot == null || !snapshot.CheckedAtKnown
            ? DateTime.MinValue
            : snapshot.CheckedAtLocal;
        AiRequestProtection.UpdateEgressSignal(
            egressKnown,
            mainlandChina,
            country,
            observedUtc);

        bool outsideConfirmed = AiRequestProtection.HasConfirmedOutsideChinaEgress();
        if (outsideConfirmed && !this.chinaEgressOutsideConfirmed)
        {
            RequestSensitiveAiRefreshAfterEgressAuthorization("出口确认境外");
        }

        this.chinaEgressOutsideConfirmed = outsideConfirmed;

        string reason;
        if (!AiRequestProtection.ShouldWarnChinaEgress(this.CurrentSettings, out reason))
        {
            ClearChinaEgressWarning("mainland signal cleared");
            return;
        }

        DateTime nowUtc = DateTime.UtcNow;
        if (nowUtc < this.chinaEgressWarningSuppressedUntilUtc)
        {
            if (this.chinaEgressWarningForm != null &&
                !this.chinaEgressWarningForm.IsDisposed &&
                this.chinaEgressWarningForm.Visible)
            {
                this.chinaEgressWarningForm.Hide();
            }

            return;
        }

        EnsureChinaEgressWarningForm();
        bool wasVisible = this.chinaEgressWarningForm.Visible;
        this.chinaEgressWarningForm.ShowReason(reason);
        if (!wasVisible)
        {
            Program.LogInfo("China egress warning shown. Reason=" + reason);
        }
    }

    private void EnsureChinaEgressWarningForm()
    {
        if (this.chinaEgressWarningForm != null && !this.chinaEgressWarningForm.IsDisposed)
        {
            return;
        }

        ChinaEgressWarningForm warning = new ChinaEgressWarningForm();
        warning.HideForCooldownRequested += OnChinaEgressWarningHideRequested;
        warning.FormClosed += OnChinaEgressWarningFormClosed;
        this.chinaEgressWarningForm = warning;
    }

    private void RequestSensitiveAiRefreshAfterEgressAuthorization(string trigger)
    {
        if (this.codexRadarForm != null && !this.codexRadarForm.IsDisposed)
        {
            this.codexRadarForm.RequestSensitiveAiRefreshAfterEgressAuthorization(trigger);
        }
    }

    private void OnChinaEgressWarningHideRequested(object sender, EventArgs e)
    {
        this.chinaEgressWarningSuppressedUntilUtc =
            DateTime.UtcNow.AddSeconds(ChinaEgressWarningCooldownSeconds);
        if (this.chinaEgressWarningForm != null &&
            !this.chinaEgressWarningForm.IsDisposed)
        {
            this.chinaEgressWarningForm.Hide();
        }

        Program.LogInfo("China egress warning temporarily hidden for 60 seconds.");
    }

    private void OnChinaEgressWarningFormClosed(object sender, FormClosedEventArgs e)
    {
        ChinaEgressWarningForm warning = sender as ChinaEgressWarningForm;
        if (warning != null)
        {
            warning.HideForCooldownRequested -= OnChinaEgressWarningHideRequested;
            warning.FormClosed -= OnChinaEgressWarningFormClosed;
        }

        if (object.ReferenceEquals(this.chinaEgressWarningForm, warning))
        {
            this.chinaEgressWarningForm = null;
        }
    }

    private void ClearChinaEgressWarning(string reason)
    {
        this.chinaEgressWarningSuppressedUntilUtc = DateTime.MinValue;
        if (this.chinaEgressWarningForm == null ||
            this.chinaEgressWarningForm.IsDisposed ||
            !this.chinaEgressWarningForm.Visible)
        {
            return;
        }

        this.chinaEgressWarningForm.Hide();
        Program.LogInfo("China egress warning hidden. Reason=" + reason);
    }

    private void CloseChinaEgressWarningForm()
    {
        ChinaEgressWarningForm warning = this.chinaEgressWarningForm;
        this.chinaEgressWarningForm = null;
        this.chinaEgressWarningSuppressedUntilUtc = DateTime.MinValue;
        if (warning == null)
        {
            return;
        }

        warning.HideForCooldownRequested -= OnChinaEgressWarningHideRequested;
        warning.FormClosed -= OnChinaEgressWarningFormClosed;
        if (!warning.IsDisposed)
        {
            warning.CloseFromOwner();
        }
    }

    private int GetCurrentWidgetTimerIntervalMs()
    {
        WidgetPerformanceMode mode = WidgetSettings.GetEffectivePerformanceMode(this.CurrentSettings.PerformanceMode);
        if (!this.hiddenForFullscreen)
        {
            return WidgetSettings.GetWidgetSampleIntervalMs(mode);
        }

        // Hidden windows still need to notice when the foreground app leaves fullscreen.
        if (mode == WidgetPerformanceMode.Smooth)
        {
            return WidgetSettings.GetWidgetSampleIntervalMs(mode);
        }

        return mode == WidgetPerformanceMode.BatterySaver ? 5000 : 2500;
    }

    private void ReloadSettingsIfChanged()
    {
        // A watcher converts the normal path to an in-memory flag check. If watcher
        // creation failed, retain timestamp polling as the compatibility fallback.
        if (this.settingsWatcher != null &&
            Interlocked.Exchange(ref this.settingsReloadRequested, 0) == 0)
        {
            return;
        }

        if (this.settingsForm != null && !this.settingsForm.IsDisposed)
        {
            // Keep the invalidation pending without touching the file while live preview owns settings.
            Interlocked.Exchange(ref this.settingsReloadRequested, 1);
            return;
        }

        DateTime settingsWriteUtc = GetSettingsWriteUtc();
        if (settingsWriteUtc == DateTime.MinValue || settingsWriteUtc == this.lastSettingsWriteUtc)
        {
            return;
        }

        WidgetSettings settings = WidgetSettings.Load();
        this.savedSettings = settings.Clone();
        ApplyRuntimeSettings(settings);
        this.lastSettingsWriteUtc = settingsWriteUtc;
        Program.LogInfo("Settings reloaded from disk.");
    }

    private void InitializeSettingsWatcher()
    {
        string settingsDirectory = Path.GetDirectoryName(WidgetSettings.SettingsPath);
        string settingsFileName = Path.GetFileName(WidgetSettings.SettingsPath);
        if (string.IsNullOrEmpty(settingsDirectory) ||
            string.IsNullOrEmpty(settingsFileName) ||
            !Directory.Exists(settingsDirectory))
        {
            return;
        }

        try
        {
            FileSystemWatcher watcher = new FileSystemWatcher(settingsDirectory, settingsFileName);
            watcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size;
            watcher.Changed += OnSettingsFileChanged;
            watcher.Created += OnSettingsFileChanged;
            watcher.Deleted += OnSettingsFileChanged;
            watcher.Renamed += OnSettingsFileRenamed;
            watcher.Error += OnSettingsWatcherError;
            watcher.EnableRaisingEvents = true;
            this.settingsWatcher = watcher;
        }
        catch (Exception ex)
        {
            // Timestamp polling remains active if the watcher cannot be created.
            Program.LogException(ex);
        }
    }

    private void OnSettingsFileChanged(object sender, FileSystemEventArgs e)
    {
        Interlocked.Exchange(ref this.settingsReloadRequested, 1);
    }

    private void OnSettingsFileRenamed(object sender, RenamedEventArgs e)
    {
        Interlocked.Exchange(ref this.settingsReloadRequested, 1);
    }

    private void OnSettingsWatcherError(object sender, ErrorEventArgs e)
    {
        Interlocked.Exchange(ref this.settingsReloadRequested, 1);
    }

    private void DisposeSettingsWatcher()
    {
        FileSystemWatcher watcher = this.settingsWatcher;
        this.settingsWatcher = null;
        if (watcher == null)
        {
            return;
        }

        watcher.EnableRaisingEvents = false;
        watcher.Changed -= OnSettingsFileChanged;
        watcher.Created -= OnSettingsFileChanged;
        watcher.Deleted -= OnSettingsFileChanged;
        watcher.Renamed -= OnSettingsFileRenamed;
        watcher.Error -= OnSettingsWatcherError;
        watcher.Dispose();
    }

    private static DateTime GetSettingsWriteUtc()
    {
        try
        {
            if (File.Exists(WidgetSettings.SettingsPath))
            {
                return File.GetLastWriteTimeUtc(WidgetSettings.SettingsPath);
            }
        }
        catch
        {
        }

        return DateTime.MinValue;
    }

    private void OnInteractionTimerTick(object sender, EventArgs e)
    {
        UiHangWatchdog.MarkUiCheckpoint("widget.interaction_tick:start");
        try
        {
            UiHangWatchdog.MarkUiCheckpoint("widget.interaction_tick:update_burn_in");
            bool burnInStateChanged = UpdateBurnInProtectionTriggers(DateTime.UtcNow);
            UiHangWatchdog.MarkUiCheckpoint("widget.interaction_tick:apply_click_through");
            ApplyClickThroughStyle();
            UiHangWatchdog.MarkUiCheckpoint("widget.interaction_tick:metric_tile_burn_in");
            bool animationActive =
                burnInStateChanged ||
                UpdateMetricTileBurnInPresentation(this.burnInVisualLevel);

            if (this.operationForm != null && !this.operationForm.IsDisposed)
            {
                UiHangWatchdog.MarkUiCheckpoint("widget.interaction_tick:operation_shared_tick");
                animationActive |= this.operationForm.ProcessSharedInteractionTick();
            }

            int desiredInterval = animationActive
                ? WidgetSettings.GetHoverAnimationIntervalMs(this.CurrentSettings.PerformanceMode)
                : WidgetSettings.GetInteractionIdlePollingIntervalMs(this.CurrentSettings.PerformanceMode);
            if (this.interactionTimer.Interval != desiredInterval)
            {
                this.interactionTimer.Interval = desiredInterval;
            }
        }
        finally
        {
            UiHangWatchdog.MarkUiHeartbeat("widget.interaction_tick:complete");
        }
    }

    private bool UpdateBurnInProtectionTriggers(DateTime nowUtc)
    {
        if (this.CurrentSettings == null)
        {
            return SetBurnInVisualLevel(BurnInVisualLevel.Normal, "settings unavailable");
        }

        UpdateBurnInActivityState(nowUtc);
        BurnInVisualLevel next = this.globalLayoutEditActive
            ? BurnInVisualLevel.Normal
            : BurnInProtection.ResolveVisualLevel(
                nowUtc - this.lastBurnInActivityUtc,
                this.CurrentSettings.BurnInProtectionEnabled,
                this.CurrentSettings.BurnInLevelOneIdleSeconds,
                this.CurrentSettings.BurnInLevelTwoDelaySeconds);
        return SetBurnInVisualLevel(next, "shared idle tick");
    }

    private void UpdateBurnInActivityState(DateTime nowUtc)
    {
        Point cursor = Cursor.Position;
        bool mouseButtonDown = NativeMethods.IsAnyMouseButtonDown();
        bool pointerMoved = cursor != this.lastBurnInActivityPosition;
        bool pointerStateChanged = pointerMoved ||
            mouseButtonDown != this.lastBurnInMouseButtonDown ||
            mouseButtonDown;
        uint inputTick;
        bool systemInputChanged = NativeMethods.TryGetLastInputTickCount(out inputTick) &&
            inputTick != this.lastBurnInInputTick;
        if (!pointerStateChanged && !systemInputChanged)
        {
            return;
        }

        this.lastBurnInActivityPosition = cursor;
        this.lastBurnInMouseButtonDown = mouseButtonDown;
        if (systemInputChanged)
        {
            this.lastBurnInInputTick = inputTick;
        }

        // Once protection is active, pointer motion is a local reveal gesture: left tabs restore
        // only their trapezoid, while any right tile/expand restores the right group. Mouse clicks,
        // wheel activity and keyboard input have no cursor displacement, so they exit the latched
        // protection state and restart both timers.
        if (BurnInProtection.ShouldResetActivityTimer(
            this.burnInVisualLevel,
            pointerMoved,
            mouseButtonDown,
            systemInputChanged))
        {
            this.lastBurnInActivityUtc = nowUtc;
        }
    }

    private void ResetBurnInProtectionActivity(DateTime nowUtc)
    {
        this.lastBurnInActivityPosition = Cursor.Position;
        this.lastBurnInMouseButtonDown = NativeMethods.IsAnyMouseButtonDown();
        NativeMethods.TryGetLastInputTickCount(out this.lastBurnInInputTick);
        this.lastBurnInActivityUtc = nowUtc;
        SetBurnInVisualLevel(BurnInVisualLevel.Normal, "activity reset");
    }

    private bool SetBurnInVisualLevel(BurnInVisualLevel level, string reason)
    {
        BurnInVisualLevel normalized = BurnInProtection.NormalizeVisualLevel(level);
        bool localChanged = this.burnInVisualLevel != normalized;
        bool publishedChanged = BurnInProtection.SetCurrentVisualLevel(normalized);
        bool operationVisibilityChanged = false;
        if (this.operationForm != null && !this.operationForm.IsDisposed)
        {
            // Both protection levels dismiss the on-demand dial and physically hide
            // it; the independent flag prevents a fullscreen/manual-visibility update from reviving
            // it until the shared burn-in state returns to Normal.
            operationVisibilityChanged = this.operationForm.SetHiddenForBurnIn(
                normalized != BurnInVisualLevel.Normal);
        }

        if (!localChanged && !publishedChanged && !operationVisibilityChanged)
        {
            return false;
        }

        this.burnInVisualLevel = normalized;
        if (this.centerClock != null && !this.centerClock.IsDisposed)
        {
            // The clock dims with the shared level but redraws on its own schedule, which in
            // minutes-only mode can be most of a minute away.
            this.centerClock.NotifyBurnInLevelChanged();
        }

        Program.LogInfo(
            "Burn-in visual level changed. Level=" + normalized.ToString() +
            ", Reason=" + (reason ?? string.Empty));
        return true;
    }

    private bool IsAnyApplicationWindowMaximizedOrFullscreen()
    {
        if (this.applicationWindowStateTracker == null)
        {
            return false;
        }

        return this.applicationWindowStateTracker.HasMaximizedOrFullscreenWindow();
    }

    private void UpdateInteractionTimer()
    {
        if (!this.hiddenForFullscreen)
        {
            if (!this.interactionTimer.Enabled)
            {
                this.interactionTimer.Start();
            }

            return;
        }

        if (this.interactionTimer.Enabled)
        {
            this.interactionTimer.Stop();
        }
    }

    private void ApplyClickThroughStyle()
    {
        if (!this.IsHandleCreated)
        {
            return;
        }

        bool clickThrough = ShouldClickThroughNow();
        int exStyle = NativeMethods.GetWindowLong(this.Handle, NativeMethods.GWL_EXSTYLE);
        int desired = clickThrough ?
            (exStyle | NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_LAYERED) :
            ((exStyle & ~NativeMethods.WS_EX_TRANSPARENT) | NativeMethods.WS_EX_LAYERED);

        if (desired == exStyle)
        {
            return;
        }

        NativeMethods.SetWindowLong(this.Handle, NativeMethods.GWL_EXSTYLE, desired);
        NativeMethods.SetWindowPos(
            this.Handle,
            IntPtr.Zero,
            0,
            0,
            0,
            0,
            NativeMethods.SWP_NOACTIVATE |
            NativeMethods.SWP_NOMOVE |
            NativeMethods.SWP_NOSIZE |
            NativeMethods.SWP_NOZORDER |
            NativeMethods.SWP_FRAMECHANGED);
    }

    private bool ShouldClickThroughNow()
    {
        if (NativeMethods.IsClickThroughModifierDown())
        {
            return false;
        }

        return WidgetSettings.ShouldEnableClickThrough(
            this.CurrentSettings.ClickThroughMode,
            this.CurrentSettings.VisibilityMode);
    }

    private bool NeedsClickThroughPolling()
    {
        return WidgetSettings.ShouldEnableClickThrough(
            this.CurrentSettings.ClickThroughMode,
            this.CurrentSettings.VisibilityMode);
    }

    private void UpdateVisibilityForMode()
    {
        if (this.globalLayoutEditActive)
        {
            bool hiddenChanged = this.hiddenForFullscreen;
            this.hiddenForFullscreen = false;
            ApplyGlobalLayoutEditStructuralVisibility();

            if (!this.TopMost)
            {
                this.TopMost = true;
            }

            if (hiddenChanged)
            {
                ApplyPerformanceTimerIntervals();
                UpdateInteractionTimer();
            }

            RestoreApplicationTopMostPriority();
            return;
        }

        // hiddenForFullscreen means exactly one thing: the visibility policy says the retained tile
        // surfaces are not allowed on screen. It still gates the control-tick rate, PDH sampling and
        // shared interaction timer; the permanently hidden host itself must never set it merely to
        // remain off screen.
        // The retired host rectangle must not decide whether ten independently positioned tiles
        // may sample. Only the explicit global hide pauses the shared runtime; fullscreen/overlap
        // policy is evaluated per retained tile below.
        bool hideForVisibilityMode = this.manualAllWindowsHidden && !this.globalLayoutEditActive;

        if (hideForVisibilityMode)
        {
            bool hiddenChanged = !this.hiddenForFullscreen;
            this.hiddenForFullscreen = true;
            if (this.Visible)
            {
                this.Hide();
            }

            if (hiddenChanged)
            {
                ApplyChildWindowsVisibilityMode();
                ApplyPerformanceTimerIntervals();
                UpdateInteractionTimer();
            }
            else
            {
                ApplyChildWindowsVisibilityMode();
            }

            return;
        }

        bool shownChanged = this.hiddenForFullscreen;
        this.hiddenForFullscreen = false;
        if (this.Visible)
        {
            this.Hide();
        }

        bool shouldBeTopMost = this.CurrentSettings.VisibilityMode != WidgetVisibilityMode.DesktopOnly;
        if (this.TopMost != shouldBeTopMost)
        {
            this.TopMost = shouldBeTopMost;
        }

        if (shownChanged)
        {
            ApplyPerformanceTimerIntervals();
            UpdateInteractionTimer();
        }

        ApplyChildWindowsVisibilityMode();
    }

    private void ApplyGlobalLayoutEditStructuralVisibility()
    {
        // Layout editing may reveal retained visible surfaces, never the retired host panel or the
        // two headless data owners. Their headless lifecycle keeps sampling independent of this
        // visibility flag, while dock tabs remain live with their board bodies collapsed.
        if (this.Visible)
        {
            this.Hide();
        }

        if (this.codexRadarForm != null && !this.codexRadarForm.IsDisposed)
        {
            this.codexRadarForm.SetHiddenForFullscreen(true);
        }

        if (this.powerThermalForm != null && !this.powerThermalForm.IsDisposed)
        {
            this.powerThermalForm.SetHiddenForFullscreen(true);
        }

        if (this.networkMonitorForm != null && !this.networkMonitorForm.IsDisposed)
        {
            this.networkMonitorForm.SetHiddenForFullscreen(false);
            this.networkMonitorForm.HideDockedPanelIfVisible();
        }

        if (this.operationForm != null && !this.operationForm.IsDisposed)
        {
            this.operationForm.SetHiddenForFullscreen(false);
            this.operationForm.SetLeftDockSurfacesHidden(false);
            this.operationForm.HideLeftDockBoardsForPeerOverlay();
        }

        ApplyMetricTilesVisibilityMode();
        ApplyCenterClockVisibility();
    }

    private bool ShouldHideFormForVisibilityMode(Form form)
    {
        if (this.CurrentSettings == null || form == null ||
            form.IsDisposed)
        {
            return false;
        }

        // Manual hide is an independent visibility source. Keeping it in the shared visibility
        // decision preserves fullscreen/overlap state so un-hiding restores the correct policy.
        if (this.manualAllWindowsHidden && !this.globalLayoutEditActive)
        {
            return true;
        }

        if (this.operationSideSurfacesHidden &&
            !this.globalLayoutEditActive &&
            !object.ReferenceEquals(form, this.operationForm))
        {
            return true;
        }

        if (this.globalLayoutEditActive || this.applicationWindowStateTracker == null)
        {
            return false;
        }

        Rectangle screenBounds = form.IsHandleCreated
            ? Screen.FromHandle(form.Handle).Bounds
            : Screen.FromControl(form).Bounds;
        Rectangle formBounds = form.IsHandleCreated
            ? new Rectangle(form.Left, form.Top, form.Width, form.Height)
            : form.Bounds;
        bool ignoreOverlapForTarget =
            this.CurrentSettings.VisibilityOverlapIgnoresOperationPanelEnabled &&
            this.CurrentSettings.VisibilityMode == WidgetVisibilityMode.HideWhenOverlapped &&
            object.ReferenceEquals(form, this.operationForm);
        return this.applicationWindowStateTracker.ShouldHideForVisibilityMode(
            this.CurrentSettings.VisibilityMode,
            formBounds,
            screenBounds,
            ignoreOverlapForTarget);
    }

    private void ApplyChildWindowsVisibilityMode()
    {
        // The retained Radar data owner remains alive and hidden; closing it would starve the tiles.
        if (this.codexRadarForm != null && !this.codexRadarForm.IsDisposed)
        {
            this.codexRadarForm.SetHiddenForFullscreen(true);
        }

        if (this.powerThermalForm != null && !this.powerThermalForm.IsDisposed)
        {
            this.powerThermalForm.SetHiddenForFullscreen(true);
        }

        if (this.networkMonitorForm != null && !this.networkMonitorForm.IsDisposed)
        {
            this.networkMonitorForm.SetHiddenForFullscreen(ShouldHideFormForVisibilityMode(this.networkMonitorForm));
        }

        if (this.operationForm != null && !this.operationForm.IsDisposed)
        {
            this.operationForm.SetHiddenForBurnIn(
                this.burnInVisualLevel != BurnInVisualLevel.Normal);
            this.operationForm.SetHiddenForFullscreen(ShouldHideFormForVisibilityMode(this.operationForm));
            this.operationForm.SetLeftDockSurfacesHidden(
                this.operationSideSurfacesHidden && !this.globalLayoutEditActive);
        }

        ApplyMetricTilesVisibilityMode();
        ApplyCenterClockVisibility();
    }

    // ── Centre widget section ────────────────────────────────────────────────────────────
    // The clock is neither a right tile nor a left dock member: it has no layout-editor slot,
    // no dock-queue entry and no data owner. The host's whole job is to tell it the settings,
    // whether it may be on screen, and when the foreground or the display state changes.
    private void ApplyCenterClockPresentation()
    {
        if (!this.childWindowLifecycleStarted || this.formClosing || this.IsDisposed || this.CurrentSettings == null)
        {
            return;
        }

        if (this.centerClock == null || this.centerClock.IsDisposed)
        {
            if (!this.CurrentSettings.CenterClockEnabled)
            {
                // Never created for a user who has it switched off: no window, no timer.
                return;
            }

            this.centerClock = new CenterClockWidgetForm(this.CurrentSettings);
            this.centerClock.SetDisplaySuspended(this.centerClockDisplaySuspended);
        }

        // Hidden state first: ApplySettings is what shows the window, and it must not show a
        // clock the visibility policy is about to take away again.
        this.centerClock.SetHostHidden(ShouldHideCenterClock());
        this.centerClock.ApplySettings(this.CurrentSettings);
    }

    private void ApplyCenterClockVisibility()
    {
        if (this.centerClock == null || this.centerClock.IsDisposed || this.CurrentSettings == null)
        {
            return;
        }

        this.centerClock.SetHostHidden(ShouldHideCenterClock());
    }

    // 原因：桌面层时钟靠 Z 序被应用窗口自然遮住，不需要任何遮挡判定；只有两种宿主级状态必须
    // 主动隐藏它——全局隐藏热键，以及布局编辑器的遮罩（时钟不参与布局编辑）。
    // 边界：仅当用户把时钟设为置顶时，才套用右侧磁贴同一套全屏/最大化/遮挡策略；
    // 「隐藏两侧表面」开关不作用于它，因为它不是侧边表面。
    // 约束：这里不为时钟单独开启跨进程窗口事件——AlwaysVisible 模式下跟踪器只收前台事件，
    // 置顶时钟在该模式下同样始终可见，与磁贴一致。
    private bool ShouldHideCenterClock()
    {
        if (this.manualAllWindowsHidden || this.globalLayoutEditActive)
        {
            return true;
        }

        if (!this.CurrentSettings.CenterClockAlwaysOnTop ||
            this.applicationWindowStateTracker == null ||
            this.centerClock == null ||
            this.centerClock.IsDisposed)
        {
            return false;
        }

        Rectangle clockBounds = this.centerClock.Bounds;
        return this.applicationWindowStateTracker.ShouldHideForVisibilityMode(
            this.CurrentSettings.VisibilityMode,
            clockBounds,
            Screen.FromRectangle(clockBounds).Bounds);
    }

    private void SetCenterClockDisplaySuspended(bool suspended)
    {
        this.centerClockDisplaySuspended = suspended;
        if (this.centerClock != null && !this.centerClock.IsDisposed)
        {
            this.centerClock.SetDisplaySuspended(suspended);
        }
    }

    private void NotifyCenterClockForegroundChanged(IntPtr foregroundHandle)
    {
        if (this.centerClock != null && !this.centerClock.IsDisposed)
        {
            this.centerClock.NotifyForegroundChanged(foregroundHandle);
        }
    }

    private void CloseCenterClock()
    {
        if (this.centerClock == null)
        {
            return;
        }

        if (!this.centerClock.IsDisposed)
        {
            this.centerClock.Close();
            this.centerClock.Dispose();
        }

        this.centerClock = null;
    }

    private void OpenSettings()
    {
        if (IsReusableSettingsWindow(this.settingsForm))
        {
            ShowSettingsWindow(this.settingsForm, "existing settings window");
            return;
        }

        CleanupSettingsWindowReference(this.settingsForm, "stale settings window before open");
        WidgetSettings baseline = this.savedSettings.Clone();
        baseline.Normalize();
        Form nextSettingsForm = CreateSettingsWindow(baseline);
        this.settingsForm = nextSettingsForm;
        nextSettingsForm.FormClosed += OnSettingsFormClosed;
        nextSettingsForm.Disposed += OnSettingsFormDisposed;
        try
        {
            nextSettingsForm.Show();
            ShowSettingsWindow(nextSettingsForm, "new settings window");
        }
        catch
        {
            CleanupSettingsWindowReference(nextSettingsForm, "settings open failed");
            throw;
        }
    }

    private Form CreateSettingsWindow(WidgetSettings baseline)
    {
        return new Win11SettingsForm(this, baseline);
    }

    private void ShowSettingsWindow(Form form, string reason)
    {
        if (form == null || form.IsDisposed)
        {
            return;
        }

        ClearOperationPanelTransientInteractionState();
        if (!form.Visible)
        {
            form.Show();
        }

        if (form.WindowState == FormWindowState.Minimized)
        {
            form.WindowState = FormWindowState.Normal;
        }

        form.BringToFront();
        bool activated = false;
        if (form.IsHandleCreated)
        {
            activated = NativeMethods.ActivateWindow(form.Handle);
        }

        if (!activated)
        {
            form.Activate();
        }

        Program.LogInfo("Settings foreground requested. Reason=" + reason + ", Activated=" + activated.ToString() + ".");
    }

    private void OnSettingsFormClosed(object sender, FormClosedEventArgs e)
    {
        CleanupSettingsWindowReference(sender as Form, "settings form closed");
    }

    private void OnSettingsFormDisposed(object sender, EventArgs e)
    {
        CleanupSettingsWindowReference(sender as Form, "settings form disposed");
    }

    private static bool IsReusableSettingsWindow(Form form)
    {
        return form != null &&
            !form.IsDisposed &&
            form.IsHandleCreated &&
            form.Visible;
    }

    private void CleanupSettingsWindowReference(Form form, string reason)
    {
        if (form == null)
        {
            return;
        }

        form.FormClosed -= OnSettingsFormClosed;
        form.Disposed -= OnSettingsFormDisposed;

        ISettingsWindow settingsWindow = form as ISettingsWindow;
        WidgetSettings revertSettings;
        if (settingsWindow != null && settingsWindow.TryConsumeUnsavedPreview(out revertSettings))
        {
            Program.LogInfo("Unsaved settings preview reverted during " + reason + ".");
            try
            {
                RevertSettings(revertSettings);
            }
            catch (Exception ex)
            {
                Program.LogException(ex);
            }
        }

        if (object.ReferenceEquals(this.settingsForm, form))
        {
            this.settingsForm = null;
        }

        try
        {
            RecoverOperationPanelAfterSettingsWindowClosed();
        }
        catch (Exception ex)
        {
            Program.LogException(ex);
        }
    }

    private void RecoverOperationPanelAfterSettingsWindowClosed()
    {
        ClearOperationPanelTransientInteractionState();
    }

    private void ClearOperationPanelTransientInteractionState()
    {
        if (this.operationForm == null || this.operationForm.IsDisposed)
        {
            return;
        }

        this.operationForm.ClearTransientInteractionState();
    }

    protected override string LayeredRenderTimingName
    {
        get { return "widget.render"; }
    }

    protected override void DrawWindowContent(Graphics g)
    {
        // Intentionally empty: the root form owns runtime orchestration only. The visible main
        // presentation is the fixed MetricTileForm column.
    }

    protected override bool CanRenderLayeredWindow()
    {
        // Runtime presentation belongs exclusively to MetricTileForm.
        return false;
    }

    protected override int WindowTransparencyOverridePercent
    {
        get { return this.CurrentSettings.MainWidgetTransparencyOverridePercent; }
    }

    protected override int WindowScaleOverridePercent
    {
        get { return this.CurrentSettings.MainWidgetScaleOverridePercent; }
    }

}
