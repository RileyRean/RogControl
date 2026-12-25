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

            public bool Has(string cls) { return On.Keys.Any(k => k.StartsWith(cls + ".", StringComparison.Ordinal)); }

            public IDictionary<string, object> Call(string cls, string method, params (string Name, object Value)[] args)
            {
                Func<Dictionary<string, object>, Dictionary<string, object>> f;
                if (!On.TryGetValue(cls + "." + method, out f)) return null;
                Calls.Add(method + "(" + string.Join(",", args.Select(a => a.Value is MakerObject ? "object" : Convert.ToUInt64(a.Value).ToString("X"))) + ")");
                return f(args.ToDictionary(a => a.Name, a => a.Value));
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
            Assert.True(c.Undo());
            Assert.Equal(1, st.Mode);
        }

        [Fact]
        public void ACustomModeIsNotGuessedBack()
        {
            var st = new LenovoState { Mode = 255 };
            var c = Open(Lenovo(st), Legion);
            c.Tick(MakerMode.Quiet, true, true, Allowed(), false);
            c.Undo();
            Assert.Equal(2, st.Mode);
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
