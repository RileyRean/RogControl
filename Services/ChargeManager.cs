using System;
using Microsoft.Win32;
using RogControl.Models;

namespace RogControl.Services
{
    public class ChargeManager
    {
        // G-Helper uses this ASUS device for the battery charge limit.
        public const uint BatteryLimitDevice = 0x00120057;

        // Devices the charge limit may be written to: settings.json must not be able to point this write at another
        // ATKACPI device (CPU temperature limit, fans). Only G-Helper's id is known for the battery limit.
        static readonly uint[] AllowedDevices = { BatteryLimitDevice };

        static uint? Parse(string id)
        {
            try { return Convert.ToUInt32((id ?? "").Trim(), 16); }
            catch { return null; }
        }

        public static bool IsAllowedDevice(string id)
        {
            var v = Parse(id);
            return v.HasValue && Array.IndexOf(AllowedDevices, v.Value) >= 0;
        }

        // The device in settings.json (AsusBatteryLimitDeviceId), the same one the battery self-test checks, if it is on the
        // allowlist; G-Helper's id otherwise.
        public static uint DeviceOf(AppSettings s)
        {
            var v = Parse(s.AsusBatteryLimitDeviceId);
            if (v.HasValue && Array.IndexOf(AllowedDevices, v.Value) >= 0) return v.Value;
            return BatteryLimitDevice;
        }
        const string AsusOptKey = @"SOFTWARE\ASUS\ASUS System Control Interface\AsusOptimization\ASUS Keyboard Hotkeys";
        const string ChargingRateName = "ChargingRate";

        DateTime? _pluggedSince;
        bool _prevAc;
        bool _first = true;
        // Plugged in already when RogControl started: since when is unknown, so the delay counts as passed. Otherwise every
        // start (or update) of RogControl would lift the limit for the length of the delay.
        bool _pluggedBefore;
        int _lastApplied = -1;
        DateTime _failAt = DateTime.MinValue;
        // The limit RogControl really wrote to the laptop in this session (never a dry run), or -1. Reset() keeps it: it is
        // what decides whether a limit must be lifted after the user switched the charge limit off.
        int _written = -1;
        // Registry write of the ASUS charging rate; the tests replace it.
        internal Func<int, bool> RateWriter = WriteChargingRate;
        public DateTime AppliedAt = DateTime.MinValue;
        public bool FullOverride;
        public bool ApplyOverride;
        public bool Calibrating;

        bool OwnLimitActive { get { return _written >= 0 && _written < 100; } }

        // Makes the next Tick write again. Called on every settings change, so it must not forget _written.
        public void Reset() { _lastApplied = -1; _failAt = DateTime.MinValue; }

        public void StartCalibration() { Calibrating = true; ApplyOverride = false; Reset(); }

        static int Clamp(int pct) { return Math.Max(40, Math.Min(100, pct)); }

