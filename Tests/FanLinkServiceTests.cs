using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RogControl.Models;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // The product's FanLinkService against a simulated ASUS firmware.
    public class FanLinkServiceTests
    {
        readonly AsusAcpi _acpi = new AsusAcpi { Mode = 2 };
        readonly FanLinkService _fans = new FanLinkService();
        static string Mark { get { return Path.Combine(Log.Dir, "fans-taken.txt"); } }

        public FanLinkServiceTests() { File.Delete(Mark); }

        // Follows the curve at once: no averaging and no ramps.
        static AppSettings Flat(int percent)
        {
            Func<List<FanPoint>> curve = () => new List<FanPoint> { new FanPoint { Temp = 0, Percent = percent }, new FanPoint { Temp = 110, Percent = percent } };
            return new AppSettings
            {
                FanLinkEnabled = true, FanWritesEnabled = true, FanSafetyTemp = 95, FanRampUpSeconds = 0, FanRampDownSeconds = 0, FanTempAvgSeconds = 0, FanSuddenRiseC = 0,
                CpuFanCurve = curve(), GpuFanCurve = curve(), MidFanCurve = curve()
            };
        }

        string Tick(double cpu, double gpu, AppSettings s, bool dry = false) { return _fans.Tick(cpu, gpu, s, _acpi, dry); }

        [Fact]
        public void Bytes_AreEightTemperaturesAndEightPercentages_ForBothFans()
        {
            Tick(50, 40, Flat(30));
            Assert.Equal(new[] { AsusAcpi.DEV_CPU_FAN_CURVE, AsusAcpi.DEV_GPU_FAN_CURVE }, _acpi.Curves.Select(c => c.Key));
            // Flat up to 58 °C, then 6 % more per degree.
            foreach (var c in _acpi.Curves) Assert.Equal(new byte[] { 30, 40, 50, 60, 70, 80, 90, 100, 30, 30, 30, 42, 100, 100, 100, 100 }, c.Value);
        }

        // Whatever the curve and the temperature, the firmware gets full speed from 90 °C, in case RogControl dies.
        [Fact]
        public void From90Degrees_TheFirmwareAlwaysGetsFullSpeed()
        {
            int curves = 0;
            for (int percent = 0; percent <= 100; percent += 10)
                for (int t = 1; t <= 125; t++)
                {
                    var acpi = new AsusAcpi();
                    var s = Flat(percent);
                    s.MidFanEnabled = true;
                    new FanLinkService { MidSupported = true }.Tick(t, t, s, acpi, false);
                    Assert.Equal(3, acpi.Curves.Count);
                    foreach (var d in acpi.Curves.Select(c => c.Value))
                    {
                        curves++;
                        Assert.True(d[14] == 100 && d[15] == 100, percent + " % at " + t + " °C: " + string.Join(" ", d));
                        Assert.All(d.Skip(8), p => Assert.InRange(p, (byte)0, (byte)100));
                        for (int i = 9; i < 16; i++) Assert.True(d[i] >= d[i - 1], percent + " % at " + t + " °C falls: " + string.Join(" ", d));
                    }
                }
            Assert.Equal(11 * 125 * 3, curves);
        }

        [Theory]
        [InlineData(80, 40)]
        [InlineData(40, 80)]
        public void TheSafetyTemperature_OfEitherChip_GivesFullSpeedAtOnce(double cpu, double gpu)
        {
            var s = Flat(20);
            s.FanSafetyTemp = 80;
            s.FanRampUpSeconds = 600;
            s.FanTempAvgSeconds = 600;
            Tick(40, 40, s);
            Assert.Equal(20, _fans.CpuPct);
            _acpi.Curves.Clear();
            string status = Tick(cpu, gpu, s);
            Assert.Equal(new[] { 100, 100 }, new[] { _fans.CpuPct, _fans.GpuPct });
            Assert.Contains("[SAFETY]", status);
            Assert.Equal(2, _acpi.Curves.Count);
            Assert.All(_acpi.Curves, c => Assert.All(c.Value.Skip(8), p => Assert.Equal(100, p)));
        }

        [Fact]
        public void OneDegreeBelowTheSafetyTemperature_TheCurveCounts()
        {
            var s = Flat(20);
            s.FanSafetyTemp = 80;
            Tick(79, 40, s);
            Assert.Equal(20, _fans.CpuPct);
        }

        [Fact]
        public void ASafetyTemperatureOutOfReach_StillCountsFrom95()
        {
            var s = Flat(0);
            s.FanSafetyTemp = 1000;
            Tick(95, 40, s);
            Assert.Equal(100, _fans.CpuPct);
        }

        // 200 and 0 °C are what a broken sensor says.
        [Theory]
        [InlineData(double.NaN, 50)]
        [InlineData(50, double.NaN)]
        [InlineData(200, 50)]
        [InlineData(50, 0)]
        public void AMissingTemperature_HandsTheFansBackToTheFirmware(double cpu, double gpu)
        {
            var s = Flat(20);
            Tick(50, 50, s);
            Assert.Equal(2, _acpi.Curves.Count);
            Assert.True(File.Exists(Mark));
            Assert.Empty(_acpi.ModeWrites);

            Tick(cpu, gpu, s);
            Assert.Equal(new[] { 2 }, _acpi.ModeWrites);
            Assert.False(File.Exists(Mark));
            // Handed back once, and no curve without both temperatures.
            Tick(cpu, gpu, s);
            Assert.Single(_acpi.ModeWrites);
            Assert.Equal(2, _acpi.Curves.Count);
        }

        [Fact]
        public void DryRun_WritesNothing()
        {
            var s = Flat(20);
            s.FanSafetyTemp = 80;
            foreach (double t in new[] { 50, 60, 85, 100, double.NaN, 40 }) Tick(t, t, s, true);
            Assert.Empty(_acpi.Curves);
            Assert.Empty(_acpi.ModeWrites);
            Assert.False(File.Exists(Mark));
            Assert.True(s.FanWritesEnabled);
        }

        [Fact]
        public void DryRunSwitchedOnLater_HandsTheFansBack()
        {
            var s = Flat(20);
            Tick(50, 50, s);
            Tick(50, 50, s, true);
            Assert.Equal(new[] { 2 }, _acpi.ModeWrites);
            Assert.Equal(2, _acpi.Curves.Count);
        }

        [Fact]
        public void WithoutTheTickForFanWrites_NothingIsWritten()
        {
            var s = Flat(20);
            s.FanWritesEnabled = false;
            Tick(50, 50, s);
            Tick(100, 100, s);
            Assert.Empty(_acpi.Curves);
        }

        [Fact]
        public void ThreeRefusedWrites_HandTheFansBack_AndStopWriting()
        {
            int told = 0;
            _fans.SafetyDisabled += () => told++;
            var s = Flat(20);
            // The GPU fan refuses, so the CPU fan keeps a curve that nobody would update.
            _acpi.CurveAnswer = id => id == AsusAcpi.DEV_GPU_FAN_CURVE ? 0 : 1;
            Tick(50, 50, s);
            Tick(50, 50, s);
            Assert.True(s.FanWritesEnabled);
            Assert.Empty(_acpi.ModeWrites);
            Tick(50, 50, s);
            Assert.False(s.FanWritesEnabled);
            Assert.Equal(new[] { 2 }, _acpi.ModeWrites);
            Assert.Equal(1, told);
            Tick(90, 90, s);
            Assert.Equal(6, _acpi.Curves.Count);
        }

        [Fact]
        public void ThreeRefusedWritesOfTheMidFan_HandTheFansBack()
        {
            var s = Flat(20);
            s.MidFanEnabled = true;
            _fans.MidSupported = true;
            _acpi.CurveAnswer = id => id == AsusAcpi.DEV_MID_FAN_CURVE ? 0 : 1;
            foreach (int t in new[] { 40, 50, 60 }) Tick(t, t, s);
            Assert.False(s.MidFanEnabled);
            Assert.True(s.FanWritesEnabled);
            Assert.Equal(new[] { 2 }, _acpi.ModeWrites);
        }

        [Fact]
        public void Restore_TriesAgain_UntilTheFirmwareTakesTheFans()
        {
            Tick(50, 50, Flat(20));
            _acpi.ModeAnswer = 0;
            Assert.False(_fans.Restore(_acpi, false));
            Assert.True(File.Exists(Mark));
            _acpi.ModeAnswer = 1;
            Assert.True(_fans.Restore(_acpi, false));
            Assert.False(File.Exists(Mark));
            int writes = _acpi.ModeWrites.Count;
            Assert.True(_fans.Restore(_acpi, false));
            Assert.Equal(writes, _acpi.ModeWrites.Count);
        }

        [Fact]
        public void Restore_WritesBalanced_WhenTheModeCannotBeRead()
        {
            Tick(50, 50, Flat(20));
            _acpi.Mode = int.MinValue;
            Assert.True(_fans.Restore(_acpi, false));
            Assert.Equal(new[] { 0 }, _acpi.ModeWrites);
        }

        // The G614PW reports 3 in every mode; writing that back would leave Turbo.
        [Fact]
        public void Restore_WritesTheModeSetLast_WhenTheFirmwareReportsAnother()
        {
            Tick(50, 50, Flat(20));
            _acpi.SetMode(1);
            _acpi.Mode = 3;
            Assert.True(_fans.Restore(_acpi, false));
            Assert.Equal(new[] { 1, 1 }, _acpi.ModeWrites);
        }

        // RogControl crashed with its curves in the firmware: the next start hands them back, also in dry run.
        [Fact]
        public void CurvesLeftByACrash_AreHandedBackAtTheNextStart()
        {
            Tick(50, 50, Flat(20));
            var next = new FanLinkService();
            next.Tick(50, 50, new AppSettings { FanLinkEnabled = false }, _acpi, true);
            Assert.Equal(new[] { 2 }, _acpi.ModeWrites);
            Assert.False(File.Exists(Mark));
        }

        [Fact]
        public void TheFakeFirmware_HasTheProductsDevices()
        {
            const string f = "Services/AsusAcpi.cs";
            string s = ProductSourceGuardTests.Source(f);
            foreach (var x in new[] { ("CPU", AsusAcpi.DEV_CPU_FAN_CURVE), ("GPU", AsusAcpi.DEV_GPU_FAN_CURVE), ("MID", AsusAcpi.DEV_MID_FAN_CURVE) })
                ProductSourceGuardTests.AssertContains(f, s, "public const uint DEV_" + x.Item1 + "_FAN_CURVE = 0x" + x.Item2.ToString("X8") + ";");
        }

        [Fact]
        public void TheEngine_WritesNoCurveBeforeTheFanSelfTest()
        {
            ProductSourceGuardTests.AssertOrder(ProductSourceGuardTests.Source("Services/Engine.cs"), "Engine",
                "bool fanLocked = !SelfTestGate.FanOk();", "Fans.Tick(CpuTemp, gpuForFans, s, Acpi, dry || fanLocked);");
        }

        // The test holds both fans at 100% while its question is open. Nobody answers it after RogControl has closed.
        [Fact]
        public void ClosingDuringTheFanTest_PutsTheFansBack()
        {
            ProductSourceGuardTests.AssertOrder(ProductSourceGuardTests.Source("Services/Engine.cs"), "Engine",
                "public void Shutdown()", "SelfTest.EndFanTest();", "Fans.Restore(Acpi, Settings.DryRun);", "AsusMode.PutBack(Acpi, true,");
            ProductSourceGuardTests.AssertOrder(ProductSourceGuardTests.Source("Services/SelfTest.cs"), "SelfTest",
                "_fanTest = this;", "a.DeviceSet(AsusAcpi.DEV_CPU_FAN_CURVE, d);", "public static void EndFanTest()", "t.FansBack(out note);");
            Assert.Contains("if (SelfTestGate.FanTestRunning) return \"", ProductSourceGuardTests.Source("Services/UpdateService.cs"));
        }

        // A restart of the graphics driver can drop a clock limit too, not only the raised offsets.
        [Fact]
        public void AfterADriverRestart_TheOtherNvidiaLimitsAreSentAgain()
        {
            ProductSourceGuardTests.AssertOrder(ProductSourceGuardTests.Source("Views/LimitsExtras.cs"), "LimitsExtras",
                "void DriverRestarted()", "_nvSent = \"\";", "if (!any) return;");
        }
    }
}
