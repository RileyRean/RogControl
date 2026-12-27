using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace StandbyCore.Tests
{
    // Which programs count as demanding, and when their files may go (StandbyCore/BusyRules.cs).
    public class BusyRulesTests
    {
        const string Blender = @"C:\Program Files\Blender Foundation\Blender 4.2\blender.exe", Game = @"D:\Stuff\Game\game.exe";

        static BusyUse Use(string path, double cpu = 0, double gpu = 0) { return new BusyUse { Path = path, Cpu = cpu, Gpu = gpu }; }
        static TimeSpan S(double seconds) { return TimeSpan.FromSeconds(seconds); }

        // Readings every 10 seconds, from and to included.
        static void Run(BusyRules r, double from, double to, params BusyUse[] uses)
        {
            for (double t = from; t <= to; t += 10) r.Add(S(t), S(t == 0 ? 0 : 10), uses, p => false);
        }

        static List<string> Hot(BusyRules r, double at) { return r.Hot(S(at)).Select(p => p.Name).ToList(); }

        [Theory]
        [InlineData(25, 0, true)]
        [InlineData(24, 39, false)]
        [InlineData(0, 40, true)]
        public void AMinuteOfLoad_MakesAProgramDemanding(double cpu, double gpu, bool demanding)
        {
            var r = new BusyRules();
            Run(r, 0, 40, Use(Blender, cpu, gpu));
            Assert.Empty(Hot(r, 40));
            Run(r, 50, 60, Use(Blender, cpu, gpu));
            Assert.Equal(demanding ? new[] { "blender" } : new string[0], Hot(r, 60));
            Assert.Equal(demanding && gpu >= 40, r.Hot(S(60)).Any(p => p.ByGpu));
        }

        [Fact]
        public void AShortPeak_IsNotEnough_ButTheAverageCounts()
        {
            var r = new BusyRules();
            Run(r, 0, 100, Use(Blender, 5));
            Run(r, 110, 110, Use(Blender, 100));
            Assert.Empty(Hot(r, 110));
            Run(r, 120, 120, Use(Blender, 100));
            Assert.Single(Hot(r, 120));
        }

        [Fact]
        public void AllProcessesOfAProgramCountTogether_WhateverTheCaseOfThePath()
        {
            var r = new BusyRules();
            Run(r, 0, 60, Use(Blender, 13), Use(Blender.ToUpperInvariant(), 13), Use(Game, 13), Use(null, 100));
            Assert.Single(Hot(r, 60));
        }

        [Fact]
        public void RareReadings_WorkToo()
        {
            var r = new BusyRules();
            r.Add(S(0), S(0), new[] { Use(Blender) }, p => false);
            r.Add(S(60), S(60), new[] { Use(Blender, 30) }, p => false);
            Assert.Single(Hot(r, 60));
        }

        [Fact]
        public void NoLongerUnderLoad_ItStaysKnownWhileItRuns()
        {
            var r = new BusyRules();
            Run(r, 0, 60, Use(Blender, 90));
            Run(r, 70, 600, Use(Blender));
            Assert.Empty(Hot(r, 600));
            Assert.Single(r.Running());
            Assert.Empty(r.Closed(S(600), S(0)));
        }

        [Fact]
        public void AfterClosing_ItIsDueAfterTheWait_UntilItIsForgotten()
        {
            var r = new BusyRules();
            Run(r, 0, 60, Use(Blender, 90));
            Run(r, 70, 70);
            Assert.Empty(r.Running());
            Assert.Empty(Hot(r, 70));
            Assert.Empty(r.Closed(S(189), S(120)));
            Run(r, 80, 9000);
            Assert.Single(r.Closed(S(190), S(120)));
            r.Forget(p => p.Path == Game);
            Assert.Single(r.Closed(S(9000), S(120)));
            r.Forget(p => p.Path == Blender);
            Assert.Empty(r.Closed(S(9000), S(0)));
        }

        [Fact]
        public void StartedAgain_ItIsNoLongerClosed_AndTheWaitStartsAnew()
        {
            var r = new BusyRules();
            Run(r, 0, 60, Use(Blender, 90));
            Run(r, 70, 170);
            Run(r, 180, 180, Use(Blender));
            Assert.Empty(r.Closed(S(200), S(120)));
            // Forget is for closed ones only.
            r.Forget(p => true);
            Assert.Single(r.Running());
            Run(r, 190, 190);
            Assert.Empty(r.Closed(S(300), S(120)));
            Assert.Single(r.Closed(S(310), S(120)));
        }

        [Fact]
        public void WhileThePcSleeps_NoTimePasses()
        {
            var r = new BusyRules();
            Run(r, 0, 60, Use(Blender, 90), Use(Game, 90));
            Run(r, 70, 100, Use(Game, 90));
            // Eight hours later; what was used on average since then says nothing.
            const double wake = 100 + 8 * 3600;
            r.Add(S(wake), S(8 * 3600), new[] { Use(Game, 90), Use(@"D:\Stuff\b.exe", 90) }, p => false);
            Assert.Equal(new[] { "game" }, Hot(r, wake));
            Assert.Empty(r.Closed(S(wake), S(31)));
            Assert.Single(r.Closed(S(wake), S(30)));
            Assert.Single(r.Closed(S(wake + 90), S(120)));
            Assert.Single(r.Running());
        }

        [Fact]
        public void ACleanUpThatFailed_IsTriedAgainInAMinute_ThreeTimesInAll()
        {
            var r = new BusyRules();
            Run(r, 0, 60, Use(Blender, 90));
            Run(r, 70, 200);
            for (int at = 200; at < 320; at += 60)
            {
                Assert.Single(r.Closed(S(at), S(120)));
                r.Again(p => true, S(at), S(120));
                Assert.Empty(r.Closed(S(at + 59), S(120)));
            }
            Assert.Single(r.Closed(S(320), S(120)));
            r.Again(p => true, S(320), S(120));
            Assert.Empty(r.Closed(S(9000), S(0)));
        }

        [Fact]
        public void AProgramThatMayNotCount_IsDropped_AlsoLater()
        {
            var r = new BusyRules();
            for (int t = 0; t <= 60; t += 10) r.Add(S(t), S(t == 0 ? 0 : 10), new[] { Use(Blender, 90), Use(Game, 90) }, p => p == Game);
            Assert.Equal(new[] { "blender" }, Hot(r, 60));
            r.Add(S(70), S(10), new[] { Use(Blender, 90) }, p => p == Blender);
            Assert.Empty(r.Running());
        }

        [Theory]
        [InlineData(@"C:\Windows\explorer.exe", true)]
        [InlineData(@"C:\Program Files\Windows Defender\MsMpEng.exe", true)]
        [InlineData(@"C:\Program Files (x86)\EasyAntiCheat_EOS\EasyAntiCheat_EOS.exe", true)]
        [InlineData(@"c:\program files\some app\App.exe", true)]
        [InlineData(@"C:\Program Files\Some App2\a.exe", false)]
        [InlineData(null, true)]
        [InlineData(Blender, false)]
        [InlineData(Game, false)]
        public void WindowsAntiCheatsAndTheAppItself_NeverCount(string path, bool never)
        {
            Assert.Equal(never, BusyRules.Never(path, @"C:\Program Files\Some App\"));
        }

        static void Put(byte[] b, int at, long pid, uint next)
        {
            BitConverter.GetBytes(next).CopyTo(b, at);
            BitConverter.GetBytes(1000L + pid).CopyTo(b, at + 32);
            BitConverter.GetBytes(30L).CopyTo(b, at + 40);
            BitConverter.GetBytes(12L).CopyTo(b, at + 48);
            BitConverter.GetBytes(pid).CopyTo(b, at + 80);
        }

        [Fact]
        public void TheProcessList_IsReadEntryByEntry_AndNeverBeyondItsEnd()
        {
            var b = new byte[1000];
            Put(b, 0, 0, 256); Put(b, 256, 4, 320); Put(b, 576, 1234, 300); Put(b, 876, 5678, 0);
            var all = BusyRules.Processes(b, b.Length);
            Assert.Equal(new[] { 1234, 5678 }, all.Select(p => p.Pid));
            Assert.Equal(2234, all[0].Created);
            Assert.Equal(42, all[0].CpuTime);
            Assert.Single(BusyRules.Processes(b, 900));
            // A size that leads nowhere ends the list.
            BitConverter.GetBytes(uint.MaxValue).CopyTo(b, 576);
            Assert.Single(BusyRules.Processes(b, b.Length));
            BitConverter.GetBytes(8u).CopyTo(b, 576);
            Assert.Single(BusyRules.Processes(b, b.Length));
            Assert.Empty(BusyRules.Processes(null, 0));
            Assert.Empty(BusyRules.Processes(b, 2000));
        }

        [Theory]
        [InlineData("pid_1234_luid_0x00000000_0x0000C85A_phys_0_eng_0_engtype_3D", 1234)]
        [InlineData("pid_1234_luid_0x00000000_0x0000C85A_phys_0_eng_9_engtype_Compute_1", 1234)]
        [InlineData("pid_1234_luid_0x00000000_0x0000C85A_phys_0_eng_9_engtype_Cuda", 1234)]
        [InlineData("pid_1234_luid_0x00000000_0x0000C85A_phys_0_eng_9_engtype_Graphics_1", 1234)]
        [InlineData("pid_1234_luid_0x00000000_0x0000C85A_phys_0_eng_5_engtype_Copy", 0)]
        [InlineData("pid_1234_luid_0x00000000_0x0000C85A_phys_0_eng_3_engtype_VideoDecode", 0)]
        [InlineData("pid_1234_luid_0x00000000_0x0000C85A_phys_0_eng_3_engtype_VideoEncode", 0)]
        [InlineData("pid_1234_luid_0x00000000_0x0000C85A_phys_0_eng_3_engtype_", 0)]
        [InlineData("pid_x_luid_engtype_3D", 0)]
        [InlineData("_Total", 0)]
        [InlineData(null, 0)]
        public void OnlyEnginesThatDrawOrCompute_Count(string engine, int pid)
        {
            Assert.Equal(pid, BusyRules.EnginePid(engine));
        }

        [Theory]
        [InlineData(@"\Device\HarddiskVolume3\Tools\sub\a.exe", @"C:\Tools\sub\a.exe")]
        [InlineData(@"\Device\HarddiskVolume3\a.exe", @"C:\a.exe")]
        [InlineData(@"\Device\HarddiskVolume33\a.exe", null)]
        [InlineData(@"\Device\Mup\server\share\a.exe", null)]
        [InlineData(@"\SystemRoot\System32\smss.exe", null)]
        [InlineData("Registry", null)]
        [InlineData(null, null)]
        public void AWindowsPath_BecomesADrivePath(string nt, string path)
        {
            Assert.Equal(path, BusyRules.DrivePath(nt, v => v == @"\Device\HarddiskVolume3" ? "C:" : null));
        }
    }
}