        public string Tick(BatteryInfo b, AppSettings s, AsusAcpi acpi, bool dry)
        {
            if (!b.Present) return "No battery detected";
            if (_first || b.OnAc != _prevAc)
            {
                _pluggedBefore = _first && b.OnAc;
                _pluggedSince = b.OnAc ? DateTime.Now : (DateTime?)null;
                if (!b.OnAc) { FullOverride = false; ApplyOverride = false; }
                _prevAc = b.OnAc;
                _first = false;
            }
            // Also ends 'Apply limit now' when the charge limit is switched off while plugged in.
            if (!s.ChargeLimitEnabled) ApplyOverride = false;
            // Undoing RogControl's own limit is allowed in dry run (like the fans and GPU preferences).
            bool lift = !s.ChargeLimitEnabled && OwnLimitActive;
            int target;
            string status;
            if (!b.OnAc)
            {
                if (!s.ChargeLimitEnabled && !lift) return "On battery - charge limit not managed";
                target = 100; status = "On battery - limit lifted to 100% for next charge";
            }
            else
            {
                double mins = _pluggedSince.HasValue ? (DateTime.Now - _pluggedSince.Value).TotalMinutes : 0;
                if (Calibrating)
                {
                    target = 100;
                    status = "Calibration: charging to 100%";
                    if (b.Percent >= 100)
                    {
                        Calibrating = false;
                        s.LastCalibration = DateTime.Now;
                        ConfigService.Save(s);
                        Log.Info("Calibration finished at 100%");
                    }
                }
                else if (FullOverride) { target = 100; status = "Full charge override active until unplugged"; }
                else if (ApplyOverride) { target = Clamp(s.ChargeLimitPercent); status = "Limit " + target + "% applied manually (until unplugged)"; }
                else if (!s.ChargeLimitEnabled)
                {
                    // Not managed: only lift a limit this session set itself; otherwise leave MyASUS's value alone.
                    if (!lift) return "Charge limit disabled (not managed by RogControl)";
                    target = 100; status = "Charge limit disabled - lifting the limit RogControl set to 100%";
                }
                else if (_pluggedBefore) { target = Clamp(s.ChargeLimitPercent); status = "Plugged in since before RogControl started - limit " + target + "% active"; }
                else if (mins >= s.PluggedMinutesBeforeLimit) { target = Clamp(s.ChargeLimitPercent); status = "Plugged " + (int)mins + " min - limit " + target + "% active"; }
                else { target = 100; status = "Plugged " + (int)mins + " min - limit " + Clamp(s.ChargeLimitPercent) + "% in " + (int)(s.PluggedMinutesBeforeLimit - mins) + " min"; }
            }

            if (target < 100 && !dry && !s.ChargeBypassTest && !SelfTestGate.ChargeOk(s))
                return status + " - LOCKED: pass the battery write test (Settings, When something is wrong) or tick the bypass box in Laptop, Battery and sleep";

            bool recheck = s.EnforceMinutes > 0 && _lastApplied >= 0 && (DateTime.Now - AppliedAt).TotalMinutes >= s.EnforceMinutes;
            if (target != _lastApplied || recheck || lift)
            {
                if ((DateTime.Now - _failAt).TotalSeconds >= 60)
                {
                    if (lift && dry) Log.Info("Dry run is on, but undoing RogControl's own charge limit");
                    if (SetLimit(target, s, acpi, dry && !lift, recheck && !lift)) { _lastApplied = target; AppliedAt = DateTime.Now; _failAt = DateTime.MinValue; }
                    else { _failAt = DateTime.Now; status += " (limit write FAILED, retrying in 60 s)"; }
                }
                else status += " (last limit write failed, waiting to retry)";
            }
            return status;
        }

        public bool ForceLimit(int pct, AppSettings s, AsusAcpi acpi, bool dry)
        {
            bool ok = SetLimit(Clamp(pct), s, acpi, dry, false);
            if (ok) { _lastApplied = Clamp(pct); AppliedAt = DateTime.Now; }
            return ok;
        }

        bool SetLimit(int pct, AppSettings s, AsusAcpi acpi, bool dry, bool recheck)
        {
            pct = Clamp(pct);
            if (dry)
            {
                if (!recheck) Log.Info("[DRYRUN] Would set ASUS battery limit to " + pct + "% (device 0x" + DeviceOf(s).ToString("X8") + ") and write ChargingRate=" + pct);
                return true;
            }
            if (!acpi.TryOpen()) return false;
            uint dev = DeviceOf(s);
            int res = acpi.DeviceSet(dev, pct);
            int back = acpi.DeviceGet(dev);
            bool wmiOk = res == 1;
            bool regOk = RateWriter(pct);
            // A limit counts as written when either half took it; it counts as lifted only when both did.
            if (pct < 100 ? wmiOk || regOk : wmiOk && regOk) _written = pct;
            if (!recheck || !wmiOk || !regOk)
                Log.Info((recheck ? "Charge limit re-check: " : "Charge limit set to ") + pct + "% (WMI result " + res + ", readback " + back + ", ChargingRate " + (regOk ? "written" : "FAILED") + ")");
            return wmiOk && regOk;
        }

        // The limit the laptop has now in percent, 100 = none; null when neither the firmware nor ASUS' registry value names one.
        public static int? LimitNow(AppSettings s, AsusAcpi acpi)
        {
            int? copy = null;
            try { using (var k = Registry.LocalMachine.OpenSubKey(AsusOptKey)) copy = k == null ? null : k.GetValue(ChargingRateName) as int?; }
            catch (Exception ex) { Log.Debug("ASUS ChargingRate not read: " + ex.Message); }
            return NowRules.ChargeLimit(acpi.TryOpen() ? acpi.DeviceGet(DeviceOf(s)) : -1, copy);
        }

        static bool WriteChargingRate(int pct)
        {
            try
            {
                using (var k = Registry.LocalMachine.CreateSubKey(AsusOptKey))
                {
                    if (k == null) return false;
                    k.SetValue(ChargingRateName, pct, RegistryValueKind.DWord);
                    return true;
                }
            }
            catch (Exception ex)
            {
                Log.Error("Could not write ASUS ChargingRate registry value: " + ex.Message);
                return false;
            }
        }
    }
}
