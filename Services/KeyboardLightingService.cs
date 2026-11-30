using System;
using System.Management;
using RogControl.Models;

namespace RogControl.Services
{
    public class KeyboardLightingService
    {
        const string WmiClass = "AsusAtkWmi_WMNB";

        static uint Id(string text)
        {
            return Convert.ToUInt32((text ?? "").Trim().Replace("0x", ""), 16);
        }

        static ManagementBaseObject Invoke(string method, uint device, byte[] data)
        {
            using var mc = new ManagementClass(WmiClass);
            var p = mc.GetMethodParameters(method);
            p["Devices"] = device;
            if (data != null) p["Data"] = data;
            return mc.InvokeMethod(method, p, null);
        }

        public string Test(AppSettings s)
        {
            try
            {
                var rgb = Invoke("DSTS", Id(s.KeyboardRgbDeviceId), null);
                var bright = Invoke("DSTS", Id(s.KeyboardBrightnessDeviceId), null);
                object a = rgb == null ? "null" : rgb.Properties["result"].Value;
                object b = bright == null ? "null" : bright.Properties["result"].Value;
                return "WMI responded. RGB device " + s.KeyboardRgbDeviceId + " -> " + a + "; brightness device " + s.KeyboardBrightnessDeviceId + " -> " + b;
            }
            catch (Exception ex) { return "FAIL: " + ex.Message; }
        }

        public string Apply(AppSettings s)
        {
            try
            {
                int mode = s.KeyboardLightingMode == "breathing" ? 1 : s.KeyboardLightingMode == "cycle" ? 2 : s.KeyboardLightingMode == "rainbow" ? 3 : s.KeyboardLightingMode == "strobe" ? 10 : 0;
                byte speed = (byte)Math.Max(0, Math.Min(2, s.KeyboardSpeed));
                var rgb = new byte[] { 0xB4, (byte)mode, (byte)s.KeyboardR, (byte)s.KeyboardG, (byte)s.KeyboardB, speed };
                var r1 = Invoke("DEVS", Id(s.KeyboardRgbDeviceId), rgb);
                int bright = s.KeyboardBrightness;
                if (s.KeyboardLightingMode == "off") bright = 0;
                var r2 = Invoke("DEVS", Id(s.KeyboardBrightnessDeviceId), BitConverter.GetBytes(bright));
                object a = r1 == null ? "null" : r1.Properties["result"].Value;
                object b = r2 == null ? "null" : r2.Properties["result"].Value;
                return "Applied " + s.KeyboardLightingMode + " RGB(" + s.KeyboardR + "," + s.KeyboardG + "," + s.KeyboardB + "), brightness " + bright + " (rgb=" + a + ", brightness=" + b + ")";
            }
            catch (Exception ex) { return "FAIL: " + ex.Message; }
        }
    }
}