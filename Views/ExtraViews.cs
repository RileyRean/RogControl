using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using RogControl.Services;

namespace RogControl
{
    // Adds the extra tabs and the Dashboard CPU card without touching MainWindow.xaml.
    public static class UiExtras
    {
        public static Brush Br(string hex) { return (Brush)new BrushConverter().ConvertFromString(hex); }

        public static void Install(MainWindow w)
        {
            try
            {
                var tabs = App.FindTabs(w);
                if (tabs == null) { Log.Warn("Extra tabs not added: tab control not found"); return; }
                var engine = w.Engine;
                InsertBeforeLast(tabs, "Advanced", new AdvancedView(engine));
                InsertBeforeLast(tabs, "Diagnostics", new DiagnosticsView(engine));
                var dash = tabs.Items.Count > 0 ? tabs.Items[0] as TabItem : null;
                var sv = dash != null ? dash.Content as ScrollViewer : null;
                var panel = sv != null ? sv.Content as StackPanel : null;
                if (panel != null) panel.Children.Insert(Math.Min(1, panel.Children.Count), new CpuCard(engine));
                else Log.Warn("CPU card not added: Dashboard layout not recognised");
            }
            catch (Exception ex) { Log.Error("Installing the extra tabs failed: " + ex); }
        }

        static void InsertBeforeLast(TabControl tabs, string header, UIElement content)
        {
            var item = new TabItem { Header = header, Content = content };
            tabs.Items.Insert(Math.Max(0, tabs.Items.Count - 1), item);
        }
    }

