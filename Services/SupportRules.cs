using System.Collections.Generic;
using System.Linq;

namespace RogControl.Services
{
    // Whether this laptop (or the screen in use) has a feature. Unknown: it could not be asked. Only a clear No hides
    // anything in the window; a feature that could not be checked stays visible.
    public enum Support { Unknown, Yes, No }

    // The decisions of the hardware check (SystemCheck), without Windows or hardware calls, so the tests can run them.
    public static class SupportRules
    {
        // An answer of AsusAcpi.DeviceGet: int.MinValue = the call failed, 0 or more = the firmware knows the device,
        // any other negative number = it does not (the same rule as AsusAcpi.IsSupported and G-Helper).
        public static Support FromFirmware(bool open, int value)
        {
            if (!open || value == int.MinValue) return Support.Unknown;
            return value >= 0 ? Support.Yes : Support.No;
        }

        // A desktop, from the platform role Windows takes from the firmware (PowerDeterminePlatformRoleEx; the same number as
        // Win32_ComputerSystem.PCSystemType, G-Helper's check): 1 desktop, 3 workstation, 4 and 7 servers, 5 small office server.
        // 2 is a laptop, 8 a tablet, 0 not told; those stay a laptop here.
        public static bool Desktop(int role) { return role == 1 || role == 3 || role == 4 || role == 5 || role == 7; }

        // The role checked against what Windows found: some mini PCs call themselves mobile, and a laptop can carry the role of
        // a desktop. Both a lid and a battery (no UPS) make a laptop; without either of them it is a desktop, whatever the role.
        public static bool Desktop(int role, bool lid, bool battery)
        {
            return Desktop(role) ? !(lid && battery) : !lid && !battery;
        }

        // The ASUS laptop firmware driver. Not there: No on a PC of another maker, Unknown on an ASUS laptop (the driver may only
        // be missing). A desktop with an ASUS main board is no ASUS laptop: only when its firmware answers the power modes
        // (desktopModes) it has the same controls.
        public static Support Asus(string maker, bool driverOpen, bool desktop = false, Support desktopModes = Support.No)
        {
            if (desktop) return driverOpen && desktopModes == Support.Yes ? Support.Yes : Support.No;
            if (driverOpen) return Support.Yes;
            string m = (maker ?? "").Trim();
            return m.Length == 0 || m.IndexOf("ASUS", System.StringComparison.OrdinalIgnoreCase) >= 0 ? Support.Unknown : Support.No;
        }

        // Part of the ASUS firmware: without ASUS firmware there is no such part either.
        public static Support WithAsus(Support asus, Support part) { return asus == Support.No ? Support.No : part; }

        // What the CPU's SMU can do for RogControl. amd false: never. Not ready (no driver yet): could not be checked.
        public static Support Smu(bool amd, bool ready, bool can)
        {
            if (!amd) return Support.No;
            return can ? Support.Yes : ready ? Support.No : Support.Unknown;
        }

        // Devices that report support as exactly 1 (panel overdrive, 0x00050020).
        public static Support FromFlag(bool open, int value)
        {
            if (!open || value == int.MinValue) return Support.Unknown;
            return value == 1 ? Support.Yes : Support.No;
        }

        // Yes when one of them is there, No only when every one is known to be missing.
        public static Support Any(params Support[] parts)
        {
            if (parts.Contains(Support.Yes)) return Support.Yes;
            return parts.Length > 0 && parts.All(p => p == Support.No) ? Support.No : Support.Unknown;
        }

        // ASUS HID devices without the lighting report can also mean that another program holds the keyboard: not a No.
        // Only on an ASUS laptop: an ASUS mouse, keyboard or main board on another PC has the same maker number, but is no laptop
        // keyboard.
        public static Support Lighting(Support asus, int asusDevices, int lightingDevices)
        {
            if (asus == Support.No) return Support.No;
            if (lightingDevices > 0) return Support.Yes;
            return asusDevices == 0 ? Support.No : Support.Unknown;
        }

        // The keyboard interface that reports the ROG key. Whether the key itself is there cannot be asked.
        public static Support RogKey(Support asus, int asusDevices, int inputDevices)
        {
            return WithAsus(asus, inputDevices > 0 ? Support.Yes : asusDevices == 0 ? Support.No : Support.Unknown);
        }

        // found: a precision touch pad is among the input devices. A touch pad that is switched off can be missing there, so on
        // a laptop Windows' own state counts too. Other touch pads cannot be switched and count as No.
        public static Support TouchPad(bool found, bool hasState, Support battery)
        {
            return found || (hasState && battery != Support.No) ? Support.Yes : Support.No;
        }

        // Switching the refresh rate needs at least two rates to choose from.
        public static Support Switching(ICollection<int> rates)
        {
            if (rates == null || rates.Count == 0) return Support.Unknown;
            return rates.Count > 1 ? Support.Yes : Support.No;
        }

        // The rate used for a wish: 0 or less = the screen's maximum; otherwise the highest rate the screen offers that is not
        // above the wish, or its lowest one. 'current' is used while the list is not known.
        public static int Resolve(ICollection<int> rates, int current, int wantHz)
        {
            if (rates == null || rates.Count == 0) return current;
            if (wantHz <= 0) return rates.Max();
            var below = rates.Where(r => r <= wantHz).ToList();
            return below.Count > 0 ? below.Max() : rates.Min();
        }

        // The rates to choose from, highest first: only what the screen offers. While that is not known, the saved values.
        public static List<int> Choices(ICollection<int> rates, IEnumerable<int> saved)
        {
            var from = rates != null && rates.Count > 0 ? rates : saved;
            return from.Where(r => r > 0).Distinct().OrderByDescending(r => r).ToList();
        }

        // Which of these choices stands for a saved value: 0 = the highest, whatever it is.
        public static int Shown(ICollection<int> rates, int saved)
        {
            if (saved <= 0) return 0;
            return rates == null || rates.Count == 0 ? saved : Resolve(rates, saved, saved);
        }
    }
}
