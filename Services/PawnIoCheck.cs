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
                OpenLink.Open("https://pawnio.eu");
                return false;
            }
            return r == System.Windows.MessageBoxResult.No;
        }
    }

    // Opens a web page or a Windows Settings page as the signed-in user, not as administrator: explorer.exe started from the
    // elevated app hands the address to the running desktop shell, so the browser does not run elevated. Only https:// and
    // ms-settings: addresses. If that fails, the address is copied to the clipboard. Call on the UI thread.
    public static class OpenLink
    {
        public static bool Open(string uri)
        {
            uri = (uri ?? "").Trim();
            if (Allowed(uri))
            {
                string exe = Proc.SystemExe("explorer.exe");
                if (exe != null)
                {
                    try
                    {
                        using (Process.Start(new ProcessStartInfo(exe, "\"" + uri + "\"") { UseShellExecute = false })) { }
                        return true;
                    }
                    catch (Exception ex) { Log.Warn("Could not open " + uri + ": " + ex.Message); }
                }
                else Log.Warn("Could not open " + uri + ": explorer.exe not found");
            }
            else Log.Warn("Not opened (only https:// and ms-settings: addresses): " + uri);
            string copied = "";
            try { System.Windows.Clipboard.SetText(uri); copied = "\n\nThe address was copied to the clipboard; paste it into your browser."; } catch { }
            System.Windows.MessageBox.Show("Could not open " + uri + "." + copied, "RogControl", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            return false;
        }

        static bool Allowed(string uri)
        {
            if (uri.Length == 0 || uri.Length > 2000) return false;
            foreach (char c in uri) if (char.IsWhiteSpace(c) || char.IsControl(c) || c == '"') return false;
            const string settings = "ms-settings:";
            if (uri.StartsWith(settings, StringComparison.OrdinalIgnoreCase))
            {
                for (int i = settings.Length; i < uri.Length; i++) if (!char.IsLetterOrDigit(uri[i]) && uri[i] != '-') return false;
                return uri.Length > settings.Length;
            }
            Uri u;
            return Uri.TryCreate(uri, UriKind.Absolute, out u) && u.Scheme == Uri.UriSchemeHttps;
        }
    }
}
