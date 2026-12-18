using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

// 自检进程的运行数据隔离。
//
// 原因：自检进程与常驻实例本来共用 %LOCALAPPDATA%\DesktopCodexAssistant。自检里预期内的异常
// （例如 CodexTaskPresentation.RunSelfTest 故意抛的 provider failure）和任何失败的自检都会经
// Program.LogException 落进正式的 error.log，排障时读这份日志的人和代理会把它们当成真实故障；
// `--test` 还会创建真实的 WidgetForm 并启动 headless Radar owner，把自己的样本追加进常驻实例的
// 历史 JSONL 和探测日志。
//
// 做法：执行自检的进程把整个数据根目录（Logger.DirectoryPath，所有运行数据路径都由它派生）
// 指向系统临时目录下一个本次运行独占的目录，读和写一起改。转交进程创建目录、通过环境变量交给
// 私有桌面上的子进程，并在子进程退出后删除——删除方活得比写入方久，子进程崩溃或被作业杀掉也照样清理。
//
// 边界与约束：
// - 只在 SelfTestDesktopIsolation 已经确认"本进程就是执行自检的进程"之后生效（Program.Main 里
//   TryRelay 返回 false 的那条路径）；正常启动、--render-*、--guard、--balances、--diagnose-* 从不调用。
// - 读也被隔离：自检看不到正式的 settings.ini、缓存和 DPAPI 凭据文件（Claude setup-token、DeepSeek key、
//   日历订阅链接），等同于一台全新机器。自检需要的输入必须自己构造，不能依赖用户的真实状态。
// - 只管本程序的数据根目录。其他程序的文件（~/.codex、~/.claude、翻译器）、注册表、命名管道和
//   命名互斥量仍与正式进程相同。
// - 必须在第一条日志之前调用：缓冲的 INFO 写入刷盘时刻的目录。
// - 建不出隔离目录就以 IsolationFailureExitCode 失败，绝不退回正式目录。
// - 转交进程被外部强杀时没有人清理；下一次创建目录时顺带删掉超过 StaleDirectoryAge 的遗留目录。
internal static class SelfTestDataIsolation
{
    internal const string DirectoryEnvironmentVariable = "DCA_SELFTEST_DATA_DIRECTORY";

    private const string DirectoryNamePrefix = ProductIdentity.MachineName + "-SelfTestData-";
    private const int DeleteAttempts = 5;
    private const int DeleteRetryMilliseconds = 100;
    // 远长于任何一次自检的运行时间，所以并发运行中的另一次自检的目录不会被误删。
    private static readonly TimeSpan StaleDirectoryAge = TimeSpan.FromHours(24);

    // 当前进程生效的隔离根目录；未隔离时为 null。
    internal static string ActiveDirectory { get; private set; }

    // 转交进程调用：创建目录并写入环境变量，随后创建的子进程继承它。失败时已向 stderr 报告。
    internal static bool TryCreateForChild(out string directory)
    {
        directory = null;
        try
        {
            directory = CreateDirectory();
            Environment.SetEnvironmentVariable(DirectoryEnvironmentVariable, directory);
            return true;
        }
        catch (Exception ex)
        {
            ReportFailure(ex);
            return false;
        }
    }

    // 执行自检的进程调用。返回 false 表示隔离没有建立，调用方必须直接退出而不运行任何自检。
    internal static bool TryActivate()
    {
        try
        {
            string inherited = Environment.GetEnvironmentVariable(DirectoryEnvironmentVariable);
            bool ownsDirectory = false;
            string directory;
            // 环境变量只是转交进程的声明；真正的判据是它指向临时目录下一个带本程序前缀的现存目录，
            // 否则一个残留或手工设置的变量就能把自检数据引到任意位置。
            if (IsIsolationDirectory(inherited) && Directory.Exists(inherited))
            {
                directory = Path.GetFullPath(inherited);
            }
            else
            {
                // 没有转交进程（--selftest-user-desktop）：自己创建，自己在退出时清理。
                directory = CreateDirectory();
                ownsDirectory = true;
            }

            Logger.RedirectStorageForSelfTest(directory);
            ActiveDirectory = directory;
            if (ownsDirectory)
            {
                AppDomain.CurrentDomain.ProcessExit += delegate
                {
                    // 先让各日志把缓冲落进隔离目录再删；它们各自的 ProcessExit 处理随后变成空操作。
                    // 之后仍有线程写日志会重建目录——尽力而为，遗留目录由 SweepStaleDirectories 回收。
                    try
                    {
                        Logger.Shutdown();
                        NetworkCheckHistoryLogger.Shutdown();
                        QuotaDecisionHistoryLogger.Shutdown();
                    }
                    catch
                    {
                    }

                    Delete(directory);
                };
            }

            return true;
        }
        catch (Exception ex)
        {
            ReportFailure(ex);
            return false;
        }
    }

    // 尽力删除；只删除确实由本类创建的目录。子进程或其后代刚退出时文件句柄可能还没释放，所以重试几次。
    internal static void Delete(string directory)
    {
        if (!IsIsolationDirectory(directory))
        {
            return;
        }

        for (int attempt = 0; attempt < DeleteAttempts; attempt++)
        {
            try
            {
                if (!Directory.Exists(directory))
                {
                    return;
                }

                Directory.Delete(directory, true);
                return;
            }
            catch
            {
                Thread.Sleep(DeleteRetryMilliseconds);
            }
        }
    }

