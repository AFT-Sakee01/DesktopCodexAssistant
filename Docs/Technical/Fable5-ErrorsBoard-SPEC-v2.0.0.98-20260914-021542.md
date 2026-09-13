# ERRORS 故障看板 执行规格（SPEC）

- 创建版本：`2.0.0.98`
- 生成模型：Fable5
- 状态：`draft`（阶段一窗口设计已实现并通过渲染验收；阶段二起待用户确认后执行）
- 目标（goal）：在左缘 Dock 增加第八个看板 **ERRORS**，集中显示三类故障——本程序状态、程序报错、系统报错——让"哪里不对劲"不再需要翻日志。

> 本文是快照文档：一经确认执行，正文不再修改；需求变化另发新版本文件。历史与验证证据进 `Docs/Maintenance/CHANGELOG.jsonl`。

---

## 1. 分阶段与当前进度

| 阶段 | 内容 | 状态 |
|---|---|---|
| 一 | 窗口设计：数据契约 + 绘制 + 离线渲染 CLI + 布局自检 | **已完成**（本次交付） |
| 二 | 接入左缘 Dock 第八角色：tab、生命周期、设置键、布局编辑器、迁移 | 待确认 |
| 三 | 三个采集器：自检、进程监视、系统事件日志 | 待确认 |
| 四 | 设置 UI、文档与索引、验证、正式部署 | 待确认 |

阶段一**不改变正式 exe 的运行时行为**：没有任何运行时代码构造 `ErrorsBoardForm`，只有 `--render-errorsboard` 会绘制它。因此阶段一不提升 `ProductIdentity.Version`、不写 CHANGELOG 变更记录、不覆盖正式 exe；版本提升与部署在阶段二一次性完成。另一个原因是执行时工作区存在其他代理的在建改动（Antigravity 额度监视，`Core/AntigravityQuotaMonitor.cs` 等未跟踪文件），此时提升版本或部署会把未完成的改动带进正式 exe。

---

## 2. 阶段一交付物（已实现）

| 文件 | 作用 |
|---|---|
| `Core/ErrorsBoardSnapshot.cs` | 只读投影：`ErrorsBoardSnapshot` / `ErrorsBoardSectionState` / `ErrorsBoardEntry` / `ErrorsBoardSeverity` / `ErrorsBoardSectionKind`，全部带 `Clone()` |
| `Core/ErrorsBoardForm.cs` | 表现层外壳：设置、尺寸、快照刷新、命中区、释放。**不含** dock 生命周期（阶段二补齐） |
| `Core/ErrorsBoardForm.Layout.cs` | 全部绘制：页眉、三张分区卡、页脚、强调边框；行槽分配与卡高解算 |
| `Core/ErrorsBoardForm.RenderSample.cs` | `--render-errorsboard` 的固定 fixture 与三张 PNG |
| `Build-Sources.json` | 四个新文件登记（构建清单必须与磁盘发现的 `.cs` 完全一致，否则构建报错） |
| `DesktopCodexAssistant.cs` | `--render-errorsboard --out <dir>` 分派 + `RenderErrorsBoardSamples`；`--test-operation-panel` 增加 `ErrorsBoardForm.RunSelfTest()` |

### 2.1 视觉与布局契约

- 沿用其他看板的视觉家族：`AppBackground` 底、`DesignTokens.Border` 发丝线、`UiFontCache` 像素字体（S(13)/S(9.6)/S(9)/S(8) 阶梯）、3 逻辑像素圆角强调边框。
- 角色强调色 = `DesignTokens.Colors.Danger`（红）。红色未被现有七个 dock 角色占用（Network 蓝、Workbench/SystemDay 橙、Guard 品红、CodexIq 青、ResetSpeed 黄、Captions 紫），且是故障看板唯一诚实的颜色。
- 页眉：最坏等级字形（`▲`/`●`）+ `ERRORS` + 白话摘要（"需要处理 4 项 · 观察 5 项"）+ 右侧 严重/警告/提示 三个计数胶囊。
- 三张分区卡：左侧竖条 = 该区最坏等级；卡头 = 标题 + 该区严重/警告计数 + 右对齐"来源 · 扫描时刻"；卡体 = 故障行。
- 故障行：等级圆点（未确认的严重项带光晕）→ 等宽时间列（今日 `HH:mm`，更早 `MM.dd`，纯 ASCII 单一字形，规避本项目已知的 CJK+拉丁混排基线漂移）→ 来源列 → 描述 → `×N` 重复徽标 → 错误码 chip。
- 空态与不可用态**必须不同**：无异常画绿点"未检测到异常 · 本轮检查 N 项"；采集器不可用画黄点"采集未启用 + 原因"。故障看板上"没有行"和"没有数据"不允许长得一样。
- 响应式：逻辑宽度 < 545 去掉错误码 chip；< 470 进一步压缩来源列。
- **行高全部来自 `MeasureLineHeight` 实测字体**，卡片再按自身矩形重算能放几行；字体比预期高时是丢一行，不是压到下一张卡上（根 `AGENTS.md` 禁止手猜像素高度的原因）。

