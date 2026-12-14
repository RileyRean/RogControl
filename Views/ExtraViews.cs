using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using RogControl.Services;

namespace RogControl
{
    // Adds the extra tabs and rebuilds the Dashboard layout without touching MainWindow.xaml.
    public static class UiExtras
    {
        static readonly Dictionary<string, Brush> BrushCache = new Dictionary<string, Brush>(StringComparer.OrdinalIgnoreCase);

        // Frozen and cached: timers ask for the same colours every few seconds.
        public static Brush Br(string hex)
        {
            lock (BrushCache)
            {
                Brush b;
                if (BrushCache.TryGetValue(hex, out b)) return b;
                b = (Brush)new BrushConverter().ConvertFromString(hex);
                b.Freeze();
                BrushCache[hex] = b;
                return b;
            }
        }

        public static void CardStyle(Border b, Thickness margin)
        {
            b.Background = Br("#242424");
            b.BorderBrush = Br("#373737");
            b.BorderThickness = new Thickness(1);
            b.CornerRadius = new CornerRadius(6);
            b.Padding = new Thickness(14, 10, 14, 10);
            b.Margin = margin;
        }

        public static void Install(MainWindow w)
        {
            try
            {
                var tabs = App.FindTabs(w);
                if (tabs == null) { Log.Warn("Extra tabs not added: tab control not found"); return; }
                var engine = w.Engine;
                InsertBeforeLast(tabs, "Advanced", new AdvancedView(engine));
                InsertBeforeLast(tabs, "Self-test and diagnostics", SelfTestAndDiagnostics(tabs, engine));
                DashboardLayout.Apply(w, tabs);
            }
            catch (Exception ex) { Log.Error("Installing the extra tabs failed: " + ex); }
        }

        // One section for both: the Self-test card (taken out of its own tab) above the Diagnostics card, report and warnings.
        static UIElement SelfTestAndDiagnostics(TabControl tabs, Engine engine)
        {
            var page = new StackPanel { Margin = new Thickness(18) };
            var selfTab = tabs.Items.OfType<TabItem>().FirstOrDefault(t => t.Header as string == "Self-test");
            if (selfTab != null && selfTab.Content is UIElement)
            {
                var self = (UIElement)selfTab.Content;
                selfTab.Content = null;
                tabs.Items.Remove(selfTab);
                page.Children.Add(Ui.Card(self));
            }
            page.Children.Add(new DiagnosticsView(engine));
            return page;
        }

        static void InsertBeforeLast(TabControl tabs, string header, UIElement content)
        {
            var item = new TabItem { Header = header, Content = content };
            tabs.Items.Insert(Math.Max(0, tabs.Items.Count - 1), item);
        }
    }

    // Regroups the twelve Dashboard cards into sections and adds the fan control card and the cores and threads view.
    internal static class DashboardLayout
    {
        static Border CardOf(FrameworkElement tv)
        {
            DependencyObject d = LogicalTreeHelper.GetParent(tv);
            while (d != null && !(d is Border)) d = LogicalTreeHelper.GetParent(d);
            return d as Border;
        }

        static TextBlock Head(string t)
        {
            return new TextBlock { Text = t, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Ui.Muted, Margin = new Thickness(0, 10, 0, 6) };
        }

        static UniformGrid Row(int cols, params Border[] cards)
        {
            var g = new UniformGrid { Columns = cols };
            foreach (var c in cards) g.Children.Add(c);
            return g;
        }

        static string W(double v) { return double.IsNaN(v) ? "n/a" : v.ToString("0", CultureInfo.InvariantCulture) + " W"; }

        // Live CPU package power (LibreHardwareMonitor) and GPU board power with the limit the NVIDIA driver enforces (NVML).
        static LiveCard CpuPower(Engine e)
        {
            return new LiveCard("CPU power (package)", () => W(e.Cpu == null ? double.NaN : e.Cpu.PackageW), () => "Limits: Power limits tab");
        }

        static LiveCard GpuPower(Engine e)
        {
            return new LiveCard("GPU power", () => e.Power.DgpuOff ? "off (Eco)" : W(e.GpuPowerW),
                () => double.IsNaN(e.GpuLimitW) ? "limit not reported" : "limit " + W(e.GpuLimitW) + " now");
        }

