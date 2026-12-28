using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using RogControl.Models;

namespace RogControl.Services
{
    public class ChargerInfo
    {
        public bool OnAc;
        public double Watts = double.NaN;
        public bool Weak;
        public bool Discharging;    // the battery is being used, also while plugged in
        public bool UsbC;
        public int ChargerMode = -1;
        public bool IsLow;
        public string LowReason;
        public string Text = "checking...";
    }

    // Detects a low-wattage charger:
    // 1) ASUS charger type (0x0012006C): 2 = USB-C, 1 = barrel;
    // 2) the negotiated charger contract (current x voltage) from the battery driver, when the laptop exposes it;
    // 3) optionally: AC is online but the battery keeps losing charge (charger cannot carry the load), see DrainWatch.
    public class ChargerService
    {
        static readonly Guid BatteryClass = new Guid("72631E54-78A4-11D0-BCF7-00AA00B7B32A");
        const uint IoctlTag = 0x00294040;
        const uint IoctlInfo = 0x00294044;

        string _path;
        bool _pathTried;
        int _failCount;
        bool _contractUnsupported;
        readonly DrainWatch _drain = new DrainWatch();
        int _limit = 100;
        DateTime _limitAt = DateTime.MinValue;

        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVICE_INTERFACE_DATA
        {
            public int cbSize;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [DllImport("setupapi.dll", SetLastError = true)]
        static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid guid, int index, ref SP_DEVICE_INTERFACE_DATA data);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int required, IntPtr info);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, int inSize, byte[] outBuf, int outSize, out int returned, IntPtr ov);
        [DllImport("powrprof.dll")]
        static extern uint CallNtPowerInformation(int level, IntPtr input, int inputLen, byte[] output, int outputLen);

        static string FindPath()
        {
            Guid g = BatteryClass;
            IntPtr set = SetupDiGetClassDevsW(ref g, IntPtr.Zero, IntPtr.Zero, 0x12);
            if (set == new IntPtr(-1)) return null;
            try
            {
                var d = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA)) };
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, 0, ref d)) return null;
                int need;
                SetupDiGetDeviceInterfaceDetailW(set, ref d, IntPtr.Zero, 0, out need, IntPtr.Zero);
                if (need <= 0) return null;
                IntPtr det = Marshal.AllocHGlobal(need);
                try
                {
                    Marshal.WriteInt32(det, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetailW(set, ref d, det, need, out need, IntPtr.Zero)) return null;
                    return Marshal.PtrToStringUni(det + 4);
                }
                finally { Marshal.FreeHGlobal(det); }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }

        double ReadContractWatts()
        {
            if (_contractUnsupported) return double.NaN;
            if (_path == null)
            {
                if (_pathTried) return double.NaN;
                _pathTried = true;
                _path = FindPath();
                if (_path == null) return double.NaN;
            }
            using (var h = CreateFileW(_path, 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero))
            {
                if (h.IsInvalid) return double.NaN;
                byte[] wait = new byte[4], tag = new byte[4];
                int ret;
                if (!DeviceIoControl(h, IoctlTag, wait, 4, tag, 4, out ret, IntPtr.Zero) || ret != 4) return double.NaN;
                uint t = BitConverter.ToUInt32(tag, 0);
                if (t == 0) return double.NaN;
                byte[] input = new byte[12];
                BitConverter.GetBytes(t).CopyTo(input, 0);
                BitConverter.GetBytes(11).CopyTo(input, 4);
                byte[] output = new byte[256];
                if (!DeviceIoControl(h, IoctlInfo, input, 12, output, output.Length, out ret, IntPtr.Zero))
                {
                    _failCount++;
                    if (_failCount >= 3) _contractUnsupported = true;
                    return double.NaN;
                }
                if (ret < 20) return double.NaN;
                uint cur = BitConverter.ToUInt32(output, 12), mv = BitConverter.ToUInt32(output, 16);
                if (cur == 0 || mv == 0 || cur == 0xFFFFFFFF || mv == 0xFFFFFFFF) return double.NaN;
                return cur * (double)mv / 1000000.0;
            }
        }

        // Without a separate GPU the USB-C charger is the normal one (ChargerRules).
        public static bool Slim { get { var g = GpuAdapters.Now; return ChargerRules.Slim(PcInfo.Desktop, g.Nvidia, g.Others); } }

        // The charge limit the laptop has now, asked for at most every 30 s. 100 = none, or nobody tells.
        int LimitNow(AppSettings s, AsusAcpi acpi, MakerControl maker)
        {
            if ((DateTime.Now - _limitAt).Duration().TotalSeconds < 30) return _limit;
            _limitAt = DateTime.Now;
            int v = acpi != null && acpi.IsOpen ? ChargeManager.LimitNow(s, acpi) ?? -1 : maker != null ? maker.BatteryLimitNow() : -1;
            return _limit = v > 0 && v <= 100 ? v : 100;
        }

        // gaming: a game or heavy work runs. installing: an installation or update runs. percent: the battery level.
        public ChargerInfo Read(AppSettings s, bool gaming, bool installing, int percent, AsusAcpi acpi, MakerControl maker)
        {
            var r = new ChargerInfo();
            try
            {
                byte[] b = new byte[32];
                if (CallNtPowerInformation(5, IntPtr.Zero, 0, b, b.Length) != 0) { r.Text = "state unavailable"; return r; }
                r.OnAc = b[0] != 0;
                bool discharging = b[3] != 0;
                r.Discharging = discharging;
                if (!r.OnAc)
                {
                    _drain.Reset();
                    r.Text = "none (on battery)";
                    return r;
                }
                // The battery of a desktop is a UPS, which has no charger.
                if (PcInfo.Desktop) { r.Text = "AC"; return r; }
                r.Watts = ReadContractWatts();

                if (acpi != null && acpi.IsOpen)
                {
                    int v = acpi.DeviceGet(AsusAcpi.DEV_CHARGER_MODE);
                    if (v != int.MinValue && v >= 0) r.ChargerMode = v & 0xFF;
                }
                r.UsbC = r.ChargerMode == 2;

                bool useFallback = s.LowChargerFallback && !(gaming && s.FallbackNotInGame);
                bool paused = installing && s.FallbackNotInGame;
                bool before = _drain.Weak;
                int charge = LimitNow(s, acpi, maker);
                _drain.Tick(!useFallback, paused, discharging, percent, charge, DateTime.Now);
                if (_drain.Weak != before)
                    Log.Info("Charger " + (_drain.Weak ? "counts as weak: the battery loses charge while plugged in" : "no longer counts as weak") + " (battery " + percent + " %, charge limit " + charge + " %)");

                bool known = !double.IsNaN(r.Watts);
                bool slim = Slim;
                int limit = ChargerRules.Limit(s.LowChargerWatts, slim);
                bool lowByWatts = known && r.Watts < limit;
                bool lowByUsb = ChargerRules.UsbCountsAsLow(s.UsbCCountsAsLow, r.UsbC, slim);
                r.Weak = useFallback && _drain.Weak && (!known || r.Watts < limit);
                r.IsLow = lowByWatts || lowByUsb || r.Weak;
                r.LowReason = lowByUsb ? "USB-C charger" : lowByWatts ? r.Watts.ToString("0") + " W (below " + limit + " W)" : r.Weak ? "battery drains while plugged in" : null;
                string kind = r.ChargerMode == 2 ? "USB-C" : r.ChargerMode == 1 ? "barrel" : r.ChargerMode >= 0 ? "type " + r.ChargerMode : "type unknown";
                r.Text = "AC, " + kind + ", " + (known ? r.Watts.ToString("0") + " W" : "wattage not reported by this laptop") + (r.Weak ? ", battery losing charge" : "");
                if (s.LowChargerFallback && !useFallback) r.Text += " - drain detection paused while gaming";
                else if (s.LowChargerFallback && paused && !r.Weak) r.Text += " - drain detection paused during an installation or update";
                if (!s.LowChargerFallback) r.Text += " - drain detection off";
            }
            catch (Exception ex) { r.Text = "error: " + ex.Message; }
            return r;
        }
    }
}