### 2.2 已跑的验证

```powershell
# 隔离构建（git archive HEAD + 仅覆盖本次新增文件，避免把他人在建改动编进来）
.\Build-Arm64.ps1 -OutputPath <scratch>\_out\DesktopCodexAssistant.exe
.\_out\DesktopCodexAssistant.exe --render-errorsboard --out <scratch>\render
.\_out\DesktopCodexAssistant.exe --test-operation-panel
```

结果：ARM64 构建成功；三张 PNG 产出（`errors-board.png` 1296×800、`errors-board-clear.png` 1296×800、`errors-board-compact.png` 720×800，均为 2× 渲染）；`--test-operation-panel` 全部 PASS（含新增的 `ErrorsBoardForm.RunSelfTest`：行槽分配、卡高解算、绘制行数、快照等级上卷与深拷贝、时间列格式、等级配色可区分）。

---

## 3. 数据契约

```
ErrorsBoardSnapshot
  UpdatedLocal/UpdatedKnown  WindowHours(默认 24)  ScanIntervalSeconds(默认 60)
  Sections[3] = ErrorsBoardSectionState
      Kind(AppStatus|Program|System)  Title  SourceLabel  ScanLocal/ScanKnown
      ChecksRun  CollectorAvailable  UnavailableReason
      Entries[] = ErrorsBoardEntry
          Key  Severity(Ok|Info|Warning|Critical)  TimeLocal/TimeKnown
          Source  Message  Code  Repeats  Acknowledged
```

约束：

1. 看板只画被交给它的克隆快照，**自身不发起任何 I/O**，与 `CodexIqBoardForm` / `SystemDayBoardForm` 的 cache-only 契约一致；页脚"重新扫描"按钮只是请求 owner 的强制刷新 token，不在 UI 线程做采集。
2. `Key` 由采集器用「来源 + 错误码 + 归一化描述」生成，是去重、`Repeats` 累加与"已确认"状态的唯一标识。
3. 排序：先 `Severity` 降序，再时间降序；`Acknowledged` 的行降到本区末尾。

---

## 4. 三个采集器

### 4.1 本程序状态（`自检`）

**原则：零新增探测。** 这一区只汇总进程内已有 owner/reader 的既有状态，不为了自检去多发一次网络或磁盘请求。

| 检测项 | 数据来源（已存在） | 判定 | 等级 | code |
|---|---|---|---|---|
| Claude 额度未接入 | `ClaudeCodeUsageReader` / `ClaudeCodeUsageScheduler` 最近结果 | 无 setup-token / 401 / 连续 3 次失败 | Critical | `NOAUTH` |
| Codex 雷达数据陈旧 | `CodexRadarForm` 缓存时间戳 | 缓存年龄 > 24h | Warning | `STALE` |
| Codex IQ 源停更 | 同上（IQ 投影） | 上游数据日期落后 > 7d | Warning | `STALE` |
| 字幕桥断开 | `CaptionBridgeClient` 连接状态 | 断开 > 60s / 重连 ≥ 3 次 | Warning / Info | `PIPE` |
| NPU 与本机不匹配 | 设备家族判定 vs 实际硬件标识 | 不在 UX3407N/UX3607O 校准名单 | Warning | `NPU-MISS` |
| 后台读取器停摆 | 各 reader 的 last-success 时间 | 超过期望间隔 ×3 未成功 | Warning | `STALL` |
| 未处理异常 / Fatal | `Logger` 错误通道指纹（`logs/error.jsonl`） | 窗口内出现 Fatal 或未处理异常 | Critical | 指纹前 8 位 |
| 设置或日志写入失败 | `WidgetSettings` 保存结果、`Logger` 写失败计数 | 任一失败 | Critical | `IO` |
| GUARD 未按预期生效 | `GuardRuntime` 状态 | 已启用但底层调用失败 | Warning | `GUARD` |

实现落点：新增 `Core/ErrorsSelfCheckCollector.cs`，由 `WidgetForm` 在既有 tick 上驱动（合并周期 5s），产出 `AppStatus` 分区。

### 4.2 程序报错（`进程监视`）

