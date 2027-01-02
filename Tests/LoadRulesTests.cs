using System;
using System.Collections.Generic;
using System.Linq;
using RogControl.Services;
using StandbyCore;
using Xunit;

namespace RogControl.Tests
{
    // Which programs are games or heavy work by what they use (Services/LoadRules.cs).
    public class LoadRulesTests
    {
        const string P = @"D:\Stuff\Thing\thing.exe", Q = @"D:\Stuff\Other\other.exe";

        static TimeSpan S(double s) { return TimeSpan.FromSeconds(s); }
        static BusyUse Use(double cpu = 0, double draw = 0, double compute = 0, string path = P) { return new BusyUse { Path = path, Cpu = cpu, Draw = draw, Gpu = Math.Max(draw, compute) }; }

        sealed class Pc
        {
            public readonly LoadRules Rules = new LoadRules();
            public double At;
            bool _any;
            public void Run(double seconds, string front, params BusyUse[] uses) { Run(seconds, front, true, uses); }
            public void Run(double seconds, string front, bool gpuKnown, params BusyUse[] uses)
            {
                if (!_any) { _any = true; Read(0, front, gpuKnown, uses); }
                for (double t = 0; t < seconds; t += 10) { At += 10; Read(10, front, gpuKnown, uses); }
            }
            public void Read(double span, string front, bool gpuKnown, params BusyUse[] uses)
            {
                Rules.Add(new BusyReading { At = S(At), Span = S(span), GpuKnown = gpuKnown, Uses = uses }, front, 40, 25);
            }
        }

        [Theory]
        [InlineData(0, 40, 0, true, true, LoadKind.Gpu)]
        [InlineData(0, 39, 0, true, false, LoadKind.None)]
        // A strategy game: mostly processor.
        [InlineData(25, 5, 0, true, true, LoadKind.Cpu)]
        // A compiler or another program whose window hardly draws.
        [InlineData(25, 1, 0, true, false, LoadKind.Cpu)]
        [InlineData(24, 30, 0, true, false, LoadKind.None)]
        // Computing on the GPU: a render, AI.
        [InlineData(0, 1, 90, true, false, LoadKind.Gpu)]
        // Drawing hard in the background.
        [InlineData(0, 80, 0, false, false, LoadKind.Gpu)]
        public void AMinuteOfLoad_TellsAGameFromWork(double cpu, double draw, double compute, bool front, bool game, LoadKind kind)
        {
            var pc = new Pc();
            pc.Run(40, front ? P : Q, Use(cpu, draw, compute));
            Assert.False(pc.Rules.Game(P));
            Assert.Equal(LoadKind.None, pc.Rules.Work(P));
            pc.Run(20, front ? P : Q, Use(cpu, draw, compute));
            Assert.Equal(game, pc.Rules.Game(P));
            Assert.Equal(kind, pc.Rules.Work(P));
        }

        [Fact]
        public void AShortPeak_DoesNotCount_EvenWithAHighAverage()
        {
            var pc = new Pc();
            pc.Run(30, P, Use(100, 100));
            pc.Run(30, P, Use(0, 0));
            Assert.False(pc.Rules.Game(P));
            Assert.Equal(LoadKind.None, pc.Rules.Work(P));
        }

        [Fact]
        public void TheProcessesOfOneProgram_CountTogether()
        {
            var pc = new Pc();
            pc.Run(60, null, Use(13), Use(13));
            Assert.Equal(LoadKind.Cpu, pc.Rules.Work(P));
        }

        [Fact]
        public void Work_EndsAMinuteAfterItsLastLoad()
        {
            var pc = new Pc();
            pc.Run(60, null, Use(50));
            // The window still holds enough load for 10 seconds.
            pc.Run(70, null, Use());
            Assert.Equal(LoadKind.Cpu, pc.Rules.Work(P));
            pc.Run(10, null, Use());
            Assert.Equal(LoadKind.None, pc.Rules.Work(P));
        }

        [Fact]
        public void KnownWork_CountsAfterTwoReadings_NotByBeingOpen()
        {
            var pc = new Pc();
            pc.Run(300, null, Use());
            Assert.Equal(LoadKind.None, pc.Rules.Work(P, true));
            pc.Run(10, null, Use(50));
            Assert.Equal(LoadKind.None, pc.Rules.Work(P, true));
            pc.Run(10, null, Use(50));
            Assert.Equal(LoadKind.Cpu, pc.Rules.Work(P, true));
            Assert.Equal(LoadKind.None, pc.Rules.Work(P));
            pc.Run(60, null, Use());
            Assert.Equal(LoadKind.Cpu, pc.Rules.Work(P, true));
            pc.Run(10, null, Use());
            Assert.Equal(LoadKind.None, pc.Rules.Work(P, true));
        }

        [Fact]
        public void KnownWork_StartsAgainAfterSleep()
        {
            var pc = new Pc();
            pc.Run(20, null, Use(50));
            pc.At += 3600;
            pc.Read(3600, null, true, Use(50));
            Assert.Equal(LoadKind.None, pc.Rules.Work(P, true));
        }

