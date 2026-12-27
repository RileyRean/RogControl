using System;

namespace RogControl.Services
{
    // Lenovo: Legion, LOQ and IdeaPad Gaming (power modes, fans) and most IdeaPad and Yoga models (conservation mode).
    // Sources: Lenovo Legion Toolkit (GPL-3.0; WMI classes, feature ids, charge mode codes, the two mode switching bugs) and
    // the Linux drivers lenovo-wmi-gamezone, lenovo-wmi-other and lenovo-wmi-capdata (GPL-2.0-or-later; mode values, capability bits).
    public sealed class MakerLenovo : MakerLaptop
    {
        const string Zone = "LENOVO_GAMEZONE_DATA", Other = "LENOVO_OTHER_METHOD", FanMethod = "LENOVO_FAN_METHOD";
        // What the feature interface supports: class and columns as in wmi-capdata.c and Lenovo Legion Toolkit (WMI.LenovoCapabilityData00).
        const string Capabilities = "LENOVO_CAPABILITY_DATA_00";
        public const int Quiet = 1, Balance = 2, Performance = 3, Extreme = 224, Custom = 255;
        public const uint CpuFan = 0x04030001, GpuFan = 0x04030002, FullSpeed = 0x04020000;
        // LWMI_SUPP_VALID, LWMI_SUPP_GET and LWMI_SUPP_SET (wmi-capdata.h).
        const long CanGetAndSet = 7;
        const uint ReadCharge = 0xFF, Conservation = 0x20;

        bool _byFeature, _fansKnown, _fullOld, _fullNew;

        public MakerLenovo(IMakerFirmware fw, PcIds pc) : base(fw, pc) { }
        public override string Brand { get { return "Lenovo"; } }
        public override bool FixedLimit { get { return true; } }

        public override bool Open()
        {
            HasModes = (Number(Fw.Call(Zone, "IsSupportSmartFan"), "Data") ?? 0) > 0 && ReadMode() > 0;
            HasFans = ReadFans().Any;
            // An answer of the getter is no proof that full speed works: a model with the capability list must name it there,
            // readable and writable. Only models from before that list go by the old getter alone.
            bool list = Fw.Has(Capabilities), unknown = Fw.Failed.Contains(Capabilities);
            _fullNew = list && ((Number(Fw.Find(Capabilities, "IDs", FullSpeed), "Capability") ?? 0) & CanGetAndSet) == CanGetAndSet && Feature(FullSpeed).HasValue;
            _fullOld = (_fullNew || !list && !unknown) && ReadFullOld().HasValue;
            HasFullFans = _fullOld || _fullNew;
            if (Fw.Energy(ReadCharge).HasValue) BatteryLimits = new[] { 80, 100 };
            return HasModes || HasFans || HasFullFans || BatteryLimits.Length > 0;
        }

        long? Feature(uint id) { return Number(Fw.Call(Other, "GetFeatureValue", ("IDs", id)), "Value"); }
        int OldFan(int id) { return Rpm(Number(Fw.Call(FanMethod, "Fan_GetCurrentFanSpeed", ("FanID", id)), "CurrentFanSpeed")); }
        long? ReadFullOld() { return Number(Fw.Call(FanMethod, "Fan_Get_FullSpeed"), "Status"); }

        // Newer models report the fans as features, older ones through the fan method. Which of the two is true can only be told
        // while a fan turns, so until then both are asked.
        public override MakerFans ReadFans()
        {
            var f = new MakerFans();
            if (!_fansKnown || _byFeature) { f.Cpu = Rpm(Feature(CpuFan)); f.Gpu = Rpm(Feature(GpuFan)); }
            if (f.Cpu > 0 || f.Gpu > 0) { _fansKnown = _byFeature = true; return f; }
            if (_fansKnown && _byFeature) return f;
            var o = new MakerFans { Cpu = OldFan(0), Gpu = OldFan(1) };
            if (o.Cpu > 0 || o.Gpu > 0) _fansKnown = true;
            return o.Any ? o : f;
        }

