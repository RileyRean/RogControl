using System;
using System.Collections.Generic;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using HidSharp;
using Microsoft.Win32;

namespace RogControl.Services
{
    // Win key lock, touch pad switch and the ROG key (Laptop, Keyboard, Special keys).

    // Swallows the Win key with a low-level keyboard hook, so it works with every keyboard and on PCs of every maker. The hook
    // exists only while the lock is on, never in dry run, and passes on every key that a program injects.
    public static class WinKeyLock
    {
        const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104, WM_QUIT = 0x12;
        const uint VK_LWIN = 0x5B, VK_RWIN = 0x5C, LLKHF_INJECTED = 0x10;

        delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential)]
        struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; public uint lPrivate; }
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc fn, IntPtr module, uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] static extern bool PeekMessage(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);
        [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);

        static readonly object Gate = new object();
        // Kept in a field so the delegate the hook calls is never collected.
        static readonly HookProc Proc = Callback;
        static Thread _thread;
        static uint _threadId;
        static bool _failed, _dryLogged;
        // Down was swallowed, so the up is too. Only on the hook thread.
        static bool _left, _right;

        public static bool On { get { lock (Gate) return _thread != null; } }

        // mode: AppSettings.WinKeyLock.
        public static void Tick(int mode, bool gaming, bool dry)
        {
            bool want = ExtraRules.WinKeyLocked(mode, gaming);
            if (want && dry)
            {
                if (!_dryLogged) Log.Info("[DRYRUN] Would lock the Win key");
                _dryLogged = true;
                want = false;
            }
            else if (!want) { _dryLogged = false; _failed = false; }
            lock (Gate)
            {
                if (want == (_thread != null) || (want && _failed)) return;
                if (want) Install(); else Remove();
            }
        }

        public static void Stop() { lock (Gate) if (_thread != null) Remove(); }

        static void Install()
        {
            string error = null;
            // Not disposed: the thread may still set it after a timeout.
            var ready = new ManualResetEventSlim();
            var t = new Thread(() =>
            {
                MSG m;
                _left = _right = false;
                // Creates the message queue before Remove can post WM_QUIT to it.
                PeekMessage(out m, IntPtr.Zero, 0, 0, 0);
                _threadId = GetCurrentThreadId();
                IntPtr hook = SetWindowsHookEx(WH_KEYBOARD_LL, Proc, GetModuleHandle(null), 0);
                if (hook == IntPtr.Zero) error = "error " + Marshal.GetLastWin32Error();
                ready.Set();
                if (hook == IntPtr.Zero) return;
                try { while (GetMessage(out m, IntPtr.Zero, 0, 0) > 0) { } }
                finally { UnhookWindowsHookEx(hook); }
            }) { IsBackground = true, Name = "RogControl Win key lock" };
            t.Start();
            if (!ready.Wait(3000)) { error = "no answer"; PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero); }
            if (error != null) { _failed = true; Log.Warn("The Win key could not be locked: " + error); return; }
            _thread = t;
            Log.Info("Win key locked");
        }

        static void Remove()
        {
            PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            _thread.Join(2000);
            _thread = null;
            Log.Info("Win key unlocked");
        }

        // Must return quickly.
        static IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                if ((k.vkCode == VK_LWIN || k.vkCode == VK_RWIN) && (k.flags & LLKHF_INJECTED) == 0)
                {
                    bool down = (int)wParam == WM_KEYDOWN || (int)wParam == WM_SYSKEYDOWN, right = k.vkCode == VK_RWIN;
                    // A key that was already held when the lock started must be released normally.
                    bool swallow = down || (right ? _right : _left);
                    if (right) _right = down; else _left = down;
                    if (swallow) return (IntPtr)1;
                }
            }
            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }
    }

    // The laptop's touch pad. Windows keeps the state; there are two ways to toggle it (G-Helper InputDispatcher.ToggleTouchpad):
    // ROG laptops through the keyboard's input report 5A F4 6B, every other one with Windows' own shortcut Ctrl+Win+F24.
    public static class TouchPad
    {
        [StructLayout(LayoutKind.Sequential)]
        struct RAWINPUTDEVICELIST { public IntPtr hDevice; public uint dwType; }
        [DllImport("user32.dll", SetLastError = true)] static extern uint GetRawInputDeviceList([Out] RAWINPUTDEVICELIST[] list, ref uint count, uint size);
        [DllImport("user32.dll", SetLastError = true)] static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, byte[] data, ref uint size);
        const uint RIDI_DEVICEINFO = 0x2000000b, RIM_TYPEHID = 2;

        // On, off, or null when Windows has no state (no precision touch pad).
        public static bool? Enabled
        {
            get
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\PrecisionTouchPad\Status"))
                {
                    var v = k == null ? null : k.GetValue("Enabled");
                    return v is int ? (int)v == 1 : (bool?)null;
                }
            }
        }

        // A precision touch pad among the input devices (HID usage page 0x0D digitizer, usage 5 touch pad). Reads only.
        public static bool Present()
        {
            uint n = 0, size = (uint)Marshal.SizeOf<RAWINPUTDEVICELIST>();
            GetRawInputDeviceList(null, ref n, size);
            var list = new RAWINPUTDEVICELIST[n];
            uint got = GetRawInputDeviceList(list, ref n, size);
            if (got == uint.MaxValue) throw new System.ComponentModel.Win32Exception();
            for (int i = 0; i < got; i++)
            {
                if (list[i].dwType != RIM_TYPEHID) continue;
                // RID_DEVICE_INFO, 32 bytes: size, type, vendor, product, version, usage page (20) and usage (22).
                var info = new byte[32];
                BitConverter.GetBytes(32).CopyTo(info, 0);
                uint len = 32;
                if (GetRawInputDeviceInfo(list[i].hDevice, RIDI_DEVICEINFO, info, ref len) == uint.MaxValue) continue;
                if (BitConverter.ToUInt16(info, 20) == 0x0D && BitConverter.ToUInt16(info, 22) == 5) return true;
            }
            return false;
        }

        // Tries the way of this laptop first, then the other one if Windows' state did not follow. True when it did. The caller
        // checks dry run and is off the UI thread.
        public static bool Set(bool on)
        {
            bool rog = PcInfo.Model.IndexOf("ROG", StringComparison.OrdinalIgnoreCase) >= 0;
            foreach (bool report in new[] { rog, !rog })
            {
                if (Enabled == on) return true;
                if (report && PcInfo.Asus == Support.No) continue;
                if (report) { if (KeyboardLightingService.SendInputReport(new byte[] { 0x5A, 0xF4, 0x6B }) == 0) continue; }
                else FnKeyHook.TouchPadShortcut();
                for (int i = 0; i < 15; i++)
                {
                    Thread.Sleep(100);
                    if (Enabled == on) { Log.Info("Touch pad " + (on ? "on" : "off")); return true; }
                }
            }
            Log.Warn("The touch pad could not be switched " + (on ? "on" : "off"));
            return false;
        }
    }

    // The ROG key (M4, or the Armoury Crate key on other ASUS laptops). It is no normal key: the keyboard reports it as an event
    // number in its input report 0x5A, some models through the ASUS WMI event instead (G-Helper KeyboardListener.cs and
    // InputDispatcher.HandleEvent). Listens only while an action is chosen, never in dry run.
    public static class RogKey
    {
        public const string Leave = "", Open = "open", Mode = "mode", Screenshot = "screenshot", Play = "play", Mute = "mute";

        // Set by the tray: the actions that need the window.
        public static volatile Action ToggleWindow;

        // When the key was pressed last (any thread raises Pressed).
        public static DateTime? LastPress { get; private set; }
        public static event Action Pressed;

        sealed class Listener { public volatile bool Stop; public ManagementEventWatcher Wmi; }

        static readonly object Gate = new object();
        static Listener _on;
        static bool _dryLogged;
        static volatile string _action = Leave;
        static long _last;

        public static void Tick(string action, bool dry)
        {
            _action = action ?? Leave;
            bool want = _action != Leave;
            if (want && dry)
            {
                if (!_dryLogged) Log.Info("[DRYRUN] Would listen to the ROG key");
                _dryLogged = true;
                want = false;
            }
            else _dryLogged = false;
            lock (Gate)
            {
                if (want == (_on != null)) return;
                if (!want) { StopNow(); return; }
                var l = _on = new Listener();
                new Thread(() => Keyboard(l)) { IsBackground = true, Name = "RogControl ROG key" }.Start();
                try
                {
                    l.Wmi = new ManagementEventWatcher(new ManagementScope(@"root\wmi"), new WqlEventQuery("SELECT * FROM AsusAtkWmiEvent"));
                    l.Wmi.EventArrived += (s, e) => { try { Event(l, Convert.ToInt32(e.NewEvent["EventID"])); } catch (Exception ex) { Log.Debug("ROG key, WMI event: " + ex.Message); } };
                    l.Wmi.Start();
                }
                catch (Exception ex) { l.Wmi = null; Log.Debug("ROG key: no ASUS WMI events (" + ex.Message + ")"); }
                Log.Info("ROG key: listening");
            }
        }

        public static void Stop() { lock (Gate) StopNow(); }

        static void StopNow()
        {
            var l = _on;
            _on = null;
            if (l == null) return;
            l.Stop = true;
            if (l.Wmi != null) { try { l.Wmi.Stop(); l.Wmi.Dispose(); } catch { } }
            Log.Info("ROG key: no longer listening");
        }

        // Reads the keyboard's events until stopped; opens it again after sleep or when it was away.
        static void Keyboard(Listener l)
        {
            while (!l.Stop)
            {
                var streams = KeyboardLightingService.OpenInput();
                var readers = new List<Thread>();
                foreach (var s in streams)
                {
                    var stream = s;
                    var t = new Thread(() => Read(l, stream)) { IsBackground = true, Name = "RogControl ROG key reader" };
                    t.Start();
                    readers.Add(t);
                }
                foreach (var t in readers) t.Join();
                for (int i = 0; i < 20 && !l.Stop; i++) Thread.Sleep(250);
                KeyboardLightingService.Forget();
            }
        }

        static void Read(Listener l, HidStream s)
        {
            using (s)
            {
                s.ReadTimeout = 1000;
                while (!l.Stop)
                {
                    try
                    {
                        var d = s.Read();
                        if (d.Length > 1 && d[0] == 0x5A) Event(l, d[1]);
                    }
                    catch (TimeoutException) { }
                    catch (Exception ex) { Log.Debug("ROG key: the keyboard stopped answering: " + ex.Message); return; }
                }
            }
        }

        static void Event(Listener l, int id)
        {
            if (l.Stop || !ExtraRules.IsRogKey(id)) return;
            // The keyboard and WMI can both report the same press.
            long now = Environment.TickCount64;
            if (now - Interlocked.Exchange(ref _last, now) < 300) return;
            LastPress = DateTime.Now;
            string a = _action;
            Log.Debug("ROG key pressed (event " + id + "): " + a);
            var run = a == Open ? ToggleWindow : a == Mode ? FnKeyHook.CycleMode : a == Screenshot ? FnKeyHook.PrintScreen : a == Play ? FnKeyHook.PlayPause : a == Mute ? FnKeyHook.MuteSound : (Action)null;
            if (run != null) run();
            var h = Pressed;
            if (h != null) h();
        }
    }
}
