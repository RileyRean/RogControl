using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RogControl.Models;

namespace RogControl.Services
{
    // One change shown in the bar at the bottom: what it is called, the value in use and the value typed.
    public sealed class PendingChange
    {
        public string Name = "", Old = "", New = "";
        // AppSettings properties it writes (empty for power limits, which have their own file).
        public string[] Props = new string[0];
        // The change is part of what a power mode sets or how Auto picks one, so power settings are applied again.
        public bool Power;
    }

    // Finds the settings that were changed in the window and not applied yet. Pure, so the automated tests cover it.
    //   live:  the settings in use
    //   clean: what the views wrote right after they loaded the live settings
    //   now:   what the views write at this moment
    // A property counts only when it differs from both. A difference to 'live' alone can come from a value the control
    // cannot show exactly, or from code that changed the setting meanwhile (a safety switch-off): that is not the
    // user's change and must never be written back.
    public static class PendingChanges
    {
        sealed class Item
        {
            public string Name;
            public string[] Props;
            public Func<AppSettings, string> Show;
            public bool Power;
        }

        static readonly List<Item> Items = new List<Item>
        {
            P("Automatic power mode", s => OnOff(s.PowerManagerEnabled), "PowerManagerEnabled"),
            P("Power mode on battery", s => s.SaverOnBattery ? "Silent" : "Same as plugged in", "SaverOnBattery"),
            P("Power mode on a weak charger", s => s.SaverOnLowCharger ? "Silent" : "Same as a strong charger", "SaverOnLowCharger"),
            P("Everyday power mode", s => s.AutoIdleProfile == "balanced" ? "Balanced" : "Silent", "AutoIdleProfile"),
            P("Game detection", s => OnOff(s.GameDetectionEnabled), "GameDetectionEnabled"),
            P("Heavy work detection", s => OnOff(s.HeavyAppDetection), "HeavyAppDetection"),
            P("Installation detection", s => OnOff(s.InstallDetection), "InstallDetection"),
            I("Automatic refresh rate", s => OnOff(s.DisplayEnabled), "DisplayEnabled"),
            I("Refresh rate on battery", s => Hz(s.HzOnBattery), "HzOnBattery"),
            I("Refresh rate on a weak charger", s => Hz(s.HzLowCharger), "HzLowCharger"),
            I("Everyday refresh rate", s => Hz(s.HzNormal), "HzNormal"),
            I("Refresh rate in games", s => Hz(s.HzGaming), "HzGaming"),
            I("Automatic keyboard light", s => OnOff(s.KbLevelAuto), "KbLevelAuto"),
            I("Keyboard light on battery", s => KeyboardLevels.Name(s.KbLevelBattery), "KbLevelBattery"),
            I("Keyboard light on a weak charger", s => KeyboardLevels.Name(s.KbLevelWeakCharger), "KbLevelWeakCharger"),
            I("Everyday keyboard light", s => KeyboardLevels.Name(s.KbLevelEveryday), "KbLevelEveryday"),
            I("Keyboard light in games", s => KeyboardLevels.Name(s.KbLevelGaming), "KbLevelGaming"),
            I("Keyboard light during heavy work", s => KeyboardLevels.Name(s.KbLevelHeavy), "KbLevelHeavy"),
            P("Energy saver", s => OnOff(s.UseEnergySaver), "UseEnergySaver"),
            P("Energy saver only in Silent", s => OnOff(s.EnergySaverOnlyInSilent), "EnergySaverOnlyInSilent"),
            P("Energy saver delay", s => N(s.EnergySaverDelayMinutes) + " min", "EnergySaverDelayMinutes"),
            P("Energy saver off under load", s => OnOff(s.EnergySaverOffOnLoad), "EnergySaverOffOnLoad"),
            P("Energy saver CPU load", s => s.EnergySaverCpuLoad + " %", "EnergySaverCpuLoad"),
            P("Energy saver GPU load", s => s.EnergySaverGpuLoad + " %", "EnergySaverGpuLoad"),
            P("Visual effects with energy saver", s => s.SaverVisualEffects ? "Off" : "Unchanged", "SaverVisualEffects"),
            P("CPU boost in Silent", s => Boost(s.SaverBoostWrite, s.SaverBoostMode), "SaverBoostWrite", "SaverBoostMode"),
            P("CPU boost in Balanced", s => Boost(s.BalancedBoostWrite, s.BalancedBoostMode), "BalancedBoostWrite", "BalancedBoostMode"),
            P("CPU boost in Turbo", s => Boost(s.PerformanceBoostWrite, s.PerformanceBoostMode), "PerformanceBoostWrite", "PerformanceBoostMode"),
            P("Windows power mode follows the mode", s => OnOff(s.UseOverlay), "UseOverlay"),
            P("Windows power mode in Silent", s => Overlay(s.SaverOverlay), "SaverOverlay"),
            P("Windows power mode in Balanced", s => Overlay(s.BalancedOverlay), "BalancedOverlay"),
            P("Windows power mode in Turbo", s => Overlay(s.PerformanceOverlay), "PerformanceOverlay"),
            P("Boost written into the power mode", s => OnOff(s.WriteBoostToOverlay), "WriteBoostToOverlay"),
            P("ASUS firmware mode", s => OnOff(s.FirmwareModeEnabled), "FirmwareModeEnabled"),
            P("NVIDIA GPU in Silent", s => s.EcoInSaver ? "Off" : "On", "EcoInSaver"),
            P("Windows CPU limits", s => OnOff(s.SaverCpuCap), "SaverCpuCap"),
            P("CPU limit in Silent", s => s.SaverMaxCpuPercent + " %", "SaverMaxCpuPercent"),
            P("Energy preference in Silent", s => N(s.SaverEpp), "SaverEpp"),
            P("CPU limit in Balanced and Turbo", s => s.PerformanceMaxCpuPercent + " %", "PerformanceMaxCpuPercent"),
            P("Energy preference in Balanced and Turbo", s => N(s.PerformanceEpp), "PerformanceEpp"),
            P("Highest CPU clock in Silent", s => Mhz(s.SaverMaxMhz), "SaverMaxMhz"),
            P("Highest CPU clock in Balanced", s => Mhz(s.BalancedMaxMhz), "BalancedMaxMhz"),
            P("Highest CPU clock in Turbo", s => Mhz(s.PerformanceMaxMhz), "PerformanceMaxMhz"),
            P("Cores awake at least in Silent", s => Share(s.SaverMinCores), "SaverMinCores"),
            P("Cores awake at least in Balanced", s => Share(s.BalancedMinCores), "BalancedMinCores"),
            P("Cores awake at least in Turbo", s => Share(s.PerformanceMinCores), "PerformanceMinCores"),
            P("Cores used at most in Silent", s => Share(s.SaverMaxCores), "SaverMaxCores"),
            P("Cores used at most in Balanced", s => Share(s.BalancedMaxCores), "BalancedMaxCores"),
            P("Cores used at most in Turbo", s => Share(s.PerformanceMaxCores), "PerformanceMaxCores"),
            I("Games run on", s => s.GameCcd == 0 ? "All cores" : "CCD " + (s.GameCcd - 1), "GameCcd"),
            P("No CPU limit in games", s => OnOff(s.NoCapInGame), "NoCapInGame"),
            P("Turbo from GPU load", s => OnOff(s.UseGpuThreshold), "UseGpuThreshold"),
            P("GPU load for Turbo", s => s.GpuThresholdPercent + " %", "GpuThresholdPercent"),
            P("Turbo from CPU load", s => OnOff(s.UseCpuThreshold), "UseCpuThreshold"),
            P("CPU load for Turbo", s => s.CpuThresholdPercent + " %", "CpuThresholdPercent"),
            P("Delay before Turbo", s => N(s.EnterPerformanceAfterMinutes) + " min", "EnterPerformanceAfterMinutes"),
            P("Delay before leaving Turbo", s => N(s.EnterSaverAfterMinutes) + " min", "EnterSaverAfterMinutes"),
            P("Weak charger below", s => s.LowChargerWatts + " W", "LowChargerWatts"),
            P("USB-C charger counts as weak", s => OnOff(s.UsbCCountsAsLow), "UsbCCountsAsLow"),
            P("Weak charger from battery drain", s => OnOff(s.LowChargerFallback), "LowChargerFallback"),
            P("Battery drain ignored in games", s => OnOff(s.FallbackNotInGame), "FallbackNotInGame"),
            P("Steam folder", s => s.SteamPath, "SteamPath"),
            P("Extra game folders", s => Count(s.ExtraGameFolders), "ExtraGameFolders"),
            P("Games added by hand", s => Count(s.ManualProcesses), "ManualProcesses"),
            P("Ignored programs", s => Count(s.IgnoredProcesses), "IgnoredProcesses"),
            P("Games noticed by their load", s => OnOff(s.GameByLoad), "GameByLoad"),
            P("Heavy work noticed by its load", s => OnOff(s.HeavyByLoad), "HeavyByLoad"),
            P("GPU load of a demanding program", s => s.LoadGpuPercent + " %", "LoadGpuPercent"),
            P("CPU load of a demanding program", s => s.LoadCpuPercent + " %", "LoadCpuPercent"),
            P("Heavy work list", s => Count(s.HeavyProcesses), "HeavyProcesses"),
            P("Installation list", s => Count(s.InstallProcesses), "InstallProcesses"),
            I("Read the GPU every", s => s.GpuPollSeconds + " s", "GpuPollSeconds"),
            I("Charge limit", s => OnOff(s.ChargeLimitEnabled), "ChargeLimitEnabled"),
            I("Charge up to", s => s.ChargeLimitPercent + " %", "ChargeLimitPercent"),
            I("Charge limit starts after", s => s.PluggedMinutesBeforeLimit + " min", "PluggedMinutesBeforeLimit"),
            I("Charge limit without the write test", s => OnOff(s.ChargeBypassTest), "ChargeBypassTest"),
            I("Calibration reminder", s => s.CalibrationReminderDays + " days", "CalibrationReminderDays"),
            I("Linked fans", s => OnOff(s.FanLinkEnabled), "FanLinkEnabled"),
            I("Fan curves written to the laptop", s => OnOff(s.FanWritesEnabled), "FanWritesEnabled"),
            I("Full fan speed from", s => s.FanSafetyTemp + " °C", "FanSafetyTemp"),
            I("CPU fan curve", s => Curve(s.CpuFanCurve), "CpuFanCurve"),
            I("GPU fan curve", s => Curve(s.GpuFanCurve), "GpuFanCurve"),
            I("Mid fan", s => OnOff(s.MidFanEnabled), "MidFanEnabled"),
            I("Mid fan follows", s => s.MidFanSource == "gpu" ? "GPU" : s.MidFanSource == "max" ? "Higher of CPU and GPU" : "CPU", "MidFanSource"),
            I("Mid fan curve", s => Curve(s.MidFanCurve), "MidFanCurve"),
            I("Laptop control (other makers)", s => OnOff(s.MakerControl), "MakerControl"),
            I("Laptop's power mode follows", s => OnOff(s.MakerModeFollow), "MakerModeFollow"),
            I("Battery limit of the laptop", s => s.MakerBatteryLimit == 0 ? "Unchanged" : s.MakerBatteryLimit + " %", "MakerBatteryLimit"),
            I("GPU undervolt curve", s => OnOff(s.GpuCurveEnabled), "GpuCurveEnabled"),
            I("Points of the GPU undervolt curve", s => Curve(s.GpuCurve), "GpuCurve"),
            I("Keyboard lighting", s => OnOff(s.KeyboardLightingEnabled), "KeyboardLightingEnabled"),
            I("Keyboard colour", s => "#" + s.KeyboardR.ToString("X2") + s.KeyboardG.ToString("X2") + s.KeyboardB.ToString("X2"), "KeyboardR", "KeyboardG", "KeyboardB"),
            I("Keyboard effect", s => Cap(s.KeyboardLightingMode), "KeyboardLightingMode"),
            I("Keyboard brightness set by RogControl", s => OnOff(s.KeyboardSetBrightness), "KeyboardSetBrightness"),
            I("Keyboard brightness", s => N(s.KeyboardBrightness), "KeyboardBrightness"),
            I("Keyboard colour at start", s => OnOff(s.KeyboardApplyOnStart), "KeyboardApplyOnStart"),
            I("Keyboard animation speed", s => s.KeyboardSpeed <= 0 ? "Slow" : s.KeyboardSpeed >= 2 ? "Fast" : "Normal", "KeyboardSpeed"),
            I("Keyboard backlight off, plugged in", s => After(s.BacklightOffPluggedSeconds), "BacklightOffPluggedSeconds"),
            I("Keyboard backlight off, on battery", s => After(s.BacklightOffBatterySeconds), "BacklightOffBatterySeconds"),
            I("Start with Windows", s => OnOff(s.StartWithWindows), "StartWithWindows"),
            I("Start hidden in the tray", s => OnOff(s.StartMinimized), "StartMinimized"),
            I("Close to the tray", s => OnOff(s.CloseToTray), "CloseToTray"),
            I("Window always on top", s => OnOff(s.AlwaysOnTop), "AlwaysOnTop"),
            I("Read the sensors every", s => s.PollSeconds + " s", "PollSeconds"),
            I("Check settings again every", s => s.EnforceMinutes == 0 ? "Off" : s.EnforceMinutes + " min", "EnforceMinutes")
        };

