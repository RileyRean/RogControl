using System;
using System.Threading.Tasks;
using RogControl.Models;

namespace RogControl.Services
{
    // Fn lock: whether F1-F12 send plain F keys (games) or the laptop's own functions (volume, brightness, ...) without Fn.
    // Source: G-Helper app/Input/InputDispatcher.cs (HardwareFnLock) and app/AsusACPI.cs (FnLock = 0x00100023):
    // the firmware device 0x00100023 is set to 1 for 'functions without Fn' and 0 for 'plain F keys', and the same choice
    // goes to the keyboard's input report 0x5A as D0 4E 00 (functions) / D0 4E 01 (plain F keys). G-Helper inverts the
    // firmware value only on TUF and a few Vivobook/Zenbook models (IsInvertedFNLock); the ROG Strix G614 is not one of them.
    // G-Helper sends this only when the firmware answers 0x00100023, and so does RogControl. Fn+Esc on the keyboard can
    // still switch it; RogControl sets the chosen value again at start, after sleep, after a profile load and when dry run
    // is turned off.
    public static class FnKeyService
    {
        public const uint DEV_FN_LOCK = 0x00100023;
        public const string Unchanged = "unchanged", PlainFKeys = "fkeys", SystemKeys = "system";

        static readonly object Gate = new object();
        static string _status = "Not sent yet.";

        public static string Status { get { lock (Gate) return _status; } }

        static string Set(string s) { lock (Gate) _status = s; return s; }

        public static string Normalize(string mode)
        {
            return mode == PlainFKeys || mode == SystemKeys ? mode : Unchanged;
        }

        // Pool thread: the HID part enumerates devices, which is slow.
        public static void ApplyLater(AppSettings s, AsusAcpi acpi, string why)
        {
            string mode = Normalize(s.FnKeysMode);
            if (mode == Unchanged) return;
            bool dry = s.DryRun;
            Task.Run(() =>
            {
                string r = Apply(mode, dry, acpi);
                Log.Info("Function keys (" + why + "): " + r);
            });
        }

        public static string Apply(string mode, bool dry, AsusAcpi acpi)
        {
            mode = Normalize(mode);
            if (mode == Unchanged) return Set("Left to the keyboard (Fn+Esc switches it).");
            bool plain = mode == PlainFKeys;
            string what = plain ? "F1-F12 as plain F keys" : "F1-F12 as laptop functions";
            try
            {
                if (acpi == null || !acpi.IsOpen) return Set("Not sent: the ASUS ACPI driver is not open.");
                if (!acpi.IsSupported(DEV_FN_LOCK))
                    return Set("Not supported: the firmware does not answer the Fn lock setting (0x00100023). Use Fn+Esc on the keyboard.");
                if (dry)
                {
                    Log.Info("[DRYRUN] Would set " + what + " (ACPI 0x00100023 = " + (plain ? 0 : 1) + ", HID 5A D0 4E " + (plain ? "01" : "00") + ")");
                    return Set("Dry run: would set " + what + ".");
                }
                int a = acpi.DeviceSet(DEV_FN_LOCK, plain ? 0 : 1);
                int h = KeyboardLightingService.SendInputReport(new byte[] { 0x5A, 0xD0, 0x4E, (byte)(plain ? 0x01 : 0x00) });
                string r = (a == int.MinValue ? "firmware write failed" : "firmware set") + ", keyboard " + (h > 0 ? "set (" + h + " device(s))" : "report not sent (no ASUS HID input device)");
                return Set(char.ToUpperInvariant(what[0]) + what.Substring(1) + ": " + r + " at " + DateTime.Now.ToString("HH:mm:ss") + ".");
            }
            catch (Exception ex) { return Set("Failed: " + ex.Message); }
        }
    }
}
