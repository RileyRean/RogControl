using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // The raised power limit of an RTX 50 laptop GPU (Services/GpuPowerRules.cs). The images are made up here, after the
    // synthetic ones in the tests of NVIDIA VBIOS Vix Editor and Druta (both GPL-3.0-or-later); no real BIOS is in the repo.
    public class GpuPowerRulesTests
    {
        const int Efi = 0x1000, Meta = 0x1200, MetaHeader = Meta + 0x1800, Directory = Meta + 0x500, Data = 0x3200, Power = 0x3800, ProfilesAt = 0x4400, Captured = 0x5200;
        const int Bit = 0x100, TokenP = 0x200, TokenI = 0x360, Row2 = Power + 0x38 + 2 * 0x66, Entries = Directory + 16;
        const uint Version = 0x98035C00;
        const byte Oem = 0x72;

        static void U16(byte[] b, int at, int v) { b[at] = (byte)v; b[at + 1] = (byte)(v >> 8); }
        static void U32(byte[] b, int at, uint v) { U16(b, at, (int)(v & 0xFFFF)); U16(b, at + 2, (int)(v >> 16)); }

        static void Part(byte[] b, int start, int header, string magic, int vendor, int device, int size, int type, bool last)
        {
            U16(b, start, magic == "PCIR" ? 0xAA55 : 0x4E56);
            U16(b, start + 24, header);
            int h = start + header;
            for (int i = 0; i < 4; i++) b[h + i] = (byte)magic[i];
            U16(b, h + 4, vendor);
            U16(b, h + 6, device);
            U16(b, h + 10, 24);
            U16(b, h + 16, size / 512);
            b[h + 20] = (byte)type;
            b[h + 21] = (byte)(last ? 0x80 : 0);
        }

        // Header sum, object hash and directory hash, as the BIOS maker would set them.
        static byte[] Seal(byte[] b)
        {
            b[Bit + 11] = 0;
            b[Bit + 11] = (byte)-b.Skip(Bit).Take(12).Sum(x => x);
            int count = BitConverter.ToInt32(b, Directory + 8), from = Entries + 60 * count;
            for (int i = 0; i < count; i++)
            {
                int at = from + BitConverter.ToInt32(b, Entries + 60 * i + 4), size = BitConverter.ToInt32(b, Entries + 60 * i + 8);
                if (at > 0 && size > 0 && at + (long)size <= b.Length) SHA384.HashData(b.AsSpan(at, size)).CopyTo(b, Entries + 60 * i + 12);
            }
            SHA384.HashData(b.AsSpan(Directory, from - Directory)).CopyTo(b, Meta + 0x209);
            return b;
        }

        // An RTX 50 laptop image as the driver returns it: from the first byte of the BIOS, the last part cut off.
        static byte[] Rom(Action<byte[]> change = null, uint min = 5000, uint def = 95000, uint bas = 150000, uint max = 175000, int header = 0x38, bool seal = true)
        {
            var b = new byte[Captured];
            Part(b, 0, 0x80, "PCIR", 0x10DE, 0x2C18, 0x1000, 0, false);
            Part(b, Efi, 0x20, "PCIR", 0, 0, 0x200, 3, true);
            Part(b, Meta, 0x1800, "PCIR", 0x10DE, 0x2C00, 0x2000, 0xE0, false);
            Part(b, Data, 0x20, "NPDS", 0x10DE, 0x2C00, 0x8000, 0xE0, true);

            new byte[] { 0xFF, 0xB8, (byte)'B', (byte)'I', (byte)'T', 0, 0, 1, 12, 6, 2 }.CopyTo(b, Bit);
            b[Bit + 12] = (byte)'P'; b[Bit + 13] = 2; U16(b, Bit + 14, 0x138); U16(b, Bit + 16, TokenP);
            b[Bit + 18] = (byte)'i'; b[Bit + 19] = 2; U16(b, Bit + 20, 5); U16(b, Bit + 22, TokenI);
            U32(b, TokenI, Version);
            b[TokenI + 4] = Oem;
            // Addresses in the BIOS leave the EFI part out.
            U32(b, TokenP + 0x2C, Power - 0x200);
            U32(b, TokenP + 0xF4, ProfilesAt - 0x200);

            new byte[] { 0x40, (byte)header, 0x66, 20 }.CopyTo(b, Power);
            new byte[] { 0xFF, 0xFF, 2 }.CopyTo(b, Power + 21);
            int row = Power + header + 2 * 0x66;
            Convert.FromHexString("010200000000012b07000ccc10").CopyTo(b, row);
            U32(b, row + 13, min); U32(b, row + 17, def); U32(b, row + 21, max); U32(b, row + 73, bas);
            Convert.FromHexString("100a0504070801100908").CopyTo(b, ProfilesAt);

            U32(b, Directory, 3); U32(b, Directory + 4, 16); U32(b, Directory + 8, 4); U32(b, Directory + 12, 0x2C18);
            int from = Entries + 4 * 60, n = 0;
            foreach (var o in new[] { new[] { 0xFB, from, 32 }, new[] { 0xBE, MetaHeader, 24 }, new[] { 0x13, Power, header + 20 * 0x66 }, new[] { 0x90, ProfilesAt, 0xFE + 16 * 0x49 } })
            {
                U32(b, Entries + 60 * n, (uint)o[0]); U32(b, Entries + 60 * n + 4, (uint)(o[1] - from)); U32(b, Entries + 60 * n++ + 8, (uint)o[2]);
            }
            if (change != null) change(b);
            return seal ? Seal(b) : b;
        }

        static GpuPowerTable Table(byte[] image) { string why; var t = GpuPowerRules.Find(image, out why); Assert.Null(why); Assert.NotNull(t); return t; }

        // What the driver does with the records at its start.
        static byte[] Apply(byte[] image, IEnumerable<byte[]> records)
        {
            var b = (byte[])image.Clone();
            foreach (var r in records) Array.Copy(r, 10, b, BitConverter.ToInt32(r, 5), r[9]);
            return b;
        }

        static void Refused(byte[] image)
        {
            string why;
            Assert.Null(GpuPowerRules.Find(image, out why));
            Assert.False(string.IsNullOrWhiteSpace(why));
        }

        [Theory]
        [InlineData(80000u, 150000u, 175000u, 0x38)]  // RTX 5080 laptop GPU
        [InlineData(95000u, 150000u, 175000u, 0x38)]  // RTX 5090 laptop GPU
        [InlineData(50000u, 60000u, 75000u, 0x3D)]    // RTX 5050 laptop GPU (with the other header the format allows)
        public void Find_ReadsTheThreeValues(uint def, uint bas, uint max, int header)
        {
            var t = Table(Rom(def: def, bas: bas, max: max, header: header));
            Assert.Equal(Power + header + 2 * 0x66 + 21, t.CeilingAt);
            Assert.Equal(t.CeilingAt - 4, t.DefaultAt);
            Assert.Equal(t.CeilingAt + 52, t.BaseAt);
            Assert.Equal(new[] { 5000u, def, bas, max }, new[] { t.MinMw, t.DefaultMw, t.BaseMw, t.MaxMw });
        }

        // Each change breaks one check; the hashes are made right again, so only that check can refuse it.
        public static IEnumerable<object[]> Breaks()
        {
            var d = new Dictionary<string, Action<byte[]>>
            {
                ["no first part"] = b => b[0] = 0,
                ["first part of another maker"] = b => U16(b, 0x84, 0x1002),
                ["two first parts"] = b => Part(b, Data + 0x1E00, 0x20, "PCIR", 0x10DE, 0x2C18, 0x200, 0, false),
                ["parts overlap"] = b => U16(b, 0x90, 9),
                ["gap after the first part"] = b => U16(b, 0x90, 7),
                ["part without size"] = b => U16(b, MetaHeader + 16, 0),
                ["no EFI part"] = b => b[Efi + 0x20 + 20] = 0x70,
                ["EFI part of another GPU"] = b => { U16(b, Efi + 0x24, 0x10DE); U16(b, Efi + 0x26, 0x2C59); },
                ["signed part of another maker"] = b => U16(b, MetaHeader + 4, 0x1002),
                ["signed part of another chip"] = b => U16(b, MetaHeader + 6, 0x2B80),
                ["signed part of another type"] = b => b[MetaHeader + 20] = 0,
                ["no data part"] = b => b[Data] = 0,
                ["data part of another maker"] = b => U16(b, Data + 0x24, 0x1002),
                ["data part of another chip"] = b => U16(b, Data + 0x26, 0x2B80),
                ["data part of another type"] = b => b[Data + 0x34] = 0x70,
                ["data part not the last"] = b => b[Data + 0x35] = 0,
                ["no BIT"] = b => b[Bit + 2] = 0,
                ["two BITs"] = b => Array.Copy(b, Bit, b, 0x800, 24),
                ["BIT header size"] = b => b[Bit + 8] = 11,
                ["BIT token size"] = b => b[Bit + 9] = 5,
                ["BIT without tokens"] = b => b[Bit + 10] = 0,
                ["same BIT token twice"] = b => b[Bit + 18] = (byte)'P',
                ["BIT token outside"] = b => U16(b, Bit + 16, 0xFF0),
                ["BIT P version"] = b => b[Bit + 13] = 1,
                ["BIT P too short"] = b => U16(b, Bit + 14, 0xF4),
                ["BIT i version"] = b => b[Bit + 19] = 1,
                ["BIT i too short"] = b => U16(b, Bit + 20, 4),
                ["BIOS of an RTX 40"] = b => b[TokenI + 3] = 0x95,
                ["no power pointer"] = b => U32(b, TokenP + 0x2C, 0),
                ["power pointer outside"] = b => U32(b, TokenP + 0x2C, 0xFFFFFFF0),
                ["power pointer into the first part"] = b => { Array.Copy(b, Power, b, 0x700, 0x830); U32(b, TokenP + 0x2C, 0x700); },
                ["power pointer without the EFI size"] = b => U32(b, TokenP + 0x2C, Power),
                ["no directory"] = b => b[Directory] = 2,
                ["directory of another GPU"] = b => U32(b, Directory + 12, 0x2C59),
                ["directory without objects"] = b => U32(b, Directory + 8, 1),
                ["first object"] = b => b[Entries] = 0xFA,
                ["second object"] = b => b[Entries + 60] = 0xBD,
                ["second object elsewhere"] = b => U32(b, Entries + 64, (uint)(MetaHeader + 4 - Entries - 240)),
                ["object without size"] = b => U32(b, Entries + 128, 0),
                ["object too long"] = b => U32(b, Entries + 128, 0x8000),
                ["same object id twice"] = b => b[Entries + 180] = 0x13,
                ["two owners of the table"] = b => { U32(b, Entries + 184, (uint)(Power - Entries - 240)); U32(b, Entries + 188, 0x1600); },
                ["other owner of the table"] = b => b[Entries + 120] = 0x14,
                ["owner of half the table"] = b => U32(b, Entries + 128, 0x400),
                ["table version"] = b => b[Power] = 0x30,
                ["table header size"] = b => b[Power + 1] = 0x39,
                ["table row size"] = b => b[Power + 2] = 0x67,
                ["table rows"] = b => b[Power + 3] = 19,
                ["desktop header"] = b => new byte[] { 0xFF, 8, 0xFF }.CopyTo(b, Power + 21),
                ["header with the limit switch on"] = b => b[Power + 22] = 2,
                ["header byte 21"] = b => b[Power + 21] = 2,
                ["header byte 23"] = b => b[Power + 23] = 8,
                ["EFI part of another maker"] = b => U16(b, Efi + 0x24, 0x1002),
                ["both data parts of another chip"] = b => { U16(b, MetaHeader + 6, 0x2B80); U16(b, Data + 0x26, 0x2B80); },
                ["EFI part of the other kind"] = b => { U16(b, Efi, 0x4E56); "NPDS"u8.CopyTo(b.AsSpan(Efi + 0x20)); },
                ["part header too short"] = b => U16(b, Efi + 0x20 + 10, 23),
                ["part header past its end"] = b => U16(b, Efi + 0x20 + 10, 0x1F0),
                ["third BIT token a second time"] = b => { b[Bit + 10] = 3; Array.Copy(b, Bit + 12, b, Bit + 24, 6); },
                ["other BIT token outside"] = b => { b[Bit + 10] = 3; b[Bit + 24] = (byte)'C'; U16(b, Bit + 26, 0x20); U16(b, Bit + 28, 0xFF0); },
                ["parts overlap behind the data"] = b => Part(b, Data + 0x1E00, 0x20, "PCIR", 0x10DE, 0x2C18, 0x200, 0x70, false),
                ["row 7 used"] = b => b[Row2 + 5 * 0x66] = 13,
                ["row 7 has a limit"] = b => U32(b, Row2 + 5 * 0x66 + 21, 1000),
                ["row 8 used"] = b => b[Row2 + 6 * 0x66] = 12,
                ["row 8 has a limit"] = b => U32(b, Row2 + 6 * 0x66 + 21, 1000),
                ["no profile pointer"] = b => U32(b, TokenP + 0xF4, 0),
                ["profile header"] = b => b[ProfilesAt + 9] = 9,
                ["first profile used"] = b => b[ProfilesAt + 0xFE] = 1,
                ["last profile used"] = b => b[ProfilesAt + 0xFE + 15 * 0x49] = 1,
                ["profiles without owner"] = b => U32(b, Entries + 188, 0x400),
            };
            for (int i = 0; i < 13; i++) { int at = Row2 + i; d["TGP row byte " + i] = b => b[at] ^= 0x40; }
            return d.Select(x => new object[] { x.Key, x.Value });
        }

        [Theory]
        [MemberData(nameof(Breaks), DisableDiscoveryEnumeration = true)]
#pragma warning disable xUnit1026
        public void Find_RefusesEveryBrokenFingerprint(string what, Action<byte[]> change) { Refused(Rom(change)); }
#pragma warning restore xUnit1026

        [Theory]
        [InlineData(0u, 95000u, 150000u, 175000u)]
        [InlineData(96000u, 95000u, 150000u, 175000u)]
        [InlineData(5000u, 151000u, 150000u, 175000u)]
        [InlineData(5000u, 95000u, 0u, 175000u)]
        [InlineData(5000u, 95000u, 176000u, 175000u)]
        [InlineData(5000u, 10000u, 20000u, 29000u)]
        [InlineData(5000u, 95000u, 150000u, 176000u)]
        [InlineData(5000u, 95000u, 150000u, uint.MaxValue)]
        public void Find_RefusesOddLimits(uint min, uint def, uint bas, uint max) { Refused(Rom(null, min, def, bas, max)); }

        [Fact]
        public void Find_RefusesChangedBytesAndSums()
        {
            Refused(Apply(Rom(), new[] { new byte[] { 0, 0, 0, 0, 0, (Bit + 11) & 255, (Bit + 11) >> 8, 0, 0, 1, 0x54 } }));
            foreach (int at in new[] { Row2 + 30, Power + 40, Entries + 125, Meta + 0x209, Entries + 120 + 12 })
            {
                var b = Rom();
                b[at] ^= 1;
                Refused(b);
            }
            // A dump of the flash chip has other bytes before the image: its offsets are not the driver's.
            Refused(new byte[512].Concat(Rom()).ToArray());
            // A table that is right in every other way, with a header size the format does not have.
            Refused(Rom(header: 0x39));
        }

        // The driver returns 1,024,000 bytes at most, so the last part may be cut, but nothing that is checked may be missing.
        [Fact]
        public void Find_AcceptsOnlyACutBehindTheTables()
        {
            var full = Rom();
            int end = ProfilesAt + 0xFE + 16 * 0x49;
            Table(full.Take(end).ToArray());
            Table(full.Concat(new byte[0x6000]).ToArray());
            for (int n = 0; n < end; n += 7) Refused(full.Take(n).ToArray());
            Refused(full.Take(end - 1).ToArray());
        }

        [Fact]
        public void Find_NeverThrows()
        {
            string why;
            Refused(null);
            Refused(new byte[0]);
            Refused(new byte[16 * 1024 * 1024 + 1]);
            var random = new Random(20250);
            var good = Rom();
            var found = Table(good);
            int[] places = { 0, 0x80, Bit, TokenP, TokenP + 0xF0, TokenI, Efi, MetaHeader, Directory, Entries, Entries + 120, Data, Data + 0x20, Power, Row2, ProfilesAt };
            for (int i = 0; i < 20000; i++)
            {
                byte[] b;
                if (i % 10 == 0) { b = new byte[random.Next(3000)]; random.NextBytes(b); }
                else
                {
                    b = (byte[])good.Clone();
                    for (int n = random.Next(1, 6); n > 0; n--)
                    {
                        int at = places[random.Next(places.Length)] + random.Next(40);
                        b[at] = random.Next(3) == 0 ? (byte)0xFF : (byte)random.Next(256);
                    }
                    // Right sums let the damage reach the checks behind them.
                    if (i % 2 == 0) try { Seal(b); } catch (Exception e) when (e is ArgumentException || e is OverflowException) { }
                    if (i % 3 == 0) Array.Resize(ref b, random.Next(b.Length));
                }
                var t = GpuPowerRules.FindRaised(b, random.Next(-1, 6) * 5, out why);
                Assert.Equal(t == null, why != null);
                // Whatever is accepted has the right places and sane limits.
                if (t != null)
                {
                    Assert.Equal(found.CeilingAt, t.CeilingAt);
                    Assert.True(t.MinMw <= t.DefaultMw && t.DefaultMw <= t.BaseMw && t.BaseMw <= t.MaxMw && t.MaxMw <= 175000);
                }
                GpuPowerRules.Carries(b, found, 5);
                GpuPowerRules.SameBios(b, Version, Oem);
            }
        }

        [Fact]
        public void Raise_GoesUpInSmallSteps()
        {
            Assert.Equal(new[] { 10, 10, 15, 20, 25, 25 }, new[] { 0, 5, 10, 15, 20, 25 }.Select(GpuPowerRules.MostNow));
            // A damaged state file gives no head start.
            foreach (int kept in new[] { -5, 7, 30, 1000, int.MinValue, int.MaxValue }) Assert.Equal(GpuPowerRules.FirstMost, GpuPowerRules.MostNow(kept));
            for (int kept = 0; kept <= 25; kept += 5)
                for (int raise = -10; raise <= 60; raise++)
                    Assert.Equal(raise > 0 && raise % 5 == 0 && raise <= 25 && raise <= Math.Max(10, kept + 5), GpuPowerRules.RaiseAllowed(raise, kept));
            Assert.False(GpuPowerRules.RaiseAllowed(int.MinValue, 25));
        }

        [Fact]
        public void Records_AreExactlyTheDocumentedBytes()
        {
            var t = new GpuPowerTable { CeilingAt = 0x0A0B0D, DefaultAt = 0x0A0B09, BaseAt = 0x0A0B41, MinMw = 5000, DefaultMw = 95000, BaseMw = 150000, MaxMw = 175000 };
            Assert.Equal(new[]
            {
                "98035C0072" + "0D0B0A00" + "04" + "A8D20200", // 185000
                "98035C0072" + "410B0A00" + "04" + "00710200", // 160000
                "98035C0072" + "090B0A00" + "04" + "289A0100"  // 105000
            }, GpuPowerRules.Records(t, Version, Oem, 10).Select(Convert.ToHexString));
            Assert.Equal(new[] { "romOverride00", "romOverride01", "romOverride0A" }, new[] { 0, 1, 10 }.Select(GpuPowerRules.Name));
        }

        [Fact]
        public void Records_RefuseWhatIsOutOfRange()
        {
            Func<GpuPowerTable> t = () => Table(Rom());
            Assert.NotNull(GpuPowerRules.Records(t(), Version, Oem, 25));
            Assert.Null(GpuPowerRules.Records(t(), Version, 0, 25)); // revision 0 fits any revision
            Assert.Null(GpuPowerRules.Records(t(), 0, Oem, 10)); // version 0 fits any BIOS
            foreach (int raise in new[] { int.MinValue, -5, 0, 3, 30, int.MaxValue }) Assert.Null(GpuPowerRules.Records(t(), Version, Oem, raise));
            Assert.Null(GpuPowerRules.Records(null, Version, Oem, 10));
            Assert.Null(GpuPowerRules.Records(new GpuPowerTable(), Version, Oem, 10));
            // A damaged state file.
            foreach (var change in new Action<GpuPowerTable>[] { x => x.CeilingAt++, x => x.BaseAt = -1, x => x.DefaultAt = int.MaxValue, x => { x.DefaultAt = -4; x.CeilingAt = 0; x.BaseAt = 52; },
                x => x.MaxMw = uint.MaxValue, x => x.BaseMw = uint.MaxValue, x => x.DefaultMw = 0, x => x.MinMw = 0 })
            {
                var bad = t();
                change(bad);
                Assert.Null(GpuPowerRules.Records(bad, Version, Oem, 10));
                Assert.False(GpuPowerRules.Carries(Rom(), bad, 0));
            }
        }

        [Fact]
        public void RecordsGiveTheRaisedImage_AndTheFactoryValuesComeBack()
        {
            foreach (uint def in new[] { 80000u, 150000u })
                for (int raise = 5; raise <= 25; raise += 5)
                {
                    var image = Rom(def: def);
                    var t = Table(image);
                    var records = GpuPowerRules.Records(t, Version, Oem, raise);
                    var raised = Apply(image, records);
                    Assert.Equal(new[] { def + raise * 1000, 150000 + raise * 1000, 175000 + raise * 1000 }, new[] { t.DefaultAt, t.BaseAt, t.CeilingAt }.Select(at => (long)BitConverter.ToUInt32(raised, at)));
                    Assert.Equal(image, Apply(raised, new[] { t.DefaultAt, t.BaseAt, t.CeilingAt }.Select(at => new byte[5].Concat(BitConverter.GetBytes(at)).Append((byte)4).Concat(image.Skip(at).Take(4)).ToArray())));
                    // Stopped at any point while writing, the order default <= base <= ceiling holds.
                    for (int n = 0; n <= 3; n++)
                    {
                        var part = Apply(image, records.Take(n));
                        Assert.True(BitConverter.ToUInt32(part, t.DefaultAt) <= BitConverter.ToUInt32(part, t.BaseAt) && BitConverter.ToUInt32(part, t.BaseAt) <= BitConverter.ToUInt32(part, t.CeilingAt));
                        Assert.Equal(n == 3, GpuPowerRules.Carries(part, t, raise));
                    }

                    // The raised values are never taken for the factory ones.
                    Refused(raised);
                    string why;
                    Assert.Equal(JsonSerializer.Serialize(t), JsonSerializer.Serialize(GpuPowerRules.FindRaised(raised, raise, out why)));
                    for (int other = 0; other <= 25; other += 5) Assert.Equal(other == raise, GpuPowerRules.Carries(raised, t, other));
                    Assert.True(GpuPowerRules.Carries(image, t, 0));
                    Assert.False(GpuPowerRules.Carries(raised, t, -5));
                    Assert.False(GpuPowerRules.Carries(null, t, raise));
                    Assert.False(GpuPowerRules.Carries(raised, null, raise));

                    // Some drivers move a firmware buffer in the last part when a record exists (Druta, 417.35).
                    raised[ProfilesAt + 0x700] ^= 0xFF;
                    Assert.True(GpuPowerRules.Carries(raised, t, raise));
                    raised[Row2 + 40] ^= 1;
                    Assert.False(GpuPowerRules.Carries(raised, t, raise));
                }
        }

        // A program that edits a BIOS can make the hashes right again, so they do not prove factory values. An image raised that way
        // must not become the base of another raise far above what any laptop has.
        [Fact]
        public void AResealedRaisedImage_IsNotTakenForFactory()
        {
            for (uint more = 5000; more <= 75000; more += 5000)
            {
                var edited = Rom(def: 95000 + more, bas: 150000 + more, max: 175000 + more);
                Refused(edited);
                Assert.False(GpuPowerRules.Carries(edited, Table(Rom()), 0));
            }
            // Nor for one that runs with our raise: its hash is the one of the edited values.
            string why;
            for (int raise = 5; raise <= 25; raise += 5) Assert.Null(GpuPowerRules.FindRaised(Rom(def: 105000, bas: 160000, max: 185000), raise, out why));
            // The most that can ever be written is 200 W.
            Assert.Equal(200000u, GpuPowerRules.Records(Table(Rom()), Version, Oem, GpuPowerRules.Most).Max(r => BitConverter.ToUInt32(r, 10)));
        }

        // A kept raise counts only for the values it was tried with (GpuPowerService.StageNow).
        [Fact]
        public void Same_ComparesEveryValue()
        {
            var t = Table(Rom());
            Assert.True(GpuPowerRules.Same(t, Table(Rom())));
            Assert.False(GpuPowerRules.Same(t, null) || GpuPowerRules.Same(null, t) || GpuPowerRules.Same(null, null));
            foreach (var p in typeof(GpuPowerTable).GetProperties())
            {
                var other = Table(Rom());
                p.SetValue(other, p.PropertyType == typeof(int) ? (object)((int)p.GetValue(other) + 1) : (uint)p.GetValue(other) + 1);
                Assert.False(GpuPowerRules.Same(t, other), p.Name);
            }
        }

        [Fact]
        public void Table_SurvivesTheStateFile()
        {
            var t = Table(Rom());
            var back = JsonSerializer.Deserialize<GpuPowerTable>(JsonSerializer.Serialize(t));
            Assert.True(GpuPowerRules.Carries(Rom(), back, 0));
        }

        [Fact]
        public void SameBios_NeedsVersionAndRevision()
        {
            Assert.True(GpuPowerRules.SameBios(Rom(), Version, Oem));
            Assert.False(GpuPowerRules.SameBios(Rom(), Version + 1, Oem));
            Assert.False(GpuPowerRules.SameBios(Rom(), Version, 0));
            Assert.False(GpuPowerRules.SameBios(Rom(), 0, Oem));
            Assert.False(GpuPowerRules.SameBios(null, Version, Oem));
        }

        [Fact]
        public void OverrideNames()
        {
            foreach (var n in new[] { "romOverride00", "ROMOVERRIDEfF", "vbios", "VBIOS" }) Assert.True(GpuPowerRules.IsOverrideName(n));
            foreach (var n in new[] { null, "", "romOverride", "romOverride0", "romOverride000", "romOverrideG0", "xromOverride00", "vbios1", "EnableGpuFirmware" }) Assert.False(GpuPowerRules.IsOverrideName(n));
        }

        [Fact]
        public void OnlyOurOwnValuesAreRecognised()
        {
            var records = GpuPowerRules.Records(Table(Rom()), Version, Oem, 10);
            Func<Dictionary<string, byte[]>> all = () => Enumerable.Range(0, 3).ToDictionary(GpuPowerRules.Name, i => (byte[])records[i].Clone());
            var v = all();
            v["DriverDesc"] = null;
            Assert.True(GpuPowerRules.AllThere(v, records));
            Assert.False(GpuPowerRules.AnyForeign(v, records));
            Assert.Equal(new[] { "romOverride02", "romOverride01", "romOverride00" }, GpuPowerRules.Ours(v, records));

            // Half written or half deleted: still only ours.
            v.Remove("romOverride02");
            Assert.False(GpuPowerRules.AllThere(v, records));
            Assert.False(GpuPowerRules.AnyForeign(v, records));

            var foreign = new Dictionary<string, Action<Dictionary<string, byte[]>>>
            {
                ["one bit"] = d => d["romOverride01"][13] ^= 1,
                ["longer"] = d => d["romOverride01"] = d["romOverride01"].Append((byte)0).ToArray(),
                ["shorter"] = d => d["romOverride01"] = d["romOverride01"].Take(13).ToArray(),
                ["other type"] = d => d["romOverride01"] = null,
                ["other place"] = d => { var x = d["romOverride01"]; d["romOverride01"] = d["romOverride00"]; d["romOverride00"] = x; },
            };
            foreach (var f in foreign)
            {
                v = all();
                f.Value(v);
                Assert.True(GpuPowerRules.AnyForeign(v, records), f.Key);
                Assert.False(GpuPowerRules.AllThere(v, records), f.Key);
                Assert.DoesNotContain("romOverride01", GpuPowerRules.Ours(v, records));
            }
            foreach (var name in new[] { "romOverride03", "vbios" })
            {
                v = all();
                v[name] = records[0];
                Assert.True(GpuPowerRules.AnyForeign(v, records));
                Assert.Equal(3, GpuPowerRules.Ours(v, records).Count);
            }
            Assert.True(GpuPowerRules.AnyForeign(all(), null));
            Assert.False(GpuPowerRules.AnyForeign(null, null));
            Assert.False(GpuPowerRules.AllThere(null, null));
            Assert.Empty(GpuPowerRules.Ours(all(), new List<byte[]> { null }));
        }
    }
}
