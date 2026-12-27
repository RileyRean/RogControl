using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Security.AccessControl;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace RogControl.Services
{
    // Power limits (PL1, PL2) and voltage offsets of Intel processors, through the PawnIO driver like RyzenSmu. What may be sent is
    // decided in IntelRules.cs. LibreHardwareMonitor's Intel module can only read, so RogControl brings PawnIO's own signed module
    // (Assets/PawnIO/IntelMSR.bin, see CREDITS.md); the driver refuses a module without the signature of its author.
    // The processor forgets both at a restart.
    public sealed class IntelCpu : IDisposable
    {
        const uint IoctlLoad = 0xA1B22084, IoctlExecute = 0xA1B22104;
        const int NameLength = 32;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, uint inSize, byte[] outBuf, uint outSize, out uint returned, IntPtr ov);

        static readonly object Gate = new object();
        static IntelCpu _instance;
        static bool _closed;

        readonly object _lock = new object();
        SafeFileHandle _h;
        Mutex _msr;
        IntelRegisters _registers;
        bool _disposed;
        IntelLimits _highest;
        // The offsets the maker had set, for 'back to the values before RogControl'.
        int _coreBefore, _cacheBefore;
        bool _beforeKnown;

        public bool Ready { get; private set; }
        public string Error { get; private set; } = "";
        public string Name { get; private set; } = "";
        public bool CanLimits { get; private set; }
        public bool CanUndervolt { get; private set; }
        // Null when they could not be read.
        public IntelLimits? Firmware { get; private set; }
        // What the maker had set: Firmware, unless RogControl's own limits were already on the processor then. Null when not known.
        public IntelLimits? MakerLimits { get; private set; }
        // Where the processor slows itself down, null when it was not read.
        public int? TjMax { get; private set; }
        public IntelLimits Highest { get { return _highest; } }

        public static bool IsIntel()
        {
            try
            {
                if (!X86Base.IsSupported) return false;
                var r = X86Base.CpuId(0, 0);
                return r.Ebx == 0x756E6547 && r.Edx == 0x49656E69 && r.Ecx == 0x6C65746E; // GenuineIntel
            }
            catch { return false; }
        }

        // One shared instance, opened on first use and off the UI thread. After Close it stays closed.
        public static IntelCpu Shared
        {
            get
            {
                lock (Gate)
                {
                    if (_instance == null)
                    {
                        _instance = new IntelCpu();
                        if (_closed) { _instance.Error = "RogControl is closing."; _instance._disposed = true; }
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

        void Open()
        {
            try
            {
                if (!IsIntel()) { Error = "This is not an Intel processor."; return; }
                using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                    Name = ((k == null ? null : k.GetValue("ProcessorNameString") as string) ?? "").Trim();
                int family, model;
                IntelRules.Identify(unchecked((uint)X86Base.CpuId(1, 0).Eax), out family, out model);
                bool limits = IntelRules.CanLimits(family, model), volt = IntelRules.CanUndervolt(family, model);
                if (!limits)
                {
                    // Known for certain without the driver, so it is not opened at all.
                    Ready = true;
                    Error = "RogControl does not know this Intel processor (family " + family + ", model 0x" + model.ToString("X") + "), so it changes nothing on it.";
                    Log.Info(Error);
                    return;
                }
                byte[] module;
                using (var s = typeof(IntelCpu).Assembly.GetManifestResourceStream("RogControl.IntelMSR.bin"))
                using (var ms = new MemoryStream()) { s.CopyTo(ms); module = ms.ToArray(); }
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
                    Error = "PawnIO refused the IntelMSR module (error " + Marshal.GetLastWin32Error() + "). Update PawnIO.";
                    return;
                }
                _msr = OpenMutex();
                if (_msr == null) { Error = "The register lock shared with other hardware tools is not available."; return; }
                _registers = new IntelRegisters(Read, Write);
                try { Firmware = Locked(() => _registers.ReadLimits()); }
                catch (IntelException ex) { Log.Warn("Intel power limits could not be read: " + ex.Message); }
                try { TjMax = Locked(() => _registers.ReadTjMax()); }
                catch (IntelException ex) { Log.Debug("Intel TjMax not read: " + ex.Message); }
                _highest = IntelRules.Highest(Name, Firmware);
                bool ours = TuningGuard.LimitsActive;
                if (!ours) MakerLimits = Firmware;
                if (Firmware.HasValue)
                {
                    var before = FactoryLimits.Keep(Name, 2, new double[] { Firmware.Value.Pl1, Firmware.Value.Pl2 }, ours);
                    if (before != null)
                    {
                        var stored = new IntelLimits(before[0], before[1]);
                        _highest = IntelRules.Higher(_highest, IntelRules.Highest(Name, stored));
                        if (ours && stored.Pl1 > 0 && stored.Pl2 > 0) MakerLimits = stored;
                    }
                }
                CanLimits = Firmware.HasValue;
                CanUndervolt = volt;
                Ready = true;
                Log.Info("Intel processor opened: " + Name + " (model 0x" + model.ToString("X") + "), " + (Firmware.HasValue ? "PL1 " + Firmware.Value.Pl1 + " W, PL2 " + Firmware.Value.Pl2 + " W now" : "power limits not readable")
                    + ", at most " + _highest.Pl1 + " and " + _highest.Pl2 + " W" + (TjMax.HasValue ? ", TjMax " + TjMax + " C" : "") + "; voltage offset " + (volt ? "known" : "not offered for this model"));
            }
            catch (Exception ex)
            {
                Error = "Intel register access failed: " + ex.Message;
                Log.Warn(Error);
            }
        }

        // The lock other hardware tools use for these registers. Without it nothing is read or written.
        static Mutex OpenMutex()
        {
            const string name = @"Global\Access_MSR";
            try { return new Mutex(false, name); }
            catch
            {
                try { return MutexAcl.OpenExisting(name, MutexRights.Synchronize | MutexRights.Modify); }
                catch (Exception ex) { Log.Warn("Lock " + name + " not available: " + ex.Message); return null; }
            }
        }

        T Locked<T>(Func<T> work)
        {
            lock (_lock)
            {
                if (_disposed || _registers == null) throw new IntelException("the processor's registers are not available");
                bool owned = false;
                try
                {
                    try { owned = _msr.WaitOne(1000); } catch (AbandonedMutexException) { owned = true; }
                    if (!owned) throw new IntelException("another program is using the processor's registers");
                    return work();
                }
                finally { if (owned) try { _msr.ReleaseMutex(); } catch { } }
            }
        }

        ulong Read(uint msr)
        {
            var o = new byte[8];
            uint ret;
            if (!Execute("ioctl_read_msr", new ulong[] { msr }, o, out ret) || ret < 8) throw new IntelException("register 0x" + msr.ToString("X") + " could not be read");
            return BitConverter.ToUInt64(o, 0);
        }

        void Write(uint msr, ulong value)
        {
            uint ret;
            if (!Execute("ioctl_write_msr", new[] { msr, value }, null, out ret)) throw new IntelException("Windows or the firmware refused the write to register 0x" + msr.ToString("X"));
        }

        bool Execute(string fn, ulong[] input, byte[] output, out uint ret)
        {
            var buf = new byte[NameLength + input.Length * 8];
            Encoding.ASCII.GetBytes(fn).CopyTo(buf, 0);
            for (int i = 0; i < input.Length; i++) BitConverter.GetBytes(input[i]).CopyTo(buf, NameLength + i * 8);
            return DeviceIoControl(_h, IoctlExecute, buf, (uint)buf.Length, output, output == null ? 0 : (uint)output.Length, out ret, IntPtr.Zero);
        }

        // "accepted" or why not. maybeSent: the processor may have taken it.
        public string SetLimits(int? pl1, int? pl2, out bool maybeSent)
        {
            maybeSent = false;
            if (!CanLimits) return Error.Length > 0 ? Error : "not available on this processor";
            // Recorded before the write, like every other limit.
            if (!TuningGuard.LimitsSending()) return "not sent, " + TuningGuard.NoMarker;
            try
            {
                Locked(() => { _registers.WriteLimits(pl1, pl2, _highest); return 0; });
                maybeSent = true;
                return "accepted";
            }
            catch (IntelException ex) { maybeSent = ex.MaybeChanged; return ex.Message; }
        }

        // What the processor has now, null when it does not answer. Only read.
        public IntelLimits? LimitsNow()
        {
            if (!CanLimits) return null;
            try { return Locked(() => (IntelLimits?)_registers.ReadLimits()); }
            catch (IntelException ex) { Log.Debug("Intel power limits not read: " + ex.Message); return null; }
        }

        // {cores, cache} in millivolts.
        public int[] VoltageNow()
        {
            if (!CanUndervolt) return null;
            try { return Locked(() => new[] { _registers.ReadMv(IntelRegisters.Core), _registers.ReadMv(IntelRegisters.Cache) }); }
            catch (IntelException ex) { Log.Debug("Intel voltage offsets not read: " + ex.Message); return null; }
        }

        // The offset of the cores and of the cache, in millivolts. Null when both are in use, otherwise the problem.
        public string SetVoltage(int coreMv, int cacheMv)
        {
            if (!IntelRules.MvAllowed(coreMv) || !IntelRules.MvAllowed(cacheMv))
            {
                Log.Warn("Refused to send voltage offsets " + coreMv + " and " + cacheMv + " mV: only " + IntelRules.MinMv + " to 0 is ever sent.");
                return "refused by RogControl (only " + IntelRules.MinMv + " to 0 mV is ever sent)";
            }
            if (!CanUndervolt) return Error.Length > 0 ? Error : "not available on this processor";
            bool ours = TuningGuard.CurveActive;
            try
            {
                return Locked(() =>
                {
                    if (!_beforeKnown)
                    {
                        // Values RogControl sent earlier in this Windows start are not the maker's.
                        _coreBefore = ours ? 0 : Maker(IntelRegisters.Core);
                        _cacheBefore = ours ? 0 : Maker(IntelRegisters.Cache);
                        _beforeKnown = true;
                    }
                    return Send(coreMv, cacheMv);
                });
            }
            catch (IntelException ex) { return ex.Message; }
        }

        // Back to what the maker had set, normally 0.
        public string ResetVoltage()
        {
            // Nothing of RogControl's is on the processor: a 0 would only remove an undervolt the maker or the BIOS has set.
            if (CanUndervolt && !_beforeKnown && !TuningGuard.CurveActive) return null;
            // Sent before RogControl restarted: the maker's values are not known any more; then 0, the processor's own voltage.
            string r = SetVoltage(_beforeKnown ? _coreBefore : 0, _beforeKnown ? _cacheBefore : 0);
            if (r == null) TuningGuard.CurveSent(TuningGuard.AllCores, 0, true);
            return r;
        }

        // A raised voltage in the BIOS is not RogControl's to send again: 0 then.
        int Maker(byte plane) { return Math.Max(IntelRules.MinMv, Math.Min(0, _registers.ReadMv(plane))); }

        string Send(int coreMv, int cacheMv)
        {
            bool before = TuningGuard.CurveActive, changed = false;
            // Back to the maker's own values is always allowed.
            bool undo = coreMv == _coreBefore && cacheMv == _cacheBefore;
            if ((coreMv < 0 || cacheMv < 0) && !TuningGuard.VoltageSending("voltage offset cores " + coreMv + " mV, cache " + cacheMv + " mV") && !undo) return "not sent, " + TuningGuard.NoMarker;
            try
            {
                // Both planes hang on the same rail on most models, so one alone often changes nothing.
                _registers.WriteMv(IntelRegisters.Core, coreMv);
                changed = true;
                _registers.WriteMv(IntelRegisters.Cache, cacheMv);
                if (coreMv == 0 && cacheMv == 0) TuningGuard.CurveSent(TuningGuard.AllCores, 0, true);
                return null;
            }
            catch (IntelException ex)
            {
                // Nothing arrived: a crash from now on has nothing to do with it.
                if (!before && !changed && !ex.MaybeChanged) TuningGuard.CurveSent(TuningGuard.AllCores, 0, true);
                return (changed ? "cores accepted, cache " : "") + ex.Message;
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                Ready = CanLimits = CanUndervolt = false;
                if (_h != null) _h.Dispose();
                if (_msr != null) _msr.Dispose();
            }
        }
    }
}
