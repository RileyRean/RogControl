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

        public static readonly bool Desktop = ReadDesktop();

        static bool ReadDesktop()
        {
            try { return SupportRules.Desktop(PowerDeterminePlatformRoleEx(2)); }
            catch { return false; }
        }

        // No only when the firmware names another maker, or on a desktop.
        public static Support Asus { get { return SupportRules.Asus(Maker, false, Desktop); } }

        // A text for a laptop and the same one for a desktop.
        public static string Words(string laptop, string desktop) { return Desktop ? desktop : laptop; }
    }
}
