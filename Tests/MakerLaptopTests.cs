using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using RogControl.Models;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // Laptops of other makers against a simulated firmware: which commands go out, and that nothing goes out without the tick.
    public class MakerLaptopTests
    {
        // Answers per "class.method"; keeps every call. A handler gets the arguments and returns the results.
        sealed class Firmware : IMakerFirmware
        {
            public readonly Dictionary<string, Func<Dictionary<string, object>, Dictionary<string, object>>> On = new Dictionary<string, Func<Dictionary<string, object>, Dictionary<string, object>>>();
            public readonly List<string> Calls = new List<string>();
            public Func<uint, uint?> OnEnergy = v => null;
            public int Waits;
            public string Failed { get; set; } = "";
            // The capability list of newer Lenovo models: id and bits; null = the class is not there.
            public Dictionary<uint, uint> Capabilities;

            public bool Has(string cls) { return cls == "LENOVO_CAPABILITY_DATA_00" ? Capabilities != null : On.Keys.Any(k => k.StartsWith(cls + ".", StringComparison.Ordinal)); }

            public IDictionary<string, object> Call(string cls, string method, params (string Name, object Value)[] args)
            {
                Func<Dictionary<string, object>, Dictionary<string, object>> f;
                if (!On.TryGetValue(cls + "." + method, out f)) return null;
                Calls.Add(method + "(" + string.Join(",", args.Select(a => a.Value is MakerObject ? "object" : Convert.ToUInt64(a.Value).ToString("X"))) + ")");
                return f(args.ToDictionary(a => a.Name, a => a.Value));
            }

            public IDictionary<string, object> Find(string cls, string key, uint value)
            {
                Assert.Equal("LENOVO_CAPABILITY_DATA_00", cls);
                Assert.Equal("IDs", key);
                uint bits;
                return Capabilities != null && Capabilities.TryGetValue(value, out bits) ? R("Capability", bits) : null;
            }

            public uint? Energy(uint value) { if (value != 0xFF) Calls.Add("Energy(" + value.ToString("X") + ")"); return OnEnergy(value); }
            public void Wait(int ms) { Waits++; }
        }

        static Dictionary<string, object> R(string name, object value) { return new Dictionary<string, object> { { name, value } }; }
        static readonly Dictionary<string, object> Done = new Dictionary<string, object>();

        // ---------- which brand ----------

        [Theory]
        [InlineData("ASUSTeK COMPUTER INC.", null)]
        [InlineData("ASUS", null)]
        [InlineData("", null)]
        [InlineData("Razer", null)]
        [InlineData("LENOVO", "Lenovo")]
        [InlineData("HP", "HP")]
        [InlineData("Hewlett-Packard", "HP")]
        [InlineData("Dell Inc.", "Dell")]
        [InlineData("Alienware", "Alienware")]
        [InlineData("Micro-Star International Co., Ltd.", "MSI")]
        [InlineData("GIGABYTE", "Gigabyte")]
        [InlineData("Acer", "Acer")]
        public void TheMakerNamePicksTheBrand(string maker, string brand)
        {
            var l = MakerLaptop.Detect(new PcIds { Maker = maker }, new Firmware());
            Assert.Equal(brand, l == null ? null : l.Brand);
        }

        [Fact]
        public void TheG614PWNeverGetsOne()
        {
            var fw = Lenovo(new LenovoState());
            var c = new MakerControl();
            c.Open(new PcIds { Maker = "ASUSTeK COMPUTER INC.", Model = "ROG Strix G16 G614PW" }, fw);
            c.Tick(MakerMode.Turbo, true, true, new AppSettings { MakerControl = true, MakerModeFollow = true, MakerBatteryLimit = 80 }, false);
            Assert.Null(c.Laptop);
            Assert.Empty(fw.Calls);
        }

        // Without the maker's interface nothing is offered, whatever the brand.
        [Theory]
        [InlineData("LENOVO")]
        [InlineData("HP")]
        [InlineData("Dell Inc.")]
        [InlineData("Micro-Star")]
        [InlineData("GIGABYTE")]
        [InlineData("Acer")]
        public void NoInterfaceMeansNoLaptop(string maker)
        {
            Assert.False(MakerLaptop.Detect(new PcIds { Maker = maker, Model = "Predator PHN16-71", Board = "8BAD", Sku = "P75" }, new Firmware()).Open());
        }

        // ---------- Lenovo ----------

        sealed class LenovoState { public int Mode = 2; public uint Charge; public int Full; public int Cpu = 2100, Gpu = 0; public bool Refuse; }

        static Firmware Lenovo(LenovoState st)
        {
            var fw = new Firmware();
            fw.On["LENOVO_GAMEZONE_DATA.IsSupportSmartFan"] = a => R("Data", 1u);
            fw.On["LENOVO_GAMEZONE_DATA.GetSmartFanMode"] = a => R("Data", (uint)st.Mode);
            fw.On["LENOVO_GAMEZONE_DATA.SetSmartFanMode"] = a => { if (!st.Refuse) st.Mode = Convert.ToInt32(a["Data"]); return Done; };
            fw.On["LENOVO_FAN_METHOD.Fan_GetCurrentFanSpeed"] = a => R("CurrentFanSpeed", (uint)(Convert.ToInt32(a["FanID"]) == 0 ? st.Cpu : st.Gpu));
            fw.On["LENOVO_FAN_METHOD.Fan_Get_FullSpeed"] = a => R("Status", st.Full == 1);
            fw.On["LENOVO_FAN_METHOD.Fan_Set_FullSpeed"] = a => { st.Full = Convert.ToInt32(a["Status"]); return Done; };
            fw.OnEnergy = v => { if (v == 0x03) st.Charge |= 0x20; if (v == 0x05) st.Charge &= ~0x20u; return st.Charge; };
            return fw;
        }

        static MakerControl Open(Firmware fw, PcIds pc, Func<DateTime> now = null)
        {
            var c = now == null ? new MakerControl() : new MakerControl(now);
            c.Open(pc, fw);
            Assert.NotNull(c.Laptop);
            return c;
        }

        static readonly PcIds Legion = new PcIds { Maker = "LENOVO", Model = "82JU", Bios = "GKCN65WW" };
        static AppSettings Allowed(bool follow = true, int limit = 0) { return new AppSettings { MakerControl = true, MakerModeFollow = follow, MakerBatteryLimit = limit }; }
        static List<string> Sent(Firmware fw) { return fw.Calls.Where(c => c.Contains("Set") || c.StartsWith("Energy") || c.StartsWith("Thermal_Control") || c.StartsWith("GameShiftStatus(1)")).ToList(); }

        [Fact]
        public void LookingAndReadingSendNothing()
        {
            var fw = Lenovo(new LenovoState());
            var c = Open(fw, Legion);
            c.Read();
            Assert.Equal(2100, c.Fans.Cpu);
            Assert.Equal(0, c.Fans.Gpu);
            Assert.Empty(Sent(fw));
        }

        [Fact]
        public void WithoutTheTickNothingIsSent()
        {
            var fw = Lenovo(new LenovoState());
            var c = Open(fw, Legion);
            var s = new AppSettings { MakerModeFollow = true, MakerBatteryLimit = 80 };
            Assert.False(s.MakerControl);
            c.Tick(MakerMode.Turbo, true, true, s, false);
            Assert.False(c.SetFullFans(true, s, false));
            Assert.Empty(Sent(fw));
        }

        [Fact]
        public void DryRunSendsNothing()
        {
            var fw = Lenovo(new LenovoState());
            var c = Open(fw, Legion);
            for (int i = 0; i < 3; i++) c.Tick(MakerMode.Turbo, true, true, Allowed(limit: 80), true);
            Assert.False(c.SetFullFans(true, Allowed(), true));
            Assert.Empty(Sent(fw));
        }

        [Fact]
        public void DryRunLogsTheModeOnce()
        {
            var c = Open(Lenovo(new LenovoState()), new PcIds { Maker = "LENOVO", Model = "once" });
            int before = Log.Snapshot().Count(l => l.Contains("Would set the Lenovo power mode to quiet"));
            for (int i = 0; i < 5; i++) c.Tick(MakerMode.Quiet, true, true, Allowed(), true);
            Assert.Equal(before + 1, Log.Snapshot().Count(l => l.Contains("Would set the Lenovo power mode to quiet")));
        }

        [Fact]
        public void TheModeFollowsAndComesBack()
        {
            var st = new LenovoState { Mode = 1 };
            var c = Open(Lenovo(st), Legion);
            c.Tick(MakerMode.Turbo, true, true, Allowed(), false);
            Assert.Equal(3, st.Mode);
            // Picked with the laptop's key: stays until RogControl changes its own mode.
            st.Mode = 2;
            c.Tick(MakerMode.Turbo, true, true, Allowed(), false);
            Assert.Equal(2, st.Mode);
            // Still being decided: nothing changes.
            c.Tick(null, true, true, Allowed(), false);
            Assert.Equal(2, st.Mode);
            // The owner's choice also outlives RogControl.
            Assert.True(c.Undo());
            Assert.Equal(2, st.Mode);
        }

        // lenovo-wmi-gamezone sets the custom and the extreme mode the same way, so exactly the mode found first comes back.
        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(224)]
        [InlineData(255)]
        public void ExactlyTheEarlierModeComesBack(int first)
        {
            var st = new LenovoState { Mode = first };
            var c = Open(Lenovo(st), Legion);
            Assert.True(c.EarlierComesBack);
            c.Tick(MakerMode.Quiet, true, true, Allowed(), false);
            c.Tick(MakerMode.Turbo, true, true, Allowed(), false);
            Assert.Equal(3, st.Mode);
            Assert.True(c.Undo());
            Assert.Equal(first, st.Mode);
            Assert.Equal("", c.ModeStatus);
        }

        // Refused, for example on battery: Balanced, and the card keeps saying so.
        [Fact]
        public void ARefusedEarlierModeBecomesBalancedAndIsSaid()
        {
            var st = new LenovoState { Mode = 255 };
            var fw = Lenovo(st);
            var c = Open(fw, Legion);
            c.Tick(MakerMode.Quiet, true, true, Allowed(), false);
            var set = fw.On["LENOVO_GAMEZONE_DATA.SetSmartFanMode"];
            fw.On["LENOVO_GAMEZONE_DATA.SetSmartFanMode"] = a => Convert.ToInt32(a["Data"]) == 255 ? Done : set(a);
            for (int i = 0; i < 3; i++) c.Tick(MakerMode.Quiet, true, false, Allowed(false), false);
            Assert.Equal(2, st.Mode);
            Assert.Equal("The laptop did not take its earlier mode back, so its balanced mode is set.", c.ModeStatus);
            c.Tick(MakerMode.Quiet, true, false, Allowed(), false);
            Assert.Equal("", c.ModeStatus);
        }

        // A mode the sources do not know is never written.
        [Fact]
        public void AnUnknownEarlierModeBecomesBalanced()
        {
            var st = new LenovoState { Mode = 9 };
            var c = Open(Lenovo(st), Legion);
            Assert.False(c.EarlierComesBack);
            c.Tick(MakerMode.Quiet, true, true, Allowed(), false);
            Assert.True(c.Undo());
            Assert.Equal(2, st.Mode);
            var go = MakerLaptop.Detect(new PcIds { Maker = "LENOVO", Model = "83E1", Family = "Legion Go 8APU1" }, Lenovo(st));
            Assert.False(go.CanRestore(224));
            Assert.True(go.CanRestore(255));
        }

        // The laptop needs a moment: the last of ten readings still counts, later is 'not accepted'.
        [Theory]
        [InlineData(9, true)]
        [InlineData(10, false)]
        public void LenovoGetsAMomentToSwitch(int late, bool ok)
        {
            var st = new LenovoState();
            var fw = Lenovo(st);
            int left = 0;
            fw.On["LENOVO_GAMEZONE_DATA.GetSmartFanMode"] = a => R("Data", (uint)(left-- > 0 ? 2 : st.Mode));
            var l = MakerLaptop.Detect(Legion, fw);
            Assert.True(l.Open());
            fw.On["LENOVO_GAMEZONE_DATA.SetSmartFanMode"] = a => { st.Mode = 3; left = late; return Done; };
            Assert.Equal(ok, l.WriteMode(3));
            Assert.Equal(9, fw.Waits);
            var energy = fw.OnEnergy;
            fw.OnEnergy = v => { if (v == 0x03) left = late; uint? r = energy(v); return v == 0xFF && left-- > 0 ? 0u : r; };
            Assert.Equal(ok, l.WriteBatteryLimit(80));
        }

        // ---------- a simulated LOQ ----------

        sealed class LoqState { public int Mode = 2, Full; public uint Charge = 0x04; }

        // A newer model: modes from the game zone, fans as features, battery through EnergyDrv. The getter of full speed answers on
        // both interfaces, but the capability list decides.
        static Firmware Loq(LoqState st, uint? fullSpeed = null)
        {
            var fw = new Firmware { Capabilities = new Dictionary<uint, uint> { { MakerLenovo.CpuFan, 3 }, { MakerLenovo.GpuFan, 3 } } };
            if (fullSpeed.HasValue) fw.Capabilities[MakerLenovo.FullSpeed] = fullSpeed.Value;
            fw.On["LENOVO_GAMEZONE_DATA.IsSupportSmartFan"] = a => R("Data", 6u);
            fw.On["LENOVO_GAMEZONE_DATA.GetSmartFanMode"] = a => R("Data", (uint)st.Mode);
            fw.On["LENOVO_GAMEZONE_DATA.SetSmartFanMode"] = a => { st.Mode = Convert.ToInt32(a["Data"]); return Done; };
            fw.On["LENOVO_OTHER_METHOD.GetFeatureValue"] = a =>
            {
                long id = Convert.ToInt64(a["IDs"]);
                return R("Value", id == MakerLenovo.CpuFan ? 2300u : id == MakerLenovo.GpuFan ? 2500u : id == MakerLenovo.FullSpeed ? (uint)st.Full : 0u);
            };
            fw.On["LENOVO_OTHER_METHOD.SetFeatureValue"] = a => { Assert.Equal((long)MakerLenovo.FullSpeed, Convert.ToInt64(a["IDs"])); st.Full = Convert.ToInt32(a["value"]); return Done; };
            fw.On["LENOVO_FAN_METHOD.Fan_Get_FullSpeed"] = a => R("Status", false);
            fw.OnEnergy = v =>
            {
                if (v == 0x03) st.Charge |= 0x20;
                if (v == 0x05) st.Charge &= ~0x20u;
                if (v == 0x08) st.Charge &= ~0x04u;
                return st.Charge;
            };
            return fw;
        }

        static readonly PcIds LoqIds = new PcIds { Maker = "LENOVO", Model = "82XV", Family = "LOQ 15IRH8", Bios = "LZCN40WW" };

        [Fact]
        public void LoqOffersWhatItReports()
        {
            var fw = Loq(new LoqState());
            var c = Open(fw, LoqIds);
            c.Read();
            Assert.Equal(new[] { 2300, 2500, -1 }, new[] { c.Fans.Cpu, c.Fans.Gpu, c.Fans.Mid });
            Assert.True(c.Laptop.HasFans && c.Laptop.HasModes && c.Laptop.CanControl);
            Assert.False(c.Laptop.HasFullFans);
            Assert.Equal(new[] { 80, 100 }, c.Laptop.BatteryLimits);
            Assert.Equal(MakerMode.Balanced, c.ModeNow());
            Assert.Equal(100, c.BatteryLimitNow());
            Assert.False(c.Incomplete);
            Assert.Empty(Sent(fw));
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        [InlineData(true, false)]
        public void LoqWritesOnlyWithTheTickAndWithoutDryRun(bool tick, bool dry)
        {
            var st = new LoqState { Mode = 1 };
            var fw = Loq(st);
            var c = Open(fw, LoqIds);
            var s = new AppSettings { MakerControl = tick, MakerModeFollow = true, MakerBatteryLimit = 80 };
            for (int i = 0; i < 3; i++) c.Tick(MakerMode.Turbo, true, true, s, dry);
            Assert.False(c.SetFullFans(true, s, dry));
            bool sent = tick && !dry;
            Assert.Equal(sent ? new[] { "SetSmartFanMode(3)", "Energy(8)", "Energy(3)" } : new string[0], Sent(fw));
            Assert.True(c.Undo());
            Assert.Equal(1, st.Mode);
            Assert.Equal(sent ? 0x20u : 0x04u, st.Charge);
        }

        // Vantage or the laptop's key picks another mode: RogControl leaves it, however often it looks.
        [Fact]
        public void NothingFightsAnotherProgram()
        {
            var st = new LoqState();
            var fw = Loq(st);
            var c = Open(fw, LoqIds);
            c.Tick(MakerMode.Turbo, true, true, Allowed(limit: 80), false);
            int sent = Sent(fw).Count;
            st.Mode = 255;
            st.Charge = 0;
            for (int i = 0; i < 20; i++) c.Tick(MakerMode.Turbo, true, true, Allowed(limit: 80), false);
            Assert.Equal(sent, Sent(fw).Count);
            Assert.True(c.Undo());
            Assert.Equal(255, st.Mode);
        }

        // Valid, readable and writable, or it is not offered.
        [Theory]
        [InlineData(0u, false)]
        [InlineData(1u, false)]
        [InlineData(3u, false)]
        [InlineData(5u, false)]
        [InlineData(7u, true)]
        public void FullSpeedNeedsTheCapability(uint bits, bool offered)
        {
            var st = new LoqState();
            var c = Open(Loq(st, bits), LoqIds);
            Assert.Equal(offered, c.Laptop.HasFullFans);
            Assert.Equal(offered, c.SetFullFans(true, Allowed(), false));
            Assert.Equal(offered ? 1 : 0, st.Full);
            Assert.True(c.Undo());
            Assert.Equal(0, st.Full);
        }

        // Neither interface counts while the list could not be read; without the class the old one does.
        [Fact]
        public void AnUnreadCapabilityListOffersNoFullSpeed()
        {
            var fw = Lenovo(new LenovoState());
            fw.Failed = "LENOVO_CAPABILITY_DATA_00";
            Assert.False(Open(fw, Legion).Laptop.HasFullFans);
            Assert.True(Open(Lenovo(new LenovoState()), Legion).Laptop.HasFullFans);
        }

        // ---------- looking again ----------

        [Fact]
        public void LookingAgainRepairsAnIncompleteLook()
        {
            var st = new LoqState();
            var bad = Loq(st);
            bad.OnEnergy = v => null;
            bad.On.Remove("LENOVO_GAMEZONE_DATA.IsSupportSmartFan");
            bad.Failed = "LENOVO_GAMEZONE_DATA";
            var c = Open(bad, LoqIds);
            Assert.True(c.Incomplete);
            Assert.False(c.Laptop.CanControl);
            c.Open(LoqIds, Loq(st));
            Assert.False(c.Incomplete);
            Assert.True(c.Laptop.HasModes);
            Assert.NotEmpty(c.Laptop.BatteryLimits);
            // A worse look with failed calls does not replace a better one.
            var good = c.Laptop;
            c.Open(LoqIds, bad);
            Assert.Same(good, c.Laptop);
        }

        [Fact]
        public void ALookThatFoundNothingIsRepeatedToo()
        {
            var c = new MakerControl();
            c.Open(LoqIds, new Firmware { Failed = "LENOVO_GAMEZONE_DATA" });
            Assert.Null(c.Laptop);
            Assert.True(c.Incomplete);
            c.Open(LoqIds, Loq(new LoqState()));
            Assert.NotNull(c.Laptop);
            Assert.False(c.Incomplete);
            // 'Not there' is an answer.
            c = new MakerControl();
            c.Open(LoqIds, new Firmware());
            Assert.False(c.Incomplete);
        }

        // What was sent must be taken back through the instance that sent it.
        [Fact]
        public void LookingAgainKeepsALaptopInUse()
        {
            var st = new LoqState();
            var c = Open(Loq(st, 7), LoqIds);
            var first = c.Laptop;
            c.Tick(MakerMode.Turbo, true, true, Allowed(), false);
            c.Open(LoqIds, Loq(st, 7));
            Assert.Same(first, c.Laptop);
            c.Undo();
            c.SetFullFans(true, Allowed(), false);
            c.Open(LoqIds, Loq(st, 7));
            Assert.Same(first, c.Laptop);
            c.Undo();
            c.Open(LoqIds, Loq(st, 7));
            Assert.NotSame(first, c.Laptop);
        }

        [Fact]
        public void TurboOnBatteryIsBalanced()
        {
            var st = new LenovoState { Mode = 1 };
            var c = Open(Lenovo(st), Legion);
            c.Tick(MakerMode.Turbo, true, false, Allowed(), false);
            Assert.Equal(2, st.Mode);
        }

        [Fact]
        public void ARefusedModeIsNotRepeatedEveryTick()
        {
            var st = new LenovoState { Refuse = true };
            var now = new DateTime(2026, 12, 24, 12, 0, 0);
            var fw = Lenovo(st);
            var c = Open(fw, Legion, () => now);
            for (int i = 0; i < 5; i++) c.Tick(MakerMode.Turbo, true, true, Allowed(), false);
            Assert.Single(Sent(fw));
            Assert.NotEqual("", c.ModeStatus);
            now = now.AddMinutes(6);
            c.Tick(MakerMode.Turbo, true, true, Allowed(), false);
            Assert.Equal(2, Sent(fw).Count);
        }

        [Fact]
        public void LenovoGoesAroundTheTwoKnownBugs()
        {
            var st = new LenovoState { Mode = 1 };
            var fw = Lenovo(st);
            var c = Open(fw, new PcIds { Maker = "LENOVO", Bios = "J2CN40WW" });
            c.Tick(MakerMode.Turbo, true, true, Allowed(), false);
            Assert.Equal(new[] { "SetSmartFanMode(2)", "SetSmartFanMode(3)" }, Sent(fw));
            Assert.Equal(1, fw.Waits);
            Assert.Equal(0, MakerLenovo.Detour("GKCN65WW", 1, 3));
            Assert.Equal(3, MakerLenovo.Detour("K1CN31WW", 255, 1));
            Assert.Equal(1, MakerLenovo.Detour("K1CN31WW", 255, 2));
            Assert.Equal(2, MakerLenovo.Detour("K1CN31WW", 255, 3));
        }

        [Fact]
        public void LenovoConservationMode()
        {
            var st = new LenovoState();
            var fw = Lenovo(st);
            var c = Open(fw, Legion);
            c.Tick(null, true, true, Allowed(false, 80), false);
            c.Tick(null, true, true, Allowed(false, 80), false);
            Assert.Equal(new[] { "Energy(8)", "Energy(3)" }, Sent(fw));
            Assert.Equal(80, c.Laptop.ReadBatteryLimit());
            // The limit stays when RogControl ends, and goes when control is handed back.
            c.Undo();
            Assert.Equal(80, c.Laptop.ReadBatteryLimit());
            Assert.True(c.NoBatteryLimit());
            Assert.Equal(100, c.Laptop.ReadBatteryLimit());
            // Lenovo has no 60 %.
            Assert.False(c.Laptop.WriteBatteryLimit(60));
        }

        [Fact]
        public void FullFansEndWithTheTickAndAtExit()
        {
            var st = new LenovoState();
            var c = Open(Lenovo(st), Legion);
            Assert.True(c.SetFullFans(true, Allowed(), false));
            Assert.Equal(1, st.Full);
            c.Tick(null, true, true, new AppSettings(), false);
            Assert.Equal(0, st.Full);
            Assert.True(c.SetFullFans(true, Allowed(), false));
            // Dry run switched on: taken back.
            c.Tick(null, true, true, Allowed(), true);
            Assert.Equal(0, st.Full);
            Assert.True(c.SetFullFans(true, Allowed(), false));
            Assert.True(c.Undo());
            Assert.Equal(0, st.Full);
            Assert.False(c.FullFansOn);
        }

        // The old interface refuses full speed but says yes to 'off' the whole time: the new one, which switched it on, must end it.
        [Fact]
        public void LenovoFullFansEndWhereTheyWereSwitchedOn()
        {
            var st = new LenovoState();
            var fw = Lenovo(st);
            int full = 0;
            fw.Capabilities = new Dictionary<uint, uint> { { MakerLenovo.FullSpeed, 7 } };
            fw.On["LENOVO_FAN_METHOD.Fan_Set_FullSpeed"] = a => Done;
            fw.On["LENOVO_OTHER_METHOD.GetFeatureValue"] = a => Convert.ToInt64(a["IDs"]) == MakerLenovo.FullSpeed ? R("Value", (uint)full) : null;
            fw.On["LENOVO_OTHER_METHOD.SetFeatureValue"] = a => { full = Convert.ToInt32(a["value"]); return Done; };
            var c = Open(fw, Legion);
            Assert.True(c.SetFullFans(true, Allowed(), false));
            Assert.Equal(1, full);
            Assert.True(c.Undo());
            Assert.Equal(0, full);
            Assert.False(c.FullFansOn);
        }

        [Fact]
        public void HandingBackSaysWhenTheLaptopKeepsTheMode()
        {
            var st = new LenovoState { Mode = 2 };
            var c = Open(Lenovo(st), Legion);
            c.Tick(MakerMode.Quiet, true, true, Allowed(), false);
            Assert.Equal(1, st.Mode);
            st.Refuse = true;
            Assert.False(c.Undo());
        }

        // ---------- HP ----------

        sealed class HpCall { public uint Command, Type; public byte[] Data; public string Method; }

        static Firmware Hp(List<HpCall> calls, int version = 1, bool profiles = false)
        {
            var fw = new Firmware();
            int profile = 1;
            foreach (int size in new[] { 0, 4, 128 })
                fw.On["hpqBIntM.hpqBIOSInt" + size] = a =>
                {
                    var o = (MakerObject)a["InData"];
                    Assert.Equal("hpqBDataIn", o.Cls);
                    Assert.Equal("SECU", Encoding.ASCII.GetString((byte[])o.Values["Sign"]));
                    var c = new HpCall { Command = (uint)o.Values["Command"], Type = (uint)o.Values["CommandType"], Data = (byte[])o.Values["hpqBData"], Method = "Int" + size };
                    Assert.Equal((uint)c.Data.Length, (uint)o.Values["Size"]);
                    // Holds the fans in the user's state for two minutes: must never be sent.
                    Assert.NotEqual(0x10u, c.Type);
                    calls.Add(c);
                    uint code = 0;
                    var d = new byte[size];
                    if (c.Type == 0x2D) { d[0] = 24; d[1] = 26; }
                    else if (c.Type == 0x11) { d[2] = 0x09; d[3] = (byte)(0xC4 + c.Data[0]); }
                    else if (c.Type == 0x28) d[3] = (byte)version;
                    else if (c.Type == 0x4C && !profiles) code = 4;
                    else if (c.Type == 0x4C && c.Command == 1) d[0] = (byte)profile;
                    else if (c.Type == 0x4C) profile = c.Data[0];
                    return R("OutData", new Dictionary<string, object> { { "rwReturnCode", code }, { "Data", d } });
                };
            return fw;
        }

        [Fact]
        public void HpOmenUsesTheModesOfItsVersion()
        {
            var calls = new List<HpCall>();
            var c = Open(Hp(calls), new PcIds { Maker = "HP", Model = "OMEN by HP Laptop 16", Board = "8787" });
            c.Read();
            Assert.Equal(0x09C4, c.Fans.Cpu);
            Assert.DoesNotContain(calls, x => x.Type == 0x1A || x.Type == 0x27);
            c.Tick(MakerMode.Turbo, true, true, Allowed(), false);
            var set = Assert.Single(calls, x => x.Type == 0x1A);
            Assert.Equal(0x20008u, set.Command);
            Assert.Equal("Int0", set.Method);
            Assert.Equal(new byte[] { 0xFF, 0x31 }, set.Data);
            // The firmware does not tell its mode: Balanced afterwards.
            c.Undo();
            Assert.Equal(new byte[] { 0xFF, 0x30 }, calls.Last(x => x.Type == 0x1A).Data);
        }

        [Theory]
        [InlineData("8607", 1, 2, 0, 1)]
        [InlineData("8A25", -1, 3, 0, 1)]
        [InlineData("8A3D", -1, 3, 0, 1)]
        [InlineData("8BD5", -1, 0, 0, 1)]
        [InlineData("8BAA", -1, 0x30, 0x30, 0x31)]
        public void HpBoards(string board, int version, int quiet, int balanced, int turbo)
        {
            var c = Open(Hp(new List<HpCall>(), version), new PcIds { Maker = "HP", Model = "OMEN", Board = board });
            Assert.Equal(new[] { quiet, balanced, turbo }, new[] { MakerMode.Quiet, MakerMode.Balanced, MakerMode.Turbo }.Select(c.Laptop.ModeFor));
        }

        [Fact]
        public void AnUnknownOmenOnlyReads()
        {
            var calls = new List<HpCall>();
            var c = Open(Hp(calls), new PcIds { Maker = "HP", Model = "OMEN 17", Board = "FFFF" });
            c.Read();
            Assert.Equal(2400, c.Fans.Cpu);
            Assert.False(c.Laptop.HasModes);
            Assert.False(c.Laptop.HasFullFans);
            c.Tick(MakerMode.Turbo, true, true, Allowed(), false);
            Assert.False(c.SetFullFans(true, Allowed(), false));
            Assert.DoesNotContain(calls, x => x.Type == 0x1A || x.Type == 0x27 || x.Command == 2);
        }

        [Fact]
        public void HpFullSpeedIsRenewedAndEnded()
        {
            var calls = new List<HpCall>();
            var now = new DateTime(2026, 12, 24, 12, 0, 0);
            var c = Open(Hp(calls), new PcIds { Maker = "HP", Model = "OMEN", Board = "8787" }, () => now);
            Assert.True(c.SetFullFans(true, Allowed(), false));
            c.Tick(null, true, true, Allowed(), false);
            Assert.Single(calls, x => x.Type == 0x27);
            now = now.AddSeconds(95);
            c.Tick(null, true, true, Allowed(), false);
            Assert.Equal(2, calls.Count(x => x.Type == 0x27 && x.Data[0] == 1));
            c.SetFullFans(false, Allowed(), false);
            Assert.Equal(0, calls.Last(x => x.Type == 0x27).Data[0]);
        }

        [Fact]
        public void OtherHpLaptopsUseTheThermalProfile()
        {
            var calls = new List<HpCall>();
            var c = Open(Hp(calls, profiles: true), new PcIds { Maker = "HP", Model = "HP EliteBook 845", Board = "8895" });
            c.Tick(MakerMode.Turbo, true, true, Allowed(), false);
            Assert.Equal(0, c.Laptop.ReadMode());
            c.Undo();
            Assert.Equal(1, c.Laptop.ReadMode());
            Assert.DoesNotContain(calls, x => x.Type == 0x1A);
        }

        // ---------- Dell ----------

        static Firmware Dell(int[] profiles, uint gameShift, Func<uint, uint> control)
        {
            var fw = new Firmware();
            var ids = new[] { 0x32, 0x33, 0x01, 0x06 }.Concat(profiles).ToArray();
            uint mode = (uint)profiles[0];
            uint shift = gameShift;
            fw.On["AWCCWmiMethodFunction.Thermal_Information"] = a =>
            {
                uint x = (uint)a["arg2"], arg = x >> 8 & 0xFF, r = 0xFFFFFFFF;
                switch (x & 0xFF)
                {
                    case 0x02: r = 2u | 2u << 8 | (uint)profiles.Length << 24; break;
                    case 0x03: if (arg < ids.Length) r = (uint)ids[arg]; break;
                    case 0x05: r = arg == 0x32 ? 1800u : 1900u; break;
                    case 0x0B: r = mode; break;
                    case 0x0C: r = 0; break;
                }
                return R("argr", r);
            };
            fw.On["AWCCWmiMethodFunction.Thermal_Control"] = a => { uint x = (uint)a["arg2"]; if ((x & 0xFF) == 1) mode = x >> 8 & 0xFF; return R("argr", control(x)); };
            fw.On["AWCCWmiMethodFunction.GameShiftStatus"] = a => { if ((uint)a["arg2"] == 1) shift ^= 1; return R("argr", shift); };
            return fw;
        }

        [Fact]
        public void DellUsesOnlyListedProfiles()
        {
            var fw = Dell(new[] { 0xA0, 0xA1, 0xA3 }, 0, x => 0);
            var c = Open(fw, new PcIds { Maker = "Dell Inc.", Model = "Dell G15 5530" });
            c.Read();
            Assert.Equal(1800, c.Fans.Cpu);
            Assert.Equal(1900, c.Fans.Gpu);
            c.Tick(MakerMode.Turbo, true, true, Allowed(), false);
            // No performance profile in the list: the one between, never one the firmware did not name.
            Assert.Equal(new[] { "Thermal_Control(A101)" }, Sent(fw));
            Assert.False(c.Laptop.WriteMode(0xA4));
            Assert.False(c.Laptop.WriteMode(0xAB));
        }

        [Fact]
        public void DellLeavesGModeFirst()
        {
            var fw = Dell(new[] { 0x97, 0x96, 0x99 }, 1, x => 0);
            var c = Open(fw, new PcIds { Maker = "Dell Inc.", Model = "Dell G15 5511" });
            c.Tick(MakerMode.Quiet, true, true, Allowed(), false);
            Assert.Equal(new[] { "GameShiftStatus(1)", "Thermal_Control(9601)" }, Sent(fw));
        }

        [Fact]
        public void DellFullFans()
        {
            var fw = Dell(new[] { 0xA0, 0xA3, 0xA4 }, 0, x => 0);
            var c = Open(fw, new PcIds { Maker = "Alienware", Model = "Alienware m16 R1" });
            Assert.True(c.SetFullFans(true, Allowed(), false));
            Assert.True(c.Undo());
            Assert.Equal(new[] { "Thermal_Control(643202)", "Thermal_Control(643302)", "Thermal_Control(3202)", "Thermal_Control(3302)" }, Sent(fw));
        }

        // alienware-wmi-wmax.c, awcc_dmi_table: 19 entries. Everything else is read only.
        [Fact]
        public void DellModelsAreTheOnesOfTheLinuxDriver()
        {
            Assert.Equal(new[]
            {
                "Alienware 16 Area-51", "Alienware 16X Aurora", "Alienware 18 Area-51", "Alienware 16 Aurora", "Alienware Area-51 AAT2250", "Alienware Area-51m", "Alienware m15",
                "Alienware m16 R1 AMD", "Alienware m16 R1", "Alienware m16 R2", "Alienware m17", "Alienware m18", "Alienware x15", "Alienware x16", "Alienware x17",
                "Dell G15", "Dell G16", "G3", "G5"
            }, MakerDell.Models.Select(m => m.Model));
            Assert.Equal(19, MakerDell.Models.Length);
            Assert.Equal(new[] { "Alienware 16 Area-51", "Alienware 16X Aurora", "Alienware 18 Area-51", "Alienware 16 Aurora", "Alienware m16 R1", "Alienware m18", "Alienware x16", "Dell G15", "Dell G16", "G3", "G5" },
                MakerDell.Models.Where(m => m.GMode).Select(m => m.Model));
        }

        [Theory]
        [InlineData("Alienware", "Alienware m16 R1 AMD", true, false)]
        [InlineData("Alienware", "Alienware m16 R1", true, true)]
        [InlineData("Alienware", "Alienware m15 R7", true, false)]
        [InlineData("Dell Inc.", "G3 3590", true, true)]
        [InlineData("Dell Inc.", "Dell G15 5530", true, true)]
        [InlineData("Dell Inc.", "XPS 15 9530", false, false)]
        [InlineData("Dell Inc.", "Alienware m15", false, false)]
        [InlineData("Dell Inc.", "G7 7700", false, false)]
        [InlineData("Alienware", "Alienware 17 R4", false, false)]
        public void DellListedModels(string maker, string model, bool listed, bool gmode)
        {
            bool g;
            Assert.Equal(listed, MakerDell.Listed(new PcIds { Maker = maker, Model = model }, out g));
            Assert.Equal(gmode, g);
        }

        [Fact]
        public void AnUnlistedDellOnlyReads()
        {
            var fw = Dell(new[] { 0xA0, 0xA3, 0xA4 }, 1, x => 0);
            var c = Open(fw, new PcIds { Maker = "Dell Inc.", Model = "XPS 15 9530" });
            c.Read();
            Assert.Equal(1800, c.Fans.Cpu);
            Assert.False(c.Laptop.CanControl);
            c.Tick(MakerMode.Turbo, true, true, Allowed(limit: 80), false);
            Assert.False(c.SetFullFans(true, Allowed(), false));
            Assert.False(c.Laptop.WriteMode(0xA0));
            Assert.Empty(Sent(fw));
        }

        // G-Mode's own profile is never written, also where the firmware lists it: Balanced instead.
        [Fact]
        public void DellNeverWritesGMode()
        {
            var fw = Dell(new[] { 0xAB, 0xA0, 0xA3, 0xA4 }, 0, x => 0);
            var c = Open(fw, new PcIds { Maker = "Dell Inc.", Model = "Dell G15 5530" });
            Assert.False(c.EarlierComesBack);
            c.Tick(MakerMode.Quiet, true, true, Allowed(), false);
            c.Undo();
            Assert.Equal(new[] { "Thermal_Control(A301)", "Thermal_Control(A001)" }, Sent(fw));
        }

        // ---------- MSI ----------

        static Firmware Msi(string version, byte[] ec)
        {
            var fw = new Firmware();
            Func<byte[], Dictionary<string, object>> answer = b => R("Data", new Dictionary<string, object> { { "Bytes", b } });
            Func<Dictionary<string, object>, byte[]> given = a => { var o = (MakerObject)a["Data"]; Assert.Equal("Package_32", o.Cls); var b = (byte[])o.Values["Bytes"]; Assert.Equal(32, b.Length); return b; };
            fw.On["MSI_ACPI.Get_EC"] = a => { var b = new byte[32]; b[0] = 1; b[1] = 0x80; Encoding.ASCII.GetBytes(version).CopyTo(b, 2); return answer(b); };
            fw.On["MSI_ACPI.Get_Fan"] = a => { var b = new byte[32]; b[0] = 1; b[2] = 0xC8; return answer(b); };
            fw.On["MSI_ACPI.Get_Data"] = a => { var b = new byte[32]; b[0] = 1; b[1] = ec[given(a)[0]]; return answer(b); };
            fw.On["MSI_ACPI.Set_Data"] = a => { var g = given(a); ec[g[0]] = g[1]; var b = new byte[32]; b[0] = 1; return answer(b); };
            return fw;
        }

        [Fact]
        public void MsiListedFirmware()
        {
            var ec = new byte[256];
            ec[0xD2] = 0xC1; ec[0xD7] = 0xE4; ec[0x98] = 0x02;
            var c = Open(Msi("17L5EMS1.115", ec), new PcIds { Maker = "Micro-Star International Co., Ltd.", Model = "Raider" });
            c.Read();
            Assert.Equal(2400, c.Fans.Cpu);
            Assert.Equal(0, c.Fans.Gpu);
            c.Tick(MakerMode.Turbo, true, true, Allowed(limit: 60), false);
            Assert.Equal(0xC4, ec[0xD2]);
            Assert.Equal(0xBC, ec[0xD7]);
            Assert.True(c.SetFullFans(true, Allowed(), false));
            Assert.Equal(0x82, ec[0x98]);
            Assert.True(c.Undo());
            Assert.Equal(0x02, ec[0x98]);
            Assert.Equal(0xC1, ec[0xD2]);
            // Nothing else was touched.
            Assert.Equal(new[] { 0x98, 0xD2, 0xD7 }, Enumerable.Range(0, 256).Where(i => ec[i] != 0));
        }

        [Fact]
        public void MsiUnlistedFirmwareOnlyReads()
        {
            var ec = new byte[256];
            ec[0xD2] = 0xC1; ec[0xF2] = 0xC1; ec[0xD7] = ec[0xEF] = 0xE4;
            var fw = Msi("99Z9EMS1.100", ec);
            var c = Open(fw, new PcIds { Maker = "Micro-Star" });
            c.Tick(MakerMode.Turbo, true, true, Allowed(limit: 60), false);
            Assert.False(c.SetFullFans(true, Allowed(), false));
            Assert.Empty(Sent(fw));
            Assert.False(c.Laptop.HasModes);
        }

        // The MSI Claw (1T41, 1T52, 1T8K) is not in the list of msi-ec.
        [Theory]
        [InlineData("1T41EMS1.106")]
        [InlineData("1T52EMS1.106")]
        [InlineData("1T8KEMS1.106")]
        public void HandheldsOfMsiOnlyRead(string version)
        {
            byte m, l; int t;
            Assert.False(MakerMsi.Registers(version, out m, out l, out t));
        }

        // Listed, but the register holds something that is no mode: it means something else here.
        [Fact]
        public void MsiRegistersMustLookRight()
        {
            var ec = new byte[256];
            ec[0xD2] = 0x37; ec[0xD7] = 0xE4;
            var c = Open(Msi("17L5EMS1.115", ec), new PcIds { Maker = "Micro-Star" });
            Assert.False(c.Laptop.HasModes);
            Assert.False(c.Laptop.HasFullFans);
            Assert.Empty(c.Laptop.BatteryLimits);
        }

        [Theory]
        [InlineData("16S3EMS1.103", 0xF2, 0xEF, 0xC4)]
        [InlineData("14D1EMS1.103", 0xF2, 0xEF, 0xC0)]
        [InlineData("1782EMS1.109", 0xF2, 0x00, 0xC0)]
        [InlineData("1824EMS1.107", 0xD2, 0xD7, 0xC4)]
        public void MsiRegisters(string version, int mode, int limit, int top)
        {
            byte m, l; int t;
            Assert.True(MakerMsi.Registers(version, out m, out l, out t));
            Assert.Equal(new[] { mode, limit, top }, new[] { m, l, t });
        }

        // ---------- Gigabyte ----------

        static Firmware Gigabyte(Dictionary<string, int> v)
        {
            var fw = new Firmware();
            foreach (var g in new[] { "getRpm1", "getRpm2", "GetAutoFanStatus", "GetChargePolicy", "GetChargeStop" })
                fw.On["GB_WMIACPI_Get." + g] = a => R("Data", (ushort)v[g.Replace("Get", "")]);
            foreach (var s in new[] { "SetFixedFanStatus", "SetStepFanStatus", "SetAutoFanStatus", "SetNvThermalTarget", "SetChargePolicy", "SetChargeStop" })
                fw.On["GB_WMIACPI_Set." + s] = a => { v[s.Replace("Set", "")] = (byte)a["Data"]; return Done; };
            return fw;
        }

        static Dictionary<string, int> Aero() { return new Dictionary<string, int> { { "getRpm1", 0xC409 }, { "getRpm2", 0 }, { "AutoFanStatus", 0 }, { "ChargePolicy", 0 }, { "ChargeStop", 97 } }; }

        [Fact]
        public void GigabyteAero15()
        {
            var v = Aero();
            var c = Open(Gigabyte(v), new PcIds { Maker = "GIGABYTE", Family = "AERO", Sku = "P75SA" });
            c.Read();
            Assert.Equal(0x09C4, c.Fans.Cpu);
            c.Tick(MakerMode.Turbo, true, true, Allowed(limit: 80), false);
            Assert.Equal(1, v["AutoFanStatus"]);
            Assert.Equal(4, v["ChargePolicy"]);
            Assert.Equal(80, v["ChargeStop"]);
            Assert.True(c.Undo());
            Assert.Equal(0, v["AutoFanStatus"]);
            Assert.True(c.NoBatteryLimit());
            Assert.Equal(0, v["ChargePolicy"]);
        }

        [Fact]
        public void OtherGigabyteFamilies()
        {
            var v = Aero();
            v["getRpm1"] = 2500;
            var c = Open(Gigabyte(v), new PcIds { Maker = "GIGABYTE", Family = "GIGABYTE AERO", Sku = "X" });
            c.Read();
            Assert.Equal(2500, c.Fans.Cpu);
            Assert.False(c.Laptop.HasModes);
            Assert.NotEmpty(c.Laptop.BatteryLimits);
        }

        // ---------- Acer ----------

        sealed class AcerState { public int Mode = 1; public bool NoTurbo; public ulong Fans; }

        static Firmware Acer(AcerState st)
        {
            var fw = new Firmware();
            fw.On["AcerGamingFunction.GetGamingSysInfo"] = a =>
            {
                uint x = (uint)a["gmInput"];
                // Sensors 1, 2, 6 and 10 are there.
                if (x == 0) return R("gmOutput", 0x223ul << 24);
                return R("gmOutput", (ulong)((x >> 8) == 2 ? 3100 : 2900) << 8);
            };
            fw.On["AcerGamingFunction.GetGamingMiscSetting"] = a => R("gmOutput", (uint)a["gmInput"] == 0x0B ? (ulong)st.Mode << 8 : 1ul);
            fw.On["AcerGamingFunction.SetGamingMiscSetting"] = a =>
            {
                ulong x = (ulong)a["gmInput"];
                Assert.Equal(0x0Bul, x & 0xFF);
                if (st.NoTurbo && x >> 8 == 5) return R("gmOutput", 1u);
                st.Mode = (int)(x >> 8);
                return R("gmOutput", 0u);
            };
            fw.On["AcerGamingFunction.SetGamingFanBehavior"] = a => { st.Fans = (ulong)a["gmInput"]; return R("gmOutput", 0u); };
            return fw;
        }

        [Theory]
        [InlineData(false, 5)]
        [InlineData(true, 4)]
        public void AcerModes(bool noTurbo, int mode)
        {
            var st = new AcerState { NoTurbo = noTurbo, Mode = 0 };
            var c = Open(Acer(st), new PcIds { Maker = "Acer", Model = "Predator PHN16-72" });
            c.Read();
            Assert.Equal(3100, c.Fans.Cpu);
            Assert.Equal(2900, c.Fans.Gpu);
            c.Tick(MakerMode.Turbo, true, true, Allowed(), false);
            Assert.Equal(mode, st.Mode);
            Assert.True(c.SetFullFans(true, Allowed(), false));
            Assert.Equal(0x820009ul, st.Fans);
            c.Undo();
            Assert.Equal(0x410009ul, st.Fans);
            Assert.Equal(0, st.Mode);
        }

        [Fact]
        public void AnUnknownAcerOnlyReads()
        {
            var c = Open(Acer(new AcerState()), new PcIds { Maker = "Acer", Model = "Aspire A315-58G" });
            Assert.True(c.Laptop.HasFans);
            Assert.False(c.Laptop.HasModes);
            Assert.False(c.Laptop.HasFullFans);
        }

        // ---------- settings ----------

        [Fact]
        public void EverythingIsOffByDefault()
        {
            var s = new AppSettings();
            Assert.False(s.MakerControl);
            Assert.False(s.MakerModeFollow);
            Assert.Equal(0, s.MakerBatteryLimit);
            s.MakerBatteryLimit = 5;
            s.Normalize();
            Assert.Equal(0, s.MakerBatteryLimit);
        }
    }
}
