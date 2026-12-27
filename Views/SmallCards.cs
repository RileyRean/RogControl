using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RogControl.Services;

namespace RogControl
{
    // Settings, App: how often the graphics sensors are read.
    public class GpuSensorCard : Border
    {
        readonly MainWindow _w;
        readonly TextBox _poll = Ui.Number();

        public GpuSensorCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            Child = Ui.Stack(
                Ui.Title("Graphics sensors"),
                Parts.When(Ui.Note("How often the GPU's load, temperature and power are read. Reading it less often lets the GPU sleep longer. While linked fans are on, the temperature for the fans is never older than 5 seconds."), Parts.MaybeAsus),
                Parts.When(Ui.Note("How often the GPU's load, temperature and power are read. Reading it less often lets the GPU sleep longer."), Parts.NoAsus),
                Ui.Row("Read the GPU every", _poll, new TextBlock { Text = "seconds (0 = every poll)", Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center }));
            SettingsEvents.Collecting += s =>
            {
                int v;
                if (!int.TryParse((_poll.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) v = 6;
                s.GpuPollSeconds = Math.Max(0, Math.Min(120, v));
            };
            SettingsEvents.Reloading += Load;
            Load();
        }

        void Load() { _poll.Text = _w.Engine.Settings.GpuPollSeconds.ToString(CultureInfo.InvariantCulture); }
    }

    // Settings, App: what the hardware check found (Services/SystemCheck.cs). It says why a setting is not in the window.
    public class SupportCard : Border
    {
        readonly Grid _rows = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        readonly TextBlock _missing = Ui.HideEmpty(new TextBlock { Foreground = Ui.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        readonly TextBlock _status = Ui.Status();

        public SupportCard()
        {
            GeneralExtras.Style(this);
            var again = new Button { Content = "Check again" };
            again.Click += async (s, a) =>
            {
                again.IsEnabled = false;
                _status.Text = Loc.T("Checking...");
                try { await System.Threading.Tasks.Task.Run(() => SystemCheck.Run("asked for in Settings")); }
                finally { again.IsEnabled = true; Show(); }
            };
            _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
            _rows.ColumnDefinitions.Add(new ColumnDefinition());
            Child = Ui.Stack(
                Ui.Title(PcInfo.Words("What this laptop supports", "What this PC supports"), again),
                Ui.Note("RogControl checks this at every start and hides settings for parts that are not there. The screen is checked again when you connect or change one. Checking only reads, and hiding a setting does not change its saved value."),
                _missing,
                Ui.Advanced(_rows, "Everything that was checked"),
                _status);
            SystemCheck.Changed += () => Dispatcher.BeginInvoke(new Action(Show));
            Loc.Changed += Show;
            Show();
        }

        void Show()
        {
            var c = SystemCheck.Now;
            _rows.Children.Clear();
            _rows.RowDefinitions.Clear();
            foreach (var r in c.Rows())
            {
                int i = _rows.RowDefinitions.Count;
                _rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                string state = Loc.T(r.State == Support.Yes ? "Available" : r.State == Support.No ? "Not available" : "Could not be checked");
                Put(new TextBlock { Text = Loc.T(r.Name), TextWrapping = TextWrapping.Wrap }, i, 0);
                Put(new TextBlock { Text = state + (r.Detail.Length == 0 ? "" : ": " + (r.State == Support.No ? Loc.F("only {0}", r.Detail) : r.Detail)), Foreground = r.State == Support.Yes ? Ui.Text : Ui.Muted, TextWrapping = TextWrapping.Wrap }, i, 1);
            }
            var gone = c.Rows().Where(r => r.State == Support.No).Select(r => Loc.T(r.Name)).ToList();
            _missing.Text = c.At == DateTime.MinValue ? "" : gone.Count == 0 ? Loc.T("Nothing is missing.") : Loc.F(PcInfo.Words("Not on this laptop: {0}.", "Not on this PC: {0}."), string.Join(", ", gone));
            _status.Text = c.At == DateTime.MinValue ? Loc.T("Checking...") : Loc.F("Checked at {0}.", c.At.ToString("HH:mm:ss"));
        }

        void Put(TextBlock t, int row, int col)
        {
            t.Margin = new Thickness(0, 4, 12, 4);
            Grid.SetRow(t, row);
            Grid.SetColumn(t, col);
            _rows.Children.Add(t);
        }
    }

    // Settings, When something is wrong: the log itself and its level of detail (saved when ticked).
    public class LoggingCard : Border
    {
        readonly MainWindow _w;
        readonly CheckBox _verbose = Ui.Check("Verbose log (adds debug detail such as sensor and powercfg readbacks)");

        public LoggingCard(MainWindow w, TextBox log)
        {
            _w = w;
            GeneralExtras.Style(this);
            ((Panel)log.Parent).Children.Remove(log);
            log.Height = 460;
            log.Margin = new Thickness(0, 4, 0, 0);
            // Closed by default, so the mouse wheel does not get caught in it while the page scrolls.
            var fold = Ui.Advanced(log, "Show the log");
            fold.Expanded += (s, a) => log.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(log.ScrollToEnd));
            _verbose.Click += (s, a) => { _w.Engine.Settings.VerboseLog = _verbose.IsChecked == true; _w.Engine.SettingsChanged(); };
            Child = Ui.Stack(
                Ui.Title("Log"),
                Ui.AtOnce(),
                Ui.Note("The log is also saved in %ProgramData%\\RogControl\\log.txt."),
                _verbose,
                fold);
            SettingsEvents.Replaced += Load;
            Load();
        }

        void Load() { _verbose.IsChecked = _w.Engine.Settings.VerboseLog; }
    }

    // Settings, Undo: every setting back to its default, behind a confirmation.
    public class ResetAllCard : Border
    {
        public ResetAllCard(MainWindow w)
        {
            GeneralExtras.Style(this);
            var reset = new Button { Content = "Reset all settings to defaults" };
            reset.Click += (s, a) => w.ResetAllToDefaults();
            Child = Ui.Stack(
                Ui.Title("Reset all settings", Ui.Danger(reset)),
                Parts.When(Ui.Note("Puts every setting back to its default: power, display, charge limit, fans, keyboard and start-up. Self-test results and saved profiles are kept."), Parts.MaybeAsus),
                Parts.When(Ui.Note("Puts every setting back to its default: power, display, start-up and the rest. Saved profiles are kept."), Parts.NoAsus),
                GeneralExtras.Warning("Save your settings as a profile first if you want to keep them."));
        }
    }
}