    public class CpuCard : Border
    {
        readonly Engine _e;
        readonly TextBlock _summary = new TextBlock { FontSize = 15, TextWrapping = TextWrapping.Wrap };
        readonly TextBlock _temps = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 6) };
        readonly TextBlock _cores = new TextBlock { FontFamily = new FontFamily("Consolas"), FontSize = 13 };
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

        public CpuCard(Engine e)
        {
            _e = e;
            Background = UiExtras.Br("#242424");
            BorderBrush = UiExtras.Br("#373737");
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(6);
            Padding = new Thickness(14, 10, 14, 10);
            Margin = new Thickness(0, 4, 8, 8);
            var label = new TextBlock { Text = "CPU", FontSize = 12, Foreground = UiExtras.Br("#A8A8A8") };
            _temps.Foreground = UiExtras.Br("#A8A8A8");
            var stack = new StackPanel();
            stack.Children.Add(label);
            stack.Children.Add(_summary);
            stack.Children.Add(_temps);
            stack.Children.Add(_cores);
            Child = stack;
            _timer.Tick += (s, a) => UpdateView();
            _timer.Start();
            UpdateView();
        }

        static string Pct(double v) { return double.IsNaN(v) ? "n/a" : v.ToString("0") + "%"; }
        static string Mhz(double v) { return double.IsNaN(v) ? "n/a" : v.ToString("0"); }
        static string Deg(double v) { return double.IsNaN(v) ? "n/a" : v.ToString("0") + " C"; }

        void UpdateView()
        {
            try
            {
                var c = _e.Cpu;
                if (c == null) return;
                var clocks = c.Cores.Where(x => !double.IsNaN(x.Mhz)).Select(x => x.Mhz).ToList();
                string avg = clocks.Count == 0 ? "n/a" : (clocks.Average() / 1000.0).ToString("0.00") + " GHz";
                string es = _e.EnergySaverOn == null ? "unknown" : _e.EnergySaverOn.Value ? "on" : "off";
                _summary.Text = "Load " + Pct(c.TotalLoad) + "    average clock " + avg + "    Windows energy saver: " + es + "    VRR: " + _e.Vrr.Status;

                if (c.Temps.Count == 0 && double.IsNaN(c.MaxTemp)) _temps.Text = "No CPU temperature sensors reported (PawnIO missing or not running as administrator?)";
                else
                {
                    string list = string.Join("    ", c.Temps.Select(t => t.Key + " " + t.Value.ToString("0") + " C"));
                    bool coreTemps = c.Cores.Any(x => !double.IsNaN(x.Temp));
                    _temps.Text = "Hottest sensor " + Deg(c.MaxTemp) + (list.Length > 0 ? "    " + list : "") + (coreTemps ? "" : "    (this CPU does not report per-core temperatures)");
                }

                if (c.Cores.Count == 0) { _cores.Text = "No per-core sensors reported."; return; }
                bool showTemp = c.Cores.Any(x => !double.IsNaN(x.Temp));
                var sb = new StringBuilder();
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0,-7}{1,7}{2,9}{3}", "Core", "Load", "MHz", showTemp ? "     Temp" : ""));
                foreach (var core in c.Cores)
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0,-7}{1,7}{2,9}{3}", "#" + core.Index, Pct(core.Load), Mhz(core.Mhz), showTemp ? "  " + Deg(core.Temp).PadLeft(7) : ""));
                _cores.Text = sb.ToString().TrimEnd();
            }
            catch (Exception ex) { Log.Debug("CPU card update failed: " + ex.Message); }
        }
    }

    public class DiagnosticsView : UserControl
    {
        readonly Engine _e;
        readonly TextBox _report = new TextBox();
        readonly TextBox _problems = new TextBox();
        readonly TextBlock _status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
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
                try { Process.Start("explorer.exe", Log.Dir); }
                catch (Exception ex) { _status.Text = ex.Message; }
            };
            _status.Foreground = UiExtras.Br("#A8A8A8");

            var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 8, 12, 4) };
            bar.Children.Add(_run);
            bar.Children.Add(copyReport);
            bar.Children.Add(copyLog);
            bar.Children.Add(folder);
            bar.Children.Add(_status);

            StyleBox(_report);
            StyleBox(_problems);
            _report.Text = "Press 'Run diagnostics' while the slowdown or stutter is happening, then copy the report.";

            var grid = new Grid { Margin = new Thickness(12, 0, 12, 12) };
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var label = new TextBlock { Text = "Warnings and errors from the log", Margin = new Thickness(0, 10, 0, 4), FontWeight = FontWeights.SemiBold };
            Grid.SetRow(_report, 0);
            Grid.SetRow(label, 1);
            Grid.SetRow(_problems, 2);
            grid.Children.Add(_report);
            grid.Children.Add(label);
            grid.Children.Add(_problems);

            var dock = new DockPanel();
            DockPanel.SetDock(bar, Dock.Top);
            dock.Children.Add(bar);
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
            t.Foreground = UiExtras.Br("#E6E6E6");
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
                Log.Info("Diagnostics report generated from the Diagnostics tab");
            }
            catch (Exception ex)
            {
                _status.Text = "Failed: " + ex.Message;
                Log.Error("Diagnostics failed: " + ex);
            }
            finally { _run.IsEnabled = true; }
        }
    }

    public class AdvancedView : UserControl
    {
        readonly Engine _e;
        readonly CheckBox _noCap = new CheckBox { Content = "Never limit the CPU in saver while a game is running (keeps boost and full speed in games, even on a weak charger)" };
        readonly TextBox _gpuPoll = new TextBox { Width = 70 };
        readonly CheckBox _verbose = new CheckBox { Content = "Verbose log (adds debug detail such as sensor and powercfg readbacks)" };
        readonly CheckBox _vrr = new CheckBox { Content = "Keep the Windows variable refresh rate setting turned on" };
        readonly TextBlock _vrrStatus = new TextBlock { Foreground = UiExtras.Br("#A8A8A8"), Margin = new Thickness(0, 2, 0, 2) };
        readonly CheckBox _uvAck = new CheckBox { Content = "I understand that a wrong value can crash or freeze this PC" };
        readonly TextBox _uvExe = new TextBox();
        readonly TextBox _uvArgs = new TextBox();
        readonly TextBox _uvOffset = new TextBox { Width = 70 };
        readonly TextBox _uvMin = new TextBox { Width = 70 };
        readonly TextBox _uvMax = new TextBox { Width = 70 };
        readonly CheckBox _uvStart = new CheckBox { Content = "Re-apply the offset at startup and after sleep" };
        readonly TextBlock _uvStatus = new TextBlock { Foreground = UiExtras.Br("#A8A8A8"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        readonly TextBlock _saved = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = UiExtras.Br("#A8A8A8"), Margin = new Thickness(6, 0, 0, 0) };

        public AdvancedView(Engine e)
        {
            _e = e;
            var p = new StackPanel { Margin = new Thickness(18) };

            p.Children.Add(Head("Performance guard and log"));
            p.Children.Add(_noCap);
            p.Children.Add(Line("GPU sensor (nvidia-smi) refresh every (seconds, 0 = every poll)", _gpuPoll));
            p.Children.Add(_verbose);

            p.Children.Add(Head("Variable refresh rate (dynamic refresh)"));
            p.Children.Add(_vrr);
            p.Children.Add(_vrrStatus);
            var vrrNow = new Button { Content = "Check / apply now", HorizontalAlignment = HorizontalAlignment.Left };
            vrrNow.Click += VrrNow;
            p.Children.Add(vrrNow);
            p.Children.Add(Note("RogControl only manages the Windows toggle. VRR also needs a panel that supports it and the G-Sync or FreeSync setting in the graphics driver. Games already running may need a restart."));

            p.Children.Add(Head("CPU undervolt (Curve Optimizer) - EXPERIMENTAL, off until you set it up"));
            p.Children.Add(Note("RogControl has no built-in undervolt writer. It runs a tool you choose (for example ryzenadj.exe) with the arguments below. A wrong value can crash or freeze the PC. G-Helper limits the offset to -40..0 by default and says its offsets reset on reboot. Start small (for example -5), test stability, and raise it in small steps. Dry run only logs the command."));
            p.Children.Add(_uvAck);
            p.Children.Add(new TextBlock { Text = "Tool (full path to the .exe)", Margin = new Thickness(0, 8, 0, 3) });
            p.Children.Add(_uvExe);
            p.Children.Add(new TextBlock { Text = "Arguments", Margin = new Thickness(0, 8, 0, 3) });
            p.Children.Add(_uvArgs);
            p.Children.Add(Note("{offset} becomes the offset (for example -20). {hex} becomes the 0x... form some tools expect (0x100000 minus the amount for negative values). RogControl cannot check which flag your tool version uses; read its help first."));
            p.Children.Add(Line("Offset to apply", _uvOffset));
            p.Children.Add(Line("Lowest allowed offset (default -40)", _uvMin));
            p.Children.Add(Line("Highest allowed offset (default 0)", _uvMax));
            p.Children.Add(_uvStart);
            var uvRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            var uvApply = new Button { Content = "Apply offset now" };
            var uvReset = new Button { Content = "Set offset to 0 now" };
            uvApply.Click += UvApply;
            uvReset.Click += UvReset;
            uvRow.Children.Add(uvApply);
            uvRow.Children.Add(uvReset);
            p.Children.Add(uvRow);
            p.Children.Add(_uvStatus);

            var saveRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0) };
            var save = new Button { Content = "Apply advanced settings" };
            save.Click += (s, a) => { Save(); _saved.Text = "Saved " + DateTime.Now.ToString("HH:mm:ss"); };
            saveRow.Children.Add(save);
            saveRow.Children.Add(_saved);
            p.Children.Add(saveRow);

            Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = p };
            IsVisibleChanged += (s, a) => { if (IsVisible) Load(); };
            Load();
        }

        static TextBlock Head(string t) { return new TextBlock { Text = t, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 18, 0, 6) }; }
        static TextBlock Note(string t) { return new TextBlock { Text = t, Foreground = UiExtras.Br("#A8A8A8"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) }; }

        static StackPanel Line(string label, FrameworkElement box)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 2) };
            row.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 5, 10, 0) });
            row.Children.Add(box);
            return row;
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
            _noCap.IsChecked = s.NoCapInGame;
            _gpuPoll.Text = s.GpuPollSeconds.ToString(CultureInfo.InvariantCulture);
            _verbose.IsChecked = s.VerboseLog;
            _vrr.IsChecked = s.VrrEnsure;
            _vrrStatus.Text = "Windows setting now: " + _e.Vrr.Status;
            _uvAck.IsChecked = s.UvAck;
            _uvExe.Text = s.UvExePath;
            _uvArgs.Text = s.UvArgs;
            _uvOffset.Text = s.UvOffset.ToString(CultureInfo.InvariantCulture);
            _uvMin.Text = s.UvMin.ToString(CultureInfo.InvariantCulture);
            _uvMax.Text = s.UvMax.ToString(CultureInfo.InvariantCulture);
            _uvStart.IsChecked = s.UvApplyOnStart;
            _uvStatus.Text = "Last result: " + _e.Undervolt.Status;
        }

        void Save()
        {
            var s = _e.Settings;
            s.NoCapInGame = _noCap.IsChecked == true;
            s.GpuPollSeconds = ParseInt(_gpuPoll.Text, 6, 0, 120);
            s.VerboseLog = _verbose.IsChecked == true;
            s.VrrEnsure = _vrr.IsChecked == true;
            s.UvAck = _uvAck.IsChecked == true;
            s.UvExePath = _uvExe.Text.Trim();
            s.UvArgs = _uvArgs.Text.Trim();
            s.UvMin = ParseInt(_uvMin.Text, -40, -100, 0);
            s.UvMax = ParseInt(_uvMax.Text, 0, 0, 20);
            s.UvOffset = ParseInt(_uvOffset.Text, 0, -100, 20);
            s.UvApplyOnStart = _uvStart.IsChecked == true;
            _e.SettingsChanged();
        }

        async void VrrNow(object sender, RoutedEventArgs a)
        {
            Save();
            var s = _e.Settings;
            string r = await Task.Run(() => _e.Vrr.CheckNow(s, s.DryRun));
            _vrrStatus.Text = "Windows setting now: " + r;
        }

        async void UvApply(object sender, RoutedEventArgs a)
        {
            Save();
            await RunUv(_e.Settings.UvOffset);
        }

        async void UvReset(object sender, RoutedEventArgs a)
        {
            _uvOffset.Text = "0";
            Save();
            await RunUv(0);
        }

        async Task RunUv(int offset)
        {
            var s = _e.Settings;
            _uvStatus.Text = "Running...";
            string r = await Task.Run(() => _e.Undervolt.Apply(s, s.DryRun, offset));
            _uvStatus.Text = "Last result: " + r;
        }
    }
}
