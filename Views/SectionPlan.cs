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
    //   Overview:    Dashboard, Profiles, Statistics
    //   Performance: Power modes, Games, Power limits, CPU and undervolt, Graphics
    //   Hardware:    Fans, Display, Keyboard, Battery
    //   App:         General, Updates, Diagnostics and log, Reset
    public static class SectionPlan
    {
        public static readonly string[] Order =
        {
            "Dashboard", "Profiles", "Statistics",
            "Power modes", "Games", "Power limits", "CPU and undervolt", "Graphics",
            "Fans", "Display", "Keyboard", "Battery",
            "General", "Updates", "Diagnostics and log", "Reset"
        };

        // Menu group heading shown above the first section of each group.
        public static readonly Dictionary<string, string> GroupStart = new Dictionary<string, string>
        {
            { "Dashboard", "Overview" }, { "Power modes", "Performance" }, { "Fans", "Hardware" }, { "General", "App" }
        };

        public static void Apply(MainWindow w)
        {
            try
            {
                var tabs = App.FindTabs(w);
                if (tabs == null) return;

                Step("Profiles", () => tabs.Items.Add(new TabItem { Header = "Profiles", Content = Page(new ProfileCard(w)) }));

                // Power modes: the Power tab without its CPU limits (they go to Power limits) and game lists (own section).
                Step("Power modes", () =>
                {
                    var power = Tab(tabs, "Power");
                    var view = power != null ? power.Content as PowerView : null;
                    if (view == null) { Log.Warn("Sections: Power view not found; Games and Windows CPU limits not placed"); return; }
                    power.Header = "Power modes";
                    tabs.Items.Add(new TabItem { Header = "Games", Content = Page(view.GamesCard) });
                    var limitsTab = Tab(tabs, "Power limits");
                    var limits = limitsTab != null ? Find<PowerLimitsView>(limitsTab.Content as DependencyObject) : null;
                    if (limits != null) limits.Children.Add(view.CpuLimitsCard);
                    else tabs.Items.Add(new TabItem { Header = "Power limits", Content = Page(view.CpuLimitsCard) });
                });

                // Statistics: the recordings and graphs, then the per-core statistics of the CPU view.
                Step("Statistics", () =>
                {
                    var cpu = Tab(tabs, "CPU");
                    var view = cpu != null ? Find<CpuTestView>(cpu.Content as DependencyObject) : null;
                    if (view == null) { Log.Warn("Sections: CPU view not found; Core statistics not placed"); return; }
                    var statsTab = Tab(tabs, "Statistics");
                    var stats = statsTab != null ? Find<StatsView>(statsTab.Content as DependencyObject) : null;
                    if (stats != null) stats.Children.Add(view.CoreStatsCard);
                    else tabs.Items.Add(new TabItem { Header = "Statistics", Content = Page(view.CoreStatsCard) });
                });

                // CPU and undervolt: chip quality, the Curve Optimizer settings, start-up safety, the Curve Optimizer test,
                // then the single-core and all-core tests.
                Step("CPU and undervolt", () =>
                {
                    var cpu = Tab(tabs, "CPU");
                    if (cpu == null) { Log.Warn("Sections: CPU section not found; Curve Optimizer and start-up safety cards not placed"); return; }
                    cpu.Header = "CPU and undervolt";
                    var view = Find<CpuTestView>(cpu.Content as DependencyObject);
                    if (view == null) { Log.Warn("Sections: CPU view not found; Curve Optimizer and start-up safety cards not placed"); return; }
                    int at = Math.Min(1, view.Children.Count);
                    view.Children.Insert(at, new CurveOptimizerCard(w.Engine));
                    view.Children.Insert(at + 1, new StartupSafetyCard(w));
                    var tests = view.Children.OfType<FrameworkElement>().FirstOrDefault(c => TitleOf(c) == "Core tests");
                    if (tests != null) { view.Children.Remove(tests); view.Children.Add(tests); }
                });

                Step("Graphics", () => tabs.Items.Add(new TabItem { Header = "Graphics", Content = Page(new GpuModeCard(w), new EcoCard(w), new GpuSensorCard(w)) }));
                Step("Updates", () => tabs.Items.Add(new TabItem { Header = "Updates", Content = Page(new UpdateCard(w), new PrerequisitesCard(w)) }));
                Step("Reset", () => tabs.Items.Add(new TabItem { Header = "Reset", Content = Page(new ResetCard(w), new ResetAllCard(w)) }));

                // Diagnostics and log: self-test, diagnostics, then the log with its verbose switch (the old Log tab).
                Step("Diagnostics and log", () =>
                {
                    var diagTab = Tab(tabs, "Diagnostics and log");
                    var diag = diagTab != null ? diagTab.Content as Panel : null;
                    var logTab = Tab(tabs, "Log");
                    if (diag == null || logTab == null) { Log.Warn("Sections: Diagnostics or Log not found; the log keeps its own section"); return; }
                    logTab.Content = null;
                    tabs.Items.Remove(logTab);
                    diag.Children.Add(new LoggingCard(w, w.tbLog));
                });

                // Dashboard: the Auto / Silent / Balanced / Turbo bar under the profile picker, then why that mode runs.
                Step("Dashboard", () =>
                {
                    var dash = Tab(tabs, "Dashboard");
                    var bar = dash != null ? Find<ProfileBar>(dash.Content as DependencyObject) : null;
                    var dashStack = bar != null ? bar.Parent as Panel : null;
                    if (dashStack != null)
                    {
                        int at = dashStack.Children.IndexOf(bar) + 1;
                        dashStack.Children.Insert(at, new ModeBar(w));
                        dashStack.Children.Insert(at + 1, NowCard(dashStack, w.txPower, w.txPowerWhy, w.txGame, w.txChargerInfo, w.txCharge));
                    }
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
            // Anything not in the plan goes before Diagnostics and log, so nothing is lost.
            int before = tabs.Items.OfType<TabItem>().ToList().FindIndex(x => x.Header as string == "Diagnostics and log");
            foreach (var t in items)
            {
                Log.Warn("Section '" + t.Header + "' is not in the section plan; placed before Diagnostics and log");
                if (before >= 0) tabs.Items.Insert(before++, t); else tabs.Items.Add(t);
            }
        }

        static TabItem Tab(TabControl tabs, string header) { return tabs.Items.OfType<TabItem>().FirstOrDefault(t => t.Header as string == header); }

        // The Dashboard's status lines (MainWindow.Refresh writes them), taken out of the bottom of the page into one card.
        static Border NowCard(Panel from, params TextBlock[] lines)
        {
            var stack = new StackPanel();
            foreach (var t in lines)
            {
                from.Children.Remove(t);
                t.FontSize = 13;
                t.Margin = new Thickness(0, 2, 0, 2);
                stack.Children.Add(t);
            }
            var card = new Border { Child = stack };
            UiExtras.CardStyle(card, new Thickness(0, 0, 8, 10));
            return card;
        }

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

    // Graphics: ASUS Eco mode (NVIDIA GPU off in Silent). Applied like the Power modes section's cards.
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
            Action save = () => _w.Engine.Settings.EcoInSaver = _eco.IsChecked == true;
            SettingsEvents.SavingAll += save;
            SettingsEvents.SavedAll += t => { Load(); _status.Text = t; };
            apply.Click += (s, a) =>
            {
                save();
                _w.Engine.SettingsChanged();
                _w.Engine.ReapplyPower();
                _status.Text = "Applied " + DateTime.Now.ToString("HH:mm:ss");
            };
            Child = Ui.Stack(
                Ui.Title("Eco mode", Ui.Primary(apply)),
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
            Action save = () =>
            {
                int v;
                if (!int.TryParse((_poll.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) v = 6;
                _w.Engine.Settings.GpuPollSeconds = Math.Max(0, Math.Min(120, v));
            };
            SettingsEvents.SavingAll += save;
            SettingsEvents.SavedAll += t => { Load(); _status.Text = t; };
            apply.Click += (s, a) =>
            {
                save();
                _w.Engine.SettingsChanged();
                Load();
                _status.Text = "Applied " + DateTime.Now.ToString("HH:mm:ss");
            };
            Child = Ui.Stack(
                Ui.Title("GPU sensors", Ui.Primary(apply)),
                Ui.Note("How often the NVIDIA GPU's load, temperature and power are read. Reading it less often lets the GPU sleep longer. While linked fans are on, the temperature for the fans is never older than 5 seconds."),
                Ui.Row("Read the GPU every", _poll, new TextBlock { Text = "seconds (0 = every poll)", Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center }),
                _status);
            SettingsEvents.Replaced += Load;
            Load();
        }

        void Load() { _poll.Text = _w.Engine.Settings.GpuPollSeconds.ToString(CultureInfo.InvariantCulture); }
    }

    // Diagnostics and log: the log itself and its level of detail (saved when ticked).
    public class LoggingCard : Border
    {
        readonly MainWindow _w;
        readonly CheckBox _verbose = Ui.Check("Verbose log (adds debug detail such as sensor and powercfg readbacks)");

        public LoggingCard(MainWindow w, TextBox log)
        {
            _w = w;
            GeneralExtras.Style(this);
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

    // Reset: every setting back to its default (the same as the old General button), behind a confirmation.
    public class ResetAllCard : Border
    {
        public ResetAllCard(MainWindow w)
        {
            GeneralExtras.Style(this);
            var reset = new Button { Content = "Reset all settings to defaults" };
            reset.Click += (s, a) => w.ResetAllToDefaults();
            Child = Ui.Stack(
                Ui.Title("Reset all settings", Ui.Danger(reset)),
                Ui.Note("Puts every setting in every section back to its default: power, display, charge limit, fans, keyboard and start-up. Self-test results and saved profiles are kept."),
                GeneralExtras.Warning("Save your settings as a profile first if you want to keep them."));
        }
    }

    // Dashboard: Auto / Silent / Balanced / Turbo, the same control as the Power modes section's Mode card (Views/ModeSelector.cs).
    public class ModeBar : Border
    {
        readonly MainWindow _w;
        readonly ModeSelector _modes;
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
            _modes = new ModeSelector(w, Show);
            DockPanel.SetDock(_modes, Dock.Left);
            row.Children.Add(_modes);
            row.Children.Add(_now);
            Child = row;
            _timer.Tick += (s, a) => { if (Shell.OnScreen(this)) Show(); };
            _timer.Start();
            Show();
        }

        void Show()
        {
            var e = _w.Engine;
            string cur = e.Power.Current == PState.Saver ? "Silent" : e.Power.Current == PState.Performance ? "Turbo" : e.Power.Current == PState.Balanced ? "Balanced" : "";
            _now.Text = e.Mode == UserMode.Auto && cur.Length > 0 ? "now " + cur : "";
        }
    }
}
