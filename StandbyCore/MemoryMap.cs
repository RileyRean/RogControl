using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace StandbyCore
{
    public class MapResult
    {
        // Why there is no map, in English (the app may translate it), or null.
        public string Error;
        // The files' names could not be read: everything from files is in one line.
        public bool NoNames;
        public long Total;
        public DateTime At;
        public List<MapGroup> Groups = new List<MapGroup>();
        // Every file with a name; only when asked for (then without Groups).
        public List<MapFile> Files = new List<MapFile>();
    }

    // Finds out what is in standby memory, the way Sysinternals RAMMap and MemInfo do: Windows describes every page of memory
    // (NtQuerySystemInformation, Superfetch class), and its FileInfo driver knows the names of the files. Only reads, also in dry
    // run; no driver of its own. The calls follow MemInfo by Pavel Yosifovich and Alex Ionescu (github.com/zodiacon/WindowsInternals,
    // MIT). They are not documented by Microsoft, so every step may fail on a new Windows version and then says so.
    // Runs when the user asks, and before a clean-up that drops single files: it takes a few seconds and up to a few hundred MB for a moment.
    public static class MemoryMap
    {
        const int SystemSuperfetchInformation = 79, PfnQuery = 6, SourceQuery = 8, RangesQuery = 17;
        const uint SuperfetchVersion = 45, SuperfetchMagic = 0x6B756843;
        const int TooSmall = unchecked((int)0xC0000023), Overflow = unchecked((int)0x80000005);
        const int DebugPrivilege = 20;
        const int PagesPerCall = 65536, RequestHeader = 192;
        const uint EnumerateFiles = 0x22000F;
        const int MostListBytes = 1024 * 1024 * 1024;

        [StructLayout(LayoutKind.Sequential)]
        struct SUPERFETCH_INFORMATION { public uint Version, Magic; public int Class; public IntPtr Data; public uint Length; }
        [StructLayout(LayoutKind.Sequential)]
        struct UNICODE_STRING { public ushort Length, MaximumLength; public IntPtr Buffer; }
        [StructLayout(LayoutKind.Sequential)]
        struct OBJECT_ATTRIBUTES { public int Length; public IntPtr Root, Name; public uint Attributes; public IntPtr Security, Quality; }
        [StructLayout(LayoutKind.Sequential)]
        struct IO_STATUS_BLOCK { public IntPtr Status, Information; }

        [DllImport("ntdll.dll")]
        static extern int NtQuerySystemInformation(int cls, ref SUPERFETCH_INFORMATION info, int length, out int needed);
        [DllImport("ntdll.dll")]
        static extern int NtOpenFile(out IntPtr handle, uint access, ref OBJECT_ATTRIBUTES oa, out IO_STATUS_BLOCK io, uint share, uint options);
        [DllImport("ntdll.dll")]
        static extern int NtDeviceIoControlFile(IntPtr handle, IntPtr ev, IntPtr apc, IntPtr context, out IO_STATUS_BLOCK io, uint code, uint[] input, int inputLength, IntPtr output, uint outputLength);
        [DllImport("ntdll.dll")]
        static extern int NtClose(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern int QueryDosDeviceW(string name, StringBuilder target, int max);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetVolumeInformationW(string root, IntPtr name, int nameSize, out uint serial, IntPtr max, IntPtr flags, IntPtr fs, int fsSize);

        static int _running;

        // filesOnly: just the files, without looking up any program.
        public static Task<MapResult> Scan(IEnumerable<string> gameFolders, bool filesOnly = false)
        {
            var folders = (gameFolders ?? new string[0]).ToList();
            var done = new TaskCompletionSource<MapResult>();
            var t = new Thread(() =>
            {
                var r = new MapResult { At = DateTime.Now };
                if (Interlocked.Exchange(ref _running, 1) == 1) { r.Error = "Already looking."; done.SetResult(r); return; }
                try { Run(r, folders, filesOnly); }
                catch (Exception ex) { r.Error = NotReadable; StandbyLog.Warn("Memory map: " + ex); }
                finally
                {
                    Interlocked.Exchange(ref _running, 0);
                    // The lists were big and are not needed again.
                    GC.Collect();
                }
                done.SetResult(r);
            // Below normal: a game or other work keeps the processor.
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Memory map" };
            t.Start();
            return done.Task;
        }

        public const string NotReadable = "Windows did not allow this to be read. The log has the reason.";

        static void Run(MapResult r, List<string> gameFolders, bool filesOnly)
        {
            var watch = Stopwatch.StartNew();
            bool was, haveDebug = false;
            StandbyMemory.Allow();
            // Without the debug right newer Windows versions hide which file a page belongs to. Given back below.
            haveDebug = StandbyMemory.RtlAdjustPrivilege(DebugPrivilege, true, false, out was) >= 0;
            try
            {
                var ranges = Ranges();
                if (ranges == null) { r.Error = NotReadable; return; }
                var count = new MapCount();
                if (!Pages(ranges, count)) { r.Error = NotReadable; return; }
                var names = FileNames(count.Files.Keys);
                r.NoNames = names.Count == 0 && count.Files.Count > 0;
                r.Total = count.Total;
                var programs = filesOnly ? null : Programs();
                if (filesOnly) r.Files = MemoryMapRules.Files(count, names);
                else r.Groups = MemoryMapRules.Groups(count, names, k => { string n; return programs.TryGetValue(k, out n) ? n : ProgramName(k); }, gameFolders, 12);
                StandbyLog.Info("Memory map: " + (r.Total >> 20) + " MB standby, " + count.Files.Count + " files, " + names.Count + " with a name, in " + watch.ElapsedMilliseconds + " ms");
            }
            finally { if (haveDebug && !was) StandbyMemory.RtlAdjustPrivilege(DebugPrivilege, false, false, out was); }
        }

        // The address stays valid for as long as the array lives; callers keep it alive.
        static byte[] Buffer(int size) { return GC.AllocateArray<byte>(size, pinned: true); }
        static IntPtr Address(byte[] b) { return Marshal.UnsafeAddrOfPinnedArrayElement(b, 0); }

        static int Superfetch(int cls, byte[] data, int length, out int needed)
        {
            var info = new SUPERFETCH_INFORMATION { Version = SuperfetchVersion, Magic = SuperfetchMagic, Class = cls, Data = Address(data), Length = (uint)length };
            int status = NtQuerySystemInformation(SystemSuperfetchInformation, ref info, Marshal.SizeOf<SUPERFETCH_INFORMATION>(), out needed);
            GC.KeepAlive(data);
            return status;
        }

        static void Put(byte[] to, int at, uint v) { BitConverter.TryWriteBytes(new Span<byte>(to, at, 4), v); }
        static void Put(byte[] to, int at, long v) { BitConverter.TryWriteBytes(new Span<byte>(to, at, 8), v); }

        // Asks with a small buffer first and again with the size Windows wants.
        static byte[] Ask(int cls, uint version, out int status)
        {
            int size = 4096;
            for (int i = 0; ; i++)
            {
                var b = Buffer(size);
                Put(b, 0, version);
                int needed;
                status = Superfetch(cls, b, size, out needed);
                if (status != TooSmall || needed <= size || needed > 64 * 1024 * 1024 || i == 4) return status >= 0 ? b : null;
                // The list may grow until the next call.
                size = needed + 4096;
            }
        }

        // First page and number of pages of each part of the physical memory.
        static List<KeyValuePair<long, long>> Ranges()
        {
            int status;
            // Current Windows versions take version 2 only, older ones version 1.
            var b = Ask(RangesQuery, 2, out status);
            int at = 16, countAt = 8;
            if (b == null) { b = Ask(RangesQuery, 1, out status); at = 8; countAt = 4; }
            if (b == null) { StandbyLog.Warn("Memory map: the memory ranges could not be read (0x" + status.ToString("X8") + ")"); return null; }
            var list = new List<KeyValuePair<long, long>>();
            int n = BitConverter.ToInt32(b, countAt);
            for (int i = 0; i < n && at + 16 <= b.Length; i++, at += 16) list.Add(new KeyValuePair<long, long>(BitConverter.ToInt64(b, at), BitConverter.ToInt64(b, at + 8)));
            return list;
        }

        static bool Pages(List<KeyValuePair<long, long>> ranges, MapCount count)
        {
            var b = Buffer(RequestHeader + PagesPerCall * MemoryMapRules.PageBytes);
            int good = 0, bad = 0, lastBad = 0;
            foreach (var r in ranges)
                for (long first = r.Key, end = r.Key + r.Value; first < end; first += PagesPerCall)
                {
                    int n = (int)Math.Min(PagesPerCall, end - first);
                    int length = RequestHeader + n * MemoryMapRules.PageBytes, needed;
                    Array.Clear(b, 0, length);
                    Put(b, 0, 1u);
                    Put(b, 4, 1u);
                    Put(b, 8, (long)n);
                    for (int i = 0; i < n; i++) Put(b, RequestHeader + i * MemoryMapRules.PageBytes + 8, first + i);
                    int status = Superfetch(PfnQuery, b, length, out needed);
                    if (status < 0) { bad++; lastBad = status; if (good == 0 && bad >= 3) break; continue; }
                    good++;
                    MemoryMapRules.Add(count, b, RequestHeader, n, Environment.SystemPageSize);
                }
            if (bad > 0) StandbyLog.Warn("Memory map: " + bad + " of " + (good + bad) + " parts of the memory could not be read (0x" + lastBad.ToString("X8") + ")");
            return good > 0;
        }

        // ---------- names ----------

        static Dictionary<ulong, string> FileNames(ICollection<ulong> wanted)
        {
            var none = new Dictionary<ulong, string>();
            IntPtr device, text = Marshal.StringToHGlobalUni("\\Device\\FileInfo"), name = Marshal.AllocHGlobal(Marshal.SizeOf<UNICODE_STRING>());
            IO_STATUS_BLOCK io;
            int status;
            try
            {
                Marshal.StructureToPtr(new UNICODE_STRING { Length = 32, MaximumLength = 34, Buffer = text }, name, false);
                var oa = new OBJECT_ATTRIBUTES { Length = Marshal.SizeOf<OBJECT_ATTRIBUTES>(), Name = name, Attributes = 0x40 };
                // FILE_GENERIC_READ, all sharing, FILE_SYNCHRONOUS_IO_NONALERT
                status = NtOpenFile(out device, 0x120089, ref oa, out io, 7, 0x20);
            }
            finally { Marshal.FreeHGlobal(name); Marshal.FreeHGlobal(text); }
            if (status < 0) { StandbyLog.Warn("Memory map: no file names, the FileInfo driver did not open (0x" + status.ToString("X8") + ")"); return none; }
            try
            {
                // 16 is what current Windows versions take; 15 and 12 are for older ones.
                foreach (uint version in new uint[] { 16, 15, 12 })
                {
                    long size = 32 * 1024 * 1024;
                    for (int attempt = 0; attempt < 4 && size <= MostListBytes; attempt++)
                    {
                        var b = Buffer((int)size);
                        status = NtDeviceIoControlFile(device, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out io, EnumerateFiles, new uint[] { version, 3, 1 }, 12, Address(b), (uint)size);
                        GC.KeepAlive(b);
                        long got = io.Information.ToInt64();
                        if (status >= 0) return MemoryMapRules.Names(b, (int)Math.Min(got, size), wanted, Drives());
                        if (status != Overflow && status != TooSmall) break;
                        size = (got > size ? got : size * 2) + 16 * 1024 * 1024;
                    }
                    if (status == Overflow || status == TooSmall) break;
                }
                StandbyLog.Warn("Memory map: the file names could not be read (0x" + status.ToString("X8") + ")");
                return none;
            }
            finally { NtClose(device); }
        }

        // From a volume's device path, or its serial number (serials), to its drive letter.
        internal static Func<string, uint, string> Drives(bool serials = true)
        {
            var byPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var bySerial = new Dictionary<uint, string>();
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable) continue;
                    string letter = d.Name.TrimEnd('\\');
                    var sb = new StringBuilder(1024);
                    if (QueryDosDeviceW(letter, sb, sb.Capacity) > 0) byPath[sb.ToString()] = letter;
                    uint serial;
                    if (serials && GetVolumeInformationW(d.Name, IntPtr.Zero, 0, out serial, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0)) bySerial[serial] = letter;
                }
                catch (Exception ex) { StandbyLog.Debug("Memory map: drive " + d.Name + ": " + ex.Message); }
            }
            return (path, serial) =>
            {
                string l;
                return byPath.TryGetValue((path ?? "").TrimEnd('\\'), out l) || bySerial.TryGetValue(serial, out l) ? l : null;
            };
        }

        // Older Windows versions mark a program's pages with an address, which this list turns into its name.
        static Dictionary<ulong, string> Programs()
        {
            var d = new Dictionary<ulong, string>();
            int status;
            var b = Ask(SourceQuery, 8, out status);
            if (b == null) { StandbyLog.Debug("Memory map: the list of programs could not be read (0x" + status.ToString("X8") + ")"); return d; }
            const int entry = 96, process = 2;
            int n = BitConverter.ToInt32(b, 8);
            for (int i = 0, at = 16; i < n && at + entry <= b.Length; i++, at += entry)
            {
                if (BitConverter.ToInt32(b, at) != process) continue;
                string image = Encoding.ASCII.GetString(b, at + 52, 16);
                int nul = image.IndexOf('\0');
                if (nul >= 0) image = image.Substring(0, nul);
                d[BitConverter.ToUInt64(b, at + 24) & 0xFFFFFFFFFFFF] = ProgramName((uint)BitConverter.ToInt32(b, at + 4)) ?? image;
            }
            return d;
        }

        // Newer versions mark them with the process id. null: it has ended.
        static string ProgramName(ulong id)
        {
            if (id == 0 || id > int.MaxValue) return null;
            try { using (var p = Process.GetProcessById((int)id)) return p.ProcessName; } catch { return null; }
        }
    }
}
