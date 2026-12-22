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
    // Laptop, Graphics: how often the NVIDIA sensors are read.
    public class GpuSensorCard : Border
    {
        readonly MainWindow _w;
        readonly TextBox _poll = Ui.Number();

        public GpuSensorCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            Child = Ui.Stack(
                Ui.Title("NVIDIA sensors"),
                Ui.Note("How often the NVIDIA GPU's load, temperature and power are read. Reading it less often lets the GPU sleep longer. While linked fans are on, the temperature for the fans is never older than 5 seconds."),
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
                Ui.Note("Puts every setting back to its default: power, display, charge limit, fans, keyboard and start-up. Self-test results and saved profiles are kept."),
                GeneralExtras.Warning("Save your settings as a profile first if you want to keep them."));
        }
    }
}
