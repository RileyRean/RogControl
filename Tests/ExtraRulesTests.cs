using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using RogControl.Models;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // The decisions of the ROG extras and the NVIDIA clocks (Services/ExtraRules.cs).
    public class ExtraRulesTests
    {
        [Theory]
        [InlineData("NVIDIA GeForce RTX 5080 Laptop GPU", 400, 1000)]
        [InlineData("NVIDIA GeForce RTX 5090 Laptop GPU", 400, 1000)]
        [InlineData("NVIDIA GeForce RTX 5070 Ti Laptop GPU", 300, 500)]
        [InlineData("NVIDIA GeForce RTX 5070 Laptop GPU", 250, 500)]
        [InlineData("NVIDIA GeForce RTX 4090 Laptop GPU", 300, 500)]
        [InlineData("NVIDIA GeForce RTX 3060", 250, 500)]
        [InlineData("NVIDIA GeForce GTX 1660 SUPER", 250, 500)]
        public void ClockOffsets_StopAtTheRangeOfTheGpu(string gpu, int core, int memory)
        {
            Assert.True(NvClockRules.Allowed(gpu, core, memory));
            Assert.True(NvClockRules.Allowed(gpu, -250, -500));
            Assert.True(NvClockRules.Allowed(gpu, null, null));
            Assert.False(NvClockRules.Allowed(gpu, core + 1, null));
            Assert.False(NvClockRules.Allowed(gpu, null, memory + 1));
            Assert.False(NvClockRules.Allowed(gpu, -251, null));
            Assert.False(NvClockRules.Allowed(gpu, null, -501));
        }

        [Theory]
        [InlineData(399, false)]
        [InlineData(400, true)]
        [InlineData(2995, true)]
        [InlineData(3000, false)]
        public void ClockLimit_Range(int mhz, bool ok) { Assert.Equal(ok, NvClockRules.LimitAllowed(mhz)); }

        // The rule 'never a positive voltage' holds for the GPU too: the driver call carries no voltage entry, and the range
        // is checked before it.
        [Fact]
        public void NvidiaClocks_ChecksFirstAndSendsNoVoltage()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(d.FullName, "RogControl.csproj"))) d = d.Parent;
            string s = File.ReadAllText(Path.Combine(d.FullName, "Services", "NvidiaClocks.cs"));
            Assert.Single(Regex.Matches(s, "SetPerformanceStates20"));
            Assert.Contains("clocks, new PerformanceStates20BaseVoltageEntryV1[0])", s);
            Assert.Single(Regex.Matches(s, "BaseVoltageEntry"));
            int check = s.IndexOf("if (!NvClockRules.Allowed(", StringComparison.Ordinal);
            Assert.True(check > 0 && check < s.IndexOf("SetPerformanceStates20", StringComparison.Ordinal));
        }

        static byte[] Vram(int status, int current, params ushort[] options)
        {
            var b = new byte[64];
            BitConverter.GetBytes(status).CopyTo(b, 0);
            BitConverter.GetBytes(current).CopyTo(b, 4);
            for (int i = 0; i < options.Length; i++) BitConverter.GetBytes(options[i]).CopyTo(b, 8 + i * 2);
            return b;
        }

        [Fact]
        public void Vram_ReadsTheOptions()
        {
            // The current value (4 bytes at 4) and the options (from 8) in units of 512 MB.
            var o = VramOptions.Parse(Vram(0x10000 | 0x20000 | 4, 2, 1, 2, 8));
            Assert.Equal(new[] { 0, 1, 2, 8 }, o.Values);
            Assert.Equal(2, o.Current);
            Assert.Equal(new[] { "Auto", "0.5 GB", "1 GB", "4 GB" }, o.Values.Select(o.Label));
            Assert.Equal("2 GB", VramOptions.Parse(Vram(0x10000 | 2, 0, 2048)).Label(2048));
        }

        [Fact]
        public void Vram_MissingOrShortAnswers_GiveNoOptions()
        {
            Assert.Empty(VramOptions.Parse(null).Values);
            Assert.Empty(VramOptions.Parse(new byte[4]).Values);
            Assert.Empty(VramOptions.Parse(Vram(4, 0, 1, 2, 3)).Values);
            Assert.Empty(VramOptions.Parse(Vram(0x10000 | 0x80000 | 4, 0, 1, 2, 3)).Values);
            Assert.Empty(VramOptions.Parse(Vram(0x10000 | 1, 0)).Values);
            // More options than the answer holds: only those in it.
            Assert.Equal(29, VramOptions.Parse(Vram(0x10000 | 0xFFFF, 0)).Values.Length);
        }

        [Fact]
        public void EcoClosesOnlyTheUsersPrograms()
        {
            const string win = @"C:\Windows";
            Assert.True(GpuAppRules.MayClose("game", 1, @"D:\Games\game.exe", win));
            Assert.True(GpuAppRules.MayClose("tool", 1, @"C:\WindowsTools\tool.exe", win));
            Assert.False(GpuAppRules.MayClose("game", 0, @"D:\Games\game.exe", win));
            Assert.False(GpuAppRules.MayClose("game", 1, null, win));
            Assert.False(GpuAppRules.MayClose("Explorer", 1, @"D:\explorer.exe", win));
            Assert.False(GpuAppRules.MayClose("anything", 1, @"c:\windows\System32\anything.exe", win));
            Assert.False(GpuAppRules.MayClose("RogControl.App", 1, @"C:\Program Files\RogControl\RogControl.App.exe", win));
        }

        [Fact]
        public void BacklightTimeout()
        {
            Assert.False(ExtraRules.BacklightDark(100000, 0));
            Assert.False(ExtraRules.BacklightDark(59, 60));
            Assert.True(ExtraRules.BacklightDark(60, 60));
        }

        [Theory]
        [InlineData(0, true, false)]
        [InlineData(1, true, true)]
        [InlineData(1, false, false)]
        [InlineData(2, false, true)]
        public void WinKey_IsLockedOnlyWhenChosen(int choice, bool gaming, bool locked) { Assert.Equal(locked, ExtraRules.WinKeyLocked(choice, gaming)); }

        [Fact]
        public void RogKey_IsNotMistakenForOtherKeys()
        {
            Assert.All(new[] { 56, 95, 134, 139 }, id => Assert.True(ExtraRules.IsRogKey(id)));
            // Microphone key, mode key, keyboard backlight, touch pad, Fn+Esc.
            Assert.All(new[] { 0, 124, 174, 196, 197, 107, 78 }, id => Assert.False(ExtraRules.IsRogKey(id)));
        }

        [Fact]
        public void SpecialKeys_AreShownWhereTheyExist()
        {
            Assert.Equal(Support.Yes, SupportRules.RogKey(Support.Yes, 3, 1));
            Assert.Equal(Support.Unknown, SupportRules.RogKey(Support.Yes, 3, 0));
            Assert.Equal(Support.No, SupportRules.RogKey(Support.Yes, 0, 0));
            // An ASUS mouse or keyboard on a PC of another maker.
            Assert.Equal(Support.No, SupportRules.RogKey(Support.No, 2, 1));
            Assert.Equal(Support.Yes, SupportRules.TouchPad(true, false, Support.No));
            Assert.Equal(Support.Yes, SupportRules.TouchPad(false, true, Support.Yes));
            Assert.Equal(Support.No, SupportRules.TouchPad(false, true, Support.No));
            Assert.Equal(Support.No, SupportRules.TouchPad(false, false, Support.Yes));
        }

        [Theory]
        [InlineData(-1, true, -1)]
        [InlineData(0, true, 0)]
        [InlineData(1, false, 1)]
        [InlineData(2, true, 1)]
        [InlineData(2, false, 0)]
        public void OptimalBrightness_FollowsTheBattery(int choice, bool battery, int sent) { Assert.Equal(sent, ExtraRules.OptimalBrightness(choice, battery)); }

        [Theory]
        [InlineData("NVIDIA core clock offset 50 MHz", true)]
        [InlineData("CPU slow boost 80 W, NVIDIA memory clock offset 100 MHz", true)]
        [InlineData("NVIDIA core clock offset -50 MHz", false)]
        [InlineData("NVIDIA core clock offset 0 MHz", false)]
        [InlineData("NVIDIA core clock limit 2000 MHz", false)]
        [InlineData(null, false)]
        public void RaisedClock_IsFoundInTheValues(string values, bool raised) { Assert.Equal(raised, ExtraRules.GpuClockRaised(values)); }

        [Fact]
        public void OnlyRaisedClocks_ArePickedOut()
        {
            const string v = "CPU slow boost 80 W, NVIDIA core clock offset 50 MHz, NVIDIA memory clock offset -100 MHz, NVIDIA core clock limit 2000 MHz";
            Assert.Equal("NVIDIA core clock offset 50 MHz", ExtraRules.RaisedClocks(v));
            Assert.Equal("CPU slow boost 80 W, NVIDIA core clock limit 2000 MHz", ExtraRules.WithoutClocks(v));
            Assert.Equal("", ExtraRules.RaisedClocks(null));
            Assert.Equal("", ExtraRules.WithoutClocks(null));
        }

        [Fact]
        public void GpuCurve_IsFoundInTheValues()
        {
            Assert.True(ExtraRules.HasGpuCurve("power limits CPU slow boost 80 W; NVIDIA GPU curve up to 2400 MHz at 850 mV"));
            Assert.False(ExtraRules.HasGpuCurve("power limits NVIDIA core clock offset 50 MHz"));
            Assert.False(ExtraRules.HasGpuCurve(null));
        }

        [Theory]
        [InlineData("NV_Core", 50, false, true, true)]
        [InlineData("NV_Mem", 50, true, false, true)]
        [InlineData("NV_Core", 50, true, true, false)]
        [InlineData("NV_Core", -50, false, false, false)]
        [InlineData("NV_Limit", 2000, false, false, false)]
        [InlineData("C0", 20, false, false, false)]
        public void RaisedClock_NeedsTheBoxAndTheCrashGuard(string key, int mhz, bool ack, bool guard, bool held) { Assert.Equal(held, ExtraRules.ClockHeld(key, mhz, ack, guard)); }

        [Fact]
        public void PlanGone_OnlyWhenTheListWasRead()
        {
            const string plan = "381b4222-f694-41f0-9685-ff5bb260df2e";
            Assert.False(ExtraRules.PlanGone("Power Scheme GUID: 381B4222-F694-41F0-9685-FF5BB260DF2E  (Balanced) *", plan));
            Assert.True(ExtraRules.PlanGone("Power Scheme GUID: 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c  (High performance) *", plan));
            Assert.False(ExtraRules.PlanGone("", plan));
            Assert.False(ExtraRules.PlanGone(null, plan));
        }

        [Fact]
        public void GraphicsBlueScreen_WithARaisedClock_GetsNoFreePass()
        {
            var v = new CrashVerdict { Cause = CrashCause.Graphics, AtUtc = DateTime.UtcNow };
            Assert.True(CrashRules.FreePass(v, false, new CrashRecord[0]));
            Assert.False(CrashRules.FreePass(v, false, new CrashRecord[0], true));
        }

        [Theory]
        [InlineData(0, 1)]   // on battery
        [InlineData(1, 0)]   // weak charger
        [InlineData(2, -1)]  // everyday: left alone
        [InlineData(3, 3)]   // gaming
        [InlineData(4, 2)]   // heavy work
        public void KeyboardLight_FollowsTheColumnOfTheSituation(int situation, int level)
        {
            var s = new AppSettings { KbLevelBattery = 1, KbLevelWeakCharger = 0, KbLevelEveryday = -1, KbLevelGaming = 9, KbLevelHeavy = 2 };
            Assert.Equal(level, KeyboardLevels.For(s, situation));
        }

        [Theory]
        [InlineData(false, 0, 2, -1)] // Automation did not switch it off
        [InlineData(true, 2, 3, -1)]  // raised with the keys meanwhile
        [InlineData(true, 0, 2, 2)]   // back to the slider
        [InlineData(true, 0, 0, 3)]   // the slider is at off: never leave it dark
        public void KeyboardLight_ComesBackWhenAutomationStops(bool switchedOff, int last, int saved, int sent)
        {
            Assert.Equal(sent, KeyboardLevels.Back(switchedOff, last, saved));
        }

        [Fact]
        public void KeyboardLight_IsOffByDefaultAndStaysInRange()
        {
            var s = new AppSettings();
            Assert.False(s.KbLevelAuto);
            s.KbLevelBattery = -7; s.KbLevelHeavy = 8;
            s.Normalize();
            Assert.Equal(-1, s.KbLevelBattery);
            Assert.Equal(3, s.KbLevelHeavy);
            Assert.Equal("Don't change", KeyboardLevels.Name(-1));
            Assert.Equal("Full", KeyboardLevels.Name(3));
        }

        [Fact]
        public void Settings_AreOffByDefaultAndStayInRange()
        {
            var s = new AppSettings();
            Assert.Equal(-1, s.OptimalBrightness);
            Assert.False(s.GpuClockAck);
            Assert.False(s.ClamshellMode || s.EcoCloseGpuApps || s.EcoStopNvServices || s.AlwaysOnTop);
            Assert.Equal(0, s.BacklightOffPluggedSeconds + s.BacklightOffBatterySeconds);
            s.BacklightOffPluggedSeconds = -5; s.BacklightOffBatterySeconds = 99999; s.OptimalBrightness = 7;
            s.Normalize();
            Assert.Equal(0, s.BacklightOffPluggedSeconds);
            Assert.Equal(3600, s.BacklightOffBatterySeconds);
            Assert.Equal(2, s.OptimalBrightness);
        }
    }
}
