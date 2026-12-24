using System;
using System.Collections.Generic;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RogControl.Services
{
    // The firmware calls of the brand files on Windows: WMI classes in root\WMI and Lenovo's energy driver. One call at a time:
    // MSI's firmware does not cope with two (Linux msi-wmi-platform), and the others are not known to.
    public sealed class MakerFirmware : IMakerFirmware
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, ref uint inBuf, uint inSize, out uint outBuf, uint outSize, out uint returned, IntPtr ov);

        // Lenovo Legion Toolkit, Drivers.cs: IOCTL_ENERGY_BATTERY_CHARGE_MODE.
        const uint ChargeMode = 0x831020F8;
        const string Scope = @"root\WMI";

        readonly object _gate = new object();
        // Null: the class or its instance is not there.
        readonly Dictionary<string, ManagementObject> _instances = new Dictionary<string, ManagementObject>();
        readonly HashSet<string> _logged = new HashSet<string>();

        public bool Has(string cls) { lock (_gate) return Instance(cls) != null; }

        ManagementObject Instance(string cls)
        {
            ManagementObject o;
            if (_instances.TryGetValue(cls, out o)) return o;
            try
            {
                using (var s = new ManagementObjectSearcher(Scope, "SELECT * FROM " + cls))
                using (var all = s.Get())
                    foreach (ManagementObject m in all) { if (o == null) o = m; else m.Dispose(); }
            }
            catch (Exception ex) { Once(cls, ex.Message); }
            _instances[cls] = o;
            return o;
        }

        public IDictionary<string, object> Call(string cls, string method, params (string Name, object Value)[] args)
        {
            lock (_gate)
            {
                var o = Instance(cls);
                if (o == null) return null;
                try
                {
                    ManagementBaseObject input = null;
                    if (args.Length > 0)
                    {
                        input = o.GetMethodParameters(method);
                        foreach (var a in args) input[a.Name] = Input(a.Value);
                    }
                    using (input)
                    using (var output = o.InvokeMethod(method, input, null))
                        return Results(output);
                }
                catch (Exception ex) { Once(cls + "." + method, ex.Message); return null; }
            }
        }

        static object Input(object value)
        {
            var e = value as MakerObject;
            if (e == null) return value;
            using (var c = new ManagementClass(Scope, e.Cls, null))
            {
                var i = c.CreateInstance();
                foreach (var v in e.Values) i[v.Key] = v.Value;
                return i;
            }
        }

        static IDictionary<string, object> Results(ManagementBaseObject o)
        {
            var r = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            if (o == null) return r;
            foreach (PropertyData p in o.Properties)
            {
                var inner = p.Value as ManagementBaseObject;
                r[p.Name] = inner != null ? Results(inner) : p.Value;
            }
            return r;
        }

        public uint? Energy(uint value)
        {
            lock (_gate)
            {
                using (var h = CreateFileW(@"\\.\EnergyDrv", 0x3, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero))
                {
                    if (h.IsInvalid) { Once("EnergyDrv", "error " + Marshal.GetLastWin32Error()); return null; }
                    uint result, returned;
                    if (DeviceIoControl(h, ChargeMode, ref value, 4, out result, 4, out returned, IntPtr.Zero)) return result;
                    Once("EnergyDrv call", "error " + Marshal.GetLastWin32Error());
                    return null;
                }
            }
        }

        public void Wait(int ms) { System.Threading.Thread.Sleep(ms); }

        // A model without a method answers the same way every few seconds.
        void Once(string what, string why) { if (_logged.Add(what)) Log.Debug("Laptop firmware, " + what + ": " + why); }
    }
}
