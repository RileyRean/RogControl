using System.Collections.Generic;
using System.Linq;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // What may leave standby memory while a game runs (Services/StandbyFiles.cs): never anything the game could want.
    public class StandbyFilesTests
    {
        const string Tarkov = @"C:\Battlestate Games\Escape from Tarkov\EscapeFromTarkov.exe";
        const string TarkovSteam = @"D:\SteamLibrary\steamapps\common\Escape from Tarkov\EscapeFromTarkov.exe";
        const string Engineers = @"C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers\Bin64\SpaceEngineers.exe";
        static readonly string[] Folders = { @"C:\Program Files\Epic Games", @"C:\GOG Games", @"C:\XboxGames", @"E:\My library", "", null };

        static bool Goes(string game, string path)
        {
            return StandbyFiles.Pick(new[] { new MapFile { Path = path, Bytes = 100 << 20 } }, new[] { game }, Folders).Count == 1;
        }

        [Theory]
        [InlineData(Tarkov, @"C:\Battlestate Games\")]
        [InlineData(TarkovSteam, @"D:\SteamLibrary\steamapps\common\Escape from Tarkov\")]
        [InlineData(Engineers, @"C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers\")]
        [InlineData(@"C:\XboxGames\Forza\Content\forza.exe", @"C:\XboxGames\Forza\")]
        [InlineData(@"E:\My library\Doom\base\doom.exe", @"E:\My library\Doom\")]
        [InlineData(@"C:\Program Files\Some Game\bin\g.exe", @"C:\Program Files\Some Game\")]
        [InlineData(@"C:\Users\me\Desktop\Game\bin\g.exe", @"C:\Users\me\Desktop\")]
        [InlineData(@"D:\Games\A\bin\a.exe", @"D:\Games\")]
        [InlineData(@"D:\a.exe", @"D:\")]
        [InlineData(@"\Device\HarddiskVolume3\a\a.exe", null)]
        [InlineData("", null)]
        public void Root_IsTheGamesFolder_OrAWiderOne(string exe, string root)
        {
            Assert.Equal(root, StandbyFiles.Root(exe, Folders));
        }

        [Theory]
        [InlineData(@"C:\Battlestate Games\Escape from Tarkov\EscapeFromTarkov_Data\StreamingAssets\Windows\a.bundle")]
        [InlineData(@"D:\SteamLibrary\steamapps\common\Escape from Tarkov\EscapeFromTarkov_Data\sharedassets1.assets")]
        [InlineData(@"C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers\Content\Textures\a.dds")]
        [InlineData(@"D:\SteamLibrary\steamapps\common\SpaceEngineers\Content\a.dds")]
        [InlineData(@"C:\Program Files (x86)\Steam\steamapps\workshop\content\244850\1\a.sbm")]
        [InlineData(@"C:\Program Files (x86)\Steam\steamapps\shadercache\244850\a.bin")]
        [InlineData(@"C:\Users\me\AppData\Roaming\SpaceEngineers\Saves\1\a.vx2")]
        [InlineData(@"C:\Users\me\AppData\LocalLow\NVIDIA\PerDriverVersion\DXCache\a.nvph")]
        [InlineData(@"C:\Users\me\AppData\Local\Temp\Battlestate Games\EscapeFromTarkov\a")]
        [InlineData(@"C:\Users\me\Documents\Escape from Tarkov\a.log")]
        [InlineData(@"D:\Documents\My Games\a.sav")]
        [InlineData(@"C:\Program Files (x86)\Common Files\BattlEye\BEService.dat")]
        [InlineData(@"C:\Program Files\NVIDIA Corporation\a.bin")]
        [InlineData(@"C:\Program Files\WindowsApps\Some.Game_1.0_x64__8we\a.pak")]
        [InlineData(@"C:\ProgramData\a\a.bin")]
        [InlineData(@"C:\Windows\Fonts\a.ttc")]
        [InlineData(@"C:\$Mft")]
        [InlineData(@"C:\pagefile.sys")]
        [InlineData(@"C:\Users\me\ntuser.dat")]
        [InlineData(@"\Device\HarddiskVolume9\Films\a.mkv")]
        [InlineData("")]
        public void WhatTheGameCouldWant_Stays(string path)
        {
            // The game's own folder counts for that game only, the shared places for every game.
            var games = path.Contains(@"\SpaceEngineers\Content") ? new[] { Engineers } : path.Contains(@"\EscapeFromTarkov_Data\") ? new[] { path[0] == 'C' ? Tarkov : TarkovSteam } : new[] { Tarkov, TarkovSteam, Engineers };
            foreach (var g in games) Assert.False(Goes(g, path));
        }

        [Theory]
        [InlineData(@"D:\SteamLibrary\steamapps\common\ELDEN RING\Game\Data0.bdt")]
        [InlineData(@"C:\XboxGames\Forza\Content\a.pak")]
        [InlineData(@"C:\Program Files\Epic Games\Fortnite\a.pak")]
        [InlineData(@"E:\My library\Doom\base\a.pk3")]
        [InlineData(@"C:\Program Files\Adobe\Photoshop\a.dat")]
        [InlineData(@"C:\Users\me\Downloads\film.mkv")]
        [InlineData(@"D:\Films\a.mkv")]
        public void FilesOfOtherThings_MayGo(string path)
        {
            Assert.True(Goes(Tarkov, path));
            Assert.True(Goes(TarkovSteam, path));
            Assert.True(Goes(Engineers, path));
        }

        [Fact]
        public void AnyGameWithoutAKnownFolder_KeepsEverything()
        {
            var files = new[] { new MapFile { Path = @"D:\Films\a.mkv", Bytes = 1 << 30 } };
            Assert.Single(StandbyFiles.Pick(files, new[] { Tarkov, Engineers }, Folders));
            Assert.Empty(StandbyFiles.Pick(files, new[] { Tarkov, "" }, Folders));
            Assert.Empty(StandbyFiles.Pick(files, new string[0], Folders));
            Assert.Empty(StandbyFiles.Pick(files, null, null));
        }

        [Fact]
        public void SmallFilesAndProgramCode_AreLeftAlone_AndTheBiggestComeFirst()
        {
            var files = new List<MapFile>
            {
                new MapFile { Path = @"D:\Films\small.mkv", Bytes = StandbyFiles.LeastBytes - 1 }, new MapFile { Path = @"D:\Films\a.mkv", Bytes = StandbyFiles.LeastBytes },
                new MapFile { Path = @"D:\Films\b.mkv", Bytes = 1 << 30 }, new MapFile { Path = @"D:\Tools\c.DLL", Bytes = 1 << 30 }
            };
            Assert.Equal(new[] { @"D:\Films\b.mkv", @"D:\Films\a.mkv" }, StandbyFiles.Pick(files, new[] { Tarkov }, Folders).Select(f => f.Path));
        }

        [Theory]
        [InlineData(@"D:\SteamLibrary\steamapps\common\DayZ\BattlEye\BEClient_x64.bin")]
        [InlineData(@"D:\SteamLibrary\steamapps\common\Escape from Tarkov\BEService_x64.bin")]
        [InlineData(@"C:\Program Files (x86)\EasyAntiCheat_EOS\a.bin")]
        [InlineData(@"C:\XboxGames\Halo\Content\Easy Anti-Cheat\a.bin")]
        [InlineData(@"C:\Program Files\EA\AC\a.bin")]
        [InlineData(@"C:\Program Files\Riot Vanguard\a.bin")]
        [InlineData(@"C:\Program Files\FACEIT AC\a.bin")]
        [InlineData(@"D:\Games2\X\GameGuard\a.des")]
        public void AntiCheats_AreLeftAlone_DuringAndAfterAGame(string path)
        {
            foreach (var g in new[] { Tarkov, TarkovSteam, Engineers }) Assert.False(Goes(g, path));
            var file = new[] { new MapFile { Path = path, Bytes = 1 << 30 } };
            Assert.Empty(StandbyFiles.OfGames(file, new[] { path.Substring(0, 3) + path.Split('\\')[1] + "\\" }));
        }

        [Fact]
        public void AfterAGame_OnlyThatGamesFilesGo()
        {
            var roots = new[] { StandbyFiles.Root(TarkovSteam, Folders), StandbyFiles.Root(@"C:\Windows\System32\game.exe", Folders) };
            var files = new[]
            {
                new MapFile { Path = @"D:\SteamLibrary\steamapps\common\Escape from Tarkov\small.bundle", Bytes = 1 << 20 }, new MapFile { Path = @"d:\steamlibrary\steamapps\common\escape from tarkov\a.bundle", Bytes = 1 << 30 },
                new MapFile { Path = @"D:\SteamLibrary\steamapps\common\Escape from Tarkov\tiny.txt", Bytes = 1000 }, new MapFile { Path = @"D:\SteamLibrary\steamapps\common\ELDEN RING\a.bdt", Bytes = 1 << 30 },
                new MapFile { Path = @"C:\Windows\a.bin", Bytes = 1 << 30 }
            };
            Assert.Equal(new long[] { 1 << 30, 1 << 20 }, StandbyFiles.OfGames(files, roots).Select(f => f.Bytes));
            Assert.Equal("Escape from Tarkov", StandbyFiles.NameOf(roots[0]));
            Assert.Empty(StandbyFiles.OfGames(files, new string[0]));
        }

        [Fact]
        public void Files_WithSeveralKeysAreAddedUp()
        {
            var c = new MapCount();
            c.Files[1] = 10; c.Files[2] = 30; c.Files[3] = 5; c.Files[4] = 99;
            var f = MemoryMapRules.Files(c, new Dictionary<ulong, string> { { 1, @"C:\a" }, { 2, @"C:\b" }, { 3, @"c:\A" } });
            Assert.Equal(new long[] { 30, 15 }, f.Select(x => x.Bytes));
        }
    }
}
