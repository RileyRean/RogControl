using System;
using System.Management;

namespace RogControl.Services
{
    public class BatteryInfo
    {
        public bool Present;
        public bool OnAc;
        public int Percent;
        public double DesignMwh;
        public double FullMwh;
        public double VoltageMv;
        public int CycleCount = -1;

        public double HealthPercent { get { return DesignMwh > 0 ? FullMwh / DesignMwh * 100.0 : 0; } }
        public double ToMah(double mwh) { return VoltageMv > 1000 ? mwh * 1000.0 / VoltageMv : 0; }
    }

    public class BatteryService
    {
        // The WMI battery values (capacity, cycles, voltage) change slowly, so they are read at most every 5 minutes.
        // Plug state and percentage come from the cheap Windows power status on every call.
        readonly object _gate = new object();
        DateTime _wmiAt = DateTime.MinValue;
        double _design, _full, _voltage;
        int _cycles = -1;

        public BatteryInfo Read()
        {
            var b = new BatteryInfo();
            try
            {
                var ps = System.Windows.Forms.SystemInformation.PowerStatus;
                b.OnAc = ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
                float pct = ps.BatteryLifePercent;
                b.Percent = pct > 1 ? 0 : (int)Math.Round(pct * 100);
                b.Present = ps.BatteryChargeStatus != System.Windows.Forms.BatteryChargeStatus.NoSystemBattery;
            }
            catch { }
            lock (_gate)
            {
                double age = (DateTime.Now - _wmiAt).TotalSeconds;
                bool missing = _design <= 0 && age >= 60;
                if (_wmiAt == DateTime.MinValue || age >= 300 || missing)
                {
                    _design = First("BatteryStaticData", "DesignedCapacity");
                    _full = First("BatteryFullChargedCapacity", "FullChargedCapacity");
                    _voltage = First("BatteryStatus", "Voltage");
                    double cyc = First("BatteryCycleCount", "CycleCount");
                    _cycles = cyc > 0 ? (int)cyc : -1;
                    _wmiAt = DateTime.Now;
                }
                b.DesignMwh = _design;
                b.FullMwh = _full;
                b.VoltageMv = _voltage;
                b.CycleCount = _cycles;
            }
            return b;
        }

        // What the whole laptop takes from the battery right now, in watts. NaN while it does not discharge, and for the values
        // some firmware reports when it does not know (0, or far out of range).
        public static double DischargeWatts()
        {
            double mw = First("BatteryStatus", "DischargeRate");
            return mw >= 1000 && mw <= 500000 ? mw / 1000 : double.NaN;
        }

        static double First(string cls, string prop)
        {
            try
            {
                using (var s = new ManagementObjectSearcher(@"root\WMI", "SELECT " + prop + " FROM " + cls))
                using (var all = s.Get())
                {
                    double found = 0;
                    bool have = false;
                    // Every object is disposed, also the ones after the first value.
                    foreach (ManagementBaseObject mo in all)
                    {
                        using (mo)
                        {
                            if (have) continue;
                            object v = mo[prop];
                            if (v != null) { found = Convert.ToDouble(v); have = true; }
                        }
                    }
                    return found;
                }
            }
            catch { }
            return 0;
        }
    }
}
