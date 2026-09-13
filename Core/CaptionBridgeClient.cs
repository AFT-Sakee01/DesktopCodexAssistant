using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

// DCA only exchanges bounded snapshots/commands. Capture, model calls, settings persistence and
// service ownership live in the independently deployed DCA-Livetranslator process.
internal static class CaptionBridgeClient
{
    private static readonly object Gate = new object();
    private static readonly object LaunchGate = new object();
    private static BridgeSnapshot latest;
    private static DateTime updatedUtc;
    private static DateTime lastLaunchUtc;

    internal static BridgeSnapshot Cached()
    {
        lock (Gate)
        {
            if (latest == null || DateTime.UtcNow - updatedUtc > TimeSpan.FromSeconds(8)) return null;
            // Consumers only read immutable wire instances; incoming objects are never mutated.
            return latest;
        }
    }
    internal static BridgeSnapshot Request(BridgeRequest request)
    {
        BridgeSnapshot reply;
        try { reply = BridgeProtocol.Send(request); }
        catch
        {
            Interlocked.CompareExchange(ref ErrorsRuntimeHealth.BridgeDisconnectedUtcTicks, DateTime.UtcNow.Ticks, 0);
            Interlocked.Increment(ref ErrorsRuntimeHealth.BridgeFailures);
            throw;
        }
        if (reply.ok)
        {
            Interlocked.Exchange(ref ErrorsRuntimeHealth.BridgeDisconnectedUtcTicks, 0);
            Interlocked.Exchange(ref ErrorsRuntimeHealth.BridgeFailures, 0);
        }
        else
        {
            Interlocked.CompareExchange(ref ErrorsRuntimeHealth.BridgeDisconnectedUtcTicks, DateTime.UtcNow.Ticks, 0);
            Interlocked.Increment(ref ErrorsRuntimeHealth.BridgeFailures);
        }
        if (reply.ok && reply.session != null) lock (Gate) { latest = reply; updatedUtc = DateTime.UtcNow; }
        return reply;
    }
    internal static bool Command(string command, string value, bool ensureProcess, out string detail)
    {
        BridgeSnapshot reply;
        return Command(command, value, ensureProcess, out detail, out reply);
    }
    internal static bool Command(string command, string value, bool ensureProcess, out string detail, out BridgeSnapshot reply)
    {
        reply = null;
        detail = string.Empty;
        try
        {
            if (ensureProcess && !EnsureProcess(out detail)) return false;
            reply = Request(new BridgeRequest { command = command, value = value, request_id = Guid.NewGuid().ToString("N") });
            detail = reply.ok ? string.Empty : reply.error;
            return reply.ok;
        }
        catch (Exception ex)
        {
            detail = "DCA-Livetranslator 未连接（" + ex.GetType().Name + "）";
            return false;
        }
    }
    internal static string ExecutablePath
    {
        get
        {
            string parent = Path.GetDirectoryName(AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
            string sibling = Path.Combine(parent, "DCA-Livetranslator", "DCA-Livetranslator.exe");
            if (File.Exists(sibling)) return sibling;
            return Path.Combine(@"E:\Codexproject\desktopdata\DCA-Livetranslator", "DCA-Livetranslator.exe");
        }
    }
    internal static bool EnsureProcess(out string detail)
    {
        lock (LaunchGate)
        {
            detail = string.Empty;
            try
            {
                try { if (Request(new BridgeRequest { command = "status" }).ok) return true; } catch { }
                string exe = ExecutablePath;
                if (!File.Exists(exe)) { detail = "未找到 DCA-Livetranslator，请先部署独立程序"; return false; }
                // A startup in progress must not spawn another settings window on each poll.
                if (DateTime.UtcNow - lastLaunchUtc > TimeSpan.FromSeconds(10))
                {
                    lastLaunchUtc = DateTime.UtcNow;
                    Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) }).Dispose();
                }
                for (int i = 0; i < 16; i++)
                {
                    Thread.Sleep(150);
                    try { if (Request(new BridgeRequest { command = "status" }).ok) return true; } catch { }
                }
                detail = "独立程序正在启动，请稍后重试"; return false;
            }
            catch (Exception ex) { detail = "启动独立程序失败（" + ex.GetType().Name + "）"; return false; }
        }
    }
}
