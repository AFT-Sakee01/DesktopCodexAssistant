using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

// Test-only render harness for --render-errorsboard. The board's whole subject is state, so the
// sample paints the three states that actually differ: a loaded board with all three collectors
// reporting, an all-clear board, and the compact single-column fallback where the code chip and the
// wide source column are dropped.
internal sealed partial class ErrorsBoardForm
{
    internal static void RenderSamples(string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        RenderState(outputDir, "errors-board.png", 648, 400, CreateLoadedFixture());
        RenderState(outputDir, "errors-board-page2.png", 648, 400, CreateLoadedFixture(), 1);
        RenderState(outputDir, "errors-board-clear.png", 648, 400, CreateClearFixture());
        var unavailable = CreateClearFixture();
        unavailable.Sections[0].CollectorAvailable = false;
        unavailable.Sections[0].UnavailableReason = "Claude 凭据未接入";
        unavailable.Sections[2].CollectorAvailable = false;
        unavailable.Sections[2].UnavailableReason = "无权读取 System 事件频道";
        RenderState(outputDir, "errors-board-unavailable.png", 648, 400, unavailable);
        RenderState(outputDir, "errors-board-compact.png", 360, 400, CreateLoadedFixture());
    }

    private static void RenderState(string outputDir, string fileName, int logicalWidth, int logicalHeight, ErrorsBoardSnapshot fixture, int initialPage = 0)
    {
        WidgetSettings settings = WidgetSettings.CreateDefaults();
        settings.SpecBoardWidth = logicalWidth;
        settings.SpecBoardHeight = logicalHeight;
        settings.Normalize();
        using (ErrorsBoardForm form = new ErrorsBoardForm(settings, delegate { return fixture; }))
        {
            form.SetLayerScale(2.0f);
            form.Size = new Size(settings.SpecBoardWidth * 2, settings.SpecBoardHeight * 2);
            form.snapshot = fixture.Clone();
            for (int i = 0; i < form.sectionPages.Length; i++) form.sectionPages[i] = initialPage;
            using (Bitmap bitmap = new Bitmap(form.Width, form.Height, PixelFormat.Format32bppPArgb))
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                g.Clear(DesignTokens.Colors.AppBackground);
                form.DrawBoard(g);
                Rectangle copyBounds = form.copyHitBounds;
                if (copyBounds.IsEmpty || copyBounds.IntersectsWith(form.closeHitBounds) ||
                    copyBounds.Right > form.Width)
                    throw new InvalidOperationException("Errors footer copy hit bounds overlap or escape the board.");
                if (fixture.GetSection(ErrorsBoardSectionKind.System).Entries.Count > 4 &&
                    (form.previousPageBounds[2].IsEmpty || form.nextPageBounds[2].IsEmpty ||
                     form.sectionPages[2] != initialPage))
                    throw new InvalidOperationException("Errors page navigation bounds or initial page are incorrect.");
                string path = Path.Combine(outputDir, fileName);
                bitmap.Save(path, ImageFormat.Png);
                Console.WriteLine("Errors board -> " + path + " (" + form.Width + "x" + form.Height + ")");
            }
        }
    }

    private static ErrorsBoardSnapshot CreateClearFixture()
    {
        ErrorsBoardSnapshot snapshot = ErrorsBoardSnapshot.CreateEmpty();
        DateTime now = new DateTime(2026, 9, 14, 12, 41, 12);
        snapshot.UpdatedKnown = true;
        snapshot.UpdatedLocal = now;
        for (int i = 0; i < snapshot.Sections.Count; i++)
        {
            snapshot.Sections[i].ScanKnown = true;
            snapshot.Sections[i].ScanLocal = now.AddSeconds(-i * 7);
        }

        snapshot.GetSection(ErrorsBoardSectionKind.AppStatus).ChecksRun = 14;
        snapshot.GetSection(ErrorsBoardSectionKind.Program).ChecksRun = 23;
        snapshot.GetSection(ErrorsBoardSectionKind.System).ChecksRun = 6;
        return snapshot;
    }

    private static ErrorsBoardSnapshot CreateLoadedFixture()
    {
        ErrorsBoardSnapshot snapshot = ErrorsBoardSnapshot.CreateEmpty();
        DateTime now = new DateTime(2026, 9, 14, 12, 41, 12);
        snapshot.UpdatedKnown = true;
        snapshot.UpdatedLocal = now;

        ErrorsBoardSectionState app = snapshot.GetSection(ErrorsBoardSectionKind.AppStatus);
        app.ScanKnown = true;
        app.ScanLocal = now;
        app.ChecksRun = 14;
        AddEntry(app, ErrorsBoardSeverity.Critical, now.AddMinutes(-3), "Claude 额度", "读数未接入 · setup-token 已过期", "NOAUTH", 1);
        AddEntry(app, ErrorsBoardSeverity.Warning, now.AddMinutes(-97), "NPU 推理", "检测到 NPU 与本机型号不匹配，已降级为 CPU", "NPU-MISS", 1);
        AddEntry(app, ErrorsBoardSeverity.Warning, now.AddHours(-5), "Codex IQ 数据源", "上游停更 64 天，看板显示历史缓存", "STALE", 1);
        AddEntry(app, ErrorsBoardSeverity.Info, now.AddHours(-9), "字幕桥", "命名管道 3 次重连后恢复", "PIPE-R3", 3);

        ErrorsBoardSectionState program = snapshot.GetSection(ErrorsBoardSectionKind.Program);
        program.ScanKnown = true;
        program.ScanLocal = now.AddSeconds(-18);
        program.ChecksRun = 23;
        AddEntry(program, ErrorsBoardSeverity.Critical, now.AddMinutes(-44), "SeelenUI", "意外退出 · 今日第 2 次", "0xC0000005", 2);
        AddEntry(program, ErrorsBoardSeverity.Warning, now.AddMinutes(-139), "Code.exe", "常驻内存 6.4 GB · 超基线 2.1 倍", "MEM-HIGH", 1);
        AddEntry(program, ErrorsBoardSeverity.Warning, now.AddMinutes(-201), "MsMpEng.exe", "10 分钟写入 8.7 GB · 磁盘持续满载", "IO-BURST", 1);
        AddEntry(program, ErrorsBoardSeverity.Info, now.AddHours(-7), "Explorer.exe", "已自动重启一次", "RESTART", 1);

        ErrorsBoardSectionState system = snapshot.GetSection(ErrorsBoardSectionKind.System);
        system.ScanKnown = true;
        system.ScanLocal = now.AddSeconds(-52);
        system.ChecksRun = 6;
        AddEntry(system, ErrorsBoardSeverity.Critical, now.Date.AddHours(7).AddMinutes(14), "Kernel-Power", "系统未正常关机后重启 · 疑似断电", "41", 1);
        AddEntry(system, ErrorsBoardSeverity.Critical, now.AddDays(-1).Date.AddHours(23).AddMinutes(10), "Service Control", "Intel NPU Compute Service 意外终止", "7034", 1);
        AddEntry(system, ErrorsBoardSeverity.Warning, now.AddDays(-1).Date.AddHours(20).AddMinutes(2), "Disk", "Harddisk0 出现坏块重映射", "153", 1);
        AddEntry(system, ErrorsBoardSeverity.Info, now.AddDays(-2).Date.AddHours(18), "WHEA-Logger", "已纠正的 PCIe 总线错误", "17", 5);
        AddEntry(system, ErrorsBoardSeverity.Info, now.AddDays(-2).Date.AddHours(9), "DistributedCOM", "权限设置未授予本地激活", "10016", 4);
        return snapshot;
    }

    private static void AddEntry(
        ErrorsBoardSectionState section,
        ErrorsBoardSeverity severity,
        DateTime timeLocal,
        string source,
        string message,
        string code,
        int repeats)
    {
        section.Entries.Add(new ErrorsBoardEntry
        {
            Key = section.Kind.ToString() + "|" + source + "|" + code,
            Section = section.Kind,
            Severity = severity,
            TimeLocal = timeLocal,
            TimeKnown = true,
            Source = source,
            Message = message,
            Code = code,
            Repeats = repeats,
            Acknowledged = false
        });
    }
}