    internal static void RunSelfTest()
    {
        string root = ActiveDirectory;
        if (string.IsNullOrEmpty(root) || !IsIsolationDirectory(root) || !Directory.Exists(root))
        {
            throw new InvalidOperationException(
                "Self-test data isolation is not active: root=" + (root ?? "null"));
        }

        string formalRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            ProductIdentity.MachineName);
        List<KeyValuePair<string, string>> paths = new List<KeyValuePair<string, string>>();
        paths.Add(new KeyValuePair<string, string>("Logger.DirectoryPath", Logger.DirectoryPath));
        paths.Add(new KeyValuePair<string, string>("Logger.LogPath", Logger.LogPath));
        paths.Add(new KeyValuePair<string, string>("Logger.ErrorLogPath", Logger.ErrorLogPath));
        paths.Add(new KeyValuePair<string, string>("Logger.GfwProbeLogPath", Logger.GfwProbeLogPath));
        paths.Add(new KeyValuePair<string, string>("NetworkCheckHistoryLogger.LogPath", NetworkCheckHistoryLogger.LogPath));
        paths.Add(new KeyValuePair<string, string>("QuotaDecisionHistoryLogger.LogPath", QuotaDecisionHistoryLogger.LogPath));
        paths.Add(new KeyValuePair<string, string>("UiHangWatchdog.LogPath", UiHangWatchdog.LogPath));
        paths.Add(new KeyValuePair<string, string>("WidgetSettings.SettingsPath", WidgetSettings.SettingsPath));
        paths.Add(new KeyValuePair<string, string>("FatalRestartBudget.StatePath", FatalRestartBudget.StatePath));
        paths.Add(new KeyValuePair<string, string>("ErrorsBoardCollector.StatePath", ErrorsBoardCollector.StatePath));
        paths.Add(new KeyValuePair<string, string>("CodexAccountStore.ResolveRoot", CodexAccountStore.ResolveRoot()));
        paths.Add(new KeyValuePair<string, string>(
            "CaptionsBoardForm.ResolveArticleExportDirectory",
            CaptionsBoardForm.ResolveArticleExportDirectory()));
        // 这两个存储的默认路径只在构造时解析，所以用默认构造实例取证；它们在隔离目录里读不到任何历史。
        using (SystemDayHistoryStore systemDay = new SystemDayHistoryStore())
        {
            paths.Add(new KeyValuePair<string, string>("SystemDayHistoryStore", systemDay.RootPathForDiagnostics));
        }

        using (CodexQuotaHistoryStore quotaHistory = new CodexQuotaHistoryStore())
        {
            paths.Add(new KeyValuePair<string, string>("CodexQuotaHistoryStore", quotaHistory.PathForDiagnostics));
        }

        for (int i = 0; i < paths.Count; i++)
        {
            if (!IsUnder(paths[i].Value, root) || IsUnder(paths[i].Value, formalRoot))
            {
                throw new InvalidOperationException(
                    "Self-test data isolation leak: " + paths[i].Key + " resolves to " + (paths[i].Value ?? "null") +
                    " outside " + root);
            }
        }

        // 走一遍真实的错误写入路径：这正是过去污染正式 error.log 的那条路径。
        string marker = "selftest-data-isolation-" + Guid.NewGuid().ToString("N");
        Logger.Error(new InvalidOperationException(marker));
        string isolatedErrorLog = Path.Combine(root, "error.log");
        if (!File.Exists(isolatedErrorLog) ||
            File.ReadAllText(isolatedErrorLog).IndexOf(marker, StringComparison.Ordinal) < 0)
        {
            throw new InvalidOperationException("Self-test data isolation: the error log did not land in " + root);
        }

        Console.WriteLine(
            "Self-test data isolation: PASS root=" + root +
            " checked_paths=" + paths.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static string CreateDirectory()
    {
        SweepStaleDirectories();
        string directory = Path.Combine(
            Path.GetFullPath(Path.GetTempPath()),
            DirectoryNamePrefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static void SweepStaleDirectories()
    {
        try
        {
            DateTime cutoffUtc = DateTime.UtcNow - StaleDirectoryAge;
            string[] candidates = Directory.GetDirectories(Path.GetTempPath(), DirectoryNamePrefix + "*");
            for (int i = 0; i < candidates.Length; i++)
            {
                try
                {
                    if (IsIsolationDirectory(candidates[i]) &&
                        Directory.GetCreationTimeUtc(candidates[i]) < cutoffUtc)
                    {
                        Directory.Delete(candidates[i], true);
                    }
                }
                catch
                {
                }
            }
        }
        catch
        {
            // 清理遗留目录只是顺手的事，不能成为自检不运行的理由。
        }
    }

    // 递归删除和重定向都只接受"临时目录的直接子目录且带本程序前缀"的路径。
    private static bool IsIsolationDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            string fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string tempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string name = Path.GetFileName(fullPath);
            return name.Length > DirectoryNamePrefix.Length &&
                name.StartsWith(DirectoryNamePrefix, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Path.GetDirectoryName(fullPath), tempRoot, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsUnder(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(root))
        {
            return false;
        }

        string fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(fullPath, fullRoot, StringComparison.OrdinalIgnoreCase) ||
            fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static void ReportFailure(Exception ex)
    {
        NativeMethods.AttachToParentConsole();
        Console.Error.WriteLine(
            "Self-test data isolation failed (" + ex.GetType().Name + ": " + ex.Message +
            "). The self-test was not run; it never falls back to the formal data directory.");
    }
}