        static string Mhz(int v) { return v == 0 ? "Unchanged" : v + " MHz"; }
        static string Share(int v) { return v == 0 ? "Unchanged" : v + " %"; }

        static string After(int seconds) { return seconds == 0 ? "Never" : seconds + " s"; }

        static Item I(string name, Func<AppSettings, string> show, params string[] props) { return new Item { Name = name, Show = show, Props = props }; }
        static Item P(string name, Func<AppSettings, string> show, params string[] props) { var i = I(name, show, props); i.Power = true; return i; }

        // Every property the list names (the tests check that each one exists and is named once).
        public static IEnumerable<string> KnownProperties { get { return Items.SelectMany(i => i.Props); } }

        // A copy that shares the lists: views replace a list in the copy, they never edit it in place.
        public static AppSettings Copy(AppSettings from)
        {
            var to = new AppSettings();
            foreach (var p in typeof(AppSettings).GetProperties())
                if (p.CanWrite && p.CanRead) p.SetValue(to, p.GetValue(from));
            return to;
        }

        public static List<PendingChange> Diff(AppSettings live, AppSettings clean, AppSettings now)
        {
            var changed = new HashSet<string>();
            foreach (var p in typeof(AppSettings).GetProperties())
            {
                if (!p.CanWrite || !p.CanRead) continue;
                object n = p.GetValue(now);
                if (!Same(n, p.GetValue(live)) && !Same(n, p.GetValue(clean))) changed.Add(p.Name);
            }
            var list = new List<PendingChange>();
            foreach (var i in Items)
            {
                var props = i.Props.Where(changed.Contains).ToArray();
                if (props.Length == 0) continue;
                list.Add(new PendingChange { Name = i.Name, Old = Text(i, live), New = Text(i, now), Props = props, Power = i.Power });
                foreach (var p in props) changed.Remove(p);
            }
            // A setting without a name here is still shown and applied.
            foreach (var p in changed.OrderBy(x => x, StringComparer.Ordinal))
                list.Add(new PendingChange { Name = p, Old = Convert.ToString(Get(p, live), CultureInfo.InvariantCulture), New = Convert.ToString(Get(p, now), CultureInfo.InvariantCulture), Props = new[] { p }, Power = true });
            return list;
        }