| 类别 | 数据来源 | 判定 | 等级 |
|---|---|---|---|
| 崩溃 / 意外退出 | `Application` 事件频道：`Application Error`(1000)、`Windows Error Reporting`(1001)、`.NET Runtime`(1026) | 取 faulting application name 与异常代码（如 `0xC0000005`）；同名同码 24h 内累加 `Repeats` | Critical |
| 内存占用异常 | 周期采样 `Process.WorkingSet64`（复用 `SoftwareRuntimePresence` / `PdhSampler` 的采样节拍） | 超过 max(该进程 24h 基线中位数 ×2，绝对阈值) 且连续 ≥3 个采样点 | Warning |
| 磁盘读写异常 | `GetProcessIoCounters`（`Interop/NativeMethods.cs` 补 P/Invoke）差分 | 10 分钟窗口内读写合计 > 阈值（默认 4 GiB） | Warning |

监视名单：默认白名单（Codex / Claude / SeelenUI / Code.exe / 字幕翻译器 / 浏览器等常驻程序）+ 当前资源占用 Top-N，避免全量进程枚举的开销。名单可在设置里编辑。

崩溃这一类**必须**走事件日志：它是唯一不需要常驻挂钩其他进程、就能拿到"意外退出 + 错误码 + 时刻"的来源。

实现落点：`Core/ErrorsProcessWatchCollector.cs`。

### 4.3 系统报错（`系统事件日志`）

复用 `Core/IdleCpuDiagnostics.cs` 已经验证过的 `EventLogSession` / `EventLogQuery` / `EventLogReader` 路径（`System.Core.dll`，`System.Diagnostics.Eventing.Reader`）。

| 事件 | Provider / ID | 等级 | 文案示例 |
|---|---|---|---|
| 意外重启 | `Kernel-Power` 41 | Critical | 系统未正常关机后重启 · 疑似断电（含 BugcheckCode 时给出停止码） |
| 蓝屏 | `BugCheck` 1001 | Critical | 停止码 `0x0000007E` |
| 服务意外终止 | `Service Control Manager` 7034 / 7031 / 7000 / 7009 | Critical / Warning | 服务 X 已停止运行 |
| 磁盘错误 | `disk` 7/11/51/153、`Ntfs` 55、`storahci` 129 | Critical / Warning | 硬件工作不正常 |
| 硬件纠错 | `WHEA-Logger` 17/18/19/47 | Info / Warning | 已纠正的 PCIe / 内存错误 |
| 显示驱动恢复 | `Display` 4101（TDR） | Warning | 显示驱动已重置并恢复 |
| 处理器降频 | `Kernel-Processor-Power` 35/37 | Info | 因温度/功耗限制降频 |
| DCOM 权限 | `DistributedCOM` 10016 | Info | 权限设置未授予本地激活 |

- 查询限窗：`timediff(@SystemTime) <= 窗口毫秒` + `Level <= 3` + 每频道上限 N 条；后台线程执行，UI 只读快照。
- 增量：记录上次 `RecordId`，首次扫 24h，之后只取增量；挂起/恢复后强制一次全窗口扫描。
- 权限：只读 `System` / `Application` 频道（普通用户可读）。**不读 `Security` 频道**（需要管理员，且隐私敏感）。抛 `UnauthorizedAccessException` → `CollectorAvailable=false` + 原因文案，而不是显示"未检测到异常"。

实现落点：`Core/ErrorsSystemEventCollector.cs`。

### 4.4 降噪与持久化

- 指纹 = `provider|eventId|归一化参数`；10 分钟内同指纹只入一行并累加 `Repeats`，与 `Logger` 现有错误排重规则一致。
- 状态文件 `%LOCALAPPDATA%\DesktopCodexAssistant\errors-board-state.json`：只存指纹、计数、上次 `RecordId`、已确认项、内存基线。**不存事件正文**——避免把系统日志内容复制一份到本程序目录。
- 事件正文里的用户名、完整路径、命令行在生成 `Message` 时裁剪为文件名与提供者名。

---

## 5. 接入触点清单（阶段二）