        public static void Apply(MainWindow w, TabControl tabs)
        {
            var dash = tabs.Items.Count > 0 ? tabs.Items[0] as TabItem : null;
            var sv = dash != null ? dash.Content as ScrollViewer : null;
            var panel = sv != null ? sv.Content as StackPanel : null;
            var old = panel != null ? panel.Children.OfType<UniformGrid>().FirstOrDefault() : null;
            if (old == null) { Log.Warn("Dashboard layout not recognised: cards not rearranged"); return; }

            Border cpuT = CardOf(w.tvCpuTemp), gpuT = CardOf(w.tvGpuTemp), eff = CardOf(w.tvEffTemp), gpuL = CardOf(w.tvGpuLoad);
            Border cpuF = CardOf(w.tvCpuFan), gpuF = CardOf(w.tvGpuFan), midF = CardOf(w.tvMidFan);
            Border hz = CardOf(w.tvHz), chg = CardOf(w.tvCharger), bat = CardOf(w.tvBatt), hlt = CardOf(w.tvBattHealth), ps = CardOf(w.tvPState);
            var all = new[] { cpuT, gpuT, eff, gpuL, cpuF, gpuF, midF, hz, chg, bat, hlt, ps };
            if (all.Any(x => x == null)) { Log.Warn("Dashboard cards not found: layout left as it was"); return; }

            old.Children.Clear();
            int at = panel.Children.IndexOf(old);
            panel.Children.RemoveAt(at);
            var parts = new List<UIElement>
            {
                Head("Temperatures and load"), Row(4, cpuT, gpuT, eff, gpuL),
                Head("Fans"), Row(3, cpuF, gpuF, midF), new FanStateCard(w.Engine),
                Head("Power, battery and screen"), Row(4, ps, CpuPower(w.Engine), GpuPower(w.Engine), chg, bat, hlt, hz),
                Head("CPU cores and threads"), new CoresView(w.Engine)
            };
            foreach (var p in parts) panel.Children.Insert(at++, p);
            w.txFan.Visibility = Visibility.Collapsed;
        }
    }

    public class FanStateCard : Border
    {
        readonly Engine _e;
        readonly TextBlock _value = new TextBlock { FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = UiExtras.Br("#F0F0F0") };
        readonly TextBlock _state = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Foreground = Ui.Muted };
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

