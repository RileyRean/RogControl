using System;
using System.Linq;

namespace RogControl.Services
{
    // Gigabyte Aero and Aorus. Sources: AeroCtl (GPL-3.0; WMI methods, power modes, charge policy) and gigabyte-laptop-wmi
    // (GPL-2.0-or-later; product families and the byte order of the fan speeds). The WMI classes exist only after Gigabyte's own
    // software has registered them once.
    public sealed class MakerGigabyte : MakerLaptop
    {
        const string GetCls = "GB_WMIACPI_Get", SetCls = "GB_WMIACPI_Set";
        public const int Quiet = 0, Normal = 1, Gaming = 2;
        const int NoLimit = 0, CustomStop = 4;

        bool _swapped;

        public MakerGigabyte(IMakerFirmware fw, PcIds pc) : base(fw, pc) { }
        public override string Brand { get { return "Gigabyte"; } }

        public override bool Open()
        {
            if (!Fw.Has(GetCls) || !Fw.Has(SetCls)) return false;
            string family = (Pc.Family ?? "").Trim().ToUpperInvariant();
            // On these two families the bytes are already in order.
            _swapped = family != "GIGABYTE GAMING" && family != "GIGABYTE AERO";
            HasFans = ReadFans().Any;
            // AeroCtl knows the modes of the Aero 15 (board P75) and says that it was tried on nothing else.
            HasModes = (Pc.Sku ?? "").StartsWith("P75", StringComparison.OrdinalIgnoreCase) && Get("GetAutoFanStatus").HasValue;
            bool known = family == "AERO" || family == "AORUS" || family == "GIGABYTE GAMING" || family == "GIGABYTE AERO" || HasModes;
            var policy = Get("GetChargePolicy");
            if (known && (policy == NoLimit || policy == CustomStop) && Get("GetChargeStop").HasValue) BatteryLimits = new[] { 60, 80, 100 };
            return HasFans || HasModes || BatteryLimits.Length > 0;
        }

        long? Get(string method) { return Number(Fw.Call(GetCls, method), "Data"); }
        bool Set(string method, int value) { return Fw.Call(SetCls, method, ("Data", (byte)value)) != null; }

        public override MakerFans ReadFans() { return new MakerFans { Cpu = Speed(Get("getRpm1")), Gpu = Speed(Get("getRpm2")) }; }

        int Speed(long? v)
        {
            if (!v.HasValue || v < 0 || v > 0xFFFF) return -1;
            return Rpm(_swapped ? (v.Value & 0xFF) << 8 | v.Value >> 8 : v);
        }

        public override int ModeFor(MakerMode m) { return !HasModes ? -1 : m == MakerMode.Quiet ? Quiet : m == MakerMode.Turbo ? Gaming : Normal; }

        // The mode is a set of switches: fixed speed and own curve off, gaming fans, and the quiet target of the NVIDIA GPU.
        public override bool WriteMode(int mode)
        {
            if (!HasModes || mode < Quiet || mode > Gaming) return false;
            return Set("SetFixedFanStatus", 0) && Set("SetStepFanStatus", 0) && Set("SetAutoFanStatus", mode == Gaming ? 1 : 0)
                && Set("SetNvThermalTarget", mode == Quiet ? 1 : 0) && Get("GetAutoFanStatus") == (mode == Gaming ? 1 : 0);
        }

        public override int ReadBatteryLimit()
        {
            var policy = Get("GetChargePolicy");
            if (policy == NoLimit) return 100;
            return policy == CustomStop ? (int)(Get("GetChargeStop") ?? -1) : -1;
        }

        public override bool WriteBatteryLimit(int percent)
        {
            if (!BatteryLimits.Contains(percent)) return false;
            if (percent == 100) return Set("SetChargePolicy", NoLimit) && ReadBatteryLimit() == 100;
            return Set("SetChargeStop", percent) && Set("SetChargePolicy", CustomStop) && ReadBatteryLimit() == percent;
        }
    }
}
