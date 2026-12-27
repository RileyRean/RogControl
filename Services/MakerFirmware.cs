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

        // A finished text, replaced and never changed, so it can be read without the lock.
        volatile string _failed = "";
        public string Failed { get { return _failed; } }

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
            catch (Exception ex) { Problem(cls, ex); }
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
                catch (Exception ex) { Problem(cls + "." + method, ex); return null; }
            }
        }

        public IDictionary<string, object> Find(string cls, string key, uint value)
        {
            lock (_gate)
            {
                IDictionary<string, object> r = null;
                try
                {
                    using (var s = new ManagementObjectSearcher(Scope, "SELECT * FROM " + cls + " WHERE " + key + " = " + value))
                    using (var all = s.Get())
                        foreach (ManagementObject m in all) using (m) if (r == null) r = Results(m);
                }
                catch (Exception ex) { Problem(cls, ex); }
                return r;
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
                    if (h.IsInvalid) { Energy("EnergyDrv", Marshal.GetLastWin32Error()); return null; }
                    uint result, returned;
                    if (DeviceIoControl(h, ChargeMode, ref value, 4, out result, 4, out returned, IntPtr.Zero)) return result;
                    Energy("EnergyDrv call", Marshal.GetLastWin32Error());
                    return null;
                }
            }
        }

        public void Wait(int ms) { System.Threading.Thread.Sleep(ms); }

        // 2 and 3: the driver is not installed. 1 and 50: it does not know the command.
        void Energy(string what, int error)
        {
            if (error != 1 && error != 2 && error != 3 && error != 50) Fail(what);
            Once(what, "error " + error);
        }

        void Problem(string what, Exception ex)
        {
            var m = ex as ManagementException;
            if (m == null || !Absent(m.ErrorCode)) Fail(what);
            Once(what, ex.Message);
        }

        // The model does not have it. Everything else (WMI not ready yet, a time-out, a refusal of the firmware) is a failure.
        static bool Absent(ManagementStatus s)
        {
            return s == ManagementStatus.InvalidClass || s == ManagementStatus.InvalidNamespace || s == ManagementStatus.NotFound || s == ManagementStatus.InvalidMethod
                || s == ManagementStatus.MethodNotImplemented || s == ManagementStatus.MethodDisabled || s == ManagementStatus.NotSupported || s == ManagementStatus.ProviderNotCapable;
        }

        void Fail(string what) { if ((", " + _failed + ", ").IndexOf(", " + what + ", ", StringComparison.Ordinal) < 0) _failed = _failed.Length == 0 ? what : _failed + ", " + what; }

        // A model without a method answers the same way every few seconds.
        void Once(string what, string why) { if (_logged.Add(what)) Log.Debug("Laptop firmware, " + what + ": " + why); }
    }
}
