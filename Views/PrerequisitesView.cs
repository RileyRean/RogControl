using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using RogControl.Services;

namespace RogControl
{
    // Settings, Updates: what the starter (RogControl.exe) installs and keeps up to date with winget.
    public class PrerequisitesCard : Border
    {
        readonly MainWindow _w;
        readonly TextBlock _state = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        readonly CheckBox _auto = Ui.Check("Look for updates of the prerequisites once a day and install them at the next start");
        readonly TextBlock _status = Ui.Status();

        public PrerequisitesCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            var look = new Button { Content = "Look for updates now" };
            look.Click += async (s, a) =>
            {
                look.IsEnabled = false;
                _status.Text = "Asking winget...";
                try { _status.Text = await System.Threading.Tasks.Task.Run(() => PrerequisiteService.Check()); }
                finally { look.IsEnabled = true; Load(); }
            };
            var now = new Button { Content = "Install updates now (restarts RogControl)" };
            now.Click += (s, a) => CheckNow();
            Child = Ui.Stack(
                Ui.Title("Prerequisites (winget)"),
                Ui.Note("The starter (RogControl.exe) installs the .NET " + Environment.Version.Major + " Desktop Runtime and the PawnIO driver with winget when they are missing."),
                _state,
                Ui.Buttons(look, now),
                GeneralExtras.Warning(PcInfo.Words("Dry run does not apply here: this installs software and changes no laptop setting.", "Dry run does not apply here: this installs software and changes no hardware setting.")),
                Ui.Advanced(Ui.Stack(
                    _auto,
                    Ui.Note("Once a day, while RogControl runs, it asks winget whether there are updates (nothing is installed then). Updates it finds are installed by the starter at the next start, before the app runs, so no file or driver is in use and no start is held up. An app update that needs a newer .NET gets it the same way."),
                    Ui.Note("If winget is missing, install 'App Installer' from the Microsoft Store.")), "Daily check and details"),
                _status);

            _auto.Click += (s, a) =>
            {
                _w.Engine.Settings.PrereqAutoUpdate = _auto.IsChecked == true;
                ConfigService.Save(_w.Engine.Settings);
                Log.Info("Daily prerequisite updates " + (_w.Engine.Settings.PrereqAutoUpdate ? "on" : "off"));
            };
            Shell.WhenShown(this, Load);
            SettingsEvents.Replaced += Load;
            Load();
        }

        // prerequisites.txt: written by the starter (versions after installing) and by the app's daily check (pending updates).
        static string StateText()
        {
            var d = PrerequisiteService.ReadState();
            if (d.Count == 0) return "Not checked for updates yet.";
            DateTime t = PrerequisiteService.LastCheck();
            var versions = PrerequisiteService.Ids.Where(id => d.ContainsKey(id)).Select(id => id + " " + d[id]);
            var pending = PrerequisiteService.Pending();
            return "Last update check " + (t == DateTime.MinValue ? "unknown" : t.ToString("yyyy-MM-dd HH:mm")) + "."
                + (versions.Any() ? " Installed by the starter: " + string.Join(", ", versions) + "." : "")
                + (pending.Count > 0 ? " Updates waiting for the next start: " + string.Join(", ", pending) + "." : " No updates waiting.");
        }

        void Load()
        {
            _auto.IsChecked = _w.Engine.Settings.PrereqAutoUpdate;
            _state.Text = "Running on .NET " + Environment.Version + ". PawnIO: " + (PawnIoCheck.IsInstalled() ? "installed" : "MISSING") + ". " + StateText();
        }

        void CheckNow()
        {
            string starter = System.IO.Path.Combine(AppContext.BaseDirectory, "RogControl.exe");
            if (!File.Exists(starter)) { _status.Text = "RogControl.exe (the starter) is not in the program folder, so nothing can be checked."; return; }
            if (MessageBox.Show("RogControl closes, the starter installs updates of the .NET Desktop Runtime and PawnIO with winget (if there are any), and then starts RogControl again." + Environment.NewLine + Environment.NewLine + "Continue?",
                "Prerequisites", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            try
            {
                // --unattended: the user confirmed a dialog of the running (elevated) app, not an administrator prompt for this start,
                // so the starter uses only the App Installer package's winget, never one found on the user's PATH.
                using (Process.Start(new ProcessStartInfo(starter, "--prereqs-now --unattended --wait-pid=" + Environment.ProcessId) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory })) { }
                Log.Info("Prerequisite check requested: RogControl restarts through the starter");
                _w.ExitApp();
            }
            catch (Exception ex) { _status.Text = "Could not start the check: " + ex.Message; }
        }
    }
}
