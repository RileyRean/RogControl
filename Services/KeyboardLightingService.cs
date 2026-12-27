using System;
using System.Collections.Generic;
using System.Linq;
using HidSharp;
using HidSharp.Reports;
using RogControl.Models;

namespace RogControl.Services
{
    // ASUS Aura keyboard lighting over USB HID (same packets G-Helper uses).
    // Backlight level (0-3) is sent only when the user turns that option on; otherwise the keyboard's own keys control it.
    public class KeyboardLightingService
    {
        const int AsusVid = 0x0B05;
        const byte AuraId = 0x5D;
        const byte InputId = 0x5A;
        // Read and written only under SendGate.
        bool _init;
        // One packet sequence at a time (colour, set and apply, then the backlight level): the timer, the colour picker and
        // applying and trying a colour may run Apply on different threads, and interleaved packets mix two colours.
        static readonly object SendGate = new object();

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

        static readonly object Gate = new object();
        static readonly Dictionary<int, KeyValuePair<DateTime, List<HidDevice>>> Found = new Dictionary<int, KeyValuePair<DateTime, List<HidDevice>>>();

        // Enumerating HID devices and reading their report descriptors is slow, and one Apply sends up to five packets
        // (several per second while a colour is dragged), so the list is kept for 30 seconds.
        static List<HidDevice> With(ReportType t, byte id)
        {
            // An ASUS mouse, keyboard or main board on another PC is no laptop keyboard: nothing is sent to it.
            if (SystemCheck.NoAsus) return new List<HidDevice>();
            int key = ((int)t << 8) | id;
            lock (Gate)
            {
                KeyValuePair<DateTime, List<HidDevice>> hit;
                if (Found.TryGetValue(key, out hit) && (DateTime.UtcNow - hit.Key).TotalSeconds < 30) return hit.Value;
                var list = DeviceList.Local.GetHidDevices(AsusVid).Where(d => Has(d, t, id)).ToList();
                Found[key] = new KeyValuePair<DateTime, List<HidDevice>>(DateTime.UtcNow, list);
                return list;
            }
        }

        // Forgets the cached devices, for example after sleep, when Windows may have re-created them.
        public static void Forget() { lock (Gate) Found.Clear(); }

        static int SendFeature(byte id, byte[] data)
        {
            int ok = 0;
            foreach (var d in With(ReportType.Feature, id))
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
            if (ok == 0) Forget();
            return ok;
        }

        static int SendFeature(byte[] data) { return SendFeature(AuraId, data); }

        // One packet to the keyboard's input report 0x5A (Fn lock, FnKeyService), in turn with the lighting packets.
        public static int SendInputReport(byte[] data)
        {
            lock (SendGate) return SendFeature(InputId, data);
        }

        // The ASUS keyboard interfaces with report 0x5A, which also carries the events of the special keys.
        public static int InputCount() { return With(ReportType.Feature, InputId).Count; }

        // Opened for reading those events (RogKey). The greeting switches them on (G-Helper AsusHid.InitInput).
        public static List<HidStream> OpenInput()
        {
            var hello = new byte[15];
            hello[0] = InputId;
            System.Text.Encoding.ASCII.GetBytes("ASUS Tech.Inc.").CopyTo(hello, 1);
            SendInputReport(hello);
            var list = new List<HidStream>();
            foreach (var d in With(ReportType.Feature, InputId))
            {
                HidStream s;
                try { if (d.GetMaxInputReportLength() > 0 && d.TryOpen(out s)) list.Add(s); }
                catch (Exception ex) { Log.Debug("ROG key: a keyboard interface did not open: " + ex.Message); }
            }
            return list;
        }

        // Backlight level 0 (off) .. 3 (full), same packet G-Helper sends to the laptop keyboard.
        public string SetBrightness(int level) { return SendBacklightLevel(level); }

