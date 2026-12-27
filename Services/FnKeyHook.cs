using System;
using System.Collections.Concurrent;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;

namespace RogControl.Services
{
    // Software Fn lock, for laptops whose firmware has no Fn lock setting (ATKACPI 0x00100023 not answered). On such models
    // F1-F12 send plain F keys and only Fn+F1..F12 give the laptop functions, so 'F1-F12 are the laptop functions' is done
    // in software: F1-F11 pressed without Ctrl, Alt, Shift or Win are swallowed and the laptop function runs instead.
    // Method from G-Helper (GPL-3.0, like RogControl): app/Input/InputDispatcher.cs registers F1..F11 as hot keys without a
    // modifier when fn_lock is on and IsHardwareFnLock() is false (DSTS 0x00100023 < 0), and KeyPressed maps them for ROG
    // models: F1 mute, F2/F3 keyboard backlight, F4 Aura mode, F5 performance mode, F6 Print Screen, F7/F8 screen
    // brightness, F9 Win+P, F10 touchpad (input report 5A F4 6B), F11 sleep. Re-implemented here with a low-level keyboard
    // hook instead of RegisterHotKey. Left out (the key stays a plain F key): F4 (RogControl's lighting modes are settings,
    // not a cycle) and F11 (G-Helper sleeps through ATKACPI 0x00100021, an id RogControl does not use).
    // Screen brightness uses WMI WmiMonitorBrightnessMethods (G-Helper app/Display/ScreenBrightness.cs), not ATKACPI.
    //
    // The hook runs on its own thread with its own message loop; its callback only queues work and returns at once (Windows
    // removes a low-level hook that is slow), and a second thread runs the queued actions. Keys RogControl injects itself
    // (and any other injected key) are passed on untouched. Never installed in dry run (FnKeyService), because it changes
    // what the keyboard does.
    public static class FnKeyHook
    {
        // Set by the tray (it knows the main window): cycles Auto, Silent, Balanced, Turbo. While null, F5 stays a plain key.
        public static volatile Action CycleMode;

        // Set by the tray: true while dry run is on. The hook is removed when dry run turns on (Engine re-applies the F keys
        // on its next tick); until then this lets every key through, so nothing is remapped in dry run.
        public static volatile Func<bool> DryRunOn;

        sealed class KeyAction
        {
            public string Name;
            public bool Repeats;
            public Action Run;
        }

        static readonly object Gate = new object();
        static Thread _thread;
        static volatile uint _threadId;
        static volatile BlockingCollection<Action> _work;
        static string _startError;
        static bool _exitHooked;
        // Which of F1..F11 had their key down swallowed, so the key up is swallowed too. Touched only on the hook thread.
        static readonly bool[] Swallowed = new bool[11];
        // 1 while an action of that key waits in the queue: auto-repeat adds no second one, so a held key never runs behind.
        static readonly int[] Pending = new int[11];
        static readonly KeyAction[] Map = BuildMap();
        // Kept in a field so the delegate the hook calls is never collected.
        static readonly HookProc Proc = Callback;
        static int _kbLevel = -1;
        // The level the software F2/F3 keys or Automation set last (0..3), or -1 when neither did.
        public static int BacklightLevel { get { return Volatile.Read(ref _kbLevel); } }
        // Automation set a level (KeyboardAuto): the keys and the backlight timeout go on from there.
        public static void RememberLevel(int level) { Interlocked.Exchange(ref _kbLevel, Math.Max(0, Math.Min(3, level))); }

        public static bool Running { get { lock (Gate) return _thread != null; } }

        // What the remapped keys do, for the status line.
        public const string Summary = "F1 mute, F2/F3 keyboard backlight, F5 mode, F6 Print Screen, F7/F8 screen brightness, F9 display switch (Win+P), F10 touchpad; F4, F11 and F12 stay F keys";