        [Theory]
        [InlineData(@"C:\Users\a\AppData\Local\Temp\is-1\thing.exe", false)]
        [InlineData(@"D:\tmp\thing.exe", false)]
        [InlineData(@"C:\Tools\Template\temp.exe", true)]
        public void ProgramsInTemporaryFolders_AreNotRemembered(string path, bool lasts) { Assert.Equal(lasts, LoadRules.Lasts(path)); }

        [Fact]
        public void AProgramIsAGameOrWork_AndEachKindHasItsOwnLimit()
        {
            var list = new List<FoundGame>();
            FoundGames.Put(list, new FoundGame { Name = "game", Path = Q });
            for (int i = 0; i <= FoundGames.Most; i++) FoundGames.Put(list, new FoundGame { Name = "w" + i, Path = @"C:\w\" + i + ".exe", Work = true });
            Assert.Equal(FoundGames.Most, list.Count(g => g.Work));
            Assert.DoesNotContain(list, g => g.Name == "w0");
            Assert.Contains(list, g => g.Name == "game");
            FoundGames.Put(list, new FoundGame { Name = "w5", Path = @"C:\w\5.exe" });
            Assert.False(Assert.Single(list, g => g.Name == "w5").Work);
        }

        [Fact]
        public void AClosedProgram_IsForgottenAtOnce()
        {
            var pc = new Pc();
            pc.Run(60, null, Use(50));
            pc.Run(10, null, Use(path: Q));
            Assert.Equal(LoadKind.None, pc.Rules.Work(P));
        }

        [Fact]
        public void AfterSleep_TheMinuteStartsAgain()
        {
            var pc = new Pc();
            pc.Run(50, P, Use(50, 90));
            pc.At += 3600;
            pc.Read(3600, P, true, Use(50, 90));
            Assert.False(pc.Rules.Game(P));
            Assert.Equal(LoadKind.None, pc.Rules.Work(P));
            pc.Run(40, P, Use(50, 90));
            Assert.False(pc.Rules.Game(P));
            pc.Run(10, P, Use(50, 90));
            Assert.True(pc.Rules.Game(P));
        }

        [Fact]
        public void AServiceInAGameFolder_StopsCounting_ButAMinimisedGameDoesNot()
        {
            var pc = new Pc();
            pc.Run(110, null, Use());
            Assert.False(pc.Rules.NeverDrew(P));
            pc.Run(10, null, Use());
            Assert.True(pc.Rules.NeverDrew(P));
            pc.Run(10, null, Use(draw: 1));
            pc.Run(600, null, Use());
            Assert.False(pc.Rules.NeverDrew(P));
        }

        [Fact]
        public void WithoutGpuNumbers_NothingIsSaidToNeverDraw()
        {
            var pc = new Pc();
            pc.Run(600, null, false, Use());
            Assert.False(pc.Rules.NeverDrew(P));
            Assert.False(pc.Rules.NeverDrew(Q));
        }

        [Theory]
        [InlineData(LoadKind.Cpu, false, true, true, true)]
        // Riley, 2026-12-24: installers must not cause Turbo.
        [InlineData(LoadKind.Cpu, true, true, true, false)]
        [InlineData(LoadKind.Cpu, false, false, true, false)]
        [InlineData(LoadKind.Gpu, true, false, true, true)]
        [InlineData(LoadKind.Gpu, false, true, false, false)]
        [InlineData(LoadKind.None, false, true, true, false)]
        public void WhenWorkMeansTurbo(LoadKind kind, bool installing, bool cpuTurbo, bool gpuTurbo, bool counts)
        {
            Assert.Equal(counts, LoadRules.Counts(kind, installing, cpuTurbo, gpuTurbo));
        }

        [Theory]
        [InlineData(@"E:\SteamLibrary\steamapps\common\Stellaris\stellaris.exe", true)]
        [InlineData(@"C:\Battlestate Games\EFT\EscapeFromTarkov.exe", true)]
        [InlineData(@"D:\Escape from Tarkov\EscapeFromTarkov.exe", true)]
        [InlineData(@"C:\Program Files (x86)\Diablo IV\Diablo IV.exe", true)]
        [InlineData(@"C:\Program Files\Epic Games\RocketLeague\Binaries\Win64\RocketLeague.exe", true)]
        // The Unreal Engine lies next to Epic's games.
        [InlineData(@"C:\Program Files\Epic Games\UE_5.4\Engine\Binaries\Win64\UnrealEditor.exe", false)]
        [InlineData(@"D:\epic games\ue_4.27\Engine\Binaries\Win64\UE4Editor.exe", false)]
        [InlineData(@"D:\Epic Games\Thing\UE_Game\thing.exe", true)]
        [InlineData(@"C:\Tools\Overwatch.exe", false)]
        [InlineData(@"D:\Stuff\Thing\thing.exe", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void GameFolders(string path, bool game) { Assert.Equal(game, LoadRules.InGameFolder(path)); }

        [Theory]
        [InlineData("BsgLauncher", true)]
        [InlineData("EpicGamesLauncher", true)]
        [InlineData("UnityCrashHandler64", true)]
        [InlineData("RiotClientServices", true)]
        [InlineData("wallpaper64", true)]
        [InlineData("CrashBandicootNSaneTrilogy", false)]
        [InlineData("EscapeFromTarkov", false)]
        [InlineData("SpaceEngineers", false)]
        [InlineData("LeagueOfLegends", false)]
        public void LaunchersInGameFolders(string name, bool launcher) { Assert.Equal(launcher, LoadRules.Launcher(name)); }

        [Theory]
        [InlineData("factorio", @"D:\Hry\Factorio\bin\x64\factorio.exe", true, true)]
        [InlineData("chrome", @"C:\Program Files\Google\Chrome\Application\chrome.exe", false, false)]
        [InlineData("blender", @"C:\Tools\blender.exe", false, true)]
        [InlineData("rustc", @"C:\Users\a\.cargo\bin\rustc.exe", false, true)]
        [InlineData("7zFM", @"C:\Program Files\7-Zip\7zFM.exe", false, false)]
        [InlineData("SearchIndexer", @"C:\Windows\System32\SearchIndexer.exe", false, false)]
        [InlineData("MsMpEng", @"C:\ProgramData\Microsoft\Windows Defender\Platform\4.18\MsMpEng.exe", false, false)]
        [InlineData("BEService", @"C:\Program Files (x86)\Common Files\BattlEye\BEService.exe", false, false)]
        public void NamesThatNeverCount(string name, string path, bool game, bool work)
        {
            Assert.Equal(game, LoadRules.MayBeGame(name, path));
            Assert.Equal(work, LoadRules.MayBeWork(name, path));
        }

        [Theory]
        [InlineData("pid_12_luid_0x0_0x1_phys_0_eng_0_engtype_3D", true)]
        [InlineData("pid_12_luid_0x0_0x1_phys_0_eng_0_engtype_Graphics_1", true)]
        [InlineData("pid_12_luid_0x0_0x1_phys_0_eng_5_engtype_Compute_0", false)]
        [InlineData("pid_12_luid_0x0_0x1_phys_0_eng_5_engtype_VideoDecode", false)]
        [InlineData(null, false)]
        public void EnginesThatDraw(string engine, bool draws) { Assert.Equal(draws, BusyRules.EngineDraws(engine)); }

        // An unknown program must not lift Silent's limits, wake the NVIDIA GPU on battery or blink the screen.
        [Fact]
        public void TheEngine_KeepsWhatItOnlyNoticedApart()
        {
            const string f = "Services/Engine.cs";
            string s = ProductSourceGuardTests.Source(f);
            Assert.Contains("bool busyApp = gaming || (Heavy != null && !HeavyOnlyByLoad);", s);
            Assert.Contains("Heavy != null && !HeavyOnlyByLoad ? \"heavy work: \" + Heavy", s);
            Assert.Contains("Display.Tick(s, onBat, lowRate, ChargerNow.LowReason, gaming && !Games.OnlyNewGames, Game, dry);", s);
        }

        [Fact]
        public void LoadAlone_IsNoHeavyWorkInSilentPickedByHand()
        {
            string s = ProductSourceGuardTests.Source("Views/NowText.cs");
            Assert.Contains("bool heavy = e.Heavy != null && !(e.HeavyOnlyByLoad && e.Mode == UserMode.ForceSaver);", s);
            Assert.Contains("if (heavy || (e.Mode == UserMode.Auto", s);
        }

        // With noticing games by their load switched off, a remembered game must not be saved again as heavy work.
        [Fact]
        public void ARememberedGame_StaysAGameWhileGamesAreNotNoticed()
        {
            Assert.Contains("!FoundGames.Has(w.Key, true) && (gameByLoad || !FoundGames.Has(w.Key))", ProductSourceGuardTests.Source("Services/GameDetector.cs"));
        }

        // An automatic update restarts RogControl, which would lose the measurement.
        [Fact]
        public void AnAutomaticUpdate_WaitsForEveryMeasurement()
        {
            string s = ProductSourceGuardTests.Source("Services/UpdateService.cs");
            foreach (var t in new[] { "CoreTuner", "GpuTest", "IdleSaving" }) Assert.Contains("if (" + t + ".Active) return \"", s);
        }

        [Fact]
        public void AStoreGame_IsTheSameAfterAnUpdate()
        {
            Assert.True(FoundGames.Same(@"C:\Program Files\WindowsApps\Pub.Game_1.0.0.0_x64__abc\game.exe", @"C:\Program Files\WindowsApps\Pub.Game_1.2.0.0_x64__abc\Game.exe"));
            Assert.False(FoundGames.Same(@"C:\Program Files\WindowsApps\Pub.Game_1.0.0.0_x64__abc\game.exe", @"C:\Program Files\WindowsApps\Pub.Other_1.0.0.0_x64__abc\game.exe"));
        }

        [Fact]
        public void ADamagedListOfFoundGames_KeepsWhatIsUsable()
        {
            var g = FoundGames.Read("[null,{\"Name\":\"\",\"Path\":\"x\"},{\"Name\":\"a\",\"Path\":\"C:\\\\a\\\\a.exe\"}]");
            Assert.Equal("a", Assert.Single(g).Name);
        }
    }
}