        // Static form for the software Fn keys (FnKeyHook F2/F3); the caller checks dry run.
        public static string SendBacklightLevel(int level)
        {
            level = Math.Max(0, Math.Min(3, level));
            try
            {
                int n;
                lock (SendGate) n = SendFeature(InputId, new byte[] { InputId, 0xBA, 0xC5, 0xC4, (byte)level });
                return n > 0 ? "Backlight level " + level + " sent (" + n + " device(s))" : "FAIL: no ASUS HID device with report 0x5A found - backlight level not sent";
            }
            catch (Exception ex) { return "FAIL: " + ex.Message; }
        }

        // For the hardware check: how many ASUS HID devices there are and how many of them have the lighting report. Sends nothing.
        public static void Count(out int all, out int lighting)
        {
            Forget();
            all = DeviceList.Local.GetHidDevices(AsusVid).Count();
            lighting = With(ReportType.Feature, AuraId).Count;
        }

        public string Test()
        {
            try
            {
                Forget();
                int all = DeviceList.Local.GetHidDevices(AsusVid).Count();
                int aura = With(ReportType.Feature, AuraId).Count;
                int input = With(ReportType.Feature, InputId).Count;
                if (aura == 0) return "FAIL: no ASUS HID device with Aura report 0x5D found (" + all + " ASUS HID devices seen). Armoury Crate may hold it, or this keyboard uses another interface.";
                return "OK: " + aura + " Aura device(s), " + input + " backlight-level device(s) found (" + all + " ASUS HID devices). Nothing was changed.";
            }
            catch (Exception ex) { return "FAIL: " + ex.Message; }
        }

        // What the keyboard last took from RogControl ("" = nothing yet). It cannot be asked for its colour.
        public static volatile string LastSent = "";

        public string Apply(AppSettings s)
        {
            lock (SendGate) return ApplyLocked(s);
        }

        string ApplyLocked(AppSettings s)
        {
            try
            {
                if (With(ReportType.Feature, AuraId).Count == 0) return "FAIL: no Aura HID device found - press 'Test the keyboard' in Laptop, Keyboard";
                if (!_init) { SendFeature(Init1); SendFeature(Init2); _init = true; }

                byte mode = (byte)(s.KeyboardLightingMode == "breathing" ? 1 : s.KeyboardLightingMode == "cycle" ? 2 : s.KeyboardLightingMode == "rainbow" ? 3 : s.KeyboardLightingMode == "strobe" ? 10 : 0);
                byte speed = (byte)(s.KeyboardSpeed <= 0 ? 0xE1 : s.KeyboardSpeed >= 2 ? 0xF5 : 0xEB);
                byte r = (byte)Math.Max(0, Math.Min(255, s.KeyboardR)), g = (byte)Math.Max(0, Math.Min(255, s.KeyboardG)), bl = (byte)Math.Max(0, Math.Min(255, s.KeyboardB));
                bool black = r == 0 && g == 0 && bl == 0;
                var msg = new byte[17];
                msg[0] = AuraId; msg[1] = 0xB3; msg[2] = 0x00; msg[3] = mode;
                msg[4] = r; msg[5] = g; msg[6] = bl; msg[7] = speed; msg[8] = 0x00;
                msg[9] = (byte)(black ? 0xFF : (mode == 1 ? 0x01 : 0x00));
                msg[10] = r; msg[11] = g; msg[12] = bl;
                int c = SendFeature(msg);
                SendFeature(SetMsg);
                SendFeature(ApplyMsg);
                if (c > 0) LastSent = "#" + r.ToString("X2") + g.ToString("X2") + bl.ToString("X2") + ", " + DateTime.Now.ToString("HH:mm:ss");
                string result = "Applied " + s.KeyboardLightingMode + " RGB(" + r + "," + g + "," + bl + ") (color packets: " + c + ")";
                // With the keyboard light row in Automation switched on, the level is Automation's.
                if (s.KeyboardSetBrightness && !s.KbLevelAuto) result += "; " + SetBrightness(s.KeyboardBrightness);
                return result;
            }
            catch (Exception ex) { return "FAIL: " + ex.Message; }
        }
    }
}
