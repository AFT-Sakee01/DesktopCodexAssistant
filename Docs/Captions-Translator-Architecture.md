# Captions translator architecture

适用版本：2.0.1.06
一句话定位：DCA 是独立 DCA-Livetranslator 的轻量字幕显示与控制客户端。

## Ownership
Windows Live Captions supplies speech recognition. DCA-Livetranslator captures its text, sends bounded non-streaming translation requests directly to local GenieX and owns contexts, configuration, service lifecycle, standalone windows and the memory-only article. DCA owns its existing caption strip, board, positioning and separate in-memory article projection.

## Bridge
`Core/BridgeProtocol.cs` is a source copy of the independent project's canonical contract, verified by SHA-256 before release. The wire uses schema_version 1, a current-user named pipe, a four-byte length and bounded UTF-8 JSON. The server restricts its ACL to the current SID and denies Network SID access. No shared DLL or DCA runtime reference is required.
`CaptionBridgeClient` sends short-lived bounded requests on worker threads. `TranslatorCaptionReader` consumes session IDs and article revision cursors. article_supported peers deliver source records and pending/translated/skipped/canceled/failed states; CaptionTranscript.Upsert updates by (session, record_id), preserving sentence order. Older peers retain completed-pair append compatibility. Both cursors survive reconnect and local Clear; late revisions of cleared records are suppressed. Snapshots are cloned before presentation. Independent-only mode withholds captions from DCA; status remains available.
`TranslatorControlReader` maps cached remote status to the board's existing shape and sends start/pause, model/context/source commands and open-settings. DCA never changes independent settings files. `LiveCaptionsWindowTidy` forwards only a user's explicit collapse command.

ERRORS 断连健康监测只跟踪已确认运行的字幕会话；未启动/待命时的 status 或 poll 失败不会累计重连告警。确认停止或成功恢复后清除故障，活跃会话传输失败仍保留断连起点。实现与诊断字段见 `ErrorsBoard-Architecture.md`。

## Output and lifetime
Modes are auto, standalone, dca and both. Auto uses DCA while its live UI provides display readiness, and falls back to the standalone strip after a missed lease. Exact refresh/lease rules belong to `Component-Refresh-Rules.md` §8.6. The independent program starts in standby; closing its main window leaves the tray. DCA exit does not stop it. GUARD recovery also restores standby. Shared GenieX is never terminated by either program's normal exit.

## Privacy and deployment
Caption bodies/context/articles remain in memory; export is explicit. DCA's existing article export remains its only text write path. Standalone export belongs to that program. Runtime logs contain status metadata only. The legacy translator/proxy installation is retained but is not used by this pipeline.
Independent source and executable: `E:/Codexproject/desktopdata/DCA-Livetranslator`. Configuration and metadata logs: `%LOCALAPPDATA%/DCA-Livetranslator`. DCA retains its existing identity and storage root. Both builds are ARM64; formal DCA builds require tracked sources and the existing detached launcher.

## Captions operation board
The footer's 字幕操作 menu in `Core/CaptionsBoardForm.Commands.cs` exposes new topic (retain article), temporary hide/restore both strips, full article, all four output routes, independent reading controls, shared idle-hide interval, glossary editor, global shortcut editor, translation settings and diagnosis/recovery. Detailed editors belong to DCA-Livetranslator and open via allowlisted settings_page commands; DCA adds no permanent window or layout slot. Existing board model/context/start-pause and local strip controls remain available. The toolbar labels the count as 上限. 字幕操作 → 翻译上下文 selects source-only (default), translation-only or bilingual through context_format; it shows the owner's last request usage, available sentence count, saved ceiling and budget truncation flag, and links to the advanced settings page. Older translator peers without context_format have switching disabled and show usage as unavailable, not zero. Settings are still owned and persisted by the translator; the protocol source copies remain identical. Context modes do not change either article's contents.

The menu uses DCA dark colors. Commands execute on workers under the board's existing single-operation gate. While any menu/submenu is open, dock hover/timeout/outside-click dismissal is suspended; closing consumes the menu click before dismissal resumes. No UI paint performs pipe I/O.

Independent article has search, copy-current-sentence, source/translation/bilingual views and pause-on-scroll with return-to-latest. DCA's preview includes untranslated source statuses and retains its own 4000-entry ceiling; the independent full article holds 10000 source records. Neither is persisted automatically. New topic resets translation context and cancels stale work while retaining both articles. DCA clear is local and does not reset the translator's context.

`display_hidden` suppresses DCA text/settled display while article revisions still arrive. `temporarily_hidden` is the user's toggle; idle hiding is separately computed by the independent engine. Diagnostics distinguish missing/unresolved capture, waiting for a model and failed translation; DCA connection readiness and shortcut conflicts are displayed. Retry/reconnect commands remain owner actions; DCA never launches ASR or hosts a second model.

## Starting translation from the board
`TranslatorControlReader.TryToggleTranslatorRunning` validates the command response's running flag rather than an independently refreshed cache. Explicit Start also restores a temporary remote hide using the existing bridge control, while preserving the selected output mode.

On confirmed Start, `CaptionsBoardForm.CompleteTranslatorPresentation` persists `CaptionOverlayEnabled=true` and `CaptionOverlayDisplayEnabled=true`, preserving geometry and reading settings. The `TranslationStarted` callback routes through `OperationForm.CaptionTranslationStarted` to `WidgetForm.OnCaptionTranslationStarted`; the host immediately prepares its existing caption surface and requests normal presentation. No extra surface is introduced. With no actual caption text, the strip stays empty/hidden until text arrives.

The board header's right side displays the green text “翻译程序已成功启动” after running-state confirmation. Failed startup does not enable the strip or claim success; pause clears the confirmation. Save failure remains visible as a settings error and does not notify the host with stale preferences. Output is still subject to selected routing and display suspension.

The context submenu exposes the independent program's default-on rolling compression switch via context_compression and shows metadata-only summary state. Enabled compression means the configured recent raw sentence count plus memory; the saved count remains the ceiling used when compression is off. Older peers without context_compression_supported cannot receive this command. The submenu opens custom compression parameters through settings_page:advanced and projects compression_recent_sentences (fallback 3 for older peers). Additive settings_json is only used by explicit translator config commands and is absent from routine snapshots; the full settings CLI belongs to the translator. DCA does no summarization and never receives, reads or stores the summary body.
