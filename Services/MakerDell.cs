using System;
using System.Collections.Generic;
using System.Linq;

namespace RogControl.Services
{
    // Dell G series and Alienware. Sources: the Linux driver alienware-wmi with its documentation (GPL-2.0-or-later) and
    // tcc-g15 (GPL-3.0). The firmware lists its own fans and thermal profiles; only listed ones are used.
    // Models that are not in the driver's list get readings only, as in Linux. Other Dell laptops use dell-smbios: not supported here.
    public sealed class MakerDell : MakerLaptop
    {
        const string Cls = "AWCCWmiMethodFunction";
        const string Info = "Thermal_Information", Control = "Thermal_Control";
        // The first listed one is used: profiles of newer models (USTT), then those of older ones.
        static readonly int[] QuietIds = { 0xA3, 0x96, 0xA2 }, BalancedIds = { 0xA0, 0x97 }, TurboIds = { 0xA4, 0x99, 0xA1, 0x98 };
        const int CpuFan = 0x32, GpuFan = 0x33, MidFan = 0x35;
        // tcc-g15 calls the extra fan speed a percentage.
        const uint Full = 100;

        // alienware-wmi-wmax.c, awcc_dmi_table, state of 2026-12-26, in its order: part of the maker's name, part of the model's name,
        // and whether G-Mode has its own switch there (g_series_quirks). The first match counts.
        public static readonly (string Maker, string Model, bool GMode)[] Models =
        {
            ("Alienware", "Alienware 16 Area-51", true), ("Alienware", "Alienware 16X Aurora", true), ("Alienware", "Alienware 18 Area-51", true),
            ("Alienware", "Alienware 16 Aurora", true), ("Alienware", "Alienware Area-51 AAT2250", false), ("Alienware", "Alienware Area-51m", false),
            ("Alienware", "Alienware m15", false), ("Alienware", "Alienware m16 R1 AMD", false), ("Alienware", "Alienware m16 R1", true),
            ("Alienware", "Alienware m16 R2", false), ("Alienware", "Alienware m17", false), ("Alienware", "Alienware m18", true),
            ("Alienware", "Alienware x15", false), ("Alienware", "Alienware x16", true), ("Alienware", "Alienware x17", false),
            ("Dell Inc.", "Dell G15", true), ("Dell Inc.", "Dell G16", true), ("Dell Inc.", "G3", true), ("Dell Inc.", "G5", true)
        };
        // The driver never takes G-Mode's profile from the firmware's list.
        const int GModeId = 0xAB;

        List<int> _fans = new List<int>(), _profiles = new List<int>();
        bool _listed, _gameShift;

        public MakerDell(IMakerFirmware fw, PcIds pc) : base(fw, pc) { }
        public override string Brand { get { return (Pc.Maker + " " + Pc.Model).IndexOf("Alienware", StringComparison.OrdinalIgnoreCase) >= 0 ? "Alienware" : "Dell"; } }

        public override bool Open()
        {
            if (!Fw.Has(Cls)) return false;
            // Byte 0 fans, 1 temperature sensors, 2 unknown, 3 profiles; their ids are listed in that order.
            var d = Ask(Info, 0x02);
            if (!d.HasValue) return false;
            int fans = (int)(d.Value & 0xFF), skip = fans + (int)(d.Value >> 8 & 0xFF) + (int)(d.Value >> 16 & 0xFF), profiles = (int)(d.Value >> 24 & 0xFF);
            if (fans > 16 || profiles > 16 || skip > 64) return false;
            _fans = Ids(0, fans).Where(i => i >= 0x32 && i <= 0x63).ToList();
            _profiles = Ids(skip, profiles).Where(i => i != GModeId).ToList();
            bool gmode;
            _listed = Listed(Pc, out gmode);
            _gameShift = gmode && Ask("GameShiftStatus", 0x02).HasValue;
            HasModes = _listed && new[] { MakerMode.Quiet, MakerMode.Balanced, MakerMode.Turbo }.All(m => ModeFor(m) >= 0);
            HasFans = ReadFans().Any;
            HasFullFans = _listed && _fans.Count > 0 && _fans.All(f => Ask(Info, 0x0C | (uint)f << 8).HasValue);
            return HasModes || HasFans;
        }

        public static bool Listed(PcIds pc, out bool gmode)
        {
            int i = Array.FindIndex(Models, m => (pc.Maker ?? "").Contains(m.Maker) && (pc.Model ?? "").Contains(m.Model));
            gmode = i >= 0 && Models[i].GMode;
            return i >= 0;
        }

        List<int> Ids(int from, int count)
        {
            return Enumerable.Range(from, count).Select(i => Ask(Info, 0x03 | (uint)i << 8)).Where(v => v.HasValue).Select(v => (int)(v.Value & 0xFF)).ToList();
        }

        // 0xFFFFFFFF and 0xFFFFFFFE mean that it failed.
        uint? Ask(string method, uint arg)
        {
            var v = Number(Fw.Call(Cls, method, ("arg2", arg)), "argr");
            if (!v.HasValue) return null;
            uint u = unchecked((uint)v.Value);
            return u >= 0xFFFFFFFE ? (uint?)null : u;
        }

        public override MakerFans ReadFans()
        {
            return new MakerFans { Cpu = Speed(CpuFan), Gpu = Speed(GpuFan), Mid = Speed(MidFan) };
        }

        int Speed(int fan) { return _fans.Contains(fan) ? Rpm(Ask(Info, 0x05 | (uint)fan << 8)) : -1; }

        public override int ReadMode()
        {
            var v = Ask(Info, 0x0B);
            return v.HasValue && v.Value <= 0xFF ? (int)v.Value : -1;
        }

        public override int ModeFor(MakerMode m)
        {
            foreach (int id in m == MakerMode.Quiet ? QuietIds : m == MakerMode.Turbo ? TurboIds : BalancedIds)
                if (_profiles.Contains(id)) return id;
            return -1;
        }

        public override bool CanRestore(int mode) { return HasModes && _profiles.Contains(mode); }

        public override bool WriteMode(int mode)
        {
            if (!HasModes || !_profiles.Contains(mode)) return false;
            // G-Mode of the G series has its own switch that must be off first.
            if (_gameShift && Ask("GameShiftStatus", 0x02) == 1u) Ask("GameShiftStatus", 0x01);
            return Ask(Control, 0x01 | (uint)mode << 8) == 0u && ReadMode() == mode;
        }

        public override bool WriteFullFans(bool on)
        {
            if (!HasFullFans) return false;
            bool ok = true;
            foreach (int f in _fans) ok &= Ask(Control, 0x02 | (uint)f << 8 | (on ? Full : 0u) << 16) == 0u;
            return ok;
        }
    }
}
