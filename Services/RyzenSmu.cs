using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Security.AccessControl;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using RogControl.Models;

namespace RogControl.Services
{
    // Result of one SMU mailbox command. The first five values are the SMU's own answers.
    public enum SmuResult : uint
    {
        Ok = 0x01,
        Failed = 0xFF,
        UnknownCommand = 0xFE,
        RejectedPrereq = 0xFD,
        Busy = 0xFC,
        NotReady = 0x1000,
        NotSupported = 0x1001,
        Timeout = 0x1002,
        Refused = 0x1003,
        NoLock = 0x1004,
        OutOfRange = 0x1005,
        NoMarker = 0x1006
    }

    // Groups of AMD processors that share SMU mailbox addresses and command numbers.
    // Matisse and Vermeer (AM4 desktop) share everything but the Curve Optimizer, which Matisse (Zen 2) does not have.
    public enum SmuFamily { Unknown, Renoir, Mobile, StrixPoint, StrixHalo, Raphael, Matisse, Vermeer }

    // SmuLimit and its allowed ranges: Services/SmuLimitRules.cs.

    // Talks to the AMD System Management Unit (SMU) through the PawnIO driver, the same driver LibreHardwareMonitor uses for sensors.
    // The signed PawnIO module 'RyzenSMU' is taken from the LibreHardwareMonitorLib assembly RogControl already ships, so no extra binary is needed.
    // Mailbox addresses and command numbers follow G-Helper (app/Pawn/RyzenSmu.cs) and Universal x86 Tuning Utility (Scripts/AMD Backend/RyzenSmu.cs),
    // which take them from RyzenAdj and ZenStates-Core. Dragon Range (Ryzen 7000HX and 8000HX, for example the 8940HX in the G614PW)
    // uses the AM5 (Raphael) mailboxes, like Fire Range (Ryzen 9000HX), which the module reports as Granite Ridge.
    public sealed class RyzenSmu : IDisposable
    {
        const string ModuleResource = "LibreHardwareMonitor.Resources.PawnIo.RyzenSMU.bin";
        const uint IoctlLoad = 0xA1B22084;
        const uint IoctlExecute = 0xA1B22104;
        const int NameLength = 32;
        const int MailboxTimeoutMs = 200;

        static readonly object Gate = new object();
        static RyzenSmu _instance;
        // Set by Close (at exit): Shared then hands out a closed instance instead of opening the driver again.
        static bool _closed;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, uint inSize, byte[] outBuf, uint outSize, out uint returned, IntPtr ov);

        readonly object _lock = new object();
        SafeFileHandle _h;
        Mutex _pci;
        bool _disposed;

        public bool Ready { get; private set; }
        public string Error { get; private set; } = "";
        public string CpuName { get; private set; } = "";
        public uint CodeName { get; private set; } = 0xFFFFFFFF;
        public uint SmuVersion { get; private set; }
        public SmuFamily Family { get; private set; } = SmuFamily.Unknown;

        public bool CanCurve { get { return Ready && Family != SmuFamily.Unknown && Family != SmuFamily.Matisse; } }
        public bool CanReadCurve { get { return Ready && ByCcd; } }
        // The SMU counts the cores per CCD instead of straight through.
        public bool ByCcd { get { return Family == SmuFamily.Raphael || Family == SmuFamily.Vermeer; } }
        bool Am4 { get { return Family == SmuFamily.Matisse || Family == SmuFamily.Vermeer; } }
        // A desktop processor: other limits and other ranges (DesktopCeilings).
        public bool Desktop { get { return DesktopCeilings.IsDesktop(CodeName, CpuName); } }
        public bool CanLimits { get { return Ready && Family != SmuFamily.Unknown; } }

        // One shared instance, opened on first use. Callers use it off the UI thread, so a slow or missing driver cannot freeze the window.
        // After Close it stays closed: a late caller (a timer or task still running at exit) gets an instance that is not Ready.
        public static RyzenSmu Shared
        {
            get
            {
                lock (Gate)
                {
                    if (_instance == null)
                    {
                        _instance = new RyzenSmu();
                        if (_closed) { _instance.Error = "RogControl is closing; the SMU is closed."; _instance._disposed = true; }
                        else _instance.Open();
                    }
                    return _instance;
                }
            }
        }

