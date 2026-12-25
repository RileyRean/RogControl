using System;
using System.Linq;
using System.Text;

namespace RogControl.Services
{
    // MSI laptops. Fan speeds: the Linux driver msi-wmi-platform. Power mode, full fan speed (Cooler Boost) and charge limit are
    // registers of the embedded controller; which register is right depends on its firmware, so they are written only for the
    // firmware versions the Linux driver msi-ec lists. Both are GPL-2.0-or-later.
    public sealed class MakerMsi : MakerLaptop
    {
        const string Cls = "MSI_ACPI";
        public const int Eco = 0xC2, Comfort = 0xC1, Sport = 0xC0, Extreme = 0xC4, Unset = 0x80;
        const byte Boost = 0x98, BoostBit = 0x80;

        // msi-ec.c, state of 2026-12-15 (https://github.com/BeardOverflow/msi-ec): the first ten characters of the version.
        // Mode register 0xF2, limit register 0xEF; fastest mode turbo.
        static readonly string[] First = List(
            "14C1EMS1.0 14C1EMS1.1 1541EMS1.1 1542EMS1.1 158KEMS1.1 158LEMS1.1 158MEMS1.1 15CKEMS1.1 16JFEMS1.1 16Q2EMS1.1 16Q2EMS1.T 16Q3EMS1.1 16Q4EMS1.1 " +
            "16R1EMS1.1 16R3EMS1.1 16R4EMS1.1 16R4EMS2.1 16R5EMS1.1 16S1EMS1.1 16S3EMS1.1 16U7EMS1.1 16U7EMS1.5 16V1EMS1.1 16V3EMS1.1 16W1EMS1.1 16W1EMS2.1 " +
            "16W2EMS1.1 16WKEMS1.1 17E7EMS1.1 17E8EMS1.1 17E9EMS1.1 17F2EMS1.1 17F3EMS1.1 17F3EMS2.1 17F4EMS1.1 17F4EMS2.1 17F5EMS1.1 17F6EMS1.1 17FKEMS1.1 " +
            "17G1EMS1.1 17G1EMS2.1 17G3EMS1.1 17G3EWS1.1 17H1EMS1.1 17K2EMS1.1 17LLEMS1.1");
        // The same, with sport as the fastest mode.
        static readonly string[] FirstSport = List(
            "14D1EMS1.1 14DKEMS1.1 14DLEMS1.1 14JKEMS1.1 14JKEMS1.3 14JKEMS1.5 14JKEMS1.6 1551EMS1.1 155LEMS1.1 15HKEMS1.1 15HKEMS1.5 16V2EMS1.1");
        // The same, without a charge limit.
        static readonly string[] FirstSportNoLimit = List(
            "16P5EMS1.1 1782EMS1.1 1799EMS1.1");
        // Mode register 0xD2, limit register 0xD7; fastest mode turbo.
        static readonly string[] Second = List(
            "13P3EMS1.1 13P3EMS1.5 13P5EMS1.1 13Q2EMS1.1 13Q3EMS1.1 14C4EMS1.1 14C6EMS1.1 14D2EMS1.1 14D3EMS1.1 14F1EMS1.1 14F1EMS1.2 14J1IMS1.1 14J1IMS1.2 " +
            "14K1EMS1.1 14K2EMS1.1 14L1EMS1.3 14N1EMS1.1 14N1EMS1.3 14N2EMS1.1 14P1IMS1.1 14P1IWS1.1 14Q2EMS1.3 14QKIMS1.1 14T2EMS1.1 1543EMS1.1 1544EMS1.1 " +
            "1545IMS1.1 1552EMS1.1 1562EMS1.1 1563EMS1.1 1571EMS1.1 1572EMS1.1 1581EMS1.1 1582EMS1.1 1583EMS1.1 1584EMS1.1 1584IMS1.1 1585EMS1.1 1585EMS2.1 " +
            "1587EMS1.1 158NIMS1.1 158NIMS1.3 158NIMS1.5 158PIMS1.1 158PIMS1.2 1591EMS1.1 1592EMS1.1 1594EMS1.1 1596EMS1.1 159KIMS1.1 15A1EMS1.1 15A3EBA1.1 " +
            "15A3EMS1.1 15B1EMS1.1 15F2EMS1.1 15F3EMS1.1 15F4EMS1.1 15F5EMS1.1 15FKIMS1.1 15FLIMS1.1 15FMIBA1.1 15G2EWS1.1 15H1IMS1.2 15H2IMS1.1 15H4IMS1.1 " +
            "15H5EMS1.1 15K1IMS1.1 15K2EMS1.1 15M1IMS1.1 15M1IMS2.1 15M2IMS1.1 15M2IMS2.1 15M3EMS1.1 15P2EMS1.1 15P3EMS1.1 15P4EMS1.1 15Q3EMS1.1 15QKIMS1.5 " +
            "16R6EMS1.1 16R7IMS1.0 16R7IMS1.1 16R8IMS1.1 16R8IMS2.1 16RKIMS1.1 16RKIMS2.1 16S6EMS1.1 16S8EMS1.1 16V4EMS1.1 16V4EMS2.1 16V5EMS1.1 16V6EMS1.1 " +
            "17K3EMS1.1 17K4EMS1.1 17K5IMS1.1 17KKIMS1.1 17L1EMS1.1 17L2EMS1.1 17L3EMS1.1 17L4EMS1.1 17L5EMS1.1 17L5EMS2.1 17L7EMS1.1 17LNIMS1.1 17LNIMS1.5 " +
            "17M1EMS1.1 17M1EMS2.1 17N1EMS1.1 17P1EMS1.1 17P2EMS1.1 17Q1IMS1.1 17Q2IMS1.1 17S1IMS1.1 17S1IMS2.1 17S2IMS1.1 17S3EMS1.1 17T2EMS1.1 1822EMS1.1 " +
            "1824EMS1.1 1824EMS1.5 182KIMS1.1 182LIMS1.1");