        public FanStateCard(Engine e)
        {
            _e = e;
            UiExtras.CardStyle(this, new Thickness(0, 0, 8, 8));
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = "Fan control (linked CPU and GPU temperature)", FontSize = 12, Foreground = Ui.Muted });
            stack.Children.Add(_value);
            stack.Children.Add(_state);
            Child = stack;
            _timer.Tick += (s, a) => UpdateView(false);
            _timer.Start();
            UpdateView(true);
        }

        void UpdateView(bool force)
        {
            if (!force && !Shell.OnScreen(this)) return;
            double t = _e.Fans.EffectiveTemp;
            _value.Text = double.IsNaN(t) ? "firmware control" : t.ToString("0") + " C effective";
            _state.Text = string.IsNullOrEmpty(_e.FanStatus) ? "waiting for the first reading..." : _e.FanStatus;
        }
    }

    // Diagnostics (in the Self-test and diagnostics section): one card with the main actions (run, copy report) and the rarely used log tools folded away,
    // then the report and the live list of warnings and errors filling the rest of the tab.
    public class DiagnosticsView : UserControl
    {
        readonly Engine _e;
        readonly TextBox _report = new TextBox();
        readonly TextBox _problems = new TextBox();
        readonly TextBlock _status = Ui.Status();
        readonly Button _run = new Button { Content = "Run diagnostics" };

        public DiagnosticsView(Engine e)
        {
            _e = e;
            var copyReport = new Button { Content = "Copy report" };
            var copyLog = new Button { Content = "Copy full log" };
            var folder = new Button { Content = "Open log folder" };
            _run.Click += RunDiag;
            copyReport.Click += (s, a) => CopyText(_report.Text);
            copyLog.Click += (s, a) => CopyText(Log.Dump());
            folder.Click += (s, a) =>
            {
                try
                {
                    string exe = Proc.SystemExe("explorer.exe");
                    if (exe == null) { _status.Text = "explorer.exe not found. The log folder is " + Log.Dir; return; }
                    using (Process.Start(new ProcessStartInfo(exe, "\"" + Log.Dir + "\"") { UseShellExecute = false })) { }
                }
                catch (Exception ex) { _status.Text = ex.Message; }
            };

            var card = Ui.Card(Ui.Stack(
                Ui.Title("Diagnostics", _run, copyReport),
                Ui.Note("Press 'Run diagnostics' while the slowdown or stutter is happening, then copy the report."),
                Ui.Advanced(Ui.Stack(
                    Ui.Note("The log files are kept in the log folder. Turn on the verbose log (Advanced tab) for more detail."),
                    Ui.Buttons(copyLog, folder)), "More log tools"),
                _status));
            card.Margin = new Thickness(0, 0, 0, 4);

            StyleBox(_report);
            StyleBox(_problems);
            _report.Text = "The report appears here.";

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var label = Ui.Section("Warnings and errors from the log");
            label.Margin = new Thickness(0, 10, 0, 4);
            Grid.SetRow(_report, 0);
            Grid.SetRow(label, 1);
            Grid.SetRow(_problems, 2);
            grid.Children.Add(_report);
            grid.Children.Add(label);
            grid.Children.Add(_problems);

            var dock = new DockPanel();
            DockPanel.SetDock(card, Dock.Top);
            dock.Children.Add(card);
            dock.Children.Add(grid);
            Content = dock;

            foreach (var line in Log.Dump().Split('\n'))
            {
                string l = line.TrimEnd('\r');
                if (IsProblem(l)) _problems.AppendText(l + Environment.NewLine);
            }
            Log.Line += OnLogLine;
        }

        static void StyleBox(TextBox t)
        {
            t.IsReadOnly = true;
            t.Background = UiExtras.Br("#0E0E12");
            t.Foreground = Ui.Text;
            t.FontFamily = new FontFamily("Consolas");
            t.TextWrapping = TextWrapping.Wrap;
            t.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }

        static bool IsProblem(string l) { return l.Contains("[WARN]") || l.Contains("[ERROR]"); }

        void OnLogLine(string line)
        {
            if (!IsProblem(line)) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _problems.AppendText(line + Environment.NewLine);
                if (_problems.Text.Length > 60000) _problems.Text = _problems.Text.Substring(30000);
                _problems.ScrollToEnd();
            }));
        }

        void CopyText(string text)
        {
            try { Clipboard.SetText(text ?? ""); _status.Text = "Copied"; }
            catch (Exception ex) { _status.Text = "Copy failed: " + ex.Message; }
        }

        async void RunDiag(object sender, RoutedEventArgs a)
        {
            _run.IsEnabled = false;
            _status.Text = "Running...";
            try
            {
                string r = await Task.Run(() => DiagnosticsService.BuildReport(_e));
                _report.Text = r;
                _status.Text = "Done " + DateTime.Now.ToString("HH:mm:ss");
                Log.Info("Diagnostics report generated from the Self-test and diagnostics section");
            }
            catch (Exception ex)
            {
                _status.Text = "Failed: " + ex.Message;
                Log.Error("Diagnostics failed: " + ex);
            }
            finally { _run.IsEnabled = true; }
        }
    }

    // Advanced tab: sensor and log settings, then the Curve Optimizer card.
    public class AdvancedView : UserControl
    {
        readonly Engine _e;
        readonly TextBox _gpuPoll = Ui.Number();
        readonly CheckBox _verbose = Ui.Check("Verbose log (adds debug detail such as sensor and powercfg readbacks)");
        readonly TextBlock _saved = Ui.Status();

        public AdvancedView(Engine e)
        {
            _e = e;
            var p = new StackPanel { Margin = new Thickness(18) };

            var save = new Button { Content = "Apply advanced settings" };
            save.Click += (s, a) => { Save(); _saved.Text = "Saved " + DateTime.Now.ToString("HH:mm:ss"); };
            p.Children.Add(Ui.Card(Ui.Stack(
                Ui.Title("Sensors and log"),
                Ui.Note("How often the GPU sensors are read and how much detail the log keeps."),
                Ui.Row("GPU sensor refresh every", _gpuPoll, new TextBlock { Text = "seconds (0 = every poll)", Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center }),
                _verbose,
                Ui.Note("Whether the CPU may be limited in Silent while a game runs is set on the Power tab. Variable refresh rate (Windows switch, G-Sync and the GPU mode) is on the Display tab."),
                Ui.Buttons(save),
                _saved)));

            p.Children.Add(new CurveOptimizerCard(e));

            Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = p };
            // Loaded at start and when all settings are replaced, not when scrolled into view (that would drop typed values).
            SettingsEvents.Replaced += Load;
            Load();
        }

        static int ParseInt(string t, int def, int min, int max)
        {
            int v;
            if (!int.TryParse((t ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return def;
            return Math.Max(min, Math.Min(max, v));
        }

        void Load()
        {
            var s = _e.Settings;
            _gpuPoll.Text = s.GpuPollSeconds.ToString(CultureInfo.InvariantCulture);
            _verbose.IsChecked = s.VerboseLog;
        }

        void Save()
        {
            var s = _e.Settings;
            s.GpuPollSeconds = ParseInt(_gpuPoll.Text, 6, 0, 120);
            s.VerboseLog = _verbose.IsChecked == true;
            _e.SettingsChanged();
        }
    }
}
