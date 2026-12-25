using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace RogControl.Services
{
    // The panel's optimal brightness (0x0005002A, G-Helper Display/ScreenControl.cs). The firmware knows only on and off;
    // 'on battery' means RogControl switches it when the charger is connected or removed.
    public static class OptimalBrightness
    {
        static int _sent = -1;

        public static void Again() { _sent = -1; }

        public static void Tick(int choice, bool onBattery, AsusAcpi acpi, bool dry)
        {
            int want = ExtraRules.OptimalBrightness(choice, onBattery);
            if (want < 0 || want == _sent) return;
            if (dry) { _sent = want; Log.Info("[DRYRUN] Would switch optimal display brightness " + (want == 1 ? "on" : "off")); return; }
            if (!acpi.IsOpen || !acpi.IsSupported(AsusAcpi.DEV_OPTIMAL_BRIGHTNESS)) return;
            _sent = want;
            Log.Info("Optimal display brightness " + (want == 1 ? "on" : "off") + ": firmware answered " + acpi.DeviceSet(AsusAcpi.DEV_OPTIMAL_BRIGHTNESS, want));
        }
    }

    // Switches the keyboard backlight off after a time without keyboard or mouse input and on again with the next input
    // (G-Helper Input/InputDispatcher.cs). Off by default. The level that comes back is the last one RogControl knows: from its
    // own function keys, otherwise the brightness slider in Laptop, Keyboard.
    public static class KeyboardTimeout
    {
        [StructLayout(LayoutKind.Sequential)]
        struct LASTINPUTINFO { public uint cbSize, dwTime; }
        [DllImport("user32.dll")]
        static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

        static Engine _e;
        static Timer _timer;
        static bool _dark, _dryLogged;
        static int _running;

        public static void Start(Engine e)
        {
            _e = e;
            _timer = new Timer(_ => Tick(), null, 1000, 1000);
        }

        public static void Stop()
        {
            var t = _timer;
            _timer = null;
            if (t != null) using (var done = new ManualResetEvent(false)) { if (t.Dispose(done)) done.WaitOne(3000); }
            if (_dark) Light();
        }

        static void Light()
        {
            int level = FnKeyHook.BacklightLevel;
            _dark = false;
            Log.Debug("Keyboard backlight on again: " + KeyboardLightingService.SendBacklightLevel(level >= 0 ? level : _e.Settings.KeyboardBrightness));
        }

        internal static double IdleSeconds()
        {
            var i = new LASTINPUTINFO { cbSize = 8 };
            return GetLastInputInfo(ref i) ? unchecked((uint)Environment.TickCount - i.dwTime) / 1000.0 : 0;
        }

        static void Tick()
        {
            if (Interlocked.Exchange(ref _running, 1) == 1) return;
            try
            {
                var s = _e.Settings;
                var b = _e.Battery;
                bool want = ExtraRules.BacklightDark(IdleSeconds(), b.Present && !b.OnAc ? s.BacklightOffBatterySeconds : s.BacklightOffPluggedSeconds);
                if (want == _dark) { if (!want) _dryLogged = false; return; }
                // Lighting it again undoes RogControl's own change, so that also runs in dry run.
                if (!want) { Light(); return; }
                if (s.DryRun) { if (!_dryLogged) { _dryLogged = true; Log.Info("[DRYRUN] Would switch the keyboard backlight off (no input)"); } return; }
                _dark = true;
                Log.Debug("Keyboard backlight off (no input): " + KeyboardLightingService.SendBacklightLevel(0));
            }
            catch (Exception ex) { Log.Debug("Keyboard backlight timeout: " + ex.Message); }
            finally { Volatile.Write(ref _running, 0); }
        }
    }
}
