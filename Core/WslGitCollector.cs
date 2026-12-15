using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal sealed class WslGitSnapshot
{
    internal string[] Running = new string[0], Branches = new string[0];
    internal string Distro = "", Architecture = "", Repository = "", Head = "", Commit = "", Upstream = "", Divergence = "";
    internal string EnvironmentNote = "正在读取运行环境…", PodNote = "", GitNote = "";
    internal int Staged, Modified, Untracked, Conflicts;
    internal DateTime Updated;
    internal Pod[] Pods = new Pod[0];

    internal sealed class Pod
    {
        internal string Name, Status;
        internal List<App> Apps = new List<App>();
        internal Pod Clone()
        {
            return new Pod { Name = Name, Status = Status, Apps = new List<App>(Apps) };
        }
    }

    internal struct App
    {
        internal string Name, State, Detail;
    }

    internal WslGitSnapshot Clone()
    {
        var copy = (WslGitSnapshot)MemberwiseClone();
        copy.Running = (string[])Running.Clone();
        copy.Branches = (string[])Branches.Clone();
        copy.Pods = Array.ConvertAll(Pods, p => p.Clone());
        return copy;
    }
}

// WidgetForm owns scheduling. The UI changes the target and visibility on its thread.
// A single worker may outlive a hide/switch, but only its original generation can publish.
internal sealed class WslGitCollector : IDisposable
{
    internal const int MaxRepositories = 16;
    private readonly OwnerOperationGeneration lifetime = new OwnerOperationGeneration();
    private volatile WslGitSnapshot published = new WslGitSnapshot();
    private string distro = "", repository = "";
    private DateTime nextUtc;
    private bool visible;
    private int busy;

    internal static string NormalizePaths(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var paths = new List<string>();
        foreach (string item in value.Split('|'))
        {
            string path = item.Trim();
            // Only local Linux paths are settings. Reject URLs, control characters and INI line breaks.
            if (path.Length > 1024 || path.Any(char.IsControl) || path.Contains("://") ||
                !(path.StartsWith("/", StringComparison.Ordinal) || path.StartsWith("~/", StringComparison.Ordinal))) continue;
            if (!paths.Contains(path)) paths.Add(path);
            if (paths.Count == MaxRepositories) break;
        }
        return string.Join("|", paths);
    }

    internal static string SelectedPath(WidgetSettings settings)
    {
        if (!string.IsNullOrEmpty(settings.WslGitRepositories))
            return settings.WslGitRepositories.Split('|')[settings.WslGitRepositoryNumber - 1];
        string path = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        return path.Length > 2 && path[1] == ':' ? "/mnt/" + char.ToLowerInvariant(path[0]) + path.Substring(2).Replace('\\', '/') : "";
    }

    internal WslGitSnapshot GetSnapshot() { return published.Clone(); }
    internal void RequestRefresh() { nextUtc = DateTime.MinValue; }
    internal void SelectDistro(string name)
    {
        distro = name;
        Reset();
    }

    internal void SetVisible(bool value)
    {
        if (visible == value) return;
        visible = value;
        Reset();
    }

    private void Reset()
    {
        lifetime.StopOrSuspend();
        published = new WslGitSnapshot();
        if (visible) lifetime.StartOrResume();
        RequestRefresh();
    }

    internal void Tick(WidgetSettings settings)
    {
        if (!visible) return;
        if (!LeftDockLayout.IsRoleEnabled(settings, EdgeDockTabRole.WslGit)) { SetVisible(false); return; }
        string path = SelectedPath(settings);
        if (repository != path) { repository = path; Reset(); }
        if (DateTime.UtcNow < nextUtc || Interlocked.CompareExchange(ref busy, 1, 0) != 0) return;
        nextUtc = DateTime.UtcNow.AddSeconds(15);
        string selected = distro;
        OwnerOperationLease lease = lifetime.Capture();
        Task.Run(delegate
        {
            try
            {
                WslGitSnapshot result = Read(selected, path, lease.CancellationToken);
                result.Updated = DateTime.Now;
                lifetime.TryExecuteCurrent(lease, delegate { published = result; });
            }
            catch (Exception)
            {
                // No raw process errors, paths or branch names enter application logs.
                lifetime.TryExecuteCurrent(lease, delegate
                {
                    published = new WslGitSnapshot { EnvironmentNote = "WSL 读取失败，请刷新", Updated = DateTime.Now };
                });
            }
            finally { Interlocked.Exchange(ref busy, 0); }
        });
    }

