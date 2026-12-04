using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace RogControl.Services
{
    // CPU temperature (and so linked fans) depends on the PawnIO driver used by LibreHardwareMonitorLib.
    public static class PawnIoCheck
    {
        public static bool IsInstalled()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO"))
                    if (k != null) return true;
            }
            catch { }
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            return Directory.Exists(System.IO.Path.Combine(pf, "PawnIO"));
        }

        // Returns true when the app should continue starting.
        public static bool Confirm()
        {
            if (IsInstalled()) return true;
            Log.Warn("PawnIO driver not detected");
            var r = System.Windows.MessageBox.Show(
                "RogControl needs the PawnIO driver to read the CPU temperature. The starter (RogControl.exe) installs it with winget; that did not work, or RogControl.App.exe was started directly.\n\n" +
                "To install it yourself: winget install namazso.PawnIO\n\n" +
                "Without it there is no CPU temperature, so linked fans stay off.\n\n" +
                "Yes = open pawnio.eu and exit\nNo = continue without CPU temperature\nCancel = exit",
                "PawnIO required", System.Windows.MessageBoxButton.YesNoCancel, System.Windows.MessageBoxImage.Warning);
            if (r == System.Windows.MessageBoxResult.Yes)
            {
                try { Process.Start(new ProcessStartInfo("https://pawnio.eu") { UseShellExecute = true }); } catch { }
                return false;
            }
            return r == System.Windows.MessageBoxResult.No;
        }
    }
}