        // Writes only the changed properties into the live settings.
        public static void Write(IEnumerable<PendingChange> changes, AppSettings now, AppSettings live)
        {
            foreach (var name in changes.SelectMany(c => c.Props))
            {
                var p = typeof(AppSettings).GetProperty(name);
                p.SetValue(live, p.GetValue(now));
            }
        }

        static object Get(string prop, AppSettings s) { return typeof(AppSettings).GetProperty(prop).GetValue(s); }

        static string Text(Item i, AppSettings s)
        {
            try { return i.Show(s) ?? ""; }
            catch { return ""; }
        }

        static bool Same(object a, object b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            var fa = a as FanPoint; var fb = b as FanPoint;
            if (fa != null && fb != null) return fa.Temp == fb.Temp && fa.Percent == fb.Percent;
            var ga = a as GpuCurvePoint; var gb = b as GpuCurvePoint;
            if (ga != null && gb != null) return ga.Mv == gb.Mv && ga.Mhz == gb.Mhz;
            if (a is string || !(a is IList) || !(b is IList)) return a.Equals(b);
            var la = (IList)a; var lb = (IList)b;
            if (la.Count != lb.Count) return false;
            for (int i = 0; i < la.Count; i++) if (!Same(la[i], lb[i])) return false;
            return true;
        }