        static string[] List(string s) { return s.Split(' '); }

        byte _modeAt, _limitAt;
        int _top;

        public MakerMsi(IMakerFirmware fw, PcIds pc) : base(fw, pc) { }
        public override string Brand { get { return "MSI"; } }
        // The embedded controller's firmware version, for the log.
        public string Version = "";

        public override bool Open()
        {
            if (!Fw.Has(Cls)) return false;
            HasFans = ReadFans().Any;
            var ec = Package("Get_EC", null);
            // A flag byte, then the version text.
            if (ec != null) Version = Encoding.ASCII.GetString(ec, 2, 28).TrimEnd('\0', ' ');
            if (Registers(Version, out _modeAt, out _limitAt, out _top))
            {
                // What the registers hold must fit too, otherwise they mean something else on this laptop.
                int mode = Get(_modeAt), boost = Get(Boost), limit = _limitAt == 0 ? -1 : Get(_limitAt);
                HasModes = mode == Eco || mode == Comfort || mode == Sport || mode == Extreme || mode == Unset;
                HasFullFans = HasModes && boost >= 0;
                if (HasModes && limit >= 0x80 + 10 && limit <= 0x80 + 100) BatteryLimits = new[] { 60, 80, 100 };
            }
            return HasModes || HasFans;
        }

        // False: this firmware is not listed, so nothing is written.
        public static bool Registers(string version, out byte modeAt, out byte limitAt, out int top)
        {
            modeAt = limitAt = 0;
            top = 0;
            if (version == null || version.Length < 10) return false;
            string v = version.Substring(0, 10);
            bool sport = FirstSport.Contains(v), noLimit = FirstSportNoLimit.Contains(v);
            if (First.Contains(v) || sport || noLimit) { modeAt = 0xF2; limitAt = noLimit ? (byte)0 : (byte)0xEF; top = sport || noLimit ? Sport : Extreme; return true; }
            if (!Second.Contains(v)) return false;
            modeAt = 0xD2;
            limitAt = 0xD7;
            top = Extreme;
            return true;
        }

        // Every method takes and returns 32 bytes; the first one of the answer is 0 when it failed.
        byte[] Package(string method, byte[] data)
        {
            var args = new (string, object)[0];
            if (data != null)
            {
                var o = new MakerObject { Cls = "Package_32" };
                var b = new byte[32];
                Array.Copy(data, b, data.Length);
                o.Values["Bytes"] = b;
                args = new (string, object)[] { ("Data", o) };
            }
            var r = Bytes(Fw.Call(Cls, method, args), "Data", "Bytes");
            return r != null && r.Length >= 32 && r[0] != 0 ? r : null;
        }

        int Get(byte address) { var r = Package("Get_Data", new[] { address }); return r == null ? -1 : r[1]; }

        bool Set(byte address, int value) { return Package("Set_Data", new[] { address, (byte)value }) != null && Get(address) == value; }

        public override MakerFans ReadFans()
        {
            var r = Package("Get_Fan", new byte[] { 0 });
            return r == null ? new MakerFans() : new MakerFans { Cpu = Speed(r[1] << 8 | r[2]), Gpu = Speed(r[3] << 8 | r[4]) };
        }

        public static int Speed(int reading) { return reading == 0 ? 0 : Rpm(480000 / reading); }

        public override int ReadMode() { return HasModes ? Get(_modeAt) : -1; }
        public override int ModeFor(MakerMode m) { return !HasModes ? -1 : m == MakerMode.Quiet ? Eco : m == MakerMode.Turbo ? _top : Comfort; }
        public override bool WriteMode(int mode) { return HasModes && (mode == Eco || mode == Comfort || mode == _top) && Set(_modeAt, mode); }

        public override bool WriteFullFans(bool on)
        {
            int now = HasFullFans ? Get(Boost) : -1;
            return now >= 0 && Set(Boost, on ? now | BoostBit : now & ~BoostBit);
        }

        public override int ReadBatteryLimit()
        {
            int v = BatteryLimits.Length == 0 ? -1 : Get(_limitAt);
            return v < 0x80 + 10 || v > 0x80 + 100 ? -1 : v - 0x80;
        }

        public override bool WriteBatteryLimit(int percent) { return BatteryLimits.Contains(percent) && Set(_limitAt, 0x80 + percent); }
    }
}