        static KeyAction[] BuildMap()
        {
            var m = new KeyAction[11];
            m[0] = new KeyAction { Name = "mute", Run = () => Tap(VK_VOLUME_MUTE) };
            m[1] = new KeyAction { Name = "keyboard backlight down", Repeats = true, Run = () => Backlight(-1) };
            m[2] = new KeyAction { Name = "keyboard backlight up", Repeats = true, Run = () => Backlight(1) };
            m[4] = new KeyAction { Name = "mode", Run = () => { var c = CycleMode; if (c != null) c(); } };
            m[5] = new KeyAction { Name = "Print Screen", Run = () => Tap(VK_SNAPSHOT) };
            m[6] = new KeyAction { Name = "brightness down", Repeats = true, Run = () => ScreenBrightness(-10) };
            m[7] = new KeyAction { Name = "brightness up", Repeats = true, Run = () => ScreenBrightness(10) };
            m[8] = new KeyAction { Name = "display switch", Run = () => Chord(VK_LWIN, VK_P) };
            m[9] = new KeyAction { Name = "touchpad", Run = Touchpad };
            return m;
        }

        // Starts the hook when it is not running; kbLevel seeds the keyboard backlight steps (0..3, -1 = keep). Returns null
        // when the hook runs, else why it could not be installed.
        public static string Start(int kbLevel)
        {
            if (SystemCheck.NoAsus) return "this PC is not an ASUS laptop";
            lock (Gate)
            {
                if (kbLevel >= 0 && _kbLevel < 0) Interlocked.Exchange(ref _kbLevel, Math.Min(3, kbLevel));
                if (_thread != null) return null;
                if (!_exitHooked) { _exitHooked = true; AppDomain.CurrentDomain.ProcessExit += (s, e) => Stop(); }
                var work = new BlockingCollection<Action>(64);
                var worker = new Thread(() => WorkLoop(work)) { IsBackground = true, Name = "RogControl Fn key actions" };
                worker.Start();
                _startError = null;
                _threadId = 0;
                for (int i = 0; i < Swallowed.Length; i++) { Swallowed[i] = false; Volatile.Write(ref Pending[i], 0); }
                // Set before the hook exists, so the first key it swallows is not dropped.
                _work = work;
                using (var ready = new ManualResetEventSlim())
                {
                    var t = new Thread(() => HookLoop(ready, work)) { IsBackground = true, Name = "RogControl Fn key hook" };
                    t.Start();
                    if (!ready.Wait(3000)) _startError = "the hook thread did not start";
                    if (_startError != null)
                    {
                        if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
                        work.CompleteAdding();
                        _threadId = 0; _work = null;
                        return _startError;
                    }
                    _thread = t;
                }
                Log.Info("Function keys: software Fn lock on (" + Summary + ")");
                return null;
            }
        }

        // Removes the hook; returns true when one was running. Safe to call from any thread, any number of times.
        public static bool Stop()
        {
            Thread t;
            uint id;
            BlockingCollection<Action> work;
            lock (Gate)
            {
                t = _thread; id = _threadId; work = _work;
                _thread = null; _threadId = 0; _work = null;
                if (t == null) return false;
                PostThreadMessage(id, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
                if (!t.Join(2000)) Log.Warn("Function keys: the hook thread did not end within 2 s (Windows removes the hook when RogControl exits)");
                try { work.CompleteAdding(); } catch { }
                // Actions still queued are dropped: after Stop a key press must not change anything any more.
                int dropped = 0;
                try { Action left; while (work.TryTake(out left)) dropped++; } catch { }
                for (int i = 0; i < Pending.Length; i++) Volatile.Write(ref Pending[i], 0);
                if (dropped > 0) Log.Debug("Function keys: " + dropped + " queued action(s) dropped on stop");
            }
            Log.Info("Function keys: software Fn lock off, F1-F11 are plain F keys again");
            return true;
        }

        static void HookLoop(ManualResetEventSlim ready, BlockingCollection<Action> mine)
        {
            MSG msg;
            _threadId = GetCurrentThreadId();
            // Creates this thread's message queue before Stop can post WM_QUIT to it.
            PeekMessage(out msg, IntPtr.Zero, 0, 0, PM_NOREMOVE);
            IntPtr hook = SetWindowsHookEx(WH_KEYBOARD_LL, Proc, GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero)
            {
                _startError = "SetWindowsHookEx failed (error " + Marshal.GetLastWin32Error() + ")";
                try { ready.Set(); } catch (ObjectDisposedException) { }
                return;
            }
            // Start gave up waiting (or Stop ran) before the hook existed: remove it again at once.
            if (_work != mine) { UnhookWindowsHookEx(hook); return; }
            try { ready.Set(); } catch (ObjectDisposedException) { UnhookWindowsHookEx(hook); return; }
            try
            {
                while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
            }
            finally { UnhookWindowsHookEx(hook); }
        }

        static void WorkLoop(BlockingCollection<Action> work)
        {
            try
            {
                foreach (var a in work.GetConsumingEnumerable())
                {
                    try { a(); }
                    catch (Exception ex) { Log.Warn("Function key action failed: " + ex.Message); }
                }
            }
            catch (Exception ex) { Log.Debug("Function key worker ended: " + ex.Message); }
        }

        // Must return quickly: it only decides and queues.
        static IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            var dryOn = DryRunOn;
            if (nCode >= 0 && _work != null && (dryOn == null || !dryOn()))
            {
                try
                {
                    var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    if (k.vkCode >= VK_F1 && k.vkCode <= VK_F11 && (k.flags & LLKHF_INJECTED) == 0)
                    {
                        int i = (int)(k.vkCode - VK_F1);
                        int m = (int)wParam;
                        bool down = m == WM_KEYDOWN || m == WM_SYSKEYDOWN, up = m == WM_KEYUP || m == WM_SYSKEYUP;
                        var a = Map[i];
                        if (down && Swallowed[i])
                        {
                            // Held key (auto-repeat): brightness and backlight step on, toggles run once.
                            if (a != null && a.Repeats && Volatile.Read(ref Pending[i]) == 0) Queue(i, a);
                            return (IntPtr)1;
                        }
                        if (down && a != null && (i != 4 || CycleMode != null) && !Modifiers(k.flags))
                        {
                            Swallowed[i] = true;
                            Queue(i, a);
                            return (IntPtr)1;
                        }
                        if (up && Swallowed[i]) { Swallowed[i] = false; return (IntPtr)1; }
                    }
                }
                catch { }
            }
            return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }

        static void Queue(int key, KeyAction a)
        {
            var w = _work;
            if (w == null) return;
            Volatile.Write(ref Pending[key], 1);
            // Runs on the worker. The flag is cleared when the action is taken off the queue (run or skipped), so the next repeat
            // may queue again. Skipped when the hook was stopped (or restarted with a new queue) since the key was pressed, or
            // dry run turned on meanwhile: a queued key press must not change anything after that.
            Action run = () =>
            {
                Volatile.Write(ref Pending[key], 0);
                if (_work != w) return;
                var dryOn = DryRunOn;
                if (dryOn != null && dryOn()) return;
                a.Run();
            };
            bool added = false;
            try { added = w.TryAdd(run); }
            catch (InvalidOperationException) { }
            if (!added)
            {
                Volatile.Write(ref Pending[key], 0);
                if (!w.IsAddingCompleted) Log.Debug("Function keys: action queue full, '" + a.Name + "' dropped");
            }
        }

        static bool Modifiers(uint flags)
        {
            if ((flags & LLKHF_ALTDOWN) != 0) return true;
            return Pressed(VK_SHIFT) || Pressed(VK_CONTROL) || Pressed(VK_MENU) || Pressed(VK_LWIN) || Pressed(VK_RWIN);
        }

        static bool Pressed(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

        // ---- actions (worker thread) ----

        static void Tap(ushort vk) { Send(new[] { Key(vk, false), Key(vk, true) }); }

        static void Chord(ushort mod, ushort vk) { Send(new[] { Key(mod, false), Key(vk, false), Key(vk, true), Key(mod, true) }); }

        // For the ROG key and the touch pad switch (SpecialKeys.cs).
        public static void PrintScreen() { Tap(VK_SNAPSHOT); }
        public static void PlayPause() { Tap(VK_MEDIA_PLAY_PAUSE); }
        public static void MuteSound() { Tap(VK_VOLUME_MUTE); }

        // Windows' shortcut that toggles a precision touch pad: Ctrl+Win+F24, held for a moment as G-Helper does.
        public static void TouchPadShortcut()
        {
            Send(new[] { Key(VK_LWIN, false), Key(VK_LCONTROL, false), Key(VK_F24, false) });
            Thread.Sleep(50);
            Send(new[] { Key(VK_F24, true), Key(VK_LCONTROL, true), Key(VK_LWIN, true) });
        }

        static INPUT Key(ushort vk, bool up)
        {
            // Media keys, Print Screen and Win are extended keys; letters are not.
            bool ext = vk != VK_P && vk != VK_LCONTROL && vk != VK_F24;
            var i = new INPUT { type = INPUT_KEYBOARD };
            i.u.ki = new KEYBDINPUT { wVk = vk, dwFlags = (ext ? KEYEVENTF_EXTENDEDKEY : 0) | (up ? KEYEVENTF_KEYUP : 0) };
            return i;
        }

        static void Send(INPUT[] inputs)
        {
            uint n = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
            if (n != inputs.Length) Log.Debug("Function keys: SendInput sent " + n + " of " + inputs.Length + " events (error " + Marshal.GetLastWin32Error() + ")");
        }

        // Keyboard backlight 0..3 through the same HID packet as the Keyboard lighting card. The level starts from the saved
        // setting and is kept in memory only; a saved level that RogControl re-applies (if switched on) wins after wake.
        static void Backlight(int delta)
        {
            int cur = Volatile.Read(ref _kbLevel);
            if (cur < 0) cur = 3;
            int next = Math.Max(0, Math.Min(3, cur + delta));
            Interlocked.Exchange(ref _kbLevel, next);
            Log.Debug("Function keys: " + KeyboardLightingService.SendBacklightLevel(next));
        }

        static void ScreenBrightness(int delta)
        {
            int cur = -1;
            using (var mc = new ManagementClass(new ManagementScope(@"\\.\root\wmi"), new ManagementPath("WmiMonitorBrightness"), null))
            using (var all = mc.GetInstances())
                foreach (ManagementObject o in all) using (o) { if (cur < 0) cur = Convert.ToInt32(o["CurrentBrightness"]); }
            if (cur < 0) { Log.Debug("Function keys: no WMI brightness control for this screen"); return; }
            int next = Math.Max(0, Math.Min(100, cur + delta));
            using (var mc = new ManagementClass(new ManagementScope(@"\\.\root\wmi"), new ManagementPath("WmiMonitorBrightnessMethods"), null))
            using (var all = mc.GetInstances())
                foreach (ManagementObject o in all) using (o) o.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)next });
        }

        // ROG touchpad toggle: input report 5A F4 6B (G-Helper InputDispatcher.ToggleTouchpad).
        static void Touchpad()
        {
            int n = KeyboardLightingService.SendInputReport(new byte[] { 0x5A, 0xF4, 0x6B });
            Log.Debug("Function keys: touchpad toggle " + (n > 0 ? "sent (" + n + " device(s))" : "not sent (no ASUS HID input device)"));
        }

        // ---- Win32 ----

        const int WH_KEYBOARD_LL = 13;
        const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105, WM_QUIT = 0x0012;
        const uint PM_NOREMOVE = 0;
        const uint LLKHF_INJECTED = 0x10, LLKHF_ALTDOWN = 0x20;
        const uint VK_F1 = 0x70, VK_F11 = 0x7A;
        const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_RWIN = 0x5C;
        const ushort VK_LWIN = 0x5B, VK_P = 0x50, VK_SNAPSHOT = 0x2C, VK_VOLUME_MUTE = 0xAD, VK_MEDIA_PLAY_PAUSE = 0xB3, VK_LCONTROL = 0xA2, VK_F24 = 0x87;
        const uint INPUT_KEYBOARD = 1, KEYEVENTF_EXTENDEDKEY = 0x0001, KEYEVENTF_KEYUP = 0x0002;

        delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Sequential)]
        struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; public uint lPrivate; }

        [StructLayout(LayoutKind.Sequential)]
        struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Sequential)]
        struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

        // MOUSEINPUT is the largest member, so the union has the size SendInput expects.
        [StructLayout(LayoutKind.Explicit)]
        struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }

        [StructLayout(LayoutKind.Sequential)]
        struct INPUT { public uint type; public InputUnion u; }

        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int idHook, HookProc fn, IntPtr hMod, uint threadId);
        [DllImport("user32.dll", SetLastError = true)] static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr hWnd, uint min, uint max);
        [DllImport("user32.dll")] static extern bool PeekMessage(out MSG msg, IntPtr hWnd, uint min, uint max, uint remove);
        [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG msg);
        [DllImport("user32.dll", SetLastError = true)] static extern bool PostThreadMessage(uint threadId, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
    }
}
