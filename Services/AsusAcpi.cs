using System;
using System.Runtime.InteropServices;

namespace RogControl.Services
{
    // Talks to the ASUS ATKACPI driver (same interface MyASUS / Armoury Crate use).
    public class AsusAcpi : IDisposable
    {
        const uint DSTS = 0x53545344;
        const uint DEVS = 0x53564544;
        const uint CONTROL_CODE = 0x0022240C;
        public const uint DEV_PERF_MODE = 0x00120075;
        // Vivobook and similar models have this one instead (G-Helper AsusACPI.VivoBookMode).
        public const uint DEV_VIVO_MODE = 0x00110019;
        public const uint DEV_CPU_FAN_CURVE = 0x00110024;
        public const uint DEV_GPU_FAN_CURVE = 0x00110025;
        public const uint DEV_GPU_ECO = 0x00090020;
        public const uint DEV_GPU_MUX = 0x00090016;
        // Which outputs of the NVIDIA GPU have a monitor (G-Helper AsusACPI.GPUDisplayConnect); read with ScreenHold.Connected.
        public const uint DEV_GPU_DISPLAY = 0x00090030;
        public const uint DEV_CPU_FAN_SPEED = 0x00110013;
        public const uint DEV_GPU_FAN_SPEED = 0x00110014;
        public const uint DEV_MID_FAN_SPEED = 0x00110031;
        public const uint DEV_MID_FAN_CURVE = 0x00110032;
        public const uint DEV_CHARGER_MODE = 0x0012006C;
        // Extras (G-Helper AsusACPI.cs): memory for the AMD graphics, optimal display brightness, status LEDs (7 on, 0 off), boot sound.
        public const uint DEV_VRAM = 0x000600C4;
        public const uint DEV_OPTIMAL_BRIGHTNESS = 0x0005002A;
        public const uint DEV_STATUS_LED = 0x000600C2;
        public const uint DEV_BOOT_SOUND = 0x00130022;

        static readonly IntPtr Invalid = new IntPtr(-1);
        IntPtr _h = IntPtr.Zero;
        bool _absentLogged;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(IntPtr h, uint code, byte[] inBuf, uint inSize, byte[] outBuf, uint outSize, out uint returned, IntPtr ov);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);

        public bool IsOpen { get { return _h != IntPtr.Zero && _h != Invalid; } }

        public bool TryOpen()
        {
            if (IsOpen) return true;
            _h = CreateFileW(@"\\.\ATKACPI", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (!IsOpen)
            {
                if (PcInfo.Asus == Support.No)
                {
                    // Not an ASUS PC: expected, so one line is enough.
                    if (!_absentLogged) { _absentLogged = true; Log.Info("This PC (" + PcInfo.Maker + " " + PcInfo.Model + ") has no ASUS firmware driver; the ASUS features are off."); }
                }
                else Log.Error("Cannot open ATKACPI (error " + Marshal.GetLastWin32Error() + "). Run as admin; MyASUS/ASUS System Control Interface must be installed.");
                _h = IntPtr.Zero;
                return false;
            }
            return true;
        }

        byte[] Call(uint method, byte[] args, int outSize = 16)
        {
            if (!IsOpen) return null;
            var inb = new byte[8 + args.Length];
            BitConverter.GetBytes(method).CopyTo(inb, 0);
            BitConverter.GetBytes((uint)args.Length).CopyTo(inb, 4);
            Array.Copy(args, 0, inb, 8, args.Length);
            var outb = new byte[outSize];
            uint ret;
            if (!DeviceIoControl(_h, CONTROL_CODE, inb, (uint)inb.Length, outb, (uint)outb.Length, out ret, IntPtr.Zero)) return null;
            return outb;
        }

        public int DeviceGet(uint id)
        {
            var a = new byte[8];
            BitConverter.GetBytes(id).CopyTo(a, 0);
            var r = Call(DSTS, a);
            return r == null ? int.MinValue : BitConverter.ToInt32(r, 0) - 65536;
        }

        // The whole answer of a device that returns a list (G-Helper DeviceGetLarge), or null.
        public byte[] DeviceGetBytes(uint id)
        {
            var a = new byte[12];
            BitConverter.GetBytes(id).CopyTo(a, 0);
            return Call(DSTS, a, 64);
        }

        public int DeviceSet(uint id, int value)
        {
            var a = new byte[8];
            BitConverter.GetBytes(id).CopyTo(a, 0);
            BitConverter.GetBytes(value).CopyTo(a, 4);
            var r = Call(DEVS, a);
            return r == null ? int.MinValue : BitConverter.ToInt32(r, 0);
        }

        public int DeviceSet(uint id, byte[] data)
        {
            var a = new byte[4 + data.Length];
            BitConverter.GetBytes(id).CopyTo(a, 0);
            Array.Copy(data, 0, a, 4, data.Length);
            var r = Call(DEVS, a);
            return r == null ? int.MinValue : BitConverter.ToInt32(r, 0);
        }

        // True when the firmware answers this device id (value >= 0).
        public bool IsSupported(uint id)
        {
            if (!IsOpen) return false;
            int v = DeviceGet(id);
            return v != int.MinValue && v >= 0;
        }

        // The device of the performance mode: the Vivobook one only when the firmware answers it and not the usual one.
        bool Vivo { get { return DeviceGet(DEV_PERF_MODE) < 0 && IsSupported(DEV_VIVO_MODE); } }

        // Performance mode, 0 Balanced, 1 Turbo, 2 Silent on every model (G-Helper AsusACPI.SetPerformanceMode).
        public int GetMode() { return Vivo ? VivoMode.Swap(DeviceGet(DEV_VIVO_MODE)) : DeviceGet(DEV_PERF_MODE); }
        public int SetMode(int mode)
        {
            int r = Vivo ? DeviceSet(DEV_VIVO_MODE, VivoMode.Swap(mode)) : DeviceSet(DEV_PERF_MODE, mode);
            if (r == 1) { _askedMode = mode; _readAfterAsk = GetMode(); }
            return r;
        }

        // The last mode the firmware accepted from RogControl (-1 = none) and what it reported right after.
        int _askedMode = -1, _readAfterAsk;

        // The mode to write when only the fans go back to the firmware. read: what GetMode reports now.
        public int ModeToKeep(int read) { return ReadbackRules.ModeToKeep(read, _askedMode, _readAfterAsk); }

        // Fan speed in RPM (firmware reports units of 100 RPM), or -1 when unavailable.
        public int GetFanRpm(uint id)
        {
            if (!IsOpen) return -1;
            int raw = DeviceGet(id);
            if (raw == int.MinValue) return -1;
            int fan = raw & 0xFFFF;
            if (fan > 120 || (fan == 0 && raw < 0)) return -1;
            return fan * 100;
        }

        public void Dispose() { if (IsOpen) CloseHandle(_h); _h = IntPtr.Zero; }
    }
}
