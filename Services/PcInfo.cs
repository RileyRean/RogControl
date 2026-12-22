using System;
using Microsoft.Win32;

namespace RogControl.Services
{
    // Who made this PC and which model it is, from the firmware tables Windows keeps in the registry (HKLM, admin-only).
    public static class PcInfo
    {
        const string Bios = @"HARDWARE\DESCRIPTION\System\BIOS";
        public static readonly string Maker = Read("SystemManufacturer");
        public static readonly string Model = Read("SystemProductName");

        static string Read(string name)
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(Bios))
                    return ((k == null ? null : k.GetValue(name) as string) ?? "").Trim();
            }
            catch { return ""; }
        }

        // No only when the firmware names another maker.
        public static Support Asus { get { return SupportRules.Asus(Maker, false); } }
    }
}
