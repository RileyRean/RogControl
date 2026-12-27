using System;
using System.Threading.Tasks;
using RogControl.Models;

namespace RogControl.Services
{
    // Fn lock: whether F1-F12 send plain F keys (games) or the laptop's own functions (volume, brightness, ...) without Fn.
    // Source: G-Helper app/Input/InputDispatcher.cs (HardwareFnLock) and app/AsusACPI.cs (FnLock = 0x00100023):
    // the firmware device 0x00100023 is set to 1 for 'functions without Fn' and 0 for 'plain F keys', and the same choice
    // goes to the keyboard's input report 0x5A as D0 4E 00 (functions) / D0 4E 01 (plain F keys). G-Helper inverts the
    // firmware value only on TUF and a few Vivobook/Zenbook models (IsInvertedFNLock, here FnLockRules); the ROG Strix G614 is
    // not one of them.
    // G-Helper sends this only when the firmware answers 0x00100023, and so does RogControl. Fn+Esc on the keyboard can
    // still switch it; RogControl sets the chosen value again at start, after sleep, after a profile load and when dry run
    // is turned off.
    // When the firmware does not answer 0x00100023 (G-Helper IsHardwareFnLock() false): 'plain F keys' needs nothing, because
    // G-Helper's software Fn lock is built on such keyboards sending plain F1-F12 and the functions only with Fn held (with
    // its fn_lock off it registers nothing); 'laptop functions' is done in software by FnKeyHook (F1-F11 remapped, method
    // from G-Helper), never in dry run. The status line names the path: firmware, software or not available.
    public static class FnKeyService
    {
        public const uint DEV_FN_LOCK = 0x00100023;
        public const string Unchanged = "unchanged", PlainFKeys = "fkeys", SystemKeys = "system";
        public const string PathFirmware = "firmware", PathSoftware = "software (RogControl remaps F1-F11)", PathNone = "not available";

        static readonly object Gate = new object();
        static string _status = "Not sent yet.";
        static string _path = "";

        public static string Status { get { lock (Gate) return _status; } }

        // Raised (any thread) when Status changes, and by NotifyModeChanged after the choice was changed outside the
        // Function keys card (tray), so the card can show it. The argument is true for a changed choice.
        public static event Action<bool> Changed;

        public static void NotifyModeChanged() { Raise(true); }

        static void Raise(bool mode)
        {
            var h = Changed;
            if (h == null) return;
            try { h(mode); } catch (Exception ex) { Log.Debug("Function keys: a listener failed: " + ex.Message); }
        }

        // Which way the last Apply took (Path* constants), or "" before the first one and while the choice is 'unchanged'.
        public static string ActivePath { get { lock (Gate) return _path; } }

        static string Set(string s, string path = "") { lock (Gate) { _status = s; _path = path; } Raise(false); return s; }

        public static string Normalize(string mode)
        {
            return mode == PlainFKeys || mode == SystemKeys ? mode : Unchanged;
        }

        // Removes the software remapping (choice set to 'unchanged'). Returns true when it was running.
        public static bool StopSoftware()
        {
            bool was = FnKeyHook.Stop();
            Set(was ? "Left to the keyboard; RogControl no longer remaps F1-F11." : "Left to the keyboard (Fn+Esc switches it).");
            return was;
        }

        // Pool thread: the HID part enumerates devices, which is slow.
        public static void ApplyLater(AppSettings s, AsusAcpi acpi, string why)
        {
            string mode = Normalize(s.FnKeysMode);
            if (mode == Unchanged)
            {
                // Stop returns at once when nothing runs; the status line then also stops naming an old path.
                Task.Run(() => { if (StopSoftware()) Log.Info("Function keys (" + why + "): software remapping removed (choice is 'leave as it is')"); });
                return;
            }
            bool dry = s.DryRun;
            int kb = s.KeyboardBrightness;
            Task.Run(() =>
            {
                string r = Apply(mode, dry, acpi, kb);
                Log.Info("Function keys (" + why + "): " + r);
            });
        }

        // kbLevel: the saved keyboard backlight level, where the software F2/F3 steps start (-1 = 3).
        public static string Apply(string mode, bool dry, AsusAcpi acpi, int kbLevel = -1)
        {
            mode = Normalize(mode);
            if (mode == Unchanged) { StopSoftware(); return Status; }
            bool plain = mode == PlainFKeys;
            // The key codes and the software remapping are those of ASUS laptops.
            if (SystemCheck.NoAsus) { FnKeyHook.Stop(); return Set("Not sent: this PC is not an ASUS laptop. Path: " + PathNone + ".", PathNone); }
            string what = plain ? "F1-F12 as plain F keys" : "F1-F12 as laptop functions";
            try
            {
                if (acpi == null || !acpi.IsOpen)
                {
                    FnKeyHook.Stop();
                    return Set("Not sent: the ASUS ACPI driver is not open, so RogControl cannot tell whether the firmware has an Fn lock. Path: " + PathNone + ".", PathNone);
                }
                if (!acpi.IsSupported(DEV_FN_LOCK))
                {
                    if (plain)
                    {
                        FnKeyHook.Stop();
                        return Set("Plain F keys: the firmware has no Fn lock setting (0x00100023), so nothing is sent. Such keyboards send plain F1-F12 by themselves and the laptop functions with Fn held (G-Helper's logic for these models). Path: " + PathNone + " (not needed).", PathNone);
                    }
                    if (dry)
                    {
                        FnKeyHook.Stop();
                        Log.Info("[DRYRUN] Would remap F1-F11 to the laptop functions in software (low-level keyboard hook; the firmware has no Fn lock 0x00100023)");
                        return Set("Dry run: the firmware has no Fn lock, so RogControl would remap F1-F11 to the laptop functions in software. Nothing is remapped while dry run is on. Path: " + PathNone + " (dry run).", PathNone);
                    }
                    string err = FnKeyHook.Start(kbLevel);
                    if (err != null) return Set("Not available: the firmware has no Fn lock and the software remapping could not start (" + err + "). Path: " + PathNone + ".", PathNone);
                    return Set("Laptop functions without Fn. Path: " + PathSoftware + ", because the firmware has no Fn lock: " + FnKeyHook.Summary
                        + ". With Ctrl, Alt, Shift or Win held the F keys stay F keys. Since " + DateTime.Now.ToString("HH:mm:ss") + ".", PathSoftware);
                }
                // The firmware does it: no software remapping on top.
                FnKeyHook.Stop();
                if (dry)
                {
                    Log.Info("[DRYRUN] Would set " + what + " (ACPI 0x00100023 = " + FnLockRules.Value(plain, PcInfo.Model) + ", HID 5A D0 4E " + (plain ? "01" : "00") + ")");
                    return Set("Dry run: would set " + what + ". Path: " + PathFirmware + ".", PathFirmware);
                }
                int a = acpi.DeviceSet(DEV_FN_LOCK, FnLockRules.Value(plain, PcInfo.Model));
                int h = KeyboardLightingService.SendInputReport(new byte[] { 0x5A, 0xD0, 0x4E, (byte)(plain ? 0x01 : 0x00) });
                string r = (a == int.MinValue ? "firmware write failed" : "firmware set") + ", keyboard " + (h > 0 ? "set (" + h + " device(s))" : "report not sent (no ASUS HID input device)");
                return Set(char.ToUpperInvariant(what[0]) + what.Substring(1) + ": " + r + " at " + DateTime.Now.ToString("HH:mm:ss") + ". Path: " + PathFirmware + ".", PathFirmware);
            }
            catch (Exception ex) { return Set("Failed: " + ex.Message); }
        }
    }
}
