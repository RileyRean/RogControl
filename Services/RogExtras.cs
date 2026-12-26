using System;
using System.Runtime.InteropServices;
using System.Threading;
using RogControl.Models;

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
        // One at a time: going dark or light again here, and a new level from Automation.
        static readonly object LevelGate = new object();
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
            lock (LevelGate) if (_dark) Light();
        }

        // A level from Automation. While the light is off for lack of input it is kept for the next input.
        internal static string SetLevel(int level)
        {
            lock (LevelGate)
            {
                if (_dark) { FnKeyHook.RememberLevel(level); return "Backlight level " + level + " kept until the next input"; }
                string r = KeyboardLightingService.SendBacklightLevel(level);
                if (!r.StartsWith("FAIL", StringComparison.Ordinal)) FnKeyHook.RememberLevel(level);
                return r;
            }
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
                if (!want) { lock (LevelGate) Light(); return; }
                if (s.DryRun) { if (!_dryLogged) { _dryLogged = true; Log.Info("[DRYRUN] Would switch the keyboard backlight off (no input)"); } return; }
                lock (LevelGate)
                {
                    _dark = true;
                    Log.Debug("Keyboard backlight off (no input): " + KeyboardLightingService.SendBacklightLevel(0));
                }
            }
            catch (Exception ex) { Log.Debug("Keyboard backlight timeout: " + ex.Message); }
            finally { Volatile.Write(ref _running, 0); }
        }
    }

    // Keyboard light of the table in Automation: one level per situation, sent once when the situation or the choice changes
    // (and after sleep), so a level picked with the keyboard's own keys stays until then. Called from Engine.TickCore, off the
    // UI thread. When it stops (switched off, RogControl closes) after it switched the light off, the light comes on again.
    public static class KeyboardAuto
    {
        static readonly object Gate = new object();
        static string _done, _failed;
        static bool _switchedOff;
        static DateTime _next = DateTime.MinValue;

        // After sleep, a dry run change and 'Re-apply': the keyboard needs a moment to come back.
        public static void Again() { lock (Gate) { _done = null; _next = DateTime.UtcNow.AddSeconds(6); } }

        public static void Tick(AppSettings s, Situation now, bool dry)
        {
            lock (Gate)
            {
                if (!s.KbLevelAuto) { _done = null; Back(s, dry, "no longer set by Automation"); return; }
                int level = KeyboardLevels.For(s, (int)now);
                string key = now + ":" + level;
                if (key == _done || DateTime.UtcNow < _next) return;
                if (level < 0) { _done = key; return; }
                if (dry) { _done = key; Log.Info("[DRYRUN] Would set the keyboard light to " + KeyboardLevels.Name(level) + " (" + now + ")"); return; }
                string r = KeyboardTimeout.SetLevel(level);
                if (r.StartsWith("FAIL", StringComparison.Ordinal))
                {
                    _next = DateTime.UtcNow.AddSeconds(60);
                    if (_failed != key) Log.Warn("Keyboard light (" + now + "): " + r + "; trying again every minute");
                    _failed = key;
                    return;
                }
                _done = key;
                _failed = null;
                _switchedOff = level == 0;
                Log.Info("Keyboard light " + KeyboardLevels.Name(level) + " (" + now + "): " + r);
            }
        }

        // After KeyboardTimeout.Stop, so the light is not dark for lack of input any more.
        public static void Stop(AppSettings s) { lock (Gate) Back(s, s.DryRun, "RogControl closes"); }

        static void Back(AppSettings s, bool dry, string why)
        {
            int level = KeyboardLevels.Back(_switchedOff, FnKeyHook.BacklightLevel, s.KeyboardBrightness);
            _switchedOff = false;
            if (level < 0) return;
            if (dry) Log.Info("[DRYRUN] Would switch the keyboard light on again (" + why + ")");
            else Log.Info("Keyboard light on again (" + why + "): " + KeyboardTimeout.SetLevel(level));
        }
    }
}
