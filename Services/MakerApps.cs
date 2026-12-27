using System;

namespace RogControl.Services
{
    // The laptop makers' own control apps. While one runs on its maker's laptop it can overwrite power settings, like Armoury
    // Crate on an ASUS one. The names are matched against running processes; nothing is ever stopped or changed.
    public static class MakerApps
    {
        // The app a process belongs to, or null. maker: the PC maker from the firmware. Pure, for the tests.
        public static string Find(string maker, string process)
        {
            string m = (maker ?? "").Trim(), p = (process ?? "").Trim();
            if (m.Length == 0 || p.Length == 0) return null;
            Func<string, bool> by = x => m.IndexOf(x, StringComparison.OrdinalIgnoreCase) >= 0;
            Func<string, bool> has = x => p.IndexOf(x, StringComparison.OrdinalIgnoreCase) >= 0;
            if (by("ASUS")) return null;
            if (by("Lenovo")) return has("LenovoVantage") || has("Lenovo Vantage") ? "Lenovo Vantage" : has("Legion Toolkit") ? "Lenovo Legion Toolkit" : null;
            if (by("Micro-Star") || m.Equals("MSI", StringComparison.OrdinalIgnoreCase)) return has("MSI Center") || has("MSI.CentralServer") || has("MSI_Central_Service") ? "MSI Center" : null;
            if (by("Hewlett") || m.Equals("HP", StringComparison.OrdinalIgnoreCase) || m.StartsWith("HP ", StringComparison.OrdinalIgnoreCase)) return has("OmenCommandCenter") || has("OMEN Gaming Hub") || has("HP.Omen") ? "OMEN Gaming Hub" : null;
            if (by("Dell") || by("Alienware")) return p.StartsWith("AWCC", StringComparison.OrdinalIgnoreCase) || has("Alienware Command Center") ? "Alienware Command Center" : null;
            // Exact capitals: gcc.exe is also a compiler.
            if (by("GIGABYTE")) return p == "GCC" || has("GigabyteControlCenter") || has("Gigabyte Control Center") ? "Gigabyte Control Center" : null;
            if (by("Acer")) return has("PredatorSense") ? "PredatorSense" : has("NitroSense") ? "NitroSense" : null;
            if (by("Razer")) return has("Razer Synapse") || has("RazerAppEngine") ? "Razer Synapse" : null;
            return null;
        }

        // What counts as ASUS software: Nahimic is the sound software of several makers.
        public static bool CanBeAsus(string name) { return !string.IsNullOrEmpty(name) && name.IndexOf("nahimic", StringComparison.OrdinalIgnoreCase) < 0; }
    }
}
