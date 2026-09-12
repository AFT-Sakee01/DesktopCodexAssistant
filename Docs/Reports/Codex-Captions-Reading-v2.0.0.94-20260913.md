# Caption reading verification

版本：2.0.0.94。验证时间：2026-09-13T03:49:56.144288+09:00。执行模型：Codex。

范围：字幕操作板新增六项能力的控制入口；轻量管道消费原文状态修订、保留未翻译句，并分离显示与文章接收。

验证结果：十组全量测试退出码均为 0；最终 ARM64 2.0.0.94 候选 --test 再次通过。字幕操作入口渲染已检查；受限命令菜单完整性、隐藏时文章继续更新、原地修订、清除后迟到修订不复活及旧游标推进均通过。两份实际程序集在隔离 SID 管道完成状态/阅读/隐藏/启停/原文文章/新话题联调。

## Commands
- `DesktopCodexAssistant.exe --test`
- `DesktopCodexAssistant.exe --test-codex-task-monitor`
- `DesktopCodexAssistant.exe --test-logger`
- `DesktopCodexAssistant.exe --test-layout`
- `DesktopCodexAssistant.exe --test-settings-bindings`
- `DesktopCodexAssistant.exe --test-specboard-manager`
- `DesktopCodexAssistant.exe --test-settings-open-close`
- `DesktopCodexAssistant.exe --test-display-recovery`
- `DesktopCodexAssistant.exe --test-radar-display-lifecycle`
- `DesktopCodexAssistant.exe --test-operation-panel`
- `DesktopCodexAssistant.exe --render-captionsboard --out _build/caption-enhancements/render`
- `Windows PowerShell 5.1 _build/caption-enhancements/bridge-check.ps1`
- `python Docs/validate_docs.py`
- `git diff --check`

## Evidence and limits
- DCA 十组结果：`_build/caption-enhancements/dca-full-results.json`；最终核心检查：`_build/caption-enhancements/dca-final-test.log`（DCA 工作区）。
- 独立测试日志、渲染和模型 smoke 记录位于 DCA 工作区 `_build/caption-enhancements/`；独立渲染位于其 `_build/reading/render/`。
- 规范协议两份 SHA256 均为 3B1107AE974C08CF157AF6F5615DE849B5525E0C94787E5D210CC60E5C7F9C7D。
- 最初 DCA 全量运行受到沙箱 LOCALAPPDATA 权限影响，正常用户权限下重跑通过。菜单测试的一次错误计数断言改为逐项命令断言后通过。跨程序集测试必须用 .NET Framework 宿主；PowerShell 7 不支持该框架管道 ACL 构造器，Windows PowerShell 5.1 验证通过。
- 未进行发声的 Windows ASR 合成语音测试，以免打扰用户；未改动 ASR 采集实现。真实文字翻译首次超时、重试通过，不能据此保证所有冷加载请求都在 20 秒内完成。
- 多显示器选择及断开回退已实现，本机仅验证当前显示器环境；不宣称物理拔插过多屏。RichTextBox 不经 DrawToBitmap 绘制文字，文章 QA 另检查实际 Text 和滚动保持。
- 文章与上下文仍只在内存；部署重启不会自动保存旧字幕。术语表只保存用户主动填写的词条。实现与职责见本项目字幕架构 owner 文档。
