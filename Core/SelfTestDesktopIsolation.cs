using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

internal enum SelfTestDesktopMode
{
    NotSelfTest,
    IsolatedChild,
    UserDesktop
}

// 自检进程的桌面隔离。
//
// 原因：自检必须真的创建并显示窗口（断言直接读 Visible、布局与滚动状态），而显示在用户的交互桌面上
// 就意味着两件事同时成立——窗口可能成为前台窗口并吃掉用户正在别处敲的键；用户的键盘输入反过来
// 改写被测窗口的状态（实测：一个字符落进设置窗口搜索框，所有设置行被过滤，随后某条无关断言失败）。
// 把窗口挪到屏幕外只解决"看不见"。逐个窗口加"不激活"样式既要每个窗体配合，也拦不住
// Form.Activate() 这类显式调用，而且被测窗口不再与正式窗口一致。
//
// 做法：`--test*` 命令把自己重新启动到一个私有桌面上（CreateDesktop + STARTUPINFO.lpDesktop），
// 原进程只等待并转交退出码。Windows 只把键盘和鼠标输入送给输入桌面，私有桌面永远不是输入桌面，
// 所以这是系统级保证：自检进程的任何线程、任何窗口都收不到用户输入，也改不了用户桌面的前台窗口。
//
// 边界与约束：
// - 这里只隔离窗口/输入。运行数据目录（日志、历史、缓存、设置）由 SelfTestDataIsolation 隔离：
//   转交进程在启动子进程前创建隔离目录、子进程退出后删除，所以两者的生命周期挂在同一条转交路径上。
//   注册表、命名管道和命名互斥量仍与正式进程相同。
// - 私有桌面上没有系统的输入法服务进程，文本输入框架会在第一个显示窗口的 GUI 线程所在进程内
//   加载（实测约多出 26 个模块、140 个句柄，一次性）。SettleInputStack 让它在任何自检开始计数前
//   完成，否则资源增量类自检会把这笔一次性开销算成泄漏。
// - SettleInputStack 只能用原生窗口：自检随后要调用 Application.SetCompatibleTextRenderingDefault，
//   它要求此前没有创建过任何 WinForms 窗口。
// - 子进程挂在 KILL_ON_JOB_CLOSE 作业上：外部超时杀掉转交进程时，不会在看不见的桌面上留下孤儿进程。
// - 隔离不可用时直接以 IsolationFailureExitCode 失败，不静默退回用户桌面；需要在用户桌面上运行
//   （调试，或无权创建桌面的环境）必须显式传 UserDesktopArgument。
internal static class SelfTestDesktopIsolation
{
    internal const string ChildArgument = "--selftest-isolated-child";
    internal const string UserDesktopArgument = "--selftest-user-desktop";
    internal const int IsolationFailureExitCode = 3;

    private const string DesktopNamePrefix = "DcaSelfTest-";
    // 实测时间线（2026-11，三次一致）：约 30-90 ms 主体加载完成，约 355 ms 还有一步延迟初始化
    // （GDI +6），此后只有回落（约 0.5 s、1.1 s、5.9 s）。安静窗口必须长于那段约 270 ms 的间隔，
    // 250 ms 时恰好在延迟那一步之前放行，资源自检会看到 6-9 个 GDI 的残余增量（阈值 10）。
    private const int SettleQuietMilliseconds = 600;
    private const int SettleMaximumMilliseconds = 4000;
    private const int SettleHandleTolerance = 2;

    // 只为持有句柄、表明它是有意保留的；见 SettleInputStack。
    private static IntPtr foregroundAnchor;

    internal static SelfTestDesktopMode Mode { get; private set; }

    internal static string DesktopName { get; private set; }

    internal static bool IsSelfTestCommand(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] != null && args[i].StartsWith("--test", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // 返回 true 表示命令已由隔离子进程执行完毕（或隔离失败），exitCode 即最终退出码，调用方直接返回。
    // 返回 false 表示应在当前进程内继续执行自检：当前进程要么就是隔离子进程，要么被显式要求留在用户桌面。
    internal static bool TryRelay(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (HasArgument(args, UserDesktopArgument))
        {
            Mode = SelfTestDesktopMode.UserDesktop;
            DesktopName = GetCurrentThreadDesktopName();
            return false;
        }

        if (HasArgument(args, ChildArgument))
        {
            string name = GetCurrentThreadDesktopName();
            // 标记参数只是"我应该在私有桌面上"的声明；真正的判据是线程实际所在的桌面，
            // 否则手工带上标记就能绕过隔离却仍被当成已隔离。
            if (name == null ||
                !name.StartsWith(DesktopNamePrefix, StringComparison.Ordinal) ||
                string.Equals(name, GetInputDesktopName(), StringComparison.OrdinalIgnoreCase))
            {
                NativeMethods.AttachToParentConsole();
                Console.Error.WriteLine(
                    "Self-test desktop isolation: child is not on a private desktop (desktop=" + (name ?? "unknown") + ").");
                exitCode = IsolationFailureExitCode;
                return true;
            }

            Mode = SelfTestDesktopMode.IsolatedChild;
            DesktopName = name;
            SettleInputStack();
            return false;
        }

        exitCode = RunIsolatedChild();
        return true;
    }

    // 供自检断言"我确实收不到用户输入"。在 UserDesktop 模式下如实返回 false，由调用方决定是否跳过。
    internal static bool IsInputIsolated
    {
        get { return Mode == SelfTestDesktopMode.IsolatedChild; }
    }

    internal static void RunSelfTest()
    {
        if (Mode == SelfTestDesktopMode.UserDesktop)
        {
            Console.WriteLine("Self-test desktop isolation: SKIPPED explicit " + UserDesktopArgument + " desktop=" + DesktopName);
            return;
        }

        string current = GetCurrentThreadDesktopName();
        string input = GetInputDesktopName();
        if (Mode != SelfTestDesktopMode.IsolatedChild ||
            current == null ||
            !current.StartsWith(DesktopNamePrefix, StringComparison.Ordinal) ||
            string.Equals(current, input, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Self-test is not isolated from the input desktop: mode=" + Mode +
                " desktop=" + (current ?? "unknown") + " input_desktop=" + (input ?? "unknown"));
        }

        if (foregroundAnchor == IntPtr.Zero)
        {
            throw new InvalidOperationException(
                "Self-test desktop has no foreground anchor; resource-delta self-tests would see input-stack noise.");
        }

        // 一个普通的可激活窗口加输入框：在私有桌面上它可以照常获得线程内焦点（与正式窗口行为一致），
        // 但这个桌面不是输入桌面，所以焦点在这里不等于能收到用户的键。
        using (Form probe = new Form())
        using (TextBox box = new TextBox())
        {
            probe.ShowInTaskbar = false;
            probe.StartPosition = FormStartPosition.Manual;
            probe.Location = new Point(-30000, -30000);
            probe.Controls.Add(box);
            probe.Show();
            box.Focus();
            Application.DoEvents();
            if (box.TextLength != 0)
            {
                throw new InvalidOperationException("Self-test isolation probe received input.");
            }
        }

        Console.WriteLine(
            "Self-test desktop isolation: PASS desktop=" + current + " input_desktop=" + (input ?? "unavailable"));
    }

    private static bool HasArgument(string[] args, string name)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static int RunIsolatedChild()
    {
        string desktopName;
        using (Process self = Process.GetCurrentProcess())
        {
            desktopName = DesktopNamePrefix + self.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        IntPtr desktop = CreateDesktop(desktopName, IntPtr.Zero, IntPtr.Zero, 0, GenericAll, IntPtr.Zero);
        if (desktop == IntPtr.Zero)
        {
            return ReportIsolationFailure("CreateDesktop", Marshal.GetLastWin32Error());
        }

        IntPtr job = IntPtr.Zero;
        PROCESS_INFORMATION process = new PROCESS_INFORMATION();
        string dataDirectory = null;
        try
        {
            // 子进程通过继承的环境变量拿到隔离数据目录，所以必须在 CreateProcess 之前建好。
            if (!SelfTestDataIsolation.TryCreateForChild(out dataDirectory))
            {
                return IsolationFailureExitCode;
            }

            STARTUPINFO startup = new STARTUPINFO();
            startup.cb = Marshal.SizeOf(typeof(STARTUPINFO));
            startup.lpDesktop = GetWindowStationName() + "\\" + desktopName;

            // 调用方重定向了输出（测试脚本、CI、代理）时，把同一组句柄交给子进程；
            // 没有重定向时改为先附着到父控制台，子进程里各自检自己的 AttachToParentConsole 就能接上同一个控制台。
            IntPtr standardInput = GetStdHandle(StdInputHandle);
            IntPtr standardOutput = GetStdHandle(StdOutputHandle);
            IntPtr standardError = GetStdHandle(StdErrorHandle);
            if (IsUsableHandle(standardOutput) || IsUsableHandle(standardError))
            {
                startup.dwFlags |= StartfUseStdHandles;
                startup.hStdInput = MakeInheritable(standardInput);
                startup.hStdOutput = MakeInheritable(standardOutput);
                startup.hStdError = MakeInheritable(standardError);
            }
            else
            {
                NativeMethods.AttachToParentConsole();
            }

            StringBuilder commandLine = new StringBuilder(Environment.CommandLine);
            commandLine.Append(' ').Append(ChildArgument);
            if (!CreateProcess(
                Application.ExecutablePath,
                commandLine,
                IntPtr.Zero,
                IntPtr.Zero,
                true,
                CreateSuspended,
                IntPtr.Zero,
                null,
                ref startup,
                out process))
            {
                return ReportIsolationFailure("CreateProcess", Marshal.GetLastWin32Error());
            }

            // 作业绑定失败不致命：隔离本身已经成立，只是外部强杀转交进程时子进程要靠自己退出。
            job = CreateKillOnCloseJob();
            if (job != IntPtr.Zero)
            {
                AssignProcessToJobObject(job, process.hProcess);
            }

            ResumeThread(process.hThread);
            WaitForSingleObject(process.hProcess, Infinite);
            uint childExitCode;
            if (!GetExitCodeProcess(process.hProcess, out childExitCode))
            {
                return ReportIsolationFailure("GetExitCodeProcess", Marshal.GetLastWin32Error());
            }

            return unchecked((int)childExitCode);
        }
        finally
        {
            if (process.hThread != IntPtr.Zero) CloseHandle(process.hThread);
            if (process.hProcess != IntPtr.Zero) CloseHandle(process.hProcess);
            if (job != IntPtr.Zero) CloseHandle(job);
            // 排在关闭作业之后：此时子进程已退出，它残留的后代也已随作业被终止，
            // 没有进程还会往隔离目录里写。
            SelfTestDataIsolation.Delete(dataDirectory);
            CloseDesktop(desktop);
        }
    }

    private static int ReportIsolationFailure(string step, int win32Error)
    {
        NativeMethods.AttachToParentConsole();
        Console.Error.WriteLine(
            "Self-test desktop isolation failed at " + step +
            " (Win32 error " + win32Error.ToString(System.Globalization.CultureInfo.InvariantCulture) +
            "). The self-test was not run. Pass " + UserDesktopArgument +
            " to run it on the interactive desktop instead.");
        return IsolationFailureExitCode;
    }

    private static IntPtr CreateKillOnCloseJob()
    {
        IntPtr job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        limits.BasicLimitInformation.LimitFlags = JobObjectLimitKillOnJobClose;
        int size = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(limits, buffer, false);
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformationClass, buffer, (uint)size))
            {
                CloseHandle(job);
                return IntPtr.Zero;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return job;
    }

    // 让私有桌面在自检看来与真实桌面等价，分两件事（原因见类注释）：
    //
    // 1. 前台锚窗口。真实桌面上总有别的程序占着前台，被测的不激活窗口（磁贴、停靠标签、看板）
    //    显示或隐藏都不会改变前台；空的私有桌面上没有任何其他窗口，每次显示都会让前台易主，
    //    进程内的输入框架随之做一轮延迟初始化（实测约 270 ms 后 GDI +6）。锚窗口占住前台和焦点，
    //    并保留到进程退出：实测保留后资源自检的 GDI 增量由 6-9 回到 0，与真实桌面基线一致。
    //    可激活的被测窗口照常从锚窗口手里拿走激活，关闭后激活回到锚窗口——和真实桌面上
    //    "回到用户原来的程序"是同一回事。
    // 2. 等一次性初始化结束。判据是"进程资源计数连续 SettleQuietMilliseconds 没有再增长"，
    //    上限 SettleMaximumMilliseconds；只看增长，因为初始化尾声的回落会持续数秒，而回落不会让
    //    任何以增量上限为准的自检误判。到上限也照常继续——这只影响资源自检的基线，不是正确性前提。
    private static void SettleInputStack()
    {
        IntPtr window = CreateWindowEx(
            WsExToolWindow,
            "EDIT",
            null,
            WsPopup,
            -32000,
            -32000,
            16,
            16,
            IntPtr.Zero,
            IntPtr.Zero,
            IntPtr.Zero,
            IntPtr.Zero);
        if (window == IntPtr.Zero)
        {
            return;
        }

        // 故意不销毁：锚窗口要活到进程退出，随进程一起回收。
        foregroundAnchor = window;
        ShowWindow(window, SwShow);
        SetFocus(window);
        Stopwatch total = Stopwatch.StartNew();
        RadarRuntimeDiagnostics.ResourceCounters peak = RadarRuntimeDiagnostics.CaptureCurrentProcessResources();
        long quietSince = 0;
        while (total.ElapsedMilliseconds < SettleMaximumMilliseconds)
        {
            PumpPendingMessages();
            Thread.Sleep(15);
            RadarRuntimeDiagnostics.ResourceCounters current = RadarRuntimeDiagnostics.CaptureCurrentProcessResources();
            if (current.HandleCount > peak.HandleCount + SettleHandleTolerance ||
                current.GdiObjects > peak.GdiObjects ||
                current.UserObjects > peak.UserObjects)
            {
                peak = current;
                quietSince = total.ElapsedMilliseconds;
            }
            else if (total.ElapsedMilliseconds - quietSince >= SettleQuietMilliseconds)
            {
                break;
            }
        }

        PumpPendingMessages();
    }

    private static void PumpPendingMessages()
    {
        MSG message;
        while (PeekMessage(out message, IntPtr.Zero, 0, 0, PmRemove))
        {
            TranslateMessage(ref message);
            DispatchMessage(ref message);
        }
    }

    private static string GetCurrentThreadDesktopName()
    {
        // GetThreadDesktop 返回的句柄不归调用方所有，不能关闭。
        return GetUserObjectName(GetThreadDesktop(GetCurrentThreadId()));
    }

    private static string GetInputDesktopName()
    {
        // 锁屏或 UAC 安全桌面期间打不开输入桌面；那种情况下私有桌面同样不是输入桌面，返回 null 即可。
        IntPtr input = OpenInputDesktop(0, false, DesktopReadObjects);
        if (input == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return GetUserObjectName(input);
        }
        finally
        {
            CloseDesktop(input);
        }
    }

    private static string GetWindowStationName()
    {
        string name = GetUserObjectName(GetProcessWindowStation());
        return string.IsNullOrEmpty(name) ? "WinSta0" : name;
    }

    private static string GetUserObjectName(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        StringBuilder buffer = new StringBuilder(256);
        int needed;
        // 长度按字节计：Unicode 下每个字符两个字节。
        return GetUserObjectInformation(handle, UoiName, buffer, buffer.Capacity * 2, out needed)
            ? buffer.ToString()
            : null;
    }

    private static bool IsUsableHandle(IntPtr handle)
    {
        return handle != IntPtr.Zero && handle != InvalidHandleValue && GetFileType(handle) != FileTypeUnknown;
    }

    private static IntPtr MakeInheritable(IntPtr handle)
    {
        if (!IsUsableHandle(handle))
        {
            return IntPtr.Zero;
        }

        SetHandleInformation(handle, HandleFlagInherit, HandleFlagInherit);
        return handle;
    }

    private const uint GenericAll = 0x10000000;
    private const uint DesktopReadObjects = 0x0001;
    private const int UoiName = 2;
    private const int StdInputHandle = -10;
    private const int StdOutputHandle = -11;
    private const int StdErrorHandle = -12;
    private const int StartfUseStdHandles = 0x00000100;
    private const uint CreateSuspended = 0x00000004;
    private const uint Infinite = 0xFFFFFFFF;
    private const uint FileTypeUnknown = 0x0000;
    private const uint HandleFlagInherit = 0x00000001;
    private const int JobObjectExtendedLimitInformationClass = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;
    private const int WsExToolWindow = 0x00000080;
    private const int WsPopup = unchecked((int)0x80000000);
    private const int SwShow = 5;
    private const uint PmRemove = 0x0001;
    private static readonly IntPtr InvalidHandleValue = new IntPtr(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string lpReserved;
        public string lpDesktop;
        public string lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int pointX;
        public int pointY;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr deviceMode, int flags, uint desiredAccess, IntPtr securityAttributes);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseDesktop(IntPtr desktop);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetThreadDesktop(uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint desiredAccess);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetProcessWindowStation();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder info, int length, out int lengthNeeded);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string windowName, int style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PeekMessage(out MSG message, IntPtr window, uint filterMin, uint filterMax, uint remove);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG message);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DispatchMessage(ref MSG message);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int standardHandle);

    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string applicationName, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles, uint creationFlags, IntPtr environment, string currentDirectory, ref STARTUPINFO startupInfo, out PROCESS_INFORMATION processInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr jobAttributes, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr job, int informationClass, IntPtr information, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
}
