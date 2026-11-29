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
        public double RemainingMwh;
        public double VoltageMv;
        public int CycleCount = -1;

        public double HealthPercent { get { return DesignMwh > 0 ? FullMwh / DesignMwh * 100.0 : 0; } }
        public double ToMah(double mwh) { return VoltageMv > 1000 ? mwh * 1000.0 / VoltageMv : 0; }
    }

    public class BatteryService
    {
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
            b.DesignMwh = First("BatteryStaticData", "DesignedCapacity");
            b.FullMwh = First("BatteryFullChargedCapacity", "FullChargedCapacity");
            b.RemainingMwh = First("BatteryStatus", "RemainingCapacity");
            b.VoltageMv = First("BatteryStatus", "Voltage");
            double cyc = First("BatteryCycleCount", "CycleCount");
            if (cyc > 0) b.CycleCount = (int)cyc;
            return b;
        }

        static double First(string cls, string prop)
        {
            try
            {
                using (var s = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM " + cls))
                {
                    foreach (ManagementBaseObject mo in s.Get())
                    {
                        object v = mo[prop];
                        if (v != null) return Convert.ToDouble(v);
                    }
                }
            }
            catch { }
            return 0;
        }
    }
}