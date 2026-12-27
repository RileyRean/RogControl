using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

// The BIOS layout, the checks and the notebook fingerprint are ported from NVIDIA VBIOS Vix Editor (rom/blackwell.py,
// rom/structure.py), Copyright (C) 2026 panchovix. The registry record and the rules for the image the driver returns follow
// Druta (registry_overrides.py, vbios_fields.py), Copyright (C) 2026 Thermetery Technology Co Limited. Both are
// GPL-3.0-or-later, as is this file.
namespace RogControl.Services
{
    // Where the driver's BIOS image keeps the three power values RogControl raises, and their factory values in mW.
    public sealed class GpuPowerTable
    {
        public int CeilingAt { get; set; }
        public int DefaultAt { get; set; }
        public int BaseAt { get; set; }
        public uint MinMw { get; set; }
        public uint DefaultMw { get; set; }
        public uint BaseMw { get; set; }
        public uint MaxMw { get; set; }
    }

    // The raised power limit of an RTX 50 laptop GPU without driver or registry calls, so the tests can run it.
    //
    // A BIOS is recognised by its tables, never by the laptop's name. Whatever is missing, double or not as in the BIOS files the
    // Vix Editor's author examined (RTX 5050, 5080 and 5090 laptop GPUs) means 'not supported': an offset is never guessed.
    public static class GpuPowerRules
    {
        public const int Step = 5, FirstMost = 10, Most = 25;
        // 175 W is the highest factory ceiling in the BIOS files the Vix Editor's author examined, so a raised one is at most 200 W.
        const uint CeilingFrom = 30000, CeilingTo = 175000;
        const int MaxImage = 16 * 1024 * 1024;

        // The power policy table: BIT token P + 0x2C, object 0x13, 20 rows of 0x66 bytes. The TGP is row 2.
        const int PowerPointer = 0x2C, PowerObject = 0x13, Rows = 20, RowSize = 0x66, TgpRow = 2;
        const int MinIn = 13, DefaultIn = 17, CeilingIn = 21, BaseIn = 73;
        // Override profiles (P + 0xF4) can replace the limits of a row; no laptop BIOS seen has one.
        const int ProfilePointer = 0xF4, ProfilesFrom = 0xFE, Profiles = 16, ProfileSize = 0x49;
        const int DirectoryHeader = 16, EntrySize = 60, DigestAt = 0x209, DigestSize = 48;

        static readonly byte[] BitMark = { 0xFF, 0xB8, (byte)'B', (byte)'I', (byte)'T', 0 };
        static readonly byte[] DirectoryMark = { 3, 0, 0, 0, 16, 0, 0, 0 };
        static readonly byte[] TgpRowStart = Convert.FromHexString("010200000000012b07000ccc10");
        static readonly byte[] ProfileHeader = Convert.FromHexString("100a0504070801100908");

        const string NotRtx50 = "the graphics BIOS is not of the RTX 50 kind RogControl knows";
        const string NotLaptop = "the power table is not the RTX 50 laptop layout RogControl knows";
        const string Cut = "the driver returns only a part of the graphics BIOS, without everything that has to be checked";
        const string Altered = "the power table of the graphics BIOS does not match its own checksum, so it is not the factory one";