| 文件 | 改动 |
|---|---|
| `Core/EdgeDockTabForm.cs` | `EdgeDockTabRole` 增加 `Errors`；`ResolveQueueAccent` 增加红色分支；角色自检常量 |
| `Core/LeftDockLayout.cs` | `DefaultQueueOrder`（插到队尾）、`ResolveTransparencyOverride`、`ResolveScaleOverride`、`IsRoleEnabled`、`ResolveConfiguredCenterY`、自动排布自检 |
| `Core/BurnInProtection.cs` | `ErrorsBoardSalt = 127`、`ErrorsBoardDockTabSalt = 131`（沿用素数序列，不与现有值冲突） |
| `Core/ErrorsBoardForm.cs` | 补 dock tab 生命周期、悬停展开、外部点击收起、自动隐藏、挂起/恢复、烧屏位移、`PositionForDisplay`——直接对照 `CodexIqBoardForm` 的同名成员移植 |
| `Core/OperationForm.ErrorsBoard.cs`（新增） | `PrepareForErrorsBoardOverlayShow`、provider 挂载、与其他左侧浮层的互斥收起 |
| `Core/WidgetForm.cs` | owner 生命周期 + `ErrorsSnapshotProvider` |
| `Core/GlobalLayoutEditorForm.cs` | 新增 `LeftDockTab.Errors` 项：布局项 19 → **20**（11 磁贴 + 8 dock tab + Operation） |
| `Settings/WidgetSettings.cs` | 见 §6：默认值、Clone、Load、Save、Normalize、迁移版本 |
| `Settings/Win11SettingsForm.cs` | ERRORS 分组；行高一律用 `GetSingleLineHeight` / `GetWrappedTextHeight` 累计，禁止手写 Y |
| `AGENTS.md`（根） | 拓扑不变量：七个 dock tab → 八个；19 个布局项 → 20；当前版本号 |
| `Docs/ErrorsBoard-Architecture.md`（新增 owner 文档） | 看板架构、采集边界、只读契约 |
| `Docs/Component-Refresh-Rules.md` | 三个采集器的间隔、单飞、冷却、手动 token、挂起/恢复行为（刷新语义的唯一 owner） |
| `Docs/Indexes/FEATURE_INDEX.jsonl`、`Docs/Interfaces/INTERFACE_INDEX.jsonl`、`Docs/Maintenance/CHANGELOG.jsonl` | 功能、接口/持久化文件/CLI、变更与部署记录 |

---

## 6. 新增设置键

`ErrorsBoardLeftDockEnabled`、`ErrorsBoardLeftDockTabCenterY`、`ErrorsBoardTransparencyOverridePercent`、`ErrorsBoardScaleOverridePercent`、`ErrorsBoardAutoHideSeconds`、`ErrorsScanIntervalSeconds`、`ErrorsWindowHours`、`ErrorsSelfCheckEnabled`、`ErrorsProcessWatchEnabled`、`ErrorsProcessWatchList`、`ErrorsMemoryBaselineMultiplier`、`ErrorsDiskBurstGib`、`ErrorsSystemEventEnabled`。

每个键都必须覆盖：默认值、`Clone`、`Load`、`Save`、`Normalize`、设置 UI、迁移版本、`--test-settings-bindings`。阶段二同时把 `ErrorsBoardForm` 里借用 `SpecBoard*` 的透明度/缩放覆写换成自己的键。

---

## 7. 刷新与调度（细则进 `Component-Refresh-Rules.md`）

| 采集器 | 间隔 | 备注 |
|---|---|---|
| 自检 | 5s 合并，跟随 owner 既有 tick | 零新增 I/O |
| 进程监视 | 30s 采样 | 复用既有采样节拍；异常判定即时 |
| 系统事件日志 | 60s 增量 | 后台线程、单飞、失败退避；挂起/恢复后强制全扫 |
| 手动"重新扫描" | 强制 token + 5s 冷却 | 看板可见时才允许 |

看板可见时快照 1s 刷新一次（只比对签名，无变化不重绘）；不可见时不驱动任何采集。

---

## 8. 验收标准

1. `--render-errorsboard` 三态 PNG 目视通过：无重叠、无越界、空态/不可用态可区分。
2. `--test-operation-panel`、`--test-layout`、`--test-settings-bindings`、`--test`、`--test-logger` 全绿。
3. 断网、无 setup-token、事件日志无权限三种情况下，对应分区显示"采集未启用 + 原因"，其余分区照常工作。
4. 看板隐藏时 CPU 占用与接入前无可测差异（`--diagnose-idle-cpu` 对比）。
5. `python .\Docs\validate_docs.py` 全绿 + `git diff --check` 干净。
6. ARM64 构建 → 备份正式 exe → 覆盖 → 重启 → 校验 PID/FileVersion/SHA256。

---

## 9. 待用户拍板的问题

1. **第八个梯形**：左缘自动排布会把现有七个 tab 压得更密。接受，还是把 ERRORS 做成"仅在有故障时出现"的动态 tab？
2. **进程监视范围**：默认白名单 + Top-N 够用，还是要全量进程？全量会显著抬高采样成本。
3. **交互深度**：本期行只读。是否需要点击行展开详情（完整事件 XML 摘要 / 跳转事件查看器）？
4. **跨重启去重**：是否允许把事件指纹与计数落盘（`errors-board-state.json`）？不落盘则每次重启会重复提示同一条历史故障。
5. **是否需要冒泡**：出现 Critical 时，ERRORS tab 是否变红/闪烁，或在右侧磁贴、托盘提示？
