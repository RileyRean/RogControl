using System;
using System.Collections.Generic;
using System.Linq;

namespace RogControl.Services
{
    // What the automation does differently on other kinds of PCs, without Windows or hardware calls (Tests/PcRulesTests.cs).

    public static class ChargerRules
    {
        public const int DefaultWatts = 120, SlimWatts = 45;

        // A laptop that certainly has no separate GPU: it comes with a USB-C charger of 45 to 100 W.
        public static bool Slim(bool desktop, Support nvidia, int otherAdapters) { return !desktop && nvidia == Support.No && otherAdapters < 2; }

        // The limit in use. A value of the user's own always counts; only the default is meant for gaming laptops.
        public static int Limit(int saved, bool slim) { return slim && saved == DefaultWatts ? SlimWatts : saved; }

        public static bool UsbCountsAsLow(bool setting, bool usbC, bool slim) { return setting && usbC && !slim; }
    }

    // The charger is weak because the battery really loses charge while it is plugged in: it drains for 20 s and is Loss points
    // lower than before. Draining alone proves nothing: a laptop stops charging at the charge limit (or when full) and takes
    // small amounts from the battery until it charges again a few points lower. So only charge below the point where every
    // laptop charges again (Hold under the limit) counts. A weak charger is strong again once the battery got the loss back.
    public sealed class DrainWatch
    {
        public const int Seconds = 20, Hold = 5, Loss = 3;
        DateTime? _since;
        int _from = -1;     // the level the loss is counted from, -1 = not known yet
        public bool Weak { get; private set; }

        public void Reset() { _since = null; _from = -1; Weak = false; }

        // off: the check is switched off, or a game pauses it. paused: an installation or update runs, whose load drains the
        // battery too. That only keeps a new drain from counting: a charger found weak before stays weak, or every background
        // updater would switch the refresh rate up and, a minute later, down again.
        // percent: the battery level, 0 or less = not known. limit: the charge limit in percent, 100 = none.
        public void Tick(bool off, bool paused, bool discharging, int percent, int limit, DateTime now)
        {
            if (off) { Reset(); return; }
            if (percent <= 0) { _since = null; return; }
            int top = limit - Hold;
            if (Weak)
            {
                if (percent >= Math.Min(_from, top)) { Reset(); _from = percent; }
                return;
            }
            if (paused) { _since = null; _from = percent; return; }
            if (percent > _from) _from = percent;
            if (!discharging) { _since = null; return; }
            if (!_since.HasValue) _since = now;
            if ((now - _since.Value).TotalSeconds >= Seconds && Math.Min(_from, top) - percent >= Loss) Weak = true;
        }
    }

    public static class EnergySaverRules
    {
        // Before Windows 11 24H2 energy saver needs a battery. Until the check is done a desktop counts as one without.
        public static bool CannotWork(bool worksOnAc, Support battery, bool desktop)
        {
            return !worksOnAc && (battery == Support.No || (battery == Support.Unknown && desktop));
        }
    }

    public static class FnLockRules
    {
        // Models whose firmware takes the Fn lock value the other way round: G-Helper app/AppConfig.cs, IsInvertedFNLock and IsTUF.
        static readonly string[] Turned = { "M140", "S550", "K650", "P540", "TUF", "TX Gaming", "TX Air" };

        public static bool Inverted(string model) { return Turned.Any(x => (model ?? "").IndexOf(x, StringComparison.OrdinalIgnoreCase) >= 0); }

        // The value for the firmware device 0x00100023 (G-Helper InputDispatcher.HardwareFnLock).
        public static int Value(bool plainFKeys, string model) { return !plainFKeys ^ Inverted(model) ? 1 : 0; }
    }

    public static class GpuRules
    {
        // 'Games use the faster GPU' needs two to choose from. A laptop with an NVIDIA GPU keeps it: the other one may be switched off.
        public static bool CanChoose(bool desktop, Support nvidia, int otherAdapters)
        {
            if (nvidia == Support.Unknown || (nvidia == Support.Yes && !desktop)) return true;
            return (nvidia == Support.Yes ? 1 : 0) + otherAdapters >= 2;
        }

        // Graphics that never reported a temperature (most built-in ones).
        public static bool NoTemperature(Support nvidia, bool seen) { return nvidia == Support.No && !seen; }
    }

    public static class FanRules
    {
        // Nobody reports fan speeds here. Both are No only after the hardware check.
        public static bool NoReadings(Support asus, Support makerFans) { return asus == Support.No && makerFans == Support.No; }
    }

    public static class SteamRules
    {
        // The folder to scan: the saved one. Only when that does not exist, the one Steam's setup wrote to HKLM, if it is a real
        // local folder with a library. An empty choice stays empty.
        public static string Folder(string saved, string installed, Func<string, bool> exists)
        {
            saved = (saved ?? "").Trim();
            installed = (installed ?? "").Trim();
            if (saved.Length == 0 || exists(saved)) return saved;
            bool local = installed.Length > 3 && char.IsAsciiLetter(installed[0]) && installed[1] == ':' && installed[2] == '\\';
            return local && exists(installed.TrimEnd('\\') + @"\steamapps") ? installed.TrimEnd('\\') : saved;
        }
    }

    public static class ResetRules
    {
        // The end of the report of 'Hand control back to Windows'; parts this PC does not have are left out.
        public static string NotTouched(Support asus, Support igpuMemory, Support cpuLimits)
        {
            var l = new List<string>();
            bool a = asus != Support.No;
            if (a) l.AddRange(new[] { "ASUS services", "boot sound", "status LEDs" });
            if (a && igpuMemory != Support.No) l.Add("memory for the AMD graphics");
            if (a) l.AddRange(new[] { "optimal display brightness", "keyboard lighting" });
            l.Add("VRR flag");
            if (cpuLimits != Support.No || a) l.Add("power limits already sent (they reset at the next restart)");
            return "Not touched: " + string.Join(", ", l) + ".";
        }

        public static string StillWorking(Support asus, Support nvidia)
        {
            bool a = asus != Support.No;
            return "Still working, because they have their own switches: " + (a && nvidia != Support.No ? "NVIDIA wake fallback, " : "") + "display colour" + (a ? ", function keys" : "") + " and Win key lock.";
        }
    }
}
