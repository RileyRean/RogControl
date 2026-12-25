using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // The memory map's reading of Windows' page descriptions and file list (Services/MemoryMapRules.cs), on made-up data.
    public class MemoryMapRulesTests
    {
        const ulong Elden = 0xFFFFA00012345670, Dll = 0xFFFFA000AAAA0010;

        static byte[] Pages(params (int use, int list, ulong process, ulong key)[] pages)
        {
            var m = new MemoryStream();
            var w = new BinaryWriter(m);
            foreach (var p in pages) { w.Write((ulong)(uint)p.use | (ulong)(uint)p.list << 4 | p.process << 9 | 5UL << 57); w.Write(1UL); w.Write(p.key); }
            return m.ToArray();
        }

        static byte[] Entry(int type, Action<BinaryWriter> body)
        {
            var m = new MemoryStream();
            var w = new BinaryWriter(m);
            w.Write(new byte[16]);
            body(w);
            while (m.Length % 8 != 0) w.Write((byte)0);
            var b = m.ToArray();
            BitConverter.GetBytes((uint)type | (uint)b.Length << 3).CopyTo(b, 0);
            return b;
        }

        static byte[] Volume(ulong key, uint serial, string path, bool wide = true)
        {
            return Entry(2, w =>
            {
                w.Write(0L);
                if (wide) w.Write(key); else w.Write((uint)key);
                w.Write(serial);
                w.Write(new byte[wide ? 20 : 24]);
                w.Write(Encoding.Unicode.GetBytes(path + "\0"));
            });
        }

        static byte[] FileEntry(ulong key, ulong volume, string name)
        {
            return Entry(0, w => { w.Write(key); w.Write(volume); w.Write(0u); w.Write(0u); w.Write((ushort)0); w.Write((ushort)name.Length); w.Write(Encoding.Unicode.GetBytes(name + "\0")); });
        }

        static byte[] List(ushort version, params byte[][] entries)
        {
            var b = new byte[0x28 + entries.Sum(e => e.Length)];
            BitConverter.GetBytes(version).CopyTo(b, 2);
            BitConverter.GetBytes((uint)b.Length).CopyTo(b, 8);
            int at = 0x28;
            foreach (var e in entries) { e.CopyTo(b, at); at += e.Length; }
            return b;
        }

        static string Drive(string path, uint serial) { return path == @"\Device\HarddiskVolume3" ? "C:" : serial == 77 ? "D:" : null; }

        [Fact]
        public void OnlyStandbyPagesCount_AndTheyAreSortedByUse()
        {
            var c = new MapCount();
            var data = Pages((1, 2, 0, Elden | 1), (1, 2, 0, Elden), (1, 6, 0, Elden), (0, 2, 4321, 0x7FF0), (0, 6, 4321, 0), (2, 2, 0, 0), (8, 2, 0, 0), (3, 2, 0, 0), (0, 1, 0, 0));
            MemoryMapRules.Add(c, data, 0, data.Length / MemoryMapRules.PageBytes, 4096);
            Assert.Equal(6 * 4096, c.Total);
            // The flag for program code is not part of the key.
            Assert.Equal(2 * 4096, Assert.Single(c.Files).Value);
            Assert.Equal(Elden, c.Files.Keys.Single());
            Assert.Equal(4096, c.Programs[4321]);
            Assert.Equal(new long[] { 4096, 4096, 4096 }, new[] { c.Shared, c.FileSystem, c.System });
        }

        [Theory]
        [InlineData(13, true)]
        [InlineData(12, false)]
        public void Names_GetTheirDriveLetter(int version, bool wide)
        {
            ulong v1 = wide ? 0xFFFFB00000000100 : 0x100, v2 = 0x200;
            var list = List((ushort)version, FileEntry(Elden, v1, @"\Games\a.pak"), Volume(v1, 1, @"\Device\HarddiskVolume3", wide), Volume(v2, 77, @"\VOLUME{x}", wide), FileEntry(Dll, v2, @"\b.dll"), FileEntry(0x5550, v2, @"\not wanted"));
            var n = MemoryMapRules.Names(list, list.Length, new HashSet<ulong> { Elden, Dll }, Drive);
            Assert.Equal(2, n.Count);
            Assert.Equal(@"C:\Games\a.pak", n[Elden]);
            Assert.Equal(@"D:\b.dll", n[Dll]);
        }

        [Fact]
        public void DamagedLists_EndTheReading()
        {
            var good = List(13, FileEntry(Elden, 1, @"\a"), FileEntry(Dll, 1, @"\b"));
            var want = new HashSet<ulong> { Elden, Dll };
            Assert.Empty(MemoryMapRules.Names(new byte[10], 10, want, Drive));
            Assert.Empty(MemoryMapRules.Names(good, 0x28, want, Drive));
            // Cut off anywhere, or with any byte of the first entry's head changed: no exception and no endless loop.
            for (int n = 0; n <= good.Length; n++) MemoryMapRules.Names(good, n, want, Drive);
            for (int i = 0; i < 4; i++)
                for (int v = 0; v < 256; v++)
                {
                    var bad = (byte[])good.Clone();
                    bad[0x28 + i] = (byte)v;
                    MemoryMapRules.Names(bad, bad.Length, want, Drive);
                }
        }

        [Theory]
        [InlineData(@"D:\SteamLibrary\steamapps\common\ELDEN RING\Game\Data0.bdt", "ELDEN RING")]
        [InlineData(@"C:\XboxGames\Forza\Content\a.bin", "Forza")]
        [InlineData(@"E:\My games\Doom\base\a.pk3", "Doom")]
        [InlineData(@"C:\Program Files\Epic Games\Fortnite\x.pak", "Fortnite")]
        [InlineData(@"C:\Windows\System32\ntdll.dll", "Windows")]
        [InlineData(@"C:\$Mft", "Windows")]
        [InlineData(@"C:\Program Files (x86)\Steam\steam.exe", "Steam")]
        [InlineData(@"C:\Program Files\WindowsApps\Microsoft.Paint_11.2_x64__8we\a.dll", "Microsoft.Paint")]
        [InlineData(@"C:\ProgramData\RogControl\log.txt", "RogControl")]
        [InlineData(@"C:\Users\me\AppData\Local\Google\Chrome\a", "Google")]
        [InlineData(@"C:\Users\me\AppData\Local\Programs\Code\a.dll", "Code")]
        [InlineData(@"C:\Users\me\Downloads\film.mkv", @"C:\Users\me\Downloads")]
        [InlineData(@"C:\Users\me\ntuser.dat", @"C:\Users\me")]
        [InlineData(@"D:\Films\a.mkv", @"D:\Films")]
        [InlineData(@"D:\a.iso", @"D:\")]
        [InlineData("", "")]
        public void Owner_IsTheGameProgramOrFolder(string path, string owner)
        {
            Assert.Equal(owner, MemoryMapRules.Owner(path, new[] { @"E:\My games", "", null }));
        }

        [Fact]
        public void Groups_AreSortedAndAddUp()
        {
            var c = new MapCount { Shared = 10, FileSystem = 20, Total = 0 };
            c.Files[1] = 500; c.Files[2] = 100; c.Files[3] = 50; c.Files[4] = 7;
            c.Programs[9] = 300; c.Programs[8] = 40;
            var names = new Dictionary<ulong, string> { { 1, @"C:\XboxGames\A\a.pak" }, { 2, @"C:\XboxGames\a\b.pak" }, { 3, @"C:\XboxGames\A\B.pak" } };
            var g = MemoryMapRules.Groups(c, names, k => k == 9 ? "chrome" : null, null, 1);
            Assert.Equal(new[] { MapKind.Files, MapKind.Program, MapKind.Program, MapKind.FileSystem, MapKind.Shared, MapKind.Unknown }, g.Select(x => x.Kind));
            Assert.Equal(650, g[0].Bytes);
            Assert.Equal(500, Assert.Single(g[0].Files).Bytes);
            Assert.Equal(new[] { "chrome", "" }, new[] { g[1].Name, g[2].Name });
            Assert.Equal(1027, g.Sum(x => x.Bytes));
        }
    }
}
