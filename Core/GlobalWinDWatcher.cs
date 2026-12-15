using System;
using System.Runtime.InteropServices;

internal sealed class GlobalWinDWatcher : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const int VkD = 0x44;
    private const int VkEscape = 0x1B;
    private const int VkShift = 0x10;
    private const int VkLWin = 0x5B;
    private const int VkRWin = 0x5C;
    private const int KeyDownMask = 0x8000;

    private readonly LowLevelKeyboardProc hookProc;
    private IntPtr hookHandle;
    private bool winDPressed;

    public GlobalWinDWatcher()
    {
        this.hookProc = HookCallback;
        this.holdTimer.Tick += OnHoldTimerTick;
        this.escapeTimer.Tick += delegate { FinishEscape(Environment.TickCount, false); };
    }

    public event EventHandler WinDPressed;
    public event EventHandler DcaHeld;
    internal Func<Action<bool>> CaptureDialEscape { get; set; }

    private const int EscapeHoldMs = 600;
    private readonly System.Windows.Forms.Timer escapeTimer = new System.Windows.Forms.Timer();
    private Action<bool> escapeAction;
    private int escapeStart;
    private bool escapeDown;
    private bool escapeCaptured;

    // Decide ownership once at the first key-down. Repeats and key-up must follow that decision,
    // even if a long press already hid the dial, or a previously hidden dial just appeared.
    private bool UpdateEscape(bool down, int time, bool modified)
    {
        if (down && !this.escapeDown)
        {
            this.escapeDown = true;
            this.escapeAction = modified || this.CaptureDialEscape == null ? null : this.CaptureDialEscape();
            this.escapeCaptured = this.escapeAction != null;
            if (this.escapeCaptured)
            {
                this.escapeStart = time;
                this.escapeTimer.Interval = EscapeHoldMs;
                this.escapeTimer.Start();
            }
        }
        bool consume = this.escapeCaptured;
        if (!down && this.escapeDown)
        {
            FinishEscape(time, true);
            this.escapeDown = this.escapeCaptured = false;
        }
        return consume;
    }

    private void FinishEscape(int time, bool released)
    {
        this.escapeTimer.Stop();
        Action<bool> action = this.escapeAction;
        if (action == null) return;
        // Hook timestamps and TickCount use the same wrapping millisecond clock. A delayed
        // UI timer must not turn a long press into a short one when key-up arrives first.
        int elapsed = Math.Max(0, unchecked(time - this.escapeStart));
        if (!released && elapsed < EscapeHoldMs)
        {
            this.escapeTimer.Interval = EscapeHoldMs - elapsed;
            this.escapeTimer.Start();
            return;
        }
        this.escapeAction = null;
        action(elapsed >= EscapeHoldMs);
    }

    private const int HoldMs = 2000;
    private readonly System.Windows.Forms.Timer holdTimer = new System.Windows.Forms.Timer();
    private readonly System.Diagnostics.Stopwatch holdClock = new System.Diagnostics.Stopwatch();
    private int dcaKeys;

    // Only changes to these three keys matter. Typematic repeats never restart or rearm a hold.
    private static int KeyBit(int vk)
    {
        switch (vk)
        {
            case VkD: return 1;
            case 0x43: return 2;
            case 0x41: return 4;
            default: return 0;
        }
    }

    private void UpdateChord(int vk, bool down)
    {
        int bit = KeyBit(vk);
        int next = down ? this.dcaKeys | bit : this.dcaKeys & ~bit;
        if (next == this.dcaKeys) return;
        this.dcaKeys = next;
        this.holdTimer.Stop();
        this.holdClock.Reset();
        if (next == 7)
        {
            this.holdClock.Start();
            this.holdTimer.Interval = HoldMs;
            this.holdTimer.Start();
        }
    }

    internal void ResetGestures()
    {
        // A display or desktop transition can swallow the release of either gesture.
        ResetChord();
        this.escapeTimer.Stop();
        this.escapeAction = null;
        this.escapeDown = this.escapeCaptured = false;
    }

    private void ResetChord()
    {
        this.holdTimer.Stop();
        this.holdClock.Reset();
        this.dcaKeys = 0;
    }

    private void OnHoldTimerTick(object sender, EventArgs e)
    {
        // A desktop switch may hide key-up events. Sample only the three chord keys at dispatch.
        bool stillHeld = (GetAsyncKeyState(VkD) & GetAsyncKeyState(0x43) & GetAsyncKeyState(0x41) & KeyDownMask) != 0;
        FinishChordHold(this.holdClock.ElapsedMilliseconds, stillHeld);
    }

    private void FinishChordHold(long elapsedMs, bool stillHeld)
    {
        this.holdTimer.Stop();
        if (!this.holdClock.IsRunning || this.dcaKeys != 7) return;
        int remaining = HoldMs - (int)Math.Min(HoldMs, elapsedMs);
        if (remaining > 0)
        {
            this.holdTimer.Interval = remaining;
            this.holdTimer.Start();
            return;
        }

        this.holdClock.Reset();
        if (stillHeld)
        {
            EventHandler handler = this.DcaHeld;
            if (handler != null) handler(this, EventArgs.Empty);
        }
        else ResetChord();
    }

    public bool IsStarted
    {
        get { return this.hookHandle != IntPtr.Zero; }
    }

    public bool Start(out int errorCode)
    {
        errorCode = 0;
        if (this.hookHandle != IntPtr.Zero)
        {
            return true;
        }

        this.hookHandle = SetWindowsHookEx(WhKeyboardLl, this.hookProc, GetModuleHandle(null), 0);
        if (this.hookHandle != IntPtr.Zero)
        {
            return true;
        }

        errorCode = Marshal.GetLastWin32Error();
        return false;
    }

    public void Stop()
    {
        ResetGestures();
        if (this.hookHandle == IntPtr.Zero)
        {
            return;
        }

        IntPtr handle = this.hookHandle;
        this.hookHandle = IntPtr.Zero;
        this.winDPressed = false;
        UnhookWindowsHookEx(handle);
    }

    public void Dispose()
    {
        Stop();
        this.holdTimer.Dispose();
        this.escapeTimer.Dispose();
    }

    private IntPtr HookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            int message = wParam.ToInt32();
            KeyboardHookStruct key = (KeyboardHookStruct)Marshal.PtrToStructure(lParam, typeof(KeyboardHookStruct));
            bool keyDown = message == WmKeyDown || message == WmSysKeyDown;
            bool keyUp = message == WmKeyUp || message == WmSysKeyUp;
            if (key.vkCode == VkEscape && (keyDown || keyUp))
            {
                bool modified = keyDown && !this.escapeDown && (message == WmSysKeyDown || IsWindowsKeyDown() ||
                    NativeMethods.IsClickThroughModifierDown() || (GetAsyncKeyState(VkShift) & KeyDownMask) != 0);
                if (UpdateEscape(keyDown, key.time, modified)) return new IntPtr(1);
            }
            if ((keyDown || keyUp) && KeyBit(key.vkCode) != 0) UpdateChord(key.vkCode, keyDown);
            if (key.vkCode == VkD)
            {
                if (IsWinDGesture(key.vkCode, keyDown, IsWindowsKeyDown()))
                {
                    if (!this.winDPressed)
                    {
                        this.winDPressed = true;
                        EventHandler handler = this.WinDPressed;
                        if (handler != null)
                        {
                            handler(this, EventArgs.Empty);
                        }
                    }
                }
                else if (keyUp)
                {
                    this.winDPressed = false;
                }
            }
            else if (keyUp && (key.vkCode == VkLWin || key.vkCode == VkRWin))
            {
                this.winDPressed = false;
            }
        }

        return CallNextHookEx(this.hookHandle, code, wParam, lParam);
    }

    internal static bool IsWinDGesture(int virtualKey, bool keyDown, bool windowsKeyDown)
    {
        return virtualKey == VkD && keyDown && windowsKeyDown;
    }

    internal static void RunGestureSelfTest()
    {
        using (GlobalWinDWatcher watcher = new GlobalWinDWatcher())
        {
            watcher.UpdateChord(0x41, true);
            watcher.UpdateChord(VkD, true);
            if (watcher.holdTimer.Enabled) throw new InvalidOperationException("Partial DCA hold armed.");
            watcher.UpdateChord(0x43, true);
            if (!watcher.holdTimer.Enabled || watcher.holdTimer.Interval != HoldMs) throw new InvalidOperationException("Full DCA hold did not arm.");
            watcher.UpdateChord(VkD, false);
            if (watcher.holdTimer.Enabled) throw new InvalidOperationException("Early D release did not cancel.");
            watcher.UpdateChord(VkD, true);
            int calls = 0;
            watcher.DcaHeld += delegate { calls++; };
            watcher.FinishChordHold(HoldMs - 1, true);
            if (calls != 0 || !watcher.holdTimer.Enabled) throw new InvalidOperationException("Hold fired before two seconds.");
            watcher.FinishChordHold(HoldMs, true);
            watcher.FinishChordHold(HoldMs + 1, true);
            if (calls != 1) throw new InvalidOperationException("A continuous hold must dispatch exactly once.");
            watcher.UpdateChord(VkD, true);
            if (watcher.holdTimer.Enabled) throw new InvalidOperationException("Repeat rearmed DCA hold.");
            watcher.UpdateChord(0x41, false);
            watcher.UpdateChord(0x41, true);
            watcher.FinishChordHold(HoldMs, false);
            if (calls != 1 || watcher.dcaKeys != 0) throw new InvalidOperationException("Stale key state summoned the dial.");

            int taps = 0, holds = 0;
            if (watcher.UpdateEscape(true, 0, false)) throw new InvalidOperationException("Escape captured without a dial.");
            watcher.CaptureDialEscape = () => held => { if (held) holds++; else taps++; };
            if (watcher.UpdateEscape(true, 10, false) || watcher.UpdateEscape(false, 20, false) ||
                watcher.UpdateEscape(true, 30, true) || watcher.UpdateEscape(false, 40, false))
                throw new InvalidOperationException("An existing press or modified Escape must pass through.");
            if (!watcher.UpdateEscape(true, 100, false) || !watcher.UpdateEscape(false, 100 + EscapeHoldMs - 1, false) ||
                taps != 1 || holds != 0 || watcher.escapeTimer.Enabled)
                throw new InvalidOperationException("Short Escape must dispatch on release only.");
            watcher.UpdateEscape(true, 1000, false);
            watcher.UpdateEscape(true, 1400, false);
            watcher.FinishEscape(1000 + EscapeHoldMs - 1, false);
            if (holds != 0 || !watcher.escapeTimer.Enabled) throw new InvalidOperationException("Escape fired early.");
            watcher.FinishEscape(1000 + EscapeHoldMs, false);
            if (holds != 1 || !watcher.UpdateEscape(true, 1800, false) || !watcher.UpdateEscape(false, 1900, false) ||
                holds != 1 || taps != 1 || watcher.escapeTimer.Enabled)
                throw new InvalidOperationException("Holding Escape must dismiss once and consume the matching release.");
            watcher.UpdateEscape(true, int.MaxValue - 20, false);
            watcher.UpdateEscape(false, int.MinValue + EscapeHoldMs, false);
            if (holds != 2 || taps != 1) throw new InvalidOperationException("Delayed Escape timer at clock wrap.");
            watcher.UpdateEscape(true, 2000, false);
            watcher.ResetGestures();
            if (watcher.UpdateEscape(false, 3000, false) || watcher.escapeTimer.Enabled || holds != 2)
                throw new InvalidOperationException("Suspending must cancel pending Escape.");
        }
        if (!IsWinDGesture(VkD, true, true) ||
            IsWinDGesture(VkD, true, false) ||
            IsWinDGesture(VkD, false, true) ||
            IsWinDGesture(0x43, true, true))
        {
            throw new InvalidOperationException("Win+D gesture policy failed.");
        }
    }

    private static bool IsWindowsKeyDown()
    {
        return (GetAsyncKeyState(VkLWin) & KeyDownMask) != 0 ||
            (GetAsyncKeyState(VkRWin) & KeyDownMask) != 0;
    }

    private delegate IntPtr LowLevelKeyboardProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardHookStruct
    {
        public int vkCode;
        public int scanCode;
        public int flags;
        public int time;
        public IntPtr extraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int hookId, LowLevelKeyboardProc hookProc, IntPtr moduleHandle, uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hookHandle);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hookHandle, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string moduleName);
}
