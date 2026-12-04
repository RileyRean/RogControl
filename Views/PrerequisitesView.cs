using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using RogControl.Services;

namespace RogControl
{
    // General tab: what the starter (RogControl.exe) installs and keeps up to date with winget.
    public class PrerequisitesCard : Border
    {
        readonly MainWindow _w;
        readonly TextBlock _state = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        readonly CheckBox _auto = new CheckBox { Content = "Check the prerequisites for updates once a day when RogControl starts", Margin = new Thickness(0, 8, 0, 0) };
        readonly TextBlock _status = new TextBlock { Foreground = UiExtras.Br("#A8A8A8"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };

        public PrerequisitesCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = "Prerequisites (winget)", FontSize = 15, FontWeight = FontWeights.SemiBold });
            stack.Children.Add(GeneralExtras.Note("RogControl.exe is a small starter. Before it starts the app it installs what is missing with winget - the .NET " + Environment.Version.Major + " Desktop Runtime and the PawnIO driver - and, once a day, installs their updates. It does this before the app runs, so no file or driver is in use. An app update that needs a newer .NET gets it the same way. Dry run does not apply here, because this installs software and changes no laptop setting. If winget is missing, install 'App Installer' from the Microsoft Store."));
            stack.Children.Add(_state);
            stack.Children.Add(_auto);
            var now = new Button { Content = "Check and update now (restarts RogControl)", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
            now.Click += (s, a) => CheckNow();
            stack.Children.Add(now);
            stack.Children.Add(_status);
            Child = stack;

            _auto.Click += (s, a) =>
            {
                _w.Engine.Settings.PrereqAutoUpdate = _auto.IsChecked == true;
                ConfigService.Save(_w.Engine.Settings);
                Log.Info("Daily prerequisite updates " + (_w.Engine.Settings.PrereqAutoUpdate ? "on" : "off"));
            };
            IsVisibleChanged += (s, a) => { if (IsVisible) Load(); };
            SettingsEvents.Replaced += Load;
            Load();
        }

        // The starter writes what it found to prerequisites.txt (checked=..., then id=version lines).
        static string StateText()
        {
            try
            {
                string f = System.IO.Path.Combine(Log.Dir, "prerequisites.txt");
                if (!File.Exists(f)) return "Not checked for updates yet.";
                var lines = File.ReadAllLines(f);
                string when = lines.Where(l => l.StartsWith("checked=")).Select(l => l.Substring(8)).FirstOrDefault() ?? "";
                DateTime t;
                string at = DateTime.TryParse(when, null, System.Globalization.DateTimeStyles.RoundtripKind, out t) ? t.ToString("yyyy-MM-dd HH:mm") : "unknown";
                var items = lines.Where(l => !l.StartsWith("checked=") && l.Contains("=")).Select(l => l.Replace("=", " "));
                return "Last update check " + at + ": " + string.Join(", ", items) + ".";
            }
            catch (Exception ex) { return "Could not read the last check: " + ex.Message; }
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
                Process.Start(new ProcessStartInfo(starter, "--prereqs-now --wait-pid=" + Environment.ProcessId) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory });
                Log.Info("Prerequisite check requested: RogControl restarts through the starter");
                _w.ExitApp();
            }
            catch (Exception ex) { _status.Text = "Could not start the check: " + ex.Message; }
        }
    }
}
