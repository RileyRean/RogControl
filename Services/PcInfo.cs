using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace RogControl.Services
{
    // Who made this PC and which model it is, from the firmware tables Windows keeps in the registry (HKLM, admin-only).
    public static class PcInfo
    {
        const string Bios = @"HARDWARE\DESCRIPTION\System\BIOS";
        public static readonly string Maker = Read("SystemManufacturer");
        public static readonly string Model = Read("SystemProductName");

        public static readonly string Family = Read("SystemFamily");
        public static readonly string Sku = Read("SystemSKU");
        // The number of the main board: HP tells its models apart by it.
        public static readonly string Board = Read("BaseBoardProduct");
        public static readonly string BiosVersion = Read("BIOSVersion");

        static string Read(string name)
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(Bios))
                    return ((k == null ? null : k.GetValue(name) as string) ?? "").Trim();
            }
            catch { return ""; }
        }

        public static PcIds Ids { get { return new PcIds { Maker = Maker, Model = Model, Family = Family, Sku = Sku, Board = Board, Bios = BiosVersion }; } }

        [DllImport("powrprof.dll")]
        static extern int PowerDeterminePlatformRoleEx(uint version);

        // SYSTEM_POWER_CAPABILITIES (winnt.h, 76 bytes; its first 32 members are single bytes).
        [DllImport("powrprof.dll")]
        [return: MarshalAs(UnmanagedType.U1)]
        static extern bool GetPwrCapabilities([Out] byte[] caps);

        static readonly byte[] Caps = ReadCaps();
        static byte[] ReadCaps()
        {
            var b = new byte[128];
            try { return GetPwrCapabilities(b) ? b : null; }
            catch { return null; }
        }

        // A lid (laptops; handhelds and tablets have none) and Modern Standby. True when Windows could not be asked.
        public static readonly bool Lid = Caps == null || Caps[2] != 0;
        public static readonly bool ModernStandby = Caps == null || Caps[20] != 0;

        // The platform role Windows reports, only for the log.
        public static int Role { get; private set; }
        public static readonly bool Desktop = ReadDesktop();

        static bool ReadDesktop()
        {
            try
            {
                Role = PowerDeterminePlatformRoleEx(2);
                // SystemBatteriesPresent without BatteriesAreShortTerm (a UPS).
                return Caps == null ? SupportRules.Desktop(Role) : SupportRules.Desktop(Role, Caps[2] != 0, Caps[30] != 0 && Caps[31] == 0);
            }
            catch { return false; }
        }

        // No only when the firmware names another maker, or on a desktop.
        public static Support Asus { get { return SupportRules.Asus(Maker, false, Desktop); } }

        // A text for a laptop and the same one for a desktop.
        public static string Words(string laptop, string desktop) { return Desktop ? desktop : laptop; }
    }
}
