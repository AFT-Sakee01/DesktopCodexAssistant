# Captions translator architecture

适用版本：2.0.0.91
一句话定位：DCA 是独立 DCA-Livetranslator 的轻量字幕显示与控制客户端。

## Ownership
Windows Live Captions supplies speech recognition. DCA-Livetranslator captures its text, sends bounded non-streaming translation requests directly to local GenieX and owns contexts, configuration, service lifecycle, standalone windows and the memory-only article. DCA owns its existing caption strip, board, positioning and separate in-memory article projection.

## Bridge
`Core/BridgeProtocol.cs` is a source copy of the independent project's canonical contract, verified by SHA-256 before release. The wire uses schema_version 1, a current-user named pipe, a four-byte length and bounded UTF-8 JSON. The server restricts its ACL to the current SID and denies Network SID access. No shared DLL or DCA runtime reference is required.
`CaptionBridgeClient` sends short-lived bounded requests on worker threads. `TranslatorCaptionReader` consumes session IDs and entry sequence IDs, appends each completed pair once, and retains its cursor on reconnect and local article Clear. Snapshots are cloned before presentation. Independent-only mode withholds captions from DCA; status remains available.
`TranslatorControlReader` maps cached remote status to the board's existing shape and sends start/pause, model/context/source commands and open-settings. DCA never changes independent settings files. `LiveCaptionsWindowTidy` forwards only a user's explicit collapse command.

## Output and lifetime
Modes are auto, standalone, dca and both. Auto uses DCA while its live UI provides display readiness, and falls back to the standalone strip after a missed lease. Exact refresh/lease rules belong to `Component-Refresh-Rules.md` §8.6. The independent program starts in standby; closing its main window leaves the tray. DCA exit does not stop it. GUARD recovery also restores standby. Shared GenieX is never terminated by either program's normal exit.

## Privacy and deployment
Caption bodies/context/articles remain in memory; export is explicit. DCA's existing article export remains its only text write path. Standalone export belongs to that program. Runtime logs contain status metadata only. The legacy translator/proxy installation is retained but is not used by this pipeline.
Independent source and executable: `E:/Codexproject/desktopdata/DCA-Livetranslator`. Configuration and metadata logs: `%LOCALAPPDATA%/DCA-Livetranslator`. DCA retains its existing identity and storage root. Both builds are ARM64; formal DCA builds require tracked sources and the existing detached launcher.
