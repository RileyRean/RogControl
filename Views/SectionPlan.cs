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
    // Puts the sections in their final order and the cards that belong together into one section. Runs after every other
    // installer and before Shell.Install (which turns the sections into the one-page layout with the grouped left menu).
    //   Overview:    Dashboard, Statistics
    //   Performance: Power, Power limits, CPU and undervolt, Graphics
    //   Hardware:    Display, Battery, Fans, Keyboard lighting
    //   App:         General, Updates
    //   Help:        Self-test and diagnostics, Log, Reset
    public static class SectionPlan
    {
        public static readonly string[] Order =
        {
            "Dashboard", "Statistics",
            "Power", "Power limits", "CPU and undervolt", "Graphics",
            "Display", "Battery", "Fans", "Keyboard lighting",
            "General", "Updates",
            "Self-test and diagnostics", "Log", "Reset"
        };

        // Menu group heading shown above the first section of each group.
        public static readonly Dictionary<string, string> GroupStart = new Dictionary<string, string>
        {
            { "Dashboard", "Overview" }, { "Power", "Performance" }, { "Display", "Hardware" }, { "General", "App" }, { "Self-test and diagnostics", "Help" }
        };

        public static void Apply(MainWindow w)
        {
            try
            {
                var tabs = App.FindTabs(w);
                if (tabs == null) return;

                // CPU and undervolt: statistics, chip quality, the Curve Optimizer settings, start-up safety, the Curve
                // Optimizer test, then the single-core and all-core tests.
                Step("CPU and undervolt", () =>
                {
                    var cpu = Tab(tabs, "CPU");
                    if (cpu == null) { Log.Warn("Sections: CPU section not found; Curve Optimizer and start-up safety cards not placed"); return; }
                    cpu.Header = "CPU and undervolt";
                    var view = Find<CpuTestView>(cpu.Content as DependencyObject);
                    if (view == null) { Log.Warn("Sections: CPU view not found; Curve Optimizer and start-up safety cards not placed"); return; }
                    int at = Math.Min(2, view.Children.Count);
                    view.Children.Insert(at, new CurveOptimizerCard(w.Engine));
                    view.Children.Insert(at + 1, new StartupSafetyCard(w));
                    var tests = view.Children.OfType<FrameworkElement>().FirstOrDefault(c => TitleOf(c) == "Core tests");
                    if (tests != null) { view.Children.Remove(tests); view.Children.Add(tests); }
                });

                Step("Graphics", () => tabs.Items.Add(new TabItem { Header = "Graphics", Content = Page(new GpuModeCard(w), new EcoCard(w), new GpuSensorCard(w)) }));
                Step("Updates", () => tabs.Items.Add(new TabItem { Header = "Updates", Content = Page(new UpdateCard(w), new PrerequisitesCard(w)) }));
                Step("Reset", () => tabs.Items.Add(new TabItem { Header = "Reset", Content = Page(new ResetCard(w), new ResetAllCard(w)) }));

                // General: the app's own settings; the verbose log joins them.
                Step("General", () =>
                {
                    var general = Tab(tabs, "General");
                    var genPanel = general != null ? Find<ProfileCard>(general.Content as DependencyObject) : null;
                    var genStack = genPanel != null ? genPanel.Parent as StackPanel : null;
                    if (genStack != null) genStack.Children.Add(new LoggingCard(w));
                    else Log.Warn("Sections: General section layout not recognised; log card not placed");
                });

                // Dashboard: the Auto / Silent / Balanced / Turbo bar under the profile picker.
                Step("Dashboard", () =>
                {
                    var dash = Tab(tabs, "Dashboard");
                    var bar = dash != null ? Find<ProfileBar>(dash.Content as DependencyObject) : null;
                    var dashStack = bar != null ? bar.Parent as Panel : null;
                    if (dashStack != null) dashStack.Children.Insert(dashStack.Children.IndexOf(bar) + 1, new ModeBar(w));
                    else Log.Warn("Sections: Dashboard profile bar not found; mode bar not placed");
                });

                Reorder(tabs);
            }
            catch (Exception ex) { Log.Error("Arranging the sections failed: " + ex); }
        }

        // Each step on its own, so one card that fails to build does not leave the other sections out.
        static void Step(string what, Action a)
        {
            try { a(); }
            catch (Exception ex) { Log.Error("Sections: " + what + " could not be arranged: " + ex); }
        }

        static void Reorder(TabControl tabs)
        {
            var items = tabs.Items.OfType<TabItem>().ToList();
            tabs.Items.Clear();
            foreach (var name in Order)
            {
                var t = items.FirstOrDefault(x => x.Header as string == name);
                if (t != null) { tabs.Items.Add(t); items.Remove(t); }
            }
            // Anything not in the plan goes before Help, so nothing is lost.
            int help = tabs.Items.OfType<TabItem>().ToList().FindIndex(x => x.Header as string == "Self-test and diagnostics");
            foreach (var t in items)
            {
                Log.Warn("Section '" + t.Header + "' is not in the section plan; placed before Help");
                if (help >= 0) tabs.Items.Insert(help++, t); else tabs.Items.Add(t);
            }
        }

        static TabItem Tab(TabControl tabs, string header) { return tabs.Items.OfType<TabItem>().FirstOrDefault(t => t.Header as string == header); }

        static StackPanel Page(params UIElement[] cards)
        {
            var p = new StackPanel { Margin = new Thickness(18) };
            foreach (var c in cards) p.Children.Add(c);
            return p;
        }

        static T Find<T>(DependencyObject node) where T : class
        {
            if (node == null) return null;
            var hit = node as T;
            if (hit != null) return hit;
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            {
                var r = Find<T>(child);
                if (r != null) return r;
            }
            return null;
        }

        static string TitleOf(DependencyObject card)
        {
            var tb = Descendants(card).OfType<TextBlock>().FirstOrDefault();
            return tb != null ? tb.Text : "";
        }

        static IEnumerable<DependencyObject> Descendants(DependencyObject node)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            {
                yield return child;
                foreach (var d in Descendants(child)) yield return d;
            }
        }
    }

    // Graphics: ASUS Eco mode (NVIDIA GPU off in Silent). Applied like the Power section's cards.
    public class EcoCard : Border
    {
        readonly MainWindow _w;
        readonly CheckBox _eco = Ui.Check("In Silent switch off the NVIDIA GPU (ASUS Eco mode: AMD graphics only)");
        readonly TextBlock _status = Ui.Status();

        public EcoCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            var apply = new Button { Content = "Apply" };
            apply.Click += (s, a) =>
            {
                _w.Engine.Settings.EcoInSaver = _eco.IsChecked == true;
                _w.Engine.SettingsChanged();
                _w.Engine.ReapplyPower();
                _status.Text = "Applied " + DateTime.Now.ToString("HH:mm:ss");
            };
            Child = Ui.Stack(
                Ui.Title("Eco mode", apply),
                Ui.Note("Saves battery: in Silent the NVIDIA GPU is switched off and the AMD graphics do everything. Not possible in Ultimate GPU mode."),
                _eco,
                Ui.Note("Eco turns the NVIDIA GPU back on when a game starts. A game that is already running keeps using the AMD graphics until you restart it."),
                _status);
            SettingsEvents.Replaced += Load;
            Load();
        }

        void Load() { _eco.IsChecked = _w.Engine.Settings.EcoInSaver; }
    }

    // Graphics: how often the NVIDIA sensors are read.
    public class GpuSensorCard : Border
    {
        readonly MainWindow _w;
        readonly TextBox _poll = Ui.Number();
        readonly TextBlock _status = Ui.Status();

        public GpuSensorCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            var apply = new Button { Content = "Apply" };
            apply.Click += (s, a) =>
            {
                int v;
                if (!int.TryParse((_poll.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) v = 6;
                _w.Engine.Settings.GpuPollSeconds = Math.Max(0, Math.Min(120, v));
                _w.Engine.SettingsChanged();
                Load();
                _status.Text = "Applied " + DateTime.Now.ToString("HH:mm:ss");
            };
            Child = Ui.Stack(
                Ui.Title("GPU sensors", apply),
                Ui.Note("How often the NVIDIA GPU's load, temperature and power are read. Reading it less often lets the GPU sleep longer. While linked fans are on, the temperature for the fans is never older than 5 seconds."),
                Ui.Row("Read the GPU every", _poll, new TextBlock { Text = "seconds (0 = every poll)", Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center }),
                _status);
            SettingsEvents.Replaced += Load;
            Load();
        }

        void Load() { _poll.Text = _w.Engine.Settings.GpuPollSeconds.ToString(CultureInfo.InvariantCulture); }
    }

    // General: log detail. Saved when ticked.
    public class LoggingCard : Border
    {
        readonly MainWindow _w;
        readonly CheckBox _verbose = Ui.Check("Verbose log (adds debug detail such as sensor and powercfg readbacks)");

        public LoggingCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            _verbose.Click += (s, a) => { _w.Engine.Settings.VerboseLog = _verbose.IsChecked == true; _w.Engine.SettingsChanged(); };
            Child = Ui.Stack(
                Ui.Title("Log"),
                Ui.Note("The log is in the Log section and in %ProgramData%\\RogControl\\log.txt."),
                _verbose);
            SettingsEvents.Replaced += Load;
            Load();
        }

        void Load() { _verbose.IsChecked = _w.Engine.Settings.VerboseLog; }
    }

    // Reset: every setting back to its default (the same as the old General button), behind a confirmation.
    public class ResetAllCard : Border
    {
        public ResetAllCard(MainWindow w)
        {
            GeneralExtras.Style(this);
            var reset = new Button { Content = "Reset all settings to defaults" };
            reset.Click += (s, a) => w.ResetAllToDefaults();
            Child = Ui.Stack(
                Ui.Title("Reset all settings", reset),
                Ui.Note("Puts every setting in every section back to its default: power, display, charge limit, fans, keyboard and start-up. Self-test results and saved profiles are kept."),
                GeneralExtras.Warning("Save your settings as a profile first if you want to keep them."));
        }
    }

    // Dashboard: Auto / Silent / Balanced / Turbo, the same choice as the Power section's Mode card.
    public class ModeBar : Border
    {
        static readonly Brush Idle = UiExtras.Br("#2A2B31"), Hover = UiExtras.Br("#34363E"), Chosen = UiExtras.Br("#3A3C46"), Mark = UiExtras.Br("#E22E3A");
        readonly MainWindow _w;
        readonly List<Tuple<UserMode, Border>> _items = new List<Tuple<UserMode, Border>>();
        readonly TextBlock _now = new TextBlock { Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };

        public ModeBar(MainWindow w)
        {
            _w = w;
            UiExtras.CardStyle(this, new Thickness(0, 0, 8, 10));
            Padding = new Thickness(12, 6, 12, 6);
            var row = new DockPanel();
            var label = new TextBlock { Text = "Mode", FontWeight = FontWeights.SemiBold, Foreground = Ui.Text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            DockPanel.SetDock(label, Dock.Left);
            row.Children.Add(label);
            var seg = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(seg, Dock.Left);
            foreach (var m in new[] { Tuple.Create(UserMode.Auto, "Auto"), Tuple.Create(UserMode.ForceSaver, "Silent"), Tuple.Create(UserMode.ForceBalanced, "Balanced"), Tuple.Create(UserMode.ForcePerformance, "Turbo") })
            {
                var mode = m.Item1;
                var item = new Border { CornerRadius = new CornerRadius(5), Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 4, 0), Cursor = Cursors.Hand, Background = Idle };
                item.Child = new TextBlock { Text = m.Item2, Foreground = Ui.Text };
                item.MouseEnter += (s, a) => { if (_w.Engine.Mode != mode) item.Background = Hover; };
                item.MouseLeave += (s, a) => Show();
                item.MouseLeftButtonUp += (s, a) => { _w.SetMode(mode); Show(); };
                Ui.Clickable(item, "Mode " + m.Item2, () => { _w.SetMode(mode); Show(); });
                _items.Add(Tuple.Create(mode, item));
                seg.Children.Add(item);
            }
            row.Children.Add(seg);
            row.Children.Add(_now);
            Child = row;
            _timer.Tick += (s, a) => { if (Shell.OnScreen(this)) Show(); };
            _timer.Start();
            Show();
        }

        void Show()
        {
            var e = _w.Engine;
            foreach (var t in _items)
            {
                bool on = e.Mode == t.Item1;
                t.Item2.Background = on ? Chosen : Idle;
                t.Item2.BorderBrush = Mark;
                t.Item2.BorderThickness = new Thickness(0, 0, 0, on ? 2 : 0);
                ((TextBlock)t.Item2.Child).FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
            string cur = e.Power.Current == PState.Saver ? "Silent" : e.Power.Current == PState.Performance ? "Turbo" : e.Power.Current == PState.Balanced ? "Balanced" : "";
            _now.Text = e.Mode == UserMode.Auto && cur.Length > 0 ? "now " + cur : "";
        }
    }
}
