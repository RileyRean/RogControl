using System;
using System.Runtime.InteropServices;

namespace RogControl.Services
{
    // Keep awake (the switches in the left menu and the tray panel): the PC does not fall asleep by itself while it is on. The
    // screen may still switch off, unless the second switch keeps it on too. Nothing in Windows is changed: RogControl only asks
    // (a power request, listed by 'powercfg /requests'), and Windows drops the request when RogControl closes or crashes.
    // Not saved on purpose: off after every start, so a laptop is not kept awake by a switch forgotten days ago.
    // Not SetThreadExecutionState: the core tests and IdleSaving use that, and ending it there would end this too.
    //
    // What Windows still does (documented at PowerSetRequest): the power button, the lid and Sleep in the Start menu always work
    // and end the request; on battery a Modern Standby PC ends it 5 minutes after its own sleep time. So it is asked for again
    // after a wake and when the charger comes back.
    public static class KeepAwake
    {
        // POWER_REQUEST_TYPE
        internal const int Display = 0, System = 1;
        static readonly object Gate = new object();
        static bool _wasOnAc = true;

        // Asks Windows for a request type (true) or takes that back (false); says whether it worked. Replaced in tests.
        internal static Func<int, bool, bool> Ask = AskWindows;

        public static bool On { get; private set; }
        // The choice for the screen; it counts only while On.
        public static bool Screen { get; private set; }

        // Raised on the caller's thread after a change.
        public static event Action Changed;

        // False when Windows refused; then it is off.
        public static bool Set(bool on, bool screen)
        {
            bool ok = true;
            lock (Gate)
            {
                if (on == On && screen == Screen) return true;
                bool wasOn = On, hadScreen = On && Screen;
                if (on && !wasOn) ok = Ask(System, true);
                On = on && ok;
                Screen = screen;
                if (hadScreen && !(On && Screen)) Ask(Display, false);
                else if (On && Screen && !hadScreen && !Ask(Display, true)) { Screen = false; ok = false; }
                if (wasOn && !On) Ask(System, false);
                Log.Info("Keep awake: " + (!ok ? "Windows refused (error " + Marshal.GetLastPInvokeError() + "); now " : "") + (On ? Screen ? "on, the screen stays on too" : "on, the screen may switch off" : "off"));
            }
            var c = Changed;
            if (c != null) c();
            return ok;
        }

        // After a wake: Windows has ended the requests.
        public static void Renew()
        {
            lock (Gate)
            {
                if (!On) return;
                Ask(System, false);
                bool ok = Ask(System, true);
                if (Screen) { Ask(Display, false); ok &= Ask(Display, true); }
                if (ok) Log.Info("Keep awake: asked for again");
                else Log.Warn("Keep awake: Windows refused to renew it");
            }
        }

        // Every Engine tick.
        public static void Tick(bool onAc)
        {
            bool back = onAc && !_wasOnAc;
            _wasOnAc = onAc;
            if (back) Renew();
        }

        public static void Shutdown() { Set(false, false); }

        // ---------- Windows ----------

        // REASON_CONTEXT with a simple text. The union in it is as large as its other form (a module, two numbers, a pointer).
        [StructLayout(LayoutKind.Sequential)]
        struct Reason
        {
            public uint Version, Flags;
            public IntPtr Text, Unused1, Unused2;
        }

        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr PowerCreateRequest(ref Reason context);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool PowerSetRequest(IntPtr request, int type);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool PowerClearRequest(IntPtr request, int type);

        static IntPtr _request;

        static bool AskWindows(int type, bool on)
        {
            if (_request == IntPtr.Zero)
            {
                var text = Marshal.StringToHGlobalUni("Keep awake is on in RogControl");
                try
                {
                    var r = new Reason { Flags = 1 /* POWER_REQUEST_CONTEXT_SIMPLE_STRING */, Text = text };
                    var h = PowerCreateRequest(ref r);
                    if (h == IntPtr.Zero || h == new IntPtr(-1)) return false;
                    _request = h;
                }
                finally { Marshal.FreeHGlobal(text); }
            }
            return on ? PowerSetRequest(_request, type) : PowerClearRequest(_request, type);
        }
    }
}