        public static void Close()
        {
            lock (Gate)
            {
                _closed = true;
                if (_instance != null) _instance.Dispose();
                _instance = null;
            }
        }

        public static bool IsAmd()
        {
            try
            {
                if (!X86Base.IsSupported) return false;
                var r = X86Base.CpuId(0, 0);
                var b = new byte[12];
                BitConverter.GetBytes(r.Ebx).CopyTo(b, 0);
                BitConverter.GetBytes(r.Edx).CopyTo(b, 4);
                BitConverter.GetBytes(r.Ecx).CopyTo(b, 8);
                return Encoding.ASCII.GetString(b) == "AuthenticAMD";
            }
            catch { return false; }
        }

        static string ReadCpuName()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                {
                    var v = k != null ? k.GetValue("ProcessorNameString") as string : null;
                    return (v ?? "").Trim();
                }
            }
            catch { return ""; }
        }

        // Code names as numbered by the PawnIO RyzenSMU module (same list as G-Helper's CpuCodeName).
        public static string CodeNameText(uint c)
        {
            switch (c)
            {
                case 1: return "Renoir";
                case 2: return "Picasso";
                case 3: return "Matisse";
                case 6: return "Raven Ridge";
                case 10: return "Rembrandt";
                case 11: return "Vermeer";
                case 12: return "Van Gogh";
                case 13: return "Cezanne";
                case 16: return "Raphael";
                case 17: return "Granite Ridge / Fire Range";
                case 19: return "Fire Flight";
                case 22: return "Lucienne";
                case 23: return "Phoenix";
                case 24: return "Phoenix 2";
                case 25: return "Mendocino";
                case 28: return "Dragon Range";
                case 30: return "Hawk Point";
                case 31: return "Strix Point";
                case 32: return "Strix Halo";
                case 33: return "Krackan Point";
                case 34: return "Krackan Point 2";
                case 0xFFFFFFFF: return "unknown";
                default: return "code " + c;
            }
        }

        static SmuFamily FamilyOf(uint c)
        {
            switch (c)
            {
                case 1: case 13: case 22: return SmuFamily.Renoir;
                case 10: case 12: case 19: case 23: case 24: case 25: case 30: return SmuFamily.Mobile;
                case 31: case 33: case 34: return SmuFamily.StrixPoint;
                case 32: return SmuFamily.StrixHalo;
                case 16: case 17: case 28: return SmuFamily.Raphael;
                case 3: return SmuFamily.Matisse;
                case 11: return SmuFamily.Vermeer;
                default: return SmuFamily.Unknown;
            }
        }

        void Open()
        {
            CpuName = ReadCpuName();
            try
            {
                if (!IsAmd()) { Error = "This is not an AMD processor; Curve Optimizer and SMU limits are AMD only."; return; }
                byte[] module = LoadModuleBytes();
                if (module == null) { Error = "The PawnIO RyzenSMU module was not found in LibreHardwareMonitorLib."; return; }
                _h = CreateFileW(@"\\?\GLOBALROOT\Device\PawnIO", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (_h.IsInvalid)
                {
                    int err = Marshal.GetLastWin32Error();
                    Error = err == 2 || err == 3 ? "The PawnIO driver is not installed (pawnio.eu)." : err == 5 ? "Access to PawnIO was denied; run RogControl as administrator." : "PawnIO could not be opened (error " + err + ").";
                    return;
                }
                uint ret;
                if (!DeviceIoControl(_h, IoctlLoad, module, (uint)module.Length, null, 0, out ret, IntPtr.Zero))
                {
                    Error = "PawnIO refused the RyzenSMU module (error " + Marshal.GetLastWin32Error() + "). Update PawnIO.";
                    return;
                }
                ulong[] o = new ulong[1];
                CodeName = Execute("ioctl_get_code_name", null, o) ? (uint)o[0] : 0xFFFFFFFF;
                _pci = OpenPciMutex();
                // The version query talks to the SMU mailbox too: hold the PCI mutex like every other SMU call.
                bool owned = false;
                try
                {
                    if (_pci != null) { try { owned = _pci.WaitOne(1000); } catch (AbandonedMutexException) { owned = true; } }
                    SmuVersion = owned && Execute("ioctl_get_smu_version", null, o) ? (uint)o[0] : 0;
                }
                finally { if (owned) try { _pci.ReleaseMutex(); } catch { } }
                Family = FamilyOf(CodeName);
                Ready = true;
                if (Family == SmuFamily.Unknown) Error = "The SMU of this processor (" + CodeNameText(CodeName) + ") is not supported by RogControl.";
                Log.Info("AMD SMU opened: " + CpuName + ", " + CodeNameText(CodeName) + " (" + Family + " mailboxes), SMU version " + VersionText);
            }
            catch (Exception ex)
            {
                Error = "SMU access failed: " + ex.Message;
                Log.Warn(Error);
            }
        }

        // The PCI bus lock shared with LibreHardwareMonitor, HWiNFO, ZenStates and others. Without it no mailbox command is sent
        // (fail closed): another program could be in the middle of its own SMU command.
        static Mutex OpenPciMutex()
        {
            const string name = @"Global\Access_PCI";
            try { return new Mutex(false, name); }
            catch (Exception ex)
            {
                try { return MutexAcl.OpenExisting(name, MutexRights.Synchronize | MutexRights.Modify); }
                catch (Exception ex2)
                {
                    Log.Warn("PCI lock " + name + " not available (" + ex.Message + "; " + ex2.Message + "): SMU commands are refused until RogControl restarts.");
                    return null;
                }
            }
        }

        public string VersionText
        {
            get { uint v = SmuVersion; return v == 0 ? "n/a" : ((v >> 16) & 0xFF) + "." + ((v >> 8) & 0xFF) + "." + (v & 0xFF); }
        }

        public string Describe()
        {
            if (!Ready) return Error;
            return (CpuName.Length > 0 ? CpuName + ", " : "") + CodeNameText(CodeName) + ", SMU " + VersionText + (Family == SmuFamily.Unknown ? " - not supported" : "");
        }

        static byte[] LoadModuleBytes()
        {
            var asm = typeof(LibreHardwareMonitor.Hardware.Computer).Assembly;
            using (var s = asm.GetManifestResourceStream(ModuleResource))
            {
                if (s == null) return null;
                using (var ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    return ms.ToArray();
                }
            }
        }

        bool Execute(string fn, ulong[] input, ulong[] output)
        {
            if (_h == null || _h.IsInvalid || _disposed) return false;
            int inCount = input == null ? 0 : input.Length;
            var buf = new byte[NameLength + inCount * 8];
            byte[] name = Encoding.ASCII.GetBytes(fn);
            Array.Copy(name, buf, Math.Min(name.Length, NameLength - 1));
            for (int i = 0; i < inCount; i++) BitConverter.GetBytes(input[i]).CopyTo(buf, NameLength + i * 8);
            int outCount = output == null ? 0 : output.Length;
            var ob = outCount > 0 ? new byte[outCount * 8] : null;
            uint ret;
            bool ok = DeviceIoControl(_h, IoctlExecute, buf, (uint)buf.Length, ob, (uint)(ob == null ? 0 : ob.Length), out ret, IntPtr.Zero);
            if (ok && ob != null) for (int i = 0; i < outCount && (i + 1) * 8 <= ret; i++) output[i] = BitConverter.ToUInt64(ob, i * 8);
            return ok;
        }

        bool Read(uint addr, out uint value)
        {
            value = 0;
            var o = new ulong[1];
            if (!Execute("ioctl_read_smu_register", new ulong[] { addr }, o)) return false;
            value = (uint)o[0];
            return true;
        }

        bool Write(uint addr, uint value) { return Execute("ioctl_write_smu_register", new ulong[] { addr, value }, null); }

        bool Mp1(out uint cmd, out uint rsp, out uint arg)
        {
            switch (Family)
            {
                case SmuFamily.Renoir: cmd = 0x03B10528; rsp = 0x03B10564; arg = 0x03B10998; return true;
                case SmuFamily.Mobile: cmd = 0x03B10528; rsp = 0x03B10578; arg = 0x03B10998; return true;
                case SmuFamily.StrixPoint:
                case SmuFamily.StrixHalo: cmd = 0x03B10928; rsp = 0x03B10978; arg = 0x03B10998; return true;
                case SmuFamily.Matisse:
                case SmuFamily.Vermeer:
                case SmuFamily.Raphael: cmd = 0x03B10530; rsp = 0x03B1057C; arg = 0x03B109C4; return true;
                default: cmd = rsp = arg = 0; return false;
            }
        }

        // The second mailbox: PSMU in RyzenAdj, RSMU in ZenStates-Core.
        bool Psmu(out uint cmd, out uint rsp, out uint arg)
        {
            switch (Family)
            {
                case SmuFamily.Matisse:
                case SmuFamily.Vermeer:
                case SmuFamily.Raphael: cmd = 0x03B10524; rsp = 0x03B10570; arg = 0x03B10A40; return true;
                case SmuFamily.Renoir:
                case SmuFamily.Mobile:
                case SmuFamily.StrixPoint:
                case SmuFamily.StrixHalo: cmd = 0x03B10A20; rsp = 0x03B10A80; arg = 0x03B10A88; return true;
                default: cmd = rsp = arg = 0; return false;
            }
        }

        static bool WaitNonZero(Func<uint?> read, out uint value)
        {
            value = 0;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int spins = 0;
            while (sw.ElapsedMilliseconds < MailboxTimeoutMs)
            {
                uint? v = read();
                if (v == null) return false;
                if (v.Value != 0) { value = v.Value; return true; }
                spins++;
                if (spins > 256) Thread.Sleep(1);
                else if (spins > 32) Thread.Yield();
            }
            return false;
        }

        SmuResult Mailbox(bool mp1, uint msg, uint argument, out uint reply)
        {
            reply = 0;
            if (!Ready || _disposed) return SmuResult.NotReady;
            uint cmd, rsp, arg;
            if (!(mp1 ? Mp1(out cmd, out rsp, out arg) : Psmu(out cmd, out rsp, out arg))) return SmuResult.NotSupported;
            lock (_lock)
            {
                // Again inside the lock: Dispose (also under _lock) may have closed the handle and the PCI mutex meanwhile.
                if (_disposed) return SmuResult.NotReady;
                bool owned = false;
                try
                {
                    if (_pci == null) return SmuResult.NoLock;
                    try { owned = _pci.WaitOne(1000); }
                    catch (AbandonedMutexException) { owned = true; }
                    // Another program (for example a sensor tool) holds the PCI bus: do not talk over it.
                    if (!owned) return SmuResult.Busy;
                    Func<uint?> readRsp = () => { uint v; return Read(rsp, out v) ? v : (uint?)null; };
                    uint status;
                    if (!WaitNonZero(readRsp, out status)) return SmuResult.Busy;
                    if (!Write(rsp, 0)) return SmuResult.Failed;
                    if (!Write(arg, argument)) return SmuResult.Failed;
                    for (uint i = 1; i < 6; i++) if (!Write(arg + i * 4, 0)) return SmuResult.Failed;
                    if (!Write(cmd, msg)) return SmuResult.Failed;
                    if (!WaitNonZero(readRsp, out status)) return SmuResult.Timeout;
                    if (status != (uint)SmuResult.Ok) return (SmuResult)status;
                    Read(arg, out reply);
                    return SmuResult.Ok;
                }
                finally
                {
                    if (owned) try { _pci.ReleaseMutex(); } catch { }
                }
            }
        }

        // Encodings and range checks live in CurveCodec (pure, covered by the automated tests).
        // ZenStates-Core / UXTU core mask: CCD in bits 28-31, core inside the CCD in bits 20-23.
        uint CoreMask(int ccd, int core) { return CurveCodec.CoreMask(ByCcd, ccd, core); }

        // Last line of defence before the hardware: a Curve Optimizer value above 0 means more voltage than stock, and is never
        // sent, whatever the settings, profiles, tester or a damaged settings file ask for. Values below the hard floor are
        // refused too, so the 20-bit form can never wrap round into a positive number.
        public const int CurveMax = CurveCodec.Max;
        public static bool CurveAllowed(int counts) { return CurveCodec.Allowed(counts); }

        SmuResult RefuseCurve(string what, int counts)
        {
            Log.Warn("Refused to send Curve Optimizer " + what + " " + counts + ": only values from " + AppSettings.UvHardFloor + " to 0 are ever sent (never a positive value).");
            return SmuResult.Refused;
        }

        public SmuResult SetCurveAll(int counts)
        {
            if (!CurveAllowed(counts)) return RefuseCurve("all cores", counts);
            uint v = CurveCodec.EncodeAll(counts);
            if (!CurveCodec.FieldSafe(v)) return RefuseCurve("all cores", counts);
            if (!CanCurve) return Ready ? SmuResult.NotSupported : SmuResult.NotReady;
            // The crash guard records a negative value before it is sent, and a 0 the SMU accepted after.
            if (!TuningGuard.CurveSending(TuningGuard.AllCores, counts)) return SmuResult.NoMarker;
            var res = SendCurveAll(v);
            TuningGuard.CurveSent(TuningGuard.AllCores, counts, res == SmuResult.Ok);
            return res;
        }

        SmuResult SendCurveAll(uint v)
        {
            uint r;
            switch (Family)
            {
                case SmuFamily.Renoir: return Mailbox(true, 0x55, v, out r);
                case SmuFamily.Mobile:
                case SmuFamily.StrixPoint: return Mailbox(true, 0x4C, v, out r);
                case SmuFamily.StrixHalo:
                    var s = Mailbox(true, 0x4C, v, out r);
                    return s == SmuResult.Ok ? s : Mailbox(false, 0x5D, v, out r);
                case SmuFamily.Vermeer: return Mailbox(true, 0x36, v, out r);
                case SmuFamily.Raphael: return Mailbox(false, 0x07, v, out r);
                default: return SmuResult.NotSupported;
            }
        }

        static bool _layoutWarned;

        // Why this processor takes only one value for all cores, or null.
        public string PerCoreProblem { get { return CanCurve ? LayoutProblem(0, 0) : null; } }

        // Per-core values need the real CCD layout: the core mask holds the CCD in bits 28-31 and the core in bits 20-23
        // (Raphael: at most 8 cores per CCD), the other families number the cores straight through. A layout Windows did
        // not report (CpuTopology's estimate puts every core in CCD 0), or one that does not fit, could put a value on the
        // wrong core, so it is refused. Null when the core may be addressed.
        string LayoutProblem(int ccd, int core)
        {
            if (!CpuTopology.LayoutKnown) return "the CPU core layout is not known (Windows did not report it), so the right core cannot be addressed";
            var ccds = CpuTopology.Ccds;
            string off = CurveLayout.Problem(CodeName, ccds.Select(c => c.CoreCount).ToList());
            if (off != null) return off;
            if (ByCcd)
            {
                if (ccd < 0 || ccd >= ccds.Count || ccd > 15) return "CCD " + ccd + " is not in the core layout (" + ccds.Count + " CCDs)";
                if (core < 0 || core >= ccds[ccd].CoreCount || core > 7) return "core " + core + " of CCD " + ccd + " does not fit the core layout (" + ccds[ccd].CoreCount + " cores in that CCD, at most 8 per CCD)";
            }
            else if (ccd != 0 || core < 0 || core >= CpuTopology.Cores.Count || core > 0xFF) return "core " + core + " is not in the core layout (" + CpuTopology.Cores.Count + " cores)";
            return null;
        }

        public SmuResult SetCurveCore(int ccd, int core, int counts)
        {
            // 20-bit two's complement, as UXTU (BuildCoperArg) and RyzenAdj encode it. The low 16 bits are the same as G-Helper's
            // 16-bit form, so the value is right whether the SMU reads 16 or 20 bits; the core mask starts at bit 20.
            if (!CurveAllowed(counts)) return RefuseCurve("core", counts);
            uint field = CurveCodec.EncodeCoreField(counts);
            // Check the encoded field once more: 0, or a 20-bit negative number (bit 19 set). Anything else is never sent.
            if (!CurveCodec.FieldSafe(field)) return RefuseCurve("core", counts);
            if (!CanCurve) return Ready ? SmuResult.NotSupported : SmuResult.NotReady;
            string layout = LayoutProblem(ccd, core);
            if (layout != null)
            {
                string m = "Refused to send Curve Optimizer core value " + counts + " (CCD " + ccd + ", core " + core + "): " + layout + ". Use the all-core value instead.";
                if (!_layoutWarned) { _layoutWarned = true; Log.Warn(m); } else Log.Debug(m);
                return SmuResult.Refused;
            }
            uint mask = CoreMask(ccd, core);
            uint v = mask | field;
            if (!TuningGuard.CurveSending(mask, counts)) return SmuResult.NoMarker;
            var res = SendCurveCore(v);
            TuningGuard.CurveSent(mask, counts, res == SmuResult.Ok);
            return res;
        }

        SmuResult SendCurveCore(uint v)
        {
            uint r;
            switch (Family)
            {
                case SmuFamily.Renoir: return Mailbox(true, 0x54, v, out r);
                case SmuFamily.Mobile:
                case SmuFamily.StrixPoint:
                case SmuFamily.StrixHalo: return Mailbox(true, 0x4B, v, out r);
                case SmuFamily.Vermeer: return Mailbox(true, 0x35, v, out r);
                case SmuFamily.Raphael: return Mailbox(false, 0x06, v, out r);
                default: return SmuResult.NotSupported;
            }
        }

        // Reads the Curve Optimizer value of one core (AM5 / Dragon Range / Fire Range: RSMU 0xD5, Vermeer: 0x7C; 'get-coper-options' in UXTU).
        // The reply format is not verified on this laptop; 16-bit and 20-bit two's complement answers are both decoded.
        public SmuResult GetCurveCore(int ccd, int core, out int counts)
        {
            counts = 0;
            if (!ByCcd) return SmuResult.NotSupported;
            uint r;
            var s = Mailbox(false, Family == SmuFamily.Vermeer ? 0x7Cu : 0xD5u, CoreMask(ccd, core), out r);
            if (s != SmuResult.Ok) return s;
            counts = CurveCodec.Decode(r);
            return SmuResult.Ok;
        }

        // The limits the CPU works with right now, from the SMU's PM table (what G-Helper reads, Pawn/RyzenSmu.cs GetPowerLimits).
        // Watts for Stapm/Fast/Slow, degrees C for Tctl. Null when the table cannot be read or its layout is not known.
        public class PmLimits
        {
            public uint Version;
            public double Stapm, Fast, Slow, Tctl;
        }

        // The highest power limits for this processor (SmuCeilings), raised once to what it already ran with when RogControl
        // first looked, before RogControl sent any limit (FactoryLimits remembers that). G614PW: 125, 125, 145 W.
        SmuCeiling? _ceiling;
        public SmuCeiling Ceiling
        {
            get
            {
                lock (_lock)
                {
                    if (_ceiling.HasValue) return _ceiling.Value;
                    var c = SmuCeilings.For(CodeName, CpuName);
                    if (Family != SmuFamily.Raphael && CanLimits)
                    {
                        var pm = ReadPmLimits();
                        var before = FactoryLimits.Keep(CpuName, 3, pm == null ? null : new[] { pm.Stapm, pm.Slow, pm.Fast }, TuningGuard.LimitsActive);
                        var preset = c;
                        if (pm != null) c = SmuCeilings.WithFactory(preset, pm.Stapm, pm.Slow, pm.Fast);
                        if (before != null) c = SmuCeilings.Higher(c, SmuCeilings.WithFactory(preset, before[0], before[1], before[2]));
                    }
                    _ceiling = c;
                    return c;
                }
            }
        }

        // The highest value of a limit for this processor.
        public int Highest(SmuLimit l) { return Desktop ? DesktopCeilings.For(CodeName, CpuName).Of(l) : Ceiling.Of(l); }

        // Not for desktop processors: their table has another layout.
        public PmLimits ReadPmLimits()
        {
            if (!Ready || _disposed || Desktop) return null;
            lock (_lock)
            {
                if (_disposed) return null;
                bool owned = false;
                try
                {
                    // Updating the PM table is a mailbox command as well: never without the PCI lock.
                    if (_pci == null) return null;
                    try { owned = _pci.WaitOne(1000); } catch (AbandonedMutexException) { owned = true; }
                    if (!owned) return null;
                    var res = new ulong[2];
                    if (!Execute("ioctl_resolve_pm_table", null, res)) return null;
                    uint ver = (uint)res[0];
                    Execute("ioctl_update_pm_table", null, null);
                    Thread.Sleep(100);
                    if (!Execute("ioctl_update_pm_table", null, null)) return null;
                    Thread.Sleep(200);
                    var words = new ulong[64];
                    if (!Execute("ioctl_read_pm_table", null, words)) return null;
                    var f = new float[128];
                    Buffer.BlockCopy(words, 0, f, 0, 512);
                    if (f[0] <= 0f) return null;
                    // Index of tctl in the table (G-Helper GetTctlIndex, from RyzenAdj): 22 for Raven and Strix Halo, 10 for the
                    // AM5 layout (Raphael, Dragon Range 0x54xxxx, Granite Ridge, Fire Range 0x62xxxx), 16 for the other mobile tables.
                    uint hi = ver >> 16;
                    int t = hi == 0x1E || hi == 0x64 ? 22 : hi == 0x54 || hi == 0x62 ? 10 : 16;
                    return new PmLimits { Version = ver, Stapm = f[0], Fast = f[2], Slow = f[4], Tctl = f[t] };
                }
                catch (Exception ex) { Log.Debug("PM table read failed: " + ex.Message); return null; }
                finally { if (owned) try { _pci.ReleaseMutex(); } catch { } }
            }
        }

        // Factory (fused) limits the SMU reports on AM5 / Dragon Range / Fire Range. Command numbers from Universal x86 Tuning
        // Utility's AM5 table: get-pbo-fused-vrmsoc-current 0xD9, -apu-slow-limit 0xDA, -vrmtdc-limit 0xDB, -slow-limit 0xDC,
        // -tctl-temp 0xDE (all on the second mailbox). Only these read commands are allowed here; the reply format is not verified.
        public static readonly uint[] FusedQueries = { 0xD9, 0xDA, 0xDB, 0xDC, 0xDE };

        public SmuResult ReadFused(uint msg, out uint reply)
        {
            reply = 0;
            if (Family != SmuFamily.Raphael || Array.IndexOf(FusedQueries, msg) < 0) return SmuResult.NotSupported;
            return Mailbox(false, msg, 0, out reply);
        }

        public bool Supports(SmuLimit l)
        {
            if (!CanLimits) return false;
            if (Desktop) return DesktopCeilings.For(CodeName, CpuName).Of(l) > 0;
            if (l == SmuLimit.Ppt) return false;
            if (l == SmuLimit.Tdc || l == SmuLimit.Edc) return Family == SmuFamily.Raphael;
            return true;
        }

        // Last guard before the hardware, whatever the window or a power-limits file asks for: power 1..145 W,
        // Tctl 60..95 C, currents 1..240 A (the tab's own ranges, UXTU's Dragon/Fire Range 'Extreme' preset).
        public const int MaxPowerW = SmuLimitRules.MaxPowerW, MinTctlC = SmuLimitRules.MinTctlC, MaxTctlC = SmuLimitRules.MaxTctlC, MaxCurrentA = SmuLimitRules.MaxCurrentA;

        public static bool LimitAllowed(SmuLimit l, int value) { return SmuLimitRules.Allowed(l, value); }

        // value: watts for Stapm/Fast/Slow, degrees C for Tctl, amperes for Tdc/Edc.
        public SmuResult SetLimit(SmuLimit l, int value)
        {
            if (!Supports(l)) return SmuResult.NotSupported;
            if (Desktop) return SetDesktopLimit(l, value);
            if (!LimitAllowed(l, value))
            {
                Log.Warn("Refused to send SMU limit " + l + " = " + value + ": outside the allowed range (power up to " + MaxPowerW + " W, Tctl " + MinTctlC + "-" + MaxTctlC + " C, current up to " + MaxCurrentA + " A).");
                return SmuResult.OutOfRange;
            }
            // Other processors than the desktop-class ones take less than the general range.
            if (Family != SmuFamily.Raphael && value > Ceiling.Of(l))
            {
                Log.Warn("Refused to send SMU limit " + l + " = " + value + ": the highest for this processor is " + Ceiling.Of(l) + " W.");
                return SmuResult.OutOfRange;
            }
            uint milli = (uint)Math.Max(0, value) * 1000;
            uint r;
            bool raphael = Family == SmuFamily.Raphael;
            // Recorded (and the crash-guard marker written) before the write: the SMU keeps the limit until Windows restarts.
            bool noted = TuningGuard.LimitsSending();
            if (!noted) return SmuResult.NoMarker;
            // 0x14, 0x15, 0x16 and 0x19 are the same on Renoir, Lucienne and Cezanne (UXTU Socket_FP6_AM4, G-Helper SetStapm, SetFast,
            // SetSlow and SetThm).
            switch (l)
            {
                case SmuLimit.Stapm: return Mailbox(true, raphael ? 0x4Fu : 0x14u, milli, out r);
                case SmuLimit.Fast: return Mailbox(true, raphael ? 0x3Eu : 0x15u, milli, out r);
                case SmuLimit.Slow: return Mailbox(true, raphael ? 0x5Fu : 0x16u, milli, out r);
                case SmuLimit.Tctl: return Mailbox(true, raphael ? 0x3Fu : 0x19u, (uint)Math.Max(0, value), out r);
                case SmuLimit.Tdc:
                {
                    var a = Mailbox(true, 0x3C, milli, out r);
                    var b = Mailbox(false, 0x57, milli, out r);
                    return a == SmuResult.Ok ? a : b;
                }
                case SmuLimit.Edc:
                {
                    var a = Mailbox(true, 0x3D, milli, out r);
                    var b = Mailbox(false, 0x58, milli, out r);
                    return a == SmuResult.Ok ? a : b;
                }
            }
            return SmuResult.NotSupported;
        }

        // AM4 and AM5 desktop processors (UXTU's Socket_AM4_V2 and Socket_AM5_V1 tables). Both mailboxes know each limit; the second
        // one is asked only when the first refuses.
        SmuResult SetDesktopLimit(SmuLimit l, int value)
        {
            var most = DesktopCeilings.For(CodeName, CpuName);
            if (!DesktopCeilings.Allowed(most, l, value))
            {
                Log.Warn("Refused to send SMU limit " + l + " = " + value + ": outside the range for " + CpuName + " (up to " + most.Of(l) + ").");
                return SmuResult.OutOfRange;
            }
            uint first, second;
            switch (l)
            {
                case SmuLimit.Ppt: first = Am4 ? 0x3Du : 0x3Eu; second = Am4 ? 0x53u : 0x56u; break;
                case SmuLimit.Tdc: first = Am4 ? 0x3Bu : 0x3Cu; second = Am4 ? 0x54u : 0x57u; break;
                case SmuLimit.Edc: first = Am4 ? 0x3Cu : 0x3Du; second = Am4 ? 0x55u : 0x58u; break;
                case SmuLimit.Tctl: first = Am4 ? 0x3Eu : 0x3Fu; second = Am4 ? 0x56u : 0x59u; break;
                default: return SmuResult.NotSupported;
            }
            uint arg = (uint)value * (l == SmuLimit.Tctl ? 1u : 1000u), r;
            bool noted = TuningGuard.LimitsSending();
            if (!noted) return SmuResult.NoMarker;
            var a = Mailbox(true, first, arg, out r);
            if (a == SmuResult.Ok) return a;
            var b = Mailbox(false, second, arg, out r);
            // The first answer when it may have arrived after all.
            return b == SmuResult.Ok || (a != SmuResult.Failed && a != SmuResult.Timeout) ? b : a;
        }

        // True when a limit certainly did not reach the SMU. Failed and Timeout are not certain, and the current limits send
        // two commands but report one answer.
        public static bool LimitNotSent(SmuLimit l, SmuResult r)
        {
            if (l == SmuLimit.Tdc || l == SmuLimit.Edc) return r == SmuResult.OutOfRange || r == SmuResult.NotReady || r == SmuResult.NoMarker;
            return r != SmuResult.Ok && r != SmuResult.Failed && r != SmuResult.Timeout;
        }

        public static string Text(SmuResult r)
        {
            switch (r)
            {
                case SmuResult.Ok: return "accepted";
                case SmuResult.Failed: return "failed";
                case SmuResult.UnknownCommand: return "unknown command (this CPU or firmware does not offer it)";
                case SmuResult.RejectedPrereq: return "rejected (prerequisite missing, for example locked by the BIOS)";
                case SmuResult.Busy: return "SMU busy";
                case SmuResult.NotReady: return "SMU not available";
                case SmuResult.NotSupported: return "not supported on this CPU";
                case SmuResult.Timeout: return "no answer (timeout)";
                case SmuResult.Refused: return "refused by RogControl (only 0 or negative values are sent, and per-core values only with a known core layout; see the log)";
                case SmuResult.NoLock: return "refused by RogControl (the PCI lock Global\\Access_PCI is not available, so the SMU is not used)";
                case SmuResult.OutOfRange: return "refused by RogControl (value outside the allowed range)";
                case SmuResult.NoMarker: return "not sent, " + TuningGuard.NoMarker;
                default: return "answer 0x" + ((uint)r).ToString("X");
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                Ready = false;
                if (_h != null) _h.Dispose();
                if (_pci != null) _pci.Dispose();
            }
        }
    }
}