        // Whether one of the GPU names Windows lists is an RTX 50 laptop GPU. Only for showing the card without waking the GPU:
        // whether a raise is possible is decided by the BIOS (Find), never by the name.
        public static bool IsRtx50Laptop(IEnumerable<string> names)
        {
            return names != null && names.Any(n => n != null && Regex.IsMatch(n, @"\bRTX 50[0-9]0( Ti)?( [0-9]+GB)? Laptop GPU\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
        }

        // The highest raise that may be chosen now. 'keptW' = the last raise the user kept, 0 = none.
        public static int MostNow(int keptW) { return IsStep(keptW) ? Math.Min(Most, Math.Max(FirstMost, keptW + Step)) : FirstMost; }

        public static bool RaiseAllowed(int raiseW, int keptW) { return IsStep(raiseW) && raiseW <= MostNow(keptW); }

        static bool IsStep(int raiseW) { return raiseW >= Step && raiseW <= Most && raiseW % Step == 0; }

        // The power table in an image without a raise of ours. Null when anything is not as expected; 'why' then says what.
        public static GpuPowerTable Find(byte[] image, out string why) { return FindRaised(image, 0, out why); }

        // The same in an image that runs with our raise: the values without it, checked against the BIOS's own SHA-384 of the table.
        // The driver leaves that hash alone when it applies the records. The hash proves that nothing but the raise was changed, not
        // that the values are the factory ones: a program that edits a BIOS can repair the hashes (the Vix Editor does). CeilingTo
        // keeps the result in bounds then.
        public static GpuPowerTable FindRaised(byte[] image, int raiseW, out string why)
        {
            why = null;
            if (raiseW != 0 && !IsStep(raiseW)) { why = "a raise of " + raiseW + " W is not possible"; return null; }
            try { return new Image(image).Power((uint)raiseW * 1000); }
            catch (Refused r) { why = r.Message; return null; }
        }

        // Whether the image has the stored factory values with exactly this raise (0 = those values themselves). The rest of the power
        // table must be unchanged. Bytes elsewhere do not count: some drivers move a firmware buffer when they find any record.
        public static bool Carries(byte[] image, GpuPowerTable factory, int raiseW)
        {
            string why;
            var t = Plausible(factory) ? FindRaised(image, raiseW, out why) : null;
            return Same(t, factory);
        }

        public static bool Same(GpuPowerTable a, GpuPowerTable b)
        {
            return a != null && b != null && a.CeilingAt == b.CeilingAt && a.DefaultAt == b.DefaultAt && a.BaseAt == b.BaseAt
                && a.MinMw == b.MinMw && a.DefaultMw == b.DefaultMw && a.BaseMw == b.BaseMw && a.MaxMw == b.MaxMw;
        }

        // Whether the image names the BIOS version and OEM revision the driver reports. The records are bound to them.
        public static bool SameBios(byte[] image, uint version, byte oem)
        {
            try { var i = new Image(image); return version != 0 && i.Version == version && i.Oem == oem; }
            catch (Refused) { return false; }
        }

        // The registry values, in the order they must be written: value i is called Name(i). Null when anything is out of range.
        // Ceiling, then base, then default: if writing stops half way, the values still rise from default to ceiling. Delete from
        // the last to the first, for the same reason and because the driver expects no gap in the numbers.
        public static List<byte[]> Records(GpuPowerTable factory, uint version, byte oem, int raiseW)
        {
            // 0 is the driver's 'any BIOS' and 'any revision'.
            if (version == 0 || oem == 0 || !IsStep(raiseW) || !Plausible(factory)) return null;
            uint mw = (uint)raiseW * 1000;
            return new List<byte[]>
            {
                Record(version, oem, factory.CeilingAt, factory.MaxMw + mw),
                Record(version, oem, factory.BaseAt, factory.BaseMw + mw),
                Record(version, oem, factory.DefaultAt, factory.DefaultMw + mw)
            };
        }

        // BIOS version (big-endian), OEM revision, offset in the image (little-endian), length, data.
        static byte[] Record(uint version, byte oem, int at, uint mw)
        {
            return new[]
            {
                (byte)(version >> 24), (byte)(version >> 16), (byte)(version >> 8), (byte)version, oem,
                (byte)at, (byte)(at >> 8), (byte)(at >> 16), (byte)(at >> 24), (byte)4,
                (byte)mw, (byte)(mw >> 8), (byte)(mw >> 16), (byte)(mw >> 24)
            };
        }

        public static string Name(int index) { return "romOverride" + index.ToString("X2", CultureInfo.InvariantCulture); }

        // A registry value that changes the BIOS the driver uses, whoever wrote it.
        public static bool IsOverrideName(string valueName)
        {
            if (valueName == null) return false;
            return valueName.Equals("vbios", StringComparison.OrdinalIgnoreCase)
                || valueName.Length == 13 && valueName.StartsWith("romOverride", StringComparison.OrdinalIgnoreCase) && Uri.IsHexDigit(valueName[11]) && Uri.IsHexDigit(valueName[12]);
        }

        // The names of the values that are byte for byte ours, in the order to delete them. 'values': name and data as read from
        // the registry, the data null when the type is not REG_BINARY.
        public static List<string> Ours(IEnumerable<KeyValuePair<string, byte[]>> values, IList<byte[]> records)
        {
            var r = new List<string>();
            var all = (values ?? Enumerable.Empty<KeyValuePair<string, byte[]>>()).ToList();
            for (int i = (records == null ? 0 : records.Count) - 1; i >= 0; i--)
                r.AddRange(all.Where(v => v.Value != null && records[i] != null && Name(i).Equals(v.Key, StringComparison.OrdinalIgnoreCase) && v.Value.AsSpan().SequenceEqual(records[i])).Select(v => v.Key));
            return r;
        }

        // Whether an override is there that is not ours. RogControl then writes nothing.
        public static bool AnyForeign(IEnumerable<KeyValuePair<string, byte[]>> values, IList<byte[]> records)
        {
            var all = (values ?? Enumerable.Empty<KeyValuePair<string, byte[]>>()).ToList();
            return all.Count(v => IsOverrideName(v.Key)) != Ours(all, records).Count;
        }

        // Exactly our records, all of them and nothing else.
        public static bool AllThere(IEnumerable<KeyValuePair<string, byte[]>> values, IList<byte[]> records)
        {
            return records != null && records.Count > 0 && Ours(values, records).Count == records.Count && !AnyForeign(values, records);
        }

        // Also the last check of a table that comes back from the state file.
        static bool Plausible(GpuPowerTable t)
        {
            return t != null && t.DefaultAt > 0 && t.DefaultAt < MaxImage && t.CeilingAt == t.DefaultAt + CeilingIn - DefaultIn && t.BaseAt == t.DefaultAt + BaseIn - DefaultIn
                && t.MaxMw >= CeilingFrom && t.MaxMw <= CeilingTo && t.MinMw >= 1000 && t.MinMw <= t.DefaultMw && t.DefaultMw <= t.BaseMw && t.BaseMw <= t.MaxMw;
        }

        sealed class Refused : Exception { public Refused(string why) : base(why) { } }

        sealed class Part
        {
            public long Start, End, Header;
            public int Vendor, Device, Type;
            public bool Pci, Last;
        }

        // Read access to an image that may hold anything: every read is checked, and a failed check ends in Refused.
        sealed class Image
        {
            readonly byte[] _b;
            readonly Part _legacy, _efi, _meta, _data;
            long _p, _pSize;
            public uint Version;
            public byte Oem;

            // The driver returns the image from its first byte, so offsets count from there. In a file from a flash chip the
            // image starts later; such an image is refused. Only the last part may be cut off (NVAPI returns 1,024,000 bytes at most).
            public Image(byte[] image)
            {
                if (image == null || image.Length == 0) throw new Refused("the driver returned no graphics BIOS");
                if (image.Length > MaxImage) throw new Refused(NotRtx50);
                _b = image;
                var parts = Parts();
                var legacy = parts.Where(p => p.Pci && p.Type == 0 && p.Vendor == 0x10DE).ToList();
                if (legacy.Count != 1 || legacy[0].Start != 0) throw new Refused(NotRtx50);
                _legacy = legacy[0];
                _efi = Next(parts, _legacy, 3, true);
                if (_efi.Vendor != 0 && _efi.Vendor != 0x10DE || _efi.Device != 0 && (_efi.Vendor == 0 || _efi.Device != _legacy.Device)) throw new Refused(NotRtx50);
                _meta = Next(parts, _efi, 0xE0, true);
                if (_meta.Vendor != 0x10DE || (_meta.Device & 0xFF80) != (_legacy.Device & 0xFF80)) throw new Refused(NotRtx50);
                _data = Next(parts, _meta, 0xE0, false);
                if (_data.Vendor != 0x10DE || _data.Device != _meta.Device || !_data.Last) throw new Refused(NotRtx50);
                if (_meta.End > _b.Length) throw new Refused(Cut);
                Bit();
            }

            void Need(long at, long size) { if (at < 0 || size < 0 || at + size > _b.Length) throw new Refused(Cut); }
            byte U8(long at) { Need(at, 1); return _b[at]; }
            int U16(long at) { Need(at, 2); return _b[at] | _b[at + 1] << 8; }
            uint U32(long at) { Need(at, 4); return (uint)(_b[at] | _b[at + 1] << 8 | _b[at + 2] << 16 | _b[at + 3] << 24); }
            ReadOnlySpan<byte> Span(long at, long size) { Need(at, size); return _b.AsSpan((int)at, (int)size); }
            bool Is(long at, byte[] what) { return at >= 0 && at + what.Length <= _b.Length && Span(at, what.Length).SequenceEqual(what); }

            // Every place where 'mark' starts and ends inside from..to.
            IEnumerable<long> Places(byte[] mark, long from, long to)
            {
                for (long at = from; ;)
                {
                    int i = Span(at, to - at).IndexOf(mark);
                    if (i < 0) yield break;
                    yield return at + i;
                    at += i + 1;
                }
            }

            List<Part> Parts()
            {
                var r = new List<Part>();
                for (long start = 0; start + 26 <= _b.Length; start += 512)
                {
                    bool pci = U16(start) == 0xAA55;
                    if (!pci && U16(start) != 0x4E56) continue; // 'VN'
                    long h = start + U16(start + 24);
                    // The mark alone can also be somewhere in the data.
                    if (!Is(h, pci ? "PCIR"u8.ToArray() : "NPDS"u8.ToArray())) continue;
                    var p = new Part { Start = start, Header = h, Pci = pci, Vendor = U16(h + 4), Device = U16(h + 6), Type = U8(h + 20), Last = (U8(h + 21) & 0x80) != 0, End = start + U16(h + 16) * 512L };
                    int size = U16(h + 10);
                    if (h < start + 26 || size < 24 || h + size > p.End || r.Count > 0 && r[r.Count - 1].End > start) throw new Refused(NotRtx50);
                    r.Add(p);
                }
                return r;
            }

            static Part Next(List<Part> parts, Part before, int type, bool pci)
            {
                var p = parts.FirstOrDefault(x => x.Start == before.End);
                if (p == null || p.Type != type || p.Pci != pci) throw new Refused(NotRtx50);
                return p;
            }

            // The directory of the oldest part: where its tables are ('P') and which BIOS this is ('i').
            void Bit()
            {
                var found = Places(BitMark, _legacy.Start, _legacy.End).ToList();
                if (found.Count != 1) throw new Refused(NotRtx50);
                long at = found[0];
                int hs = U8(at + 8), ts = U8(at + 9), count = U8(at + 10);
                if (hs < 12 || ts < 6 || count == 0 || at + hs + ts * count > _legacy.End || Sum(at, hs) != 0) throw new Refused(NotRtx50);
                var seen = new HashSet<byte>();
                for (int i = 0; i < count; i++)
                {
                    long t = at + hs + ts * i;
                    byte id = U8(t), version = U8(t + 1);
                    int size = U16(t + 2), data = U16(t + 4);
                    if (!seen.Add(id) || data + size > _legacy.End) throw new Refused(NotRtx50);
                    if (id == 'P' && version == 2) { _p = data; _pSize = size; }
                    if (id == 'i' && version == 2 && size >= 5) { Version = U32(data); Oem = U8(data + 4); }
                }
                // 98.xx are the RTX 50 BIOS versions.
                if (_p == 0 || Version >> 24 != 0x98) throw new Refused(NotRtx50);
            }

            int Sum(long at, int size) { int s = 0; foreach (byte x in Span(at, size)) s += x; return s & 255; }

            // The BIOS counts its table addresses without the EFI part.
            long Pointer(int offset)
            {
                if (offset + 4 > _pSize) throw new Refused(NotRtx50);
                long at = U32(_p + offset);
                if (at == 0) throw new Refused(NotRtx50);
                return at < _legacy.End ? at : at + _efi.End - _efi.Start;
            }

            sealed class Owner { public uint Id; public long Data, Size, Hash; }

            List<Owner> Objects()
            {
                List<Owner> found = null;
                foreach (long at in Places(DirectoryMark, _meta.Start, _meta.Header))
                {
                    if (at + DirectoryHeader > _meta.Header) continue;
                    long count = U32(at + 8), from = at + DirectoryHeader + EntrySize * count;
                    if (count < 2 || count > 1024 || U32(at + 12) != _legacy.Device || from > _meta.Header) continue;
                    var list = new List<Owner>();
                    for (long e = at + DirectoryHeader; e < from; e += EntrySize)
                    {
                        var o = new Owner { Id = U32(e), Data = from + U32(e + 4), Size = U32(e + 8), Hash = e + 12 };
                        if (o.Size == 0 || o.Data + o.Size > _data.End) break;
                        list.Add(o);
                    }
                    if (list.Count != count || list[0].Id != 0xFB || list[1].Id != 0xBE || list[1].Data != _meta.Header) continue;
                    if (found != null || list.Select(o => o.Id).Distinct().Count() != list.Count || _meta.Start + DigestAt + DigestSize > at) throw new Refused(NotRtx50);
                    if (!Hashed(_b, at, from - at, _meta.Start + DigestAt)) throw new Refused(Altered);
                    found = list;
                }
                if (found == null) throw new Refused(NotRtx50);
                return found;
            }

            bool Hashed(byte[] b, long at, long size, long hash)
            {
                Need(at, size);
                return SHA384.HashData(b.AsSpan((int)at, (int)size)).AsSpan().SequenceEqual(Span(hash, DigestSize));
            }

            static Owner Only(List<Owner> objects, long at, long size)
            {
                var o = objects.Where(x => x.Data <= at && at + size <= x.Data + x.Size).ToList();
                if (o.Count != 1) throw new Refused(NotRtx50);
                return o[0];
            }

            // 'raised': mW to take off the three values before they are compared with the hash of the factory table.
            public GpuPowerTable Power(uint raised)
            {
                var objects = Objects();
                long at = Pointer(PowerPointer);
                int hs = U8(at + 1);
                if (U8(at) != 0x40 || hs != 0x38 && hs != 0x3D || U8(at + 2) != RowSize || U8(at + 3) != Rows) throw new Refused(NotLaptop);
                var owner = Only(objects, at, hs + Rows * RowSize);
                if (owner.Id != PowerObject) throw new Refused(NotLaptop);

                Func<int, long> row = i => at + hs + i * RowSize;
                // Header bytes 21 to 23 say which row holds the TGP: row 2 on laptops. Rows 7 and 8, used on desktop cards, are empty.
                if (U8(at + 21) != 0xFF || U8(at + 22) != 0xFF || U8(at + 23) != TgpRow || U8(row(7)) != 0 || U32(row(7) + CeilingIn) != 0
                    || U8(row(8)) != 0 || U32(row(8) + CeilingIn) != 0 || !Is(row(TgpRow), TgpRowStart)) throw new Refused(NotLaptop);
                NoProfiles(objects);

                long tgp = row(TgpRow);
                uint max = U32(tgp + CeilingIn), def = U32(tgp + DefaultIn), bas = U32(tgp + BaseIn);
                if (Math.Min(Math.Min(max, def), bas) < raised) throw new Refused(Altered);
                var t = new GpuPowerTable
                {
                    CeilingAt = (int)tgp + CeilingIn, DefaultAt = (int)tgp + DefaultIn, BaseAt = (int)tgp + BaseIn,
                    MinMw = U32(tgp + MinIn), DefaultMw = def - raised, BaseMw = bas - raised, MaxMw = max - raised
                };
                if (!Plausible(t)) throw new Refused("the power limits in the graphics BIOS are outside the range RogControl knows");

                Need(owner.Data, owner.Size);
                var b = _b;
                if (raised > 0)
                {
                    b = (byte[])_b.Clone();
                    Put(b, t.CeilingAt, t.MaxMw);
                    Put(b, t.DefaultAt, t.DefaultMw);
                    Put(b, t.BaseAt, t.BaseMw);
                }
                if (!Hashed(b, owner.Data, owner.Size, owner.Hash)) throw new Refused(Altered);
                return t;
            }

            static void Put(byte[] b, int at, uint v) { for (int i = 0; i < 4; i++) b[at + i] = (byte)(v >> 8 * i); }

            void NoProfiles(List<Owner> objects)
            {
                long at = Pointer(ProfilePointer);
                if (!Is(at, ProfileHeader)) throw new Refused(at + ProfileHeader.Length > _b.Length ? Cut : NotLaptop);
                Need(at, ProfilesFrom + Profiles * ProfileSize);
                Only(objects, at, ProfilesFrom + Profiles * ProfileSize);
                for (int i = 0; i < Profiles; i++)
                    if ((U8(at + ProfilesFrom + i * ProfileSize) & 15) != 0) throw new Refused(NotLaptop);
            }
        }
    }
}
