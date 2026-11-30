using System;
using RogControl.Models;

namespace RogControl.Services
{
    public class ChargeManager
    {
        DateTime? _pluggedSince;
        bool _prevAc;
        bool _first = true;
        int _lastApplied = -1;
        DateTime _failAt = DateTime.MinValue;
        public DateTime AppliedAt = DateTime.MinValue;
        public bool FullOverride;
        public bool ApplyOverride;
        public bool Calibrating;

        public void Reset() { _lastApplied = -1; _failAt = DateTime.MinValue; }

        public void StartCalibration() { Calibrating = true; ApplyOverride = false; Reset(); }

        public string Tick(BatteryInfo b, AppSettings s, AsusAcpi acpi, bool dry)
        {
            if (!b.Present) return "No battery detected";
            if (_first || b.OnAc != _prevAc)
            {
                _pluggedSince = b.OnAc ? DateTime.Now : (DateTime?)null;
                if (!b.OnAc) { FullOverride = false; ApplyOverride = false; }
                _prevAc = b.OnAc;
                _first = false;
            }
            int target;
            string status;
            if (!b.OnAc) { target = 100; status = "On battery - limit lifted to 100% for next charge"; }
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
                else if (ApplyOverride) { target = s.ChargeLimitPercent; status = "Limit " + target + "% applied manually (until unplugged)"; }
                else if (!s.ChargeLimitEnabled) { target = 100; status = "Charge limit disabled"; }
                else if (mins >= s.PluggedMinutesBeforeLimit) { target = s.ChargeLimitPercent; status = "Plugged " + (int)mins + " min - limit " + target + "% active"; }
                else { target = 100; status = "Plugged " + (int)mins + " min - limit " + s.ChargeLimitPercent + "% in " + (int)(s.PluggedMinutesBeforeLimit - mins) + " min"; }
            }

            if (target < 100 && !dry && !s.ChargeBypassTest && !SelfTestGate.ChargeOk(s))
                return status + " - LOCKED: pass the battery write test (Self-test tab) or tick the bypass box on the Battery tab";

            bool recheck = s.EnforceMinutes > 0 && _lastApplied >= 0 && (DateTime.Now - AppliedAt).TotalMinutes >= s.EnforceMinutes;
            if (target != _lastApplied || recheck)
            {
                if ((DateTime.Now - _failAt).TotalSeconds >= 60)
                {
                    if (SetLimit(target, s, acpi, dry, recheck)) { _lastApplied = target; AppliedAt = DateTime.Now; _failAt = DateTime.MinValue; }
                    else { _failAt = DateTime.Now; status += " (limit write FAILED, retrying in 60 s)"; }
                }
                else status += " (last limit write failed, waiting to retry)";
            }
            return status;
        }

        public bool ForceLimit(int pct, AppSettings s, AsusAcpi acpi, bool dry)
        {
            bool ok = SetLimit(pct, s, acpi, dry, false);
            if (ok) { _lastApplied = pct; AppliedAt = DateTime.Now; }
            return ok;
        }

        static bool SetLimit(int pct, AppSettings s, AsusAcpi acpi, bool dry, bool recheck)
        {
            if (dry) { if (!recheck) Log.Info("[DRYRUN] Would set battery charge limit to " + pct + "%"); return true; }
            if (!acpi.TryOpen()) return false;
            uint id;
            try { id = Convert.ToUInt32(s.AsusBatteryLimitDeviceId.Trim(), 16); }
            catch { Log.Error("Invalid device ID: " + s.AsusBatteryLimitDeviceId); return false; }
            int res = acpi.DeviceSet(id, pct);
            int back = acpi.DeviceGet(id);
            if (!recheck || res != 1) Log.Info((recheck ? "Charge limit re-check: " : "Charge limit set to ") + pct + "% (result " + res + ", readback " + back + ")");
            return res == 1;
        }
    }
}
