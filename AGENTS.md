# Desktop Codex Assistant Project Rules

Inherit `C:\Users\GengH\.codex\AGENTS.md`; keep only project constraints here. Documentation rules and owner map: `Docs/AGENTS.md`.

Current version: `2.0.1.37`

## Workflow

- `primary_model: Codex`
- `creator_model_exempt: Codex`
- Read `README.md` and the affected module's owner document. Assume concurrent edits; re-read files before patching and preserve unrelated changes.
- Agent-to-agent communication: complete, accurate, actionable information comes first; then minimize message length and frequency. Batch task scope, constraints and acceptance criteria; consolidate results, file references and verification evidence. Send additional messages for blockers, conflicts, required decisions or material changes; avoid repeated context, redundant acknowledgments, routine status requests and short-interval polling. Never omit necessary information or delay critical updates to save messages.

## Product Scope

- ASUS UX3407N / UX3607O dedicated Windows on Arm edition, not a generic hardware monitor. Build/test ARM64; compile, publish or validate x64 only on explicit request. Generic power/thermal fallbacks must not replace device-family calibration.
- Preserve identity `Desktop Codex Assistant UX3407N/UX3607O`, executable `DesktopCodexAssistant.exe`; persist runtime data only under `%LOCALAPPDATA%\DesktopCodexAssistant`, never beside the executable.
- Legacy Dock, Launchpad, top bar and Direct2D remain disabled; do not restore or depend on them. This does not disable the current edge dock tabs/boards.
- Only visible surfaces: 13 independent right-edge `MetricTileForm` tiles; 10 left-edge dock tabs/boards (Network, Workbench, GUARD, Codex IQ, Reset / Speed, System Day, 字幕/Captions, ERRORS, 日历/Calendar, WSL & GIT); `OperationForm`; on-demand Settings; `CaptionOverlayForm`; the centre widget section (`CenterClockWidgetForm`). Operation opens centered on its target display after holding D+C+A for two seconds. Only the 13 tiles and 10 tabs are layout-editable (23 items); boards, Settings, centre widgets and hidden forms are excluded.
- Two surfaces live outside the tile/dock model, both click-through with no input, dock queue or layout slot: `CaptionOverlayForm`, visible only while the translator produces captions; and the centre widget section, a third module kind independent of the right tiles and the left dock. Its only member is `CenterClockWidgetForm`, centred on the main display, owning no data source and starting no I/O. Owner: `Docs/Fable5-CenterWidgets-Architecture.md`.
- Centre widgets default to the desktop layer (non-topmost, bottom of the z-order) so application windows cover them without any window tracking. Do not enable cross-process object events or add polling on their behalf; topmost is an explicit per-widget setting.
- `NetworkMonitorForm` is Dock-only; Radar and Power/Thermal display in right tiles, Clean IP in Network. Removed `ClaudeRadarForm`/`ConnectionCheckForm` stay removed; retain official `ClaudeCodeUsageReader`/`ClaudeCodeUsageScheduler` quota and Clean IP readers through current owners.
- Render CLIs: `--render-networkmonitor`, `--render-tilecolumn`, `--render-operation`, `--render-centerclock` and board renderers; none for hidden hosts/headless owners.
- Calendar accounts are read-only ICS subscriptions. The subscription URL is a credential: it lives DPAPI-protected under `%LOCALAPPDATA%`, never in `settings.ini` and never in a log. Calendar event titles and locations are memory-only, like caption text.

## Runtime Invariants

- Hidden `WidgetForm` coordinates settings, refresh, fullscreen visibility, suspend/resume, display recovery and surface/owner lifetime. `CodexRadarForm`/`PowerThermalForm` are permanent headless owners, explicitly started/stopped; never call `Show()` on them.
- Layered surfaces reuse `NativeMethods.LayeredBitmapSurface`, `UiFontCache`, `DesignTokens`, `BurnInProtection`; release/recreate rendering resources across display suspend/resume. Headless owners have no presentation buffers, hover, positioning, burn-in or Z-order work.
- Keep Codex public Radar isolated from Claude's official quota/service-health family. Both families and `PowerThermalForm.BuildStripSnapshot()` publish cache-only snapshots; construction and board drawing must not start I/O/sampling. Readers publish clones; UI must not mutate reader-owned state or block on network work. System Day may persist cloned performance and Power/Thermal snapshots.
- `PowerThermalIntegratedEnabled` is hidden compatibility-only state, never a visibility/lifetime/sampling gate. Main display/work-area settings remain the right-tile layout baseline.
- Schedule GFW and cloud probes independently; GFW results must not suppress or recolor cloud results.
- New settings must cover defaults, clone, load, save, normalization, settings UI, migration version, and `--test-settings-bindings`.
- Caption text, including `CaptionTranscript`, is memory-only: no automatic persistence, caching or logging; only pressing the board's export button writes it to disk. DCA-Livetranslator owns capture, translation, settings and its display; DCA reads only local named-pipe snapshots, not translator files.
- In every manually laid-out WinForms `Form`/`Panel`, measure text controls using their actual fonts (`Win11SettingsForm.GetSingleLineHeight`/`GetWrappedTextHeight` or `TextRenderer.MeasureText`), then accumulate Y from measured heights. Never guess fixed text heights/Y offsets: machine font metrics vary and cause overlap.

## Verification

- Run the narrowest relevant checks first: `--test`, `--test-logger`, `--test-layout`, `--test-settings-bindings`, `--test-display-recovery` as applicable.
- Every `--test*` command relays itself to a child on a private desktop (`SelfTestDesktopIsolation`), so self-test windows cannot receive user input or take the foreground. The process that runs the tests also redirects the whole data root to a per-run temp directory (`SelfTestDataIsolation`), deleted when the run ends: self-tests neither read nor write the formal `%LOCALAPPDATA%\DesktopCodexAssistant`, so derive every data path from `Logger.DirectoryPath` and never from `SpecialFolder.LocalApplicationData` directly. Exit code `3` means the isolation failed and no test ran, not a test failure. Do not make a test pass by adding `--selftest-user-desktop`; that switch is for debugging only. Owner: `Docs/Performance-And-Window-Runtime.md`.
- Formal builds use exactly `Build-Sources.json`. Before deployment, run `Build-Arm64.ps1 -RequireTrackedSources` from a local commit to exclude untracked source.
- Completed source/runtime changes default to ARM64 build, backup of the formal executable, overwrite and restart unless the user explicitly excludes those actions. Keep `Core/ProductIdentity.cs`, artifacts and new changelog records version-aligned.
- Keep only the two most recent prior formal ARM64 versions as rollback backups; the deployed version is not counted. Put new rollback copies in `_build/backups/`, one verified executable per version when root and Release hashes match. Prune older confirmed rollback executables to the Recycle Bin only after the new process is verified running and both retained hashes are checked. Do not prune source snapshots, settings, runtime data, test artifacts, or Git history.
- Start the deployed resident with `Start-DesktopAssistant.ps1` to detach its lifetime from the agent/terminal job; direct child execution is only for bounded tests and `--stop`.
- Documentation-only checks: `Docs/AGENTS.md` Gate, JSONL/path/reference/version validation and `git diff --check`; never overwrite the executable just to validate documentation or metadata.


