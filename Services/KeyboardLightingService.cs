using System;
using System.Collections.Generic;
using System.Linq;
using HidSharp;
using HidSharp.Reports;
using RogControl.Models;

namespace RogControl.Services
{
    // ASUS Aura keyboard lighting over USB HID (same packets G-Helper uses).
    public class KeyboardLightingService
    {
        const int AsusVid = 0x0B05;
        const byte AuraId = 0x5D;
        const byte InputId = 0x5A;
        bool _init;

        static readonly byte[] Init1 = { 0x5D, 0x41, 0x53, 0x55, 0x53, 0x20, 0x54, 0x65, 0x63, 0x68, 0x2E, 0x49, 0x6E, 0x63, 0x2E, 0x00 };
        static readonly byte[] Init2 = { 0x5D, 0x05, 0x20, 0x31, 0x00, 0x08 };
        static readonly byte[] SetMsg = { 0x5D, 0xB5, 0x00, 0x00, 0x00 };
        static readonly byte[] ApplyMsg = { 0x5D, 0xB4 };

        static bool Has(HidDevice d, ReportType t, byte id)
        {
            try
            {
                Report r;
                return d.GetReportDescriptor().TryGetReport(t, id, out r);
            }
            catch { return false; }
        }

        static List<HidDevice> With(ReportType t, byte id)
        {
            return DeviceList.Local.GetHidDevices(AsusVid).Where(d => Has(d, t, id)).ToList();
        }

        static int SendFeature(byte[] data)
        {
            int ok = 0;
            foreach (var d in With(ReportType.Feature, AuraId))
            {
                try
                {
                    HidStream s;
                    if (!d.TryOpen(out s)) continue;
                    using (s)
                    {
                        var buf = new byte[Math.Max(d.GetMaxFeatureReportLength(), data.Length)];
                        Array.Copy(data, buf, data.Length);
                        s.SetFeature(buf);
                        ok++;
                    }
                }
                catch { }
            }
            return ok;
        }

        static int SendInput(byte[] data)
        {
            int ok = 0;
            foreach (var d in With(ReportType.Output, InputId))
            {
                try
                {
                    HidStream s;
                    if (!d.TryOpen(out s)) continue;
                    using (s)
                    {
                        var buf = new byte[Math.Max(d.GetMaxOutputReportLength(), data.Length)];
                        Array.Copy(data, buf, data.Length);
                        s.Write(buf);
                        ok++;
                    }
                }
                catch { }
            }
            return ok;
        }

        public string Test(AppSettings s)
        {
            try
            {
                int all = DeviceList.Local.GetHidDevices(AsusVid).Count();
                int aura = With(ReportType.Feature, AuraId).Count;
                int inp = With(ReportType.Output, InputId).Count;
                if (aura == 0) return "FAIL: no ASUS HID device with Aura report 0x5D found (" + all + " ASUS HID devices seen). Armoury Crate may hold it, or this keyboard uses another interface.";
                return "OK: " + aura + " Aura device(s), " + inp + " brightness device(s) found (" + all + " ASUS HID devices). Nothing was changed.";
            }
            catch (Exception ex) { return "FAIL: " + ex.Message; }
        }

        public string Apply(AppSettings s)
        {
            try
            {
                if (With(ReportType.Feature, AuraId).Count == 0) return "FAIL: no Aura HID device found - run Test lighting";
                if (!_init) { SendFeature(Init1); SendFeature(Init2); _init = true; }

                int level = s.KeyboardLightingMode == "off" ? 0 : Math.Max(0, Math.Min(3, s.KeyboardBrightness));
                int b = SendInput(new byte[] { InputId, 0xBA, 0xC5, 0xC4, (byte)level });
                if (level == 0) return "Keyboard lighting off (brightness packets sent: " + b + ")";

                byte mode = (byte)(s.KeyboardLightingMode == "breathing" ? 1 : s.KeyboardLightingMode == "cycle" ? 2 : s.KeyboardLightingMode == "rainbow" ? 3 : s.KeyboardLightingMode == "strobe" ? 10 : 0);
                byte speed = (byte)(s.KeyboardSpeed <= 0 ? 0xE1 : s.KeyboardSpeed >= 2 ? 0xF5 : 0xEB);
                byte r = (byte)s.KeyboardR, g = (byte)s.KeyboardG, bl = (byte)s.KeyboardB;
                bool black = r == 0 && g == 0 && bl == 0;
                var msg = new byte[17];
                msg[0] = AuraId; msg[1] = 0xB3; msg[2] = 0x00; msg[3] = mode;
                msg[4] = r; msg[5] = g; msg[6] = bl; msg[7] = speed; msg[8] = 0x00;
                msg[9] = (byte)(black ? 0xFF : (mode == 1 ? 0x01 : 0x00));
                msg[10] = r; msg[11] = g; msg[12] = bl;
                int c = SendFeature(msg);
                SendFeature(SetMsg);
                SendFeature(ApplyMsg);
                return "Applied " + s.KeyboardLightingMode + " RGB(" + r + "," + g + "," + bl + "), brightness " + level + " (color packets: " + c + ", brightness packets: " + b + ")";
            }
            catch (Exception ex) { return "FAIL: " + ex.Message; }
        }
    }
}
