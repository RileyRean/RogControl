using System;
using RogControl.Services;

namespace RogControl
{
    // The situations of the table in Automation, in its column order.
    public enum Situation { Battery, WeakCharger, Everyday, Gaming, HeavyWork }

    // Says in plain words which mode runs, why, and what comes next (Home, the rail and the tray panel).
    // The conditions are asked in the same order as PowerManager.Decide.
    public static class NowText
    {
        public static bool ByHand(Engine e) { return e.Mode != UserMode.Auto; }

        // Auto with the automatic power manager switched off: RogControl sets no mode.
        public static bool Off(Engine e) { return !ByHand(e) && !e.Settings.PowerManagerEnabled; }

        public static Situation Now(Engine e)
        {
            var s = e.Settings;
            if (e.Battery.Present && !e.Battery.OnAc) return Situation.Battery;
            if (e.ChargerNow.IsLow) return Situation.WeakCharger;
            if (e.Game != null) return Situation.Gaming;
            // An unknown program's load changes nothing while the owner picked Silent, so the keyboard light does not follow it either.
            bool heavy = e.Heavy != null && !(e.HeavyOnlyByLoad && e.Mode == UserMode.ForceSaver);
            if (heavy || (e.Mode == UserMode.Auto && s.PowerManagerEnabled && e.Power.Current == PState.Performance)) return Situation.HeavyWork;
            return Situation.Everyday;
        }

        public static string ModeName(Engine e)
        {
            string n = Ui.ModeName(e.Power.Current);
            return Loc.T(n.Length > 0 ? n : Off(e) ? "No mode" : "Starting");
        }

        public static string Why(Engine e)
        {
            var s = e.Settings;
            if (ByHand(e)) return Loc.T("You picked it.");
            if (Off(e)) return Loc.T("The automatic power mode is switched off in Automation.");
            if (s.SaverOnBattery && e.Battery.Present && !e.Battery.OnAc) return Loc.T(PcInfo.Words("The laptop runs on battery, so it saves power.", "The PC runs on the UPS, so it saves power."));
            if (s.SaverOnLowCharger && e.ChargerNow.IsLow) return Loc.T("The connected charger is weak, so the laptop saves power.");
            if (e.Game != null) return Loc.F("{0} is running.", e.Game);
            if (e.Heavy != null) return Loc.F("Heavy work is running: {0}.", e.Heavy);
            if (e.Power.Current == PState.Performance) return Loc.T("The processor or the graphics are busy.");
            if (e.Installing != null) return Loc.F("An installation or update is running and does not need Turbo: {0}.", e.Installing);
            return Loc.T("Nothing demanding is running.");
        }

        public static string Next(Engine e)
        {
            var s = e.Settings;
            if (ByHand(e)) return Loc.T("It stays until you pick another mode or Auto.");
            if (Off(e)) return Loc.T("Pick a mode yourself, or switch it on again in Automation.");
            var p = e.Power.PendingState;
            if (p != PState.Unknown && p != e.Power.Current)
            {
                double m = e.Power.PendingMinutes;
                return m < 1 ? Loc.F("Switches to {0} in {1} seconds.", Loc.T(Ui.ModeName(p)), Math.Max(1, (int)Math.Round(m * 60)))
                    : Loc.F("Switches to {0} in {1} minutes.", Loc.T(Ui.ModeName(p)), m.ToString("0.#"));
            }
            if (s.SaverOnBattery && e.Battery.Present && !e.Battery.OnAc) return Loc.T(PcInfo.Words("It changes when you plug in the charger.", "It changes when the mains power is back."));
            if (s.SaverOnLowCharger && e.ChargerNow.IsLow) return Loc.T(e.ChargerNow.Weak ? "It changes when the battery has charged again or you plug in a stronger charger." : "It changes when you plug in a stronger charger.");
            string idle = Loc.T(string.Equals(s.AutoIdleProfile, "balanced", StringComparison.OrdinalIgnoreCase) ? "Balanced" : "Silent");
            if (e.Game != null) return Loc.F("Goes back to {0} after the game ends.", idle);
            if (e.Heavy != null || e.Power.Current == PState.Performance) return Loc.F("Goes back to {0} after the work ends.", idle);
            return Loc.T(s.GameDetectionEnabled ? "Goes to Turbo when a game or heavy work starts." : "Goes to Turbo when heavy work starts.");
        }

        // The line under the dry run switch.
        public static string DryRun(bool on)
        {
            return on ? PcInfo.Words("Nothing is written to the laptop.", "Nothing is written to the PC.") : PcInfo.Words("Off. Changes reach the laptop.", "Off. Changes reach the PC.");
        }

        public static string Temp(double v) { return double.IsNaN(v) ? "–" : v.ToString("0") + " °C"; }
        public static string Watts(double v) { return double.IsNaN(v) ? "–" : v.ToString("0") + " W"; }
        // The main value of the graphics: the temperature, or the load where there never is one.
        public static string Gpu(Engine e, out bool load)
        {
            load = GpuRules.NoTemperature(SystemCheck.Now.Nvidia, e.GpuTempSeen) && e.GpuOk;
            return load ? e.GpuUtil + " %" : Temp(e.GpuOk ? e.GpuTemp : double.NaN);
        }
        public static string Rpm(double v) { return double.IsNaN(v) || v < 0 ? "–" : v.ToString("0"); }
    }
}