    public void Dispose() { visible = false; lifetime.Dispose(); }

    private static string Run(string arguments, string script, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "wsl.exe"), arguments)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardError = true, RedirectStandardOutput = true,
            StandardOutputEncoding = script == null ? Encoding.Unicode : Encoding.UTF8
        };
        // Keep the management CLI on its default UTF-16 output even when the parent shell
        // opts into UTF-8. Linux program output remains UTF-8.
        info.EnvironmentVariables.Remove("WSL_UTF8");
        using (var process = new Process { StartInfo = info })
        {
            var output = new StringBuilder();
            // Drain both streams concurrently. Bound the retained projection even for a large repo.
            process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
            {
                if (e.Data != null && e.Data.Length < 4096 && output.Length < 131072) output.AppendLine(e.Data);
            };
            process.ErrorDataReceived += delegate { };
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            try
            {
                if (script != null)
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(script.Replace("\r", ""));
                    process.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                }
                process.StandardInput.Close();
                var watch = Stopwatch.StartNew();
                while (!process.WaitForExit(100))
                {
                    token.ThrowIfCancellationRequested();
                    if (watch.ElapsedMilliseconds > (script == null ? 3500 : 10500)) return null;
                }
                process.WaitForExit();
                return process.ExitCode == 0 ? output.ToString() : null;
            }
            finally
            {
                // Only stop our client. Never terminate a distro, pod or application.
                if (!process.HasExited) process.Kill();
            }
        }
    }

    private static string[] Lines(string value)
    {
        return value.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
    }

    internal static WslGitSnapshot Read(string preferred, string path, CancellationToken token)
    {
        var data = new WslGitSnapshot { Repository = path };
        string list = Run("--list --running --quiet", null, token);
        if (list == null) { data.EnvironmentNote = "WSL 不可用或查询超时"; return data; }
        // Never pass an arbitrary settings string to wsl.exe. Only a running, non-internal
        // distribution from this scan can be selected, using its own default Linux user.
        data.Running = Lines(list).Select(x => x.Trim().TrimStart('\uFEFF'))
            .Where(x => x.Length > 0 && x.Length <= 128 && char.IsLetterOrDigit(x[0]) &&
                x.All(c => char.IsLetterOrDigit(c) || " ._-".Contains(c)) &&
                !x.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (data.Running.Length == 0) { data.EnvironmentNote = "没有运行中的用户发行版"; return data; }
        data.Distro = data.Running.Contains(preferred) ? preferred :
            data.Running.FirstOrDefault(x => x.StartsWith("Ubuntu", StringComparison.OrdinalIgnoreCase)) ?? data.Running[0];
        data.EnvironmentNote = "";
        string result = Run("--distribution " + (data.Distro.Contains(" ") ? "\"" + data.Distro + "\"" : data.Distro) + " --cd / --exec /usr/bin/timeout -k 1 9 /bin/sh -s",
            BuildScript(path), token);
        if (result == null) { data.EnvironmentNote = "发行版响应超时或命令不可用"; return data; }
        Parse(data, result);
        return data;
    }

    // stdin keeps paths out of the Windows command line. Quote as one POSIX literal, even
    // for single quotes or shell metacharacters. No eval, login shell or remote Git operations.
    internal static string BuildScript(string path)
    {
        bool home = path.StartsWith("~/", StringComparison.Ordinal);
        string literal = (home ? "\"$HOME\"/" : "") + "'" + (home ? path.Substring(2) : path).Replace("'", "'\\''") + "'";
        return "repo=" + literal + "\n" + @"
export LC_ALL=C GIT_OPTIONAL_LOCKS=0 GIT_TERMINAL_PROMPT=0 GIT_NO_LAZY_FETCH=1
printf 'arch %s  ·  %s\n' ""$(uname -m)"" ""$(uname -r | cut -d- -f1)""
if command -v podman >/dev/null; then
  if timeout 2 podman pod ps --format 'pod {{.Name}}|{{.Status}}' &&
     timeout 2 podman ps -a --pod --format 'app {{.PodName}}|{{.Names}}|{{.State}}|{{.Status}}|{{.IsInfra}}'; then
    echo pods-ok
  fi
else
  echo no-podman
fi
if ! command -v git >/dev/null; then echo no-git; exit 0; fi
if ! cd -- ""$repo"" 2>/dev/null; then echo no-directory; exit 0; fi
# Return only headers and aggregate counts. Never send changed file names or remote URLs.
( timeout 3 git -c core.fsmonitor=false -c core.hooksPath=/dev/null status --porcelain=v2 --branch --ahead-behind --untracked-files=normal --ignore-submodules=all &&
  echo complete ) | awk '
  /^# branch\./ {print}
  /^[12] / {if(substr($2,1,1)!=""."") s++; if(substr($2,2,1)!=""."") m++}
  /^\? / {n++}
  /^u / {u++}
  /^complete$/ {print ""counts"", s+0, m+0, n+0, u+0}'
timeout 1 git for-each-ref --sort=-committerdate --count=100 --format='ref %(objectname:short) %(refname:strip=2)' refs/heads
exit 0
";
    }

    internal static void Parse(WslGitSnapshot data, string payload)
    {
        var pods = new List<WslGitSnapshot.Pod>();
        var refs = new List<string>();
        data.PodNote = "Podman 查询失败";
        data.GitNote = "未找到工作树或读取超时";
        foreach (string line in Lines(payload))
        {
            int space = line.IndexOf(' ');
            string key = space < 0 ? line : line.Substring(0, space);
            string value = line.Substring(space + 1);
            switch (key)
            {
                case "arch": data.Architecture = value; break;
                case "no-podman": data.PodNote = "未安装 Podman"; break;
                case "pods-ok": data.PodNote = pods.Count == 0 ? "暂无 Pod" : ""; break;
                case "pod":
                    string[] meta = value.Split('|');
                    if (meta.Length == 2) pods.Add(new WslGitSnapshot.Pod { Name = meta[0], Status = meta[1] });
                    break;
                case "app":
                    string[] app = value.Split('|');
                    if (app.Length != 5 || app[4] != "false") break;
                    var pod = pods.Find(p => p.Name == app[0]);
                    if (pod != null) pod.Apps.Add(new WslGitSnapshot.App { Name = AppName(app[1]), State = app[2], Detail = app[3] });
                    break;
                case "no-git": data.GitNote = "尚未安装 Git"; break;
                case "no-directory": data.GitNote = "目录不可用，请配置仓库"; break;
                case "#":
                    if (value.StartsWith("branch.head ")) data.Head = value.Substring(12);
                    if (value.StartsWith("branch.oid ")) data.Commit = value.Substring(11);
                    if (value.StartsWith("branch.upstream ")) data.Upstream = value.Substring(16);
                    if (value.StartsWith("branch.ab ")) data.Divergence = value.Substring(10);
                    break;
                case "counts":
                    string[] counts = value.Split(' ');
                    if (counts.Length == 4 && int.TryParse(counts[0], out data.Staged) &&
                        int.TryParse(counts[1], out data.Modified) && int.TryParse(counts[2], out data.Untracked) &&
                        int.TryParse(counts[3], out data.Conflicts) && data.Head.Length > 0) data.GitNote = "";
                    break;
                case "ref": refs.Add(value); break;
            }
        }
        data.Pods = pods.OrderBy(p => p.Name).ToArray();
        data.Branches = refs.ToArray();
        if (data.Commit == "(initial)") data.Commit = "无提交";
        if (data.Commit.Length > 8) data.Commit = data.Commit.Substring(0, 8);
        if (data.Head == "(detached)") data.Head = "分离 HEAD";
    }

    private static string AppName(string name)
    {
        switch (name)
        {
            case "gui-qq": return "QQ";
            case "gui-wechat": return "微信";
            case "gui-quark": return "夸克网盘";
            case "gui-123pan": return "123 云盘";
            case "gui-baidu": return "百度网盘";
            default: return name;
        }
    }

    internal static WslGitSnapshot Sample()
    {
        var data = new WslGitSnapshot { Distro = "Ubuntu-26.04", Running = new[] { "Ubuntu-26.04", "Waydroid" },
            EnvironmentNote = "", Updated = new DateTime(2026, 12, 15, 14, 26, 34) };
        Parse(data, @"arch aarch64  ·  6.6.87
pod tencent|Degraded
pod baidu|Degraded
app baidu|infra|running|Up|true
app baidu|gui-baidu|running|Up 27 minutes|false
app baidu|gui-123pan|exited|Exited|false
app baidu|gui-quark|exited|Exited|false
app tencent|gui-wechat|exited|Exited|false
app tencent|gui-qq|running|Up 3 hours|false
pods-ok
# branch.head feature/workspace
# branch.oid 738bb4ea97
# branch.upstream origin/feature/workspace
# branch.ab +3 -1
counts 2 5 1 0
ref 738bb4e feature/workspace
ref 2b9fc2d main
ref 9125c5d feature/status-bar
ref 72e01ba fix/layout
ref a1d0049 release
ref d339ea0 staging
ref a952160 integration
ref 4c2db9c docs");
        return data;
    }

    internal static void RunSelfTest()
    {
        var data = Sample();
        if (data.Pods.Length != 2 || data.Pods.Sum(p => p.Apps.Count) != 5 ||
            data.Pods[0].Apps[0].Name != "百度网盘" || data.Head != "feature/workspace" ||
            data.Upstream != "origin/feature/workspace" || data.Divergence != "+3 -1" ||
            data.Staged != 2 || data.Modified != 5 || data.Untracked != 1 || data.GitNote != "")
            throw new InvalidOperationException("WSL projection");
        var copy = data.Clone();
        copy.Pods[0].Apps.Clear();
        if (data.Pods[0].Apps.Count != 3) throw new InvalidOperationException("WSL clone");
        var idle = new WslGitSnapshot();
        Parse(idle, "no-podman\n# branch.head (detached)\n# branch.oid abcdef1234\ncounts 0 0 0 1");
        if (idle.Head != "分离 HEAD" || idle.Conflicts != 1 || idle.PodNote == "" || idle.Commit != "abcdef12")
            throw new InvalidOperationException("WSL detached HEAD");
        if (!BuildScript("~/a'b $(echo test)").StartsWith("repo=\"$HOME\"/'a'\\''b $(echo test)'") ||
            NormalizePaths("https://example.invalid|relative|/a\nb") != "")
            throw new InvalidOperationException("WSL path handling");
    }

    internal static int RunLiveSelfTest(string path)
    {
        NativeMethods.AttachToParentConsole();
        try
        {
            RunSelfTest();
            if (string.IsNullOrEmpty(path)) path = SelectedPath(WidgetSettings.CreateDefaults());
            if (string.IsNullOrEmpty(path) || NormalizePaths(path) != path || path.Contains("|")) return 2;
            var data = Read("", path, CancellationToken.None);
            Console.WriteLine("WSL running={0} pods={1} apps={2} active={3} branches={4} git={5} env={6} podman={7}",
                data.Running.Length, data.Pods.Length, data.Pods.Sum(p => p.Apps.Count),
                data.Pods.Sum(p => p.Apps.Count(a => a.State == "running")), data.Branches.Length,
                data.GitNote == "" && data.Head != "" ? "ok" : data.GitNote, data.EnvironmentNote, data.PodNote);
            return data.EnvironmentNote == "" && data.Head != "" && data.GitNote == "" &&
                (data.PodNote == "" || data.PodNote == "暂无 Pod") ? 0 : 1;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.GetType().Name); return 1; }
    }
}
