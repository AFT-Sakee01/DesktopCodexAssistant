# Docs 维护规则

适用版本：2.0.1.34
本文件管 `Docs/`、`README.md` 与三套索引；与根 `AGENTS.md` 冲突时以根规则为准。

继承全局规则；通用索引字段、更新时机和 SPEC 生命周期见 `sakees-coding-skills` 的 `references/index-schemas.md`，维护记录字段、词表及追加规则见 `references/changelog.md`，按需读取。以下只保留项目补充与例外，不复制通用规则。

## 文档 owner 地图

下表路径相对项目根。修改对应主题时更新 owner，其他文档只引用；新增主题须在此登记，已有主题不得另建副本。

| 文档 | 唯一负责的主题 |
|---|---|
| `AGENTS.md` | 项目约束、运行时不变量、构建/部署/验证、当前版本 |
| `Docs/AGENTS.md` | 文档规则、owner 地图及项目格式例外 |
| `README.md` | 产品概览、安装/卸载、CLI 一览 |
| `Docs/Component-Refresh-Rules.md` | 全部刷新间隔、定时器归属、手动 token、网络事件失效、单飞、冷却、测试刷新及挂起/恢复 |
| `Docs/Performance-And-Window-Runtime.md` | 分层窗口、渲染缓冲、烧屏防护、性能模式、显示恢复 |
| `Docs/CodexRadar-Architecture.md` | headless Radar owner、Codex/Claude 双 family、缓存与只读投影 |
| `Docs/Codex-ClaudeRadar-Architecture.md` | Claude 官方额度、缓存、CLD tile、服务健康边界 |
| `Docs/NetworkMonitor-Architecture.md` | Network Dock |
| `Docs/PowerThermal-Architecture.md` | Power/Thermal owner |
| `Docs/ErrorsBoard-Architecture.md` | ERRORS 三分区、采集/投影边界及元数据状态文件 |
| `Docs/WslGitBoard-Architecture.md` | WSL 发行版、Podman 应用、Git 工作树与仓库选择 |
| `Docs/CalendarBoard-Architecture.md` | 日历看板、ICS 订阅接入、两种视图、内部日程与隐私边界 |
| `Docs/SystemDayBoard-Architecture.md` | 系统日记、按日历史、峰值/热区数据契约 |
| `Docs/Captions-Translator-Architecture.md` | 字幕程序与 DCA 的职责、管道、显示及数据边界 |
| `Docs/Fable5-CenterWidgets-Architecture.md` | 中央小组件板块：时钟的版式、对时调度、层级、显隐与成本边界 |
| `Docs/Hardware-Support.md` | 硬件支持与设备家族差异 |
| `Docs/Interface-And-Reuse-Resources.md` | 可复用资源/助手的人读参考，机器登记见接口索引 |
| `Docs/Guard-CLI.md` | GUARD CLI、退出码、JSON 字段与代理调用契约 |
| `Docs/SpecBoard-Architecture.md` | Spec 账本读取、对账、窗口、交互及只读边界 |
| `Docs/Indexes/FEATURE_INDEX.jsonl` | 功能定位、设置键、关联接口、推荐测试 |
| `Docs/Interfaces/INTERFACE_INDEX.jsonl` | 接口与持久化资源 |
| `Docs/Technical/` + `INDEX.jsonl` | SPEC、GoalSpec、变更总结等版本化快照 |
| `Docs/Maintenance/CHANGELOG.jsonl` | 变更、部署、确认问题及历史 |
| `Docs/Reports/` | 诊断、性能等归档报告 |

下列文件仅供历史追溯，非必读材料；不得采用其中的旧窗口、命令、设置或验收要求：

| 历史快照（均在 `Docs/`） | 当前 owner |
|---|---|
| `Fable5-Frontend-Rendering-Technical.md` | 运行时架构与对应模块架构 |
| `Fable5-Data-Sources-And-Caching-Technical.md` | 接口索引、刷新规则及两份 Radar 架构 |
| `Claude-EvenRow-DialCard-Technical.md` | 两份 Radar 架构 |

## 命名与同步

- 模型前缀遵循根规则的创建者豁免；`AGENTS.md`、`README.md` 等功能性文件名除外。文件名不含空格、中文或 `-final`/`-new`/`-v2` 等相对词；历史文件不重命名。
- 活文档保留在 `Docs/<主题>-<类型>.md`，用 PascalCase，不带版本/日期；首两行为最后核对的 `适用版本：x.y.z.w` 和一句话定位，核对仍准确也刷新版本。
- SPEC：`Docs/Technical/<模型前缀>-<主题>-SPEC-v<版本>-<yyyyMMdd-HHmmss>.md`；GoalSpec 用全局命名；报告：`Docs/Reports/<分类>/<模型前缀>-<主题>-v<版本>-<yyyyMMdd>.md`。版本取创建时 `ProductIdentity.Version`，时间用本地时间；豁免模型可省前缀。索引/维护日志固定路径，不改名、不分卷。
- 活文档只写现状；引用文件和成员名，不用裸行号；常量同时写名称和值。删除失效段落，只有刻意保留的回滚路径可留下并标注门控旗标。
- 变更同步：刷新策略 → 刷新规则 owner；设置键 → FEATURE 的 `setting_keys` 与模块架构；URL/持久化文件/CLI/IPC → INTERFACE 与模块架构；窗口布局/绘制结构（非纯配色） → 模块架构；功能/入口/推荐测试 → FEATURE；版本 → 根 `Current version`。
- `ProductIdentity.Version`、根 `Current version`、新 CHANGELOG 的 `version`、受影响索引的 `updated_version` 保持一致。

## 索引与记录例外

沿用现有 schema，不新增私有字段；通用字段以开头所指技能为准。

- FEATURE 的 `feature_name` 用中文，`aliases` 保留中英检索词；纯视觉微调不动索引。
- INTERFACE 的 `kind` 限 `external_api` / `internal_api` / `command` / `event` / `service` / `config` / `file_format` / `resource_directory`；本项目 `direction` 兼容既有 `both`，不为统一而迁移历史行。
- 三个索引可更新现状；CHANGELOG 只能追加。索引废弃项先标 `deprecated` 并注明替代物，代码删除后标 `removed`，保留定位。
- CHANGELOG 使用技能的 13 个 `change_type`，历史越表值不回改；更正用 `correction` 引用原 `id`。部署独立记 `deployment`，包含备份/目标路径、版本与哈希核对证据。
- 所有技术快照登记 `Docs/Technical/INDEX.jsonl`，执行类用 `draft → approved → implemented / abandoned`，记录类为 `complete`；用户明确要求执行即批准，结束时必须回填状态。开始执行后正文不可改；GoalSpec 引用 SPEC 必须登记 `spec_path`、`spec_sha256`。

## 验证 Gate

任何 `Docs/**` 变更提交前运行：

```powershell
python .\Docs\validate_docs.py
git diff --check
```

必须无错误：JSONL 可解析、ID 唯一、必填字段完整、引用路径存在；FEATURE/INTERFACE 的 `status`、`added_version` 不得为空。FEATURE 入口符号无文本命中和历史 CHANGELOG 越表值仅警告，须识别是否与本次修改有关。

另查版本一致性、接口 `location`、跨索引关联、测试命令有效性、CHANGELOG 只追加及新记录词表/实际验证证据；不能以一次 Gate PASS 代替这些检查。