        static string OnOff(bool v) { return v ? "On" : "Off"; }
        static string N(double v) { return v.ToString("0.##", CultureInfo.CurrentCulture); }
        static string Hz(int v) { return v <= 0 ? "Highest" : v + " Hz"; }
        static string Count(List<string> l) { int n = l == null ? 0 : l.Count; return n.ToString(CultureInfo.InvariantCulture) + (n == 1 ? " entry" : " entries"); }
        static string Cap(string s) { return string.IsNullOrEmpty(s) ? "" : char.ToUpperInvariant(s[0]) + s.Substring(1); }

        static string Curve(List<FanPoint> c)
        {
            if (c == null || c.Count == 0) return "";
            return c.Count + " points, " + c[0].Percent + " to " + c[c.Count - 1].Percent + " %";
        }

        static string Curve(List<GpuCurvePoint> c)
        {
            if (c == null || c.Count == 0) return "None";
            return c.Count + " points, up to " + c[c.Count - 1].Mhz + " MHz at " + c[c.Count - 1].Mv + " mV";
        }

        static readonly string[] BoostNames = { "Disabled", "Enabled", "Aggressive", "Efficient enabled", "Efficient aggressive" };
        static string Boost(bool write, int v) { return !write ? "Unchanged" : v >= 0 && v < BoostNames.Length ? BoostNames[v] : N(v); }

        static string Overlay(string v)
        {
            switch (v ?? "")
            {
                case "": return "Unchanged";
                case "OVERLAY_SCHEME_MIN": return "Best power efficiency";
                case "OVERLAY_SCHEME_NONE": return "Balanced";
                case "OVERLAY_SCHEME_HIGH": return "Higher performance";
                case "OVERLAY_SCHEME_MAX": return "Best performance";
                default: return v;
            }
        }
    }
}