        public override int ReadMode() { return (int)(Number(Fw.Call(Zone, "GetSmartFanMode"), "Data") ?? -1); }

        public override int ModeFor(MakerMode m) { return m == MakerMode.Quiet ? Quiet : m == MakerMode.Turbo ? Performance : Balance; }

        // SetSmartFanMode takes these two as well (lenovo-wmi-gamezone, lwmi_gz_profile_set). RogControl only ever goes back to
        // them (ModeFor never names them), and the laptop keeps the values of its custom mode by itself.
        // Legion Go: its firmware names Extreme without really having it (fwbug_list there).
        public override bool CanRestore(int mode)
        {
            return mode == Extreme ? (Pc.Family + " " + Pc.Model).IndexOf("Legion Go", StringComparison.OrdinalIgnoreCase) < 0 : mode == Custom || base.CanRestore(mode);
        }

        public override bool WriteMode(int mode)
        {
            if (!CanRestore(mode)) return false;
            int now = ReadMode();
            if (now == mode) return true;
            // Two firmware families lose a direct switch; Lenovo Legion Toolkit goes through another mode there.
            int over = Detour(Pc.Bios, now, mode);
            if (over > 0) { Send(over); Fw.Wait(500); }
            return Send(mode) && Arrives(() => ReadMode() == mode);
        }

        // The laptop may need a moment: Lenovo Legion Toolkit reads up to ten times, 50 ms apart (AbstractDriverFeature.cs).
        // Never on the window's thread (only the engine, the buttons and the end of RogControl come here).
        bool Arrives(Func<bool> done)
        {
            for (int i = 0; ; i++)
            {
                if (done()) return true;
                if (i == 9) return false;
                Fw.Wait(50);
            }
        }

        public static int Detour(string bios, int from, int to)
        {
            bios = bios ?? "";
            if (bios.StartsWith("J2CN", StringComparison.OrdinalIgnoreCase) && from == Quiet && to == Performance) return Balance;
            if (bios.StartsWith("K1CN", StringComparison.OrdinalIgnoreCase) && from == Custom) return to == Quiet ? Performance : to == Balance ? Quiet : Balance;
            return 0;
        }

        bool Send(int mode) { return Fw.Call(Zone, "SetSmartFanMode", ("Data", mode)) != null; }

        // The old interface refused full speed, so the new one was asked: only that one can end it.
        bool _newUsed;

        public override bool WriteFullFans(bool on)
        {
            bool old = _fullOld && Fw.Call(FanMethod, "Fan_Set_FullSpeed", ("Status", on ? 1 : 0)) != null && ReadFullOld() == (on ? 1 : 0);
            if (old && (on || !_newUsed)) return true;
            if (!_fullNew) return false;
            if (on) _newUsed = true;
            bool ok = Fw.Call(Other, "SetFeatureValue", ("IDs", FullSpeed), ("value", on ? 1 : 0)) != null && Feature(FullSpeed) == (on ? 1 : 0);
            if (on || !ok) return ok;
            _newUsed = false;
            return !_fullOld || ReadFullOld() != 1;
        }

        public override int ReadBatteryLimit()
        {
            var v = Fw.Energy(ReadCharge);
            return !v.HasValue ? -1 : (v.Value & Conservation) != 0 ? 80 : 100;
        }

        // Conservation mode: rapid charge off, then conservation on. No limit: conservation off, rapid charge off.
        public override bool WriteBatteryLimit(int percent)
        {
            if (percent != 80 && percent != 100) return false;
            foreach (uint code in percent == 80 ? new uint[] { 0x08, 0x03 } : new uint[] { 0x05, 0x08 })
                if (!Fw.Energy(code).HasValue) return false;
            return Arrives(() => ReadBatteryLimit() == percent);
        }
    }
}
