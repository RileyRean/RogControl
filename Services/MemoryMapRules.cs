using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace RogControl.Services
{
    public enum MapKind { Files, Program, Shared, FileSystem, System, Unknown }

    public class MapFile { public string Path; public long Bytes; }

    // One line of the map: a game, a program or a folder, with the files that hold the most.
    public class MapGroup
    {
        public MapKind Kind;
        public string Name = "";
        public long Bytes;
        public List<MapFile> Files = new List<MapFile>();
    }

    // Standby memory added up from Windows' page descriptions: per file, per program, and the rest by kind.
    public class MapCount
    {
        public readonly Dictionary<ulong, long> Files = new Dictionary<ulong, long>();
        public readonly Dictionary<ulong, long> Programs = new Dictionary<ulong, long>();
        public long Shared, FileSystem, System, Total;
    }

    // The part of the memory map that needs no Windows calls (Services/MemoryMap.cs makes them): what the page descriptions and
    // the file list mean, and which program or folder a file belongs to. The layouts are from MemInfo by Pavel Yosifovich and
    // Alex Ionescu (github.com/zodiacon/WindowsInternals, MIT), which keeps them right for current Windows versions.
    public static class MemoryMapRules
    {
        public const int PageBytes = 24;
        const int Standby = 2;
        const int UsePrivate = 0, UseFile = 1, UseShared = 2, UseMetafile = 8;
        // The lowest bits of a file's key in a page description are flags.
        const ulong KeyMask = ~3UL, ProcessMask = 0xFFFFFFFFFFFF;

        // Adds the standby pages of count page descriptions (MMPFN_IDENTITY) that start at offset.
        public static void Add(MapCount to, byte[] data, int offset, int count, int pageSize)
        {
            for (int i = 0; i < count; i++, offset += PageBytes)
            {
                ulong u1 = BitConverter.ToUInt64(data, offset);
                if (((u1 >> 4) & 7) != Standby) continue;
                to.Total += pageSize;
                switch ((int)(u1 & 15))
                {
                    case UseFile: Plus(to.Files, BitConverter.ToUInt64(data, offset + 16) & KeyMask, pageSize); break;
                    case UsePrivate: Plus(to.Programs, (u1 >> 9) & ProcessMask, pageSize); break;
                    case UseShared: to.Shared += pageSize; break;
                    case UseMetafile: to.FileSystem += pageSize; break;
                    default: to.System += pageSize; break;
                }
            }
        }

        static void Plus(Dictionary<ulong, long> d, ulong key, long bytes)
        {
            long v;
            d.TryGetValue(key, out v);
            d[key] = v + bytes;
        }

        // ---------- the file list of the FileInfo driver ----------

        const int ListHeader = 0x28, EntryHeader = 12, TypeFile = 0, TypeVolume = 2;

        // Names of the wanted files. drive turns a volume (its device path and serial number) into "C:", or null.
        // Never reads beyond an entry or the list, whatever its sizes say.
        public static Dictionary<ulong, string> Names(byte[] list, int length, ICollection<ulong> wanted, Func<string, uint, string> drive)
        {
            var names = new Dictionary<ulong, string>();
            if (list == null || length < ListHeader || length > list.Length) return names;
            // From version 13 on the key of a volume has 64 bits.
            bool wide = BitConverter.ToUInt16(list, 2) >= 13;
            long end = Math.Min(length, BitConverter.ToUInt32(list, 8));
            var volumes = new Dictionary<ulong, string>();
            foreach (var e in Entries(list, end, TypeVolume))
            {
                if (e.Value < 58) continue;
                ulong key = wide ? BitConverter.ToUInt64(list, e.Key + 24) : BitConverter.ToUInt32(list, e.Key + 24);
                string path = Text(list, e.Key + 56, e.Key + e.Value);
                if (!volumes.ContainsKey(key)) volumes[key] = drive(path, BitConverter.ToUInt32(list, e.Key + (wide ? 32 : 28))) ?? path;
            }
            foreach (var e in Entries(list, end, TypeFile))
            {
                if (e.Value < 46) continue;
                ulong key = BitConverter.ToUInt64(list, e.Key + 16) & KeyMask;
                if (names.ContainsKey(key) || !wanted.Contains(key)) continue;
                string name = Text(list, e.Key + 44, e.Key + e.Value);
                if (name.Length == 0) continue;
                ulong v = BitConverter.ToUInt64(list, e.Key + 24);
                string volume;
                if (volumes.TryGetValue(wide ? v : (uint)v, out volume) && !name.StartsWith("\\Device\\", StringComparison.OrdinalIgnoreCase)) name = volume + name;
                names[key] = name;
            }
            return names;
        }

        // Offset and size of the entries of one type.
        static IEnumerable<KeyValuePair<int, int>> Entries(byte[] list, long end, int type)
        {
            long at = ListHeader;
            while (at + EntryHeader <= end)
            {
                uint head = BitConverter.ToUInt32(list, (int)at);
                long size = (head >> 3) & 0x0FFFFFFF;
                if (size < EntryHeader || size > end - at) yield break;
                if ((head & 7) == type) yield return new KeyValuePair<int, int>((int)at, (int)size);
                at += size;
            }
        }

        static string Text(byte[] list, int from, int to)
        {
            int n = from;
            while (n + 1 < to && (list[n] != 0 || list[n + 1] != 0)) n += 2;
            return n <= from ? "" : Encoding.Unicode.GetString(list, from, n - from);
        }

        // ---------- which program or folder ----------

        // The game, program or folder a file belongs to. gameFolders: folders with one game per subfolder.
        public static string Owner(string path, IEnumerable<string> gameFolders = null)
        {
            if (string.IsNullOrEmpty(path)) return "";
            foreach (var g in gameFolders ?? new string[0])
            {
                string root = (g ?? "").Trim().TrimEnd('\\') + "\\";
                if (root.Length < 4 || !path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                string rest = path.Substring(root.Length);
                int cut = rest.IndexOf('\\');
                if (cut > 0) return rest.Substring(0, cut);
            }
            var p = path.Split('\\');
            // A folder counts only when something is in it: the last part is the file itself.
            Func<int, string> folder = i => i < p.Length - 1 ? p[i] : null;
            for (int i = 1; i < p.Length - 2; i++)
            {
                if (Is(p[i], "steamapps") && Is(p[i + 1], "common") && folder(i + 2) != null) return p[i + 2];
                if ((Is(p[i], "XboxGames") || Is(p[i], "Epic Games") || Is(p[i], "GOG Games")) && folder(i + 1) != null) return p[i + 1];
            }
            if (p.Length < 2) return path;
            string top = p[1];
            if (top.StartsWith("$", StringComparison.Ordinal) || Is(top, "Windows") || Is(top, "System Volume Information")
                || Is(top, "pagefile.sys") || Is(top, "swapfile.sys") || Is(top, "hiberfil.sys")) return "Windows";
            if (Is(top, "Program Files") || Is(top, "Program Files (x86)"))
            {
                if (Is(folder(2), "WindowsApps") && folder(3) != null) return Package(p[3]);
                return folder(2) ?? p[0] + "\\" + top;
            }
            if (Is(top, "ProgramData")) return folder(2) ?? p[0] + "\\" + top;
            if (Is(top, "Users") && folder(2) != null)
            {
                if (Is(folder(3), "AppData") && folder(5) != null)
                {
                    if (Is(p[5], "Packages") && folder(6) != null) return Package(p[6]);
                    if (Is(p[5], "Programs") && folder(6) != null) return p[6];
                    return p[5];
                }
                return string.Join("\\", p.Take(folder(3) != null ? 4 : 3));
            }
            return folder(1) != null ? p[0] + "\\" + top : p[0] + "\\";
        }

        static bool Is(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        // Microsoft.WindowsTerminal_1.21.0.0_x64__8wekyb3d8bbwe -> Microsoft.WindowsTerminal
        static string Package(string name) { int i = name.IndexOf('_'); return i > 0 ? name.Substring(0, i) : name; }

        // The lines of the map, the biggest first.
        public static List<MapGroup> Groups(MapCount c, Dictionary<ulong, string> fileNames, Func<ulong, string> program, IEnumerable<string> gameFolders, int filesPerGroup)
        {
            var folders = (gameFolders ?? new string[0]).ToList();
            var groups = new Dictionary<string, MapGroup>(StringComparer.OrdinalIgnoreCase);
            Func<MapKind, string, MapGroup> get = (kind, name) =>
            {
                MapGroup g;
                string id = kind + "|" + name;
                if (!groups.TryGetValue(id, out g)) groups[id] = g = new MapGroup { Kind = kind, Name = name };
                return g;
            };
            foreach (var f in c.Files)
            {
                string path;
                if (!fileNames.TryGetValue(f.Key, out path)) { get(MapKind.Unknown, "").Bytes += f.Value; continue; }
                var g = get(MapKind.Files, Owner(path, folders));
                g.Bytes += f.Value;
                g.Files.Add(new MapFile { Path = path, Bytes = f.Value });
            }
            foreach (var p in c.Programs) get(MapKind.Program, program(p.Key) ?? "").Bytes += p.Value;
            if (c.Shared > 0) get(MapKind.Shared, "").Bytes = c.Shared;
            if (c.FileSystem > 0) get(MapKind.FileSystem, "").Bytes = c.FileSystem;
            if (c.System > 0) get(MapKind.System, "").Bytes = c.System;
            foreach (var g in groups.Values) g.Files = Merge(g.Files).Take(filesPerGroup).ToList();
            return groups.Values.OrderByDescending(g => g.Bytes).ToList();
        }

        // Every file with a name, the biggest first.
        public static List<MapFile> Files(MapCount c, Dictionary<ulong, string> fileNames)
        {
            return Merge(c.Files.Where(f => fileNames.ContainsKey(f.Key)).Select(f => new MapFile { Path = fileNames[f.Key], Bytes = f.Value })).ToList();
        }

        // One file can have several keys (its data and its program code).
        static IEnumerable<MapFile> Merge(IEnumerable<MapFile> files)
        {
            return files.GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase).Select(x => new MapFile { Path = x.First().Path, Bytes = x.Sum(f => f.Bytes) }).OrderByDescending(f => f.Bytes);
        }

        // "9.2 GB", "340 MB"
        public static string Size(long bytes)
        {
            double mb = bytes / 1048576.0;
            return mb >= 1024 ? (mb / 1024).ToString("0.0", CultureInfo.CurrentCulture) + " GB" : mb >= 1 || bytes == 0 ? mb.ToString("0", CultureInfo.CurrentCulture) + " MB" : (bytes / 1024.0).ToString("0", CultureInfo.CurrentCulture) + " KB";
        }
    }
}
