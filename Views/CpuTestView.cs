using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using RogControl.Models;
using RogControl.Services;

namespace RogControl
{
    // A simple read-only table: one header row and text cells, updated in place.
    public class TextTable : Grid
    {
        static readonly Brush Line = UiExtras.Br("#434953");
        static readonly FontFamily TextFont = Ui.Font, NumberFont = Ui.Font;
        readonly int _cols;
        readonly List<TextBlock[]> _rows = new List<TextBlock[]>();
        readonly TextBlock[] _heads;
        // A column that says nothing on this PC.
        int _hidden = -1;

        public TextTable(params string[] headers)
        {
            _cols = headers.Length;
            _heads = new TextBlock[_cols];
            Margin = new Thickness(0, 6, 0, 0);
            for (int c = 0; c < _cols; c++) ColumnDefinitions.Add(new ColumnDefinition { Width = c == _cols - 1 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int c = 0; c < _cols; c++)
            {
                var t = new TextBlock { Text = headers[c], Foreground = Ui.Muted, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 14, 4) };
                SetColumn(t, c);
                Children.Add(_heads[c] = t);
            }
        }

        public void Hide(int column)
        {
            _hidden = column;
            _heads[column].Visibility = Visibility.Collapsed;
        }

        public void SetRows(IList<string[]> rows)
        {
            while (_rows.Count < rows.Count)
            {
                int r = _rows.Count + 1;
                RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var cells = new TextBlock[_cols];
                var bg = new Border { Background = r % 2 == 0 ? Line : Brushes.Transparent };
                SetRow(bg, r);
                SetColumnSpan(bg, _cols);
                Children.Add(bg);
                for (int c = 0; c < _cols; c++)
                {
                    cells[c] = new TextBlock { Margin = new Thickness(0, 2, 14, 2), FontFamily = c == 0 ? TextFont : NumberFont, TextWrapping = c == _cols - 1 ? TextWrapping.Wrap : TextWrapping.NoWrap };
                    SetRow(cells[c], r);
                    SetColumn(cells[c], c);
                    Children.Add(cells[c]);
                }
                _rows.Add(cells);
            }
            for (int r = 0; r < _rows.Count; r++)
            {
                bool shown = r < rows.Count;
                for (int c = 0; c < _cols; c++)
                {
                    _rows[r][c].Visibility = shown && c != _hidden ? Visibility.Visible : Visibility.Collapsed;
                    if (shown) _rows[r][c].Text = c < rows[r].Length ? rows[r][c] : "";
                }
            }
        }
    }

    // Tuning, Core tests: statistics per core and thread, preferred cores, a single-core boost test, an all-core test, the
    // Curve Optimizer tester and the CPU boost comparison (Views/BoostCard.cs).
    public class CpuTestView : StackPanel
    {
        readonly Engine _e;
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };

        readonly TextBlock _statHead = new TextBlock { Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap };
        readonly TextBlock _prefNote = Ui.Status();
        readonly TextTable _stats = new TextTable("Core", "CCD", "Preferred", "Threads", "Clock now", "Min", "Avg", "Max", "Temp max", "Load avg", "Power max");
        readonly TextTable _threads = new TextTable("Thread", "Core", "Load now", "Load avg", "Load max", "");
        List<PreferredCores.Rank> _ranks = new List<PreferredCores.Rank>();
        string _rankSource = "reading...";

        readonly TextBox _scanSec = Ui.Number(), _allSec = Ui.Number();
        readonly TextBlock _testStatus = Ui.Status();
        readonly TextTable _results = new TextTable("Core", "1-core avg", "1-core max", "Rank", "1-core temp", "1-core power", "All-core avg", "All-core max", "All-core temp", "Errors");
        readonly TextBlock _resultHead = new TextBlock { Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };

        readonly TextBox _tuneMin = Ui.Number(), _tuneStep = Ui.Number(), _tuneMargin = Ui.Number(), _tuneFloor = Ui.Number();
        readonly RadioButton _modeFind = new RadioButton { Content = "Find the lowest stable value for every core (automatic)", GroupName = "TuneMode", Margin = new Thickness(0, 4, 0, 0) };
        readonly RadioButton _modeVerify = new RadioButton { Content = "Only check the start values (pass or fail per core)", GroupName = "TuneMode", Margin = new Thickness(0, 2, 0, 0) };
        readonly RadioButton _fromZero = new RadioButton { Content = "Start at 0 on every core (recommended)", GroupName = "TuneStart", Margin = new Thickness(0, 8, 0, 0) };
        readonly RadioButton _fromSettings = new RadioButton { Content = "Start at my Curve Optimizer settings (Tuning, Processor)", GroupName = "TuneStart", Margin = new Thickness(0, 2, 0, 0) };
        readonly CheckBox _refine = Ui.Check("After the first failure, go on in single steps from the last value that passed");
        readonly CheckBox _useQuality = Ui.Check("Use the factory ranking of the cores (CPPC): smaller steps and a longer final check for the best cores");
        readonly CheckBox _finalCheck = Ui.Check("Check every result once more at the end, with short bursts of work from idle, and compare the speed with 0");
        readonly RadioButton _loadBuiltin = new RadioButton { Content = "Built-in load (light, AVX, cache and burst phases with idle pauses; checks every result)", GroupName = "TuneLoad", Margin = new Thickness(0, 4, 0, 0) };
        readonly RadioButton _loadYc = new RadioButton { Content = "y-cruncher stress test (download it with the button below, or pick a binary you have)", GroupName = "TuneLoad", Margin = new Thickness(0, 2, 0, 0) };
        readonly TextBox _ycPath = new TextBox { MinWidth = 300, Margin = new Thickness(0, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center };
        readonly Button _ycDownload = new Button { Content = "Download y-cruncher" };
        readonly TextBlock _ycStatus = new TextBlock { Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap };
        System.Threading.CancellationTokenSource _ycCts;
        readonly TextBlock _estimate = new TextBlock { Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        readonly TextBlock _tuneStatus = Ui.Status();
        readonly TextTable _tuneTable = new TextTable("Core", "CCD", "Quality", "Last passed", "Testing now", "Tests", "Result", "Notes");
        readonly TextBox _tuneLog = new TextBox { Height = 160, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = Ui.Mono, Margin = new Thickness(0, 6, 0, 0) };
        readonly Button _start = new Button { Content = "Start" }, _stop = new Button { Content = "Stop" }, _continue = new Button { Content = "Continue" }, _use = new Button { Content = "Use these results" }, _clear = new Button { Content = "Clear" };
        readonly TextTable _quality = new TextTable("Core", "CCD", "CPPC highest", "Chip rank", "Max clock (estimated)", "Windows preferred", "1-core test max", "Curve Optimizer result", "");
        readonly TextBlock _qualityNote = Ui.Status();
        readonly Button _qualityBtn = new Button { Content = "Read from the CPU again" };
        readonly TextBox _extendFloor = Ui.Number();
        readonly Button _extendBtn = new Button { Content = "Test these cores further" };
        readonly TextBlock _floorCores = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        readonly Button _scanBtn = new Button { Content = "Single-core boost test" }, _allBtn = new Button { Content = "All-core test" }, _stopTests = new Button { Content = "Stop" };
        readonly Button _compareBtn = new Button { Content = "Compare power and heat with 0" };
        readonly TextBlock _compareHead = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
        readonly TextTable _compare = new TextTable("", "Every core: at 0", "Undervolted", "Difference", "A few cores: at 0", "Undervolted", "Difference");
        int _logCount = -1;
        string _logLast;
        // When a message from a button was shown in the Curve Optimizer status line; the timer leaves it there for a while.
        DateTime _tuneMsgAt = DateTime.MinValue;

        // A unit after a number box ("s", "min").
        static TextBlock Unit(string t) { return new TextBlock { Text = t, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) }; }

        readonly Border _qualityCard;

        // 'Core 5', with its kind where the cores differ. Without it when the sensors count other cores than Windows.
        static string CoreName(int index, int count)
        {
            var topo = CpuTopology.Cores;
            return CpuTopology.CoreName(index + 1, topo.Count == count && index >= 0 && index < count ? topo[index].Kind : CoreKind.Standard);
        }

        public Border CoreStatsCard { get; private set; }

        public CpuTestView(MainWindow w)
        {
            _e = w.Engine;

            // ---- statistics ----
            var reset = new Button { Content = "Reset statistics" };
            reset.Click += (s, a) => { CpuStats.Reset(); UpdateStats(); };
            // Shown in History, CPU cores (Views/Places.cs).
            CoreStatsCard = Ui.Card(Ui.Stack(
                Ui.Title("Core statistics", Ui.Danger(reset)),
                Ui.Note("Collected from every sensor reading since RogControl started or since Reset. 'Min' is usually the idle clock, 'Max' the highest boost seen."),
                _statHead,
                _stats,
                Ui.Advanced(_threads, "Threads"),
                Ui.Advanced(Ui.Note(IntelCpu.IsIntel() ? "Readings come once per poll, every few seconds. 'Preferred' is the order Windows uses to place work on the fastest cores (CPPC preferred cores, set by the firmware)."
                    : "Readings come once per poll, every few seconds. Temperatures are per CCD when the CPU has no per-core sensor. 'Preferred' is the order Windows uses to place work on the fastest cores (CPPC preferred cores, set by the firmware); Ryzen Master's 'best core' stars are a different, electrical ranking, so the two can differ."),
                    "About these numbers"),
                _prefNote));

            // ---- Curve Optimizer tester ----
            var browse = new Button { Content = "Choose y-cruncher binary..." };
            browse.Click += (s, a) => Browse();
            _ycDownload.Click += (s, a) => DownloadYCruncher();
            var curve = Ui.Card(Ui.Stack(
                Ui.Title("Curve Optimizer test per core (PBO undervolt)", true),
                Ui.Note("Finds how far each core can be undervolted, one core at a time, the way CoreCycler's automatic mode and Hydra work."),
                new TextBlock { Text = "Expect the PC to freeze or restart during this test: save and close your work first. After such a restart, RogControl marks the value as failed and waits for you to press Continue. The values are only used after you press 'Use these results' and then apply them in Tuning, Processor.", Foreground = Ui.Warn, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) },
                _modeFind,
                _modeVerify,
                _fromZero,
                _fromSettings,
                Now.Line(UndervoltService.CoresNow, CurveOptimizerCard.OffsetsText, 60),
                _useQuality,
                _finalCheck,
                Ui.Advanced(Ui.Stack(
                    Ui.Row("Minutes per core and step", _tuneMin, Unit("min")),
                    Ui.Row("Step", _tuneStep),
                    Ui.Row("Safety margin", _tuneMargin),
                    Ui.Row("Lowest value to try", _tuneFloor),
                    _refine),
                    "Step, safety margin and lowest value"),
                Ui.Advanced(Ui.Stack(
                    _loadBuiltin,
                    _loadYc,
                    Ui.Row("", _ycPath, browse),
                    Ui.Buttons(_ycDownload),
                    _ycStatus,
                    Ui.Note("Download y-cruncher gets the latest release from its author's GitHub page (about 45 MB), checks it against the checksum GitHub publishes, unpacks it to %ProgramData%\\RogControl\\y-cruncher and picks the binary built for this processor. y-cruncher is free software by Alexander J. Yee."),
                    Ui.Note("Because RogControl runs as administrator, it only starts a y-cruncher from that folder or from Program Files (a copy in Downloads could be swapped by another program). Or pick a file from its Binaries folder there, for example the one named after the generation of your processor (heaviest), '19-ZN2 ~ Kagari.exe' (AVX2) or '00-x86.exe' (lightest, highest boost). RogControl runs its stress test pinned to the core and notices an error when y-cruncher stops working or ends; it cannot read y-cruncher's own messages.")),
                    "Test load (built-in or y-cruncher)"),
                Ui.Advanced(Ui.Note("One core at a time runs a single-thread load at a more negative value while the other cores stay at values that already passed, so a failure points at that core. A step fails on a wrong calculation, a WHEA hardware error in the Windows log, a stalled core, or a freeze or restart of the PC. After a failure the core gets its last passed value plus the safety margin (less negative). Then the next core goes on."),
                    "How the test works"),
                Ui.Advanced(Ui.Note("The ranking is a hint, the test decides. The best cores already run their high clocks at a low voltage, so they often take less undervolt than the others. RogControl therefore goes down in half steps on the best quarter of the cores, and every core goes as far as its own tests allow. At the end every result is tested again with short bursts from idle, where a too low value often fails, twice as long on the best cores because Windows gives them most of the light work. A core that fails there, or that is more than 2% slower than at 0, gets a value 2 points less negative and is checked again."),
                    "Core quality and the final check"),
                _estimate,
                Ui.Buttons(_start, _stop, _continue, _use, Ui.Danger(_clear)),
                _tuneStatus,
                _tuneTable,
                Ui.Row("", _floorCores, new TextBlock { Text = "down to", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }, _extendFloor, _extendBtn),
                Ui.Buttons(_compareBtn),
                _compareHead,
                _compare,
                Ui.Advanced(Ui.Note("Runs the same load at 0, with all results active, and at 0 again: once on a few cores, about like a game, and once on every core. It takes about 6 to 10 minutes and also runs by itself after a test with the final check. 'Power for the same work' is what the undervolted processor needs for the speed it had at 0. At a power limit the watts stay the same and the clock rises instead, so this line shows the real saving. Watts are the processor's own estimate, without the graphics card, screen and charger losses. The temperature is the average of the hottest sensor."),
                    "How power and heat are compared"),
                Ui.Advanced(_tuneLog, "Test log")));
            Children.Add(curve);

            // ---- boost and all-core tests ----
            Children.Add(Ui.Card(Ui.Stack(
                Ui.Title("Core tests"),
                Ui.Note("Nothing is written to the CPU; Auto switches to Turbo while a test runs."),
                CpuTopology.OtherGroups ? Ui.Note("Windows splits more than 64 threads into groups. Only the cores of the group RogControl runs in are shown and tested.") : (UIElement)new StackPanel(),
                Ui.Buttons(_scanBtn, _allBtn, _stopTests),
                _testStatus,
                Ui.Advanced(Ui.Stack(
                    Ui.Row("Single-core boost test, per core", _scanSec, Unit("s")),
                    Ui.Row("All-core test", _allSec, Unit("s")),
                    Ui.Note("Single-core boost test: a light load runs on one core at a time and the clock it holds is recorded; the fastest cores are usually the preferred ones. All-core test: every thread is loaded with RogControl's checked calculations, which shows the all-core clock, temperatures and power and finds cores that calculate wrongly under full load.")),
                    "Test length and how the tests work"),
                _resultHead,
                _results)));
            _scanBtn.Click += (s, a) => { SaveChoices(); Show(_testStatus, CoreTuner.StartScan(_e.Settings.CpuScanSecondsPerCore)); };
            _allBtn.Click += (s, a) => { SaveChoices(); Show(_testStatus, CoreTuner.StartAllCore(_e.Settings.CpuAllCoreSeconds)); };
            _stopTests.Click += (s, a) => CoreTuner.Stop();

            Children.Add(new BoostCard(w));

            // ---- chip quality ----
            var quality = Ui.Card(Ui.Stack(
                Ui.Title("Chip quality", _qualityBtn),
                Ui.Note("Every core's factory-fused 'highest performance' value, read straight from the processor: a higher value means a better core that boosts higher."),
                _quality,
                Ui.Advanced(Ui.Note("The value comes from the CPPC capabilities (MSR 0xC00102B0), the same value AMD's preferred-core order and Linux's amd-pstate driver use; where it only ranks the cores, the estimated maximum clock is the same for all of them. Next to it: Windows' preferred-core order, the clock each core held in the single-core boost test, and how far each core went in the Curve Optimizer test. Good cores often take less undervolt, not more - the Curve Optimizer test is what really tells."),
                    "How to read this table"),
                _qualityNote));
            Children.Add(quality);
            // Both read or write what only AMD processors have; the core tests run on every PC.
            _qualityCard = quality;
            quality.Visibility = IntelCpu.IsIntel() ? Visibility.Collapsed : Visibility.Visible;
            // CCDs only mean something with more than one group of cores.
            if (CpuTopology.Ccds.Count < 2 || IntelCpu.IsIntel()) foreach (var t in new[] { _stats, _tuneTable, _quality }) t.Hide(1);
            // The test sends one offset per core, so it needs a chip that takes those (No there too without any undervolt).
            Action showCurve = () => curve.Visibility = SystemCheck.Now.PerCoreCurve == Support.No ? Visibility.Collapsed : Visibility.Visible;
            SystemCheck.Changed += () => Dispatcher.BeginInvoke(showCurve);
            showCurve();
            _qualityBtn.Click += (s, a) => ReadQuality();

            _extendBtn.Click += (s, a) =>
            {
                int f = -(int)Math.Abs(D(_extendFloor, -50, -1000, 1000));
                var wt = CoreTuner.Results.Tune;
                if (wt != null && wt.WaitingAfterCrash) { ShowTune("The test is waiting after a crash: press Continue first."); return; }
                if (MessageBox.Show("Test cores " + string.Join(", ", CoreTuner.CoresAtFloor().Select(c => c + 1)) + " further, down to " + Math.Max(_e.Settings.UvFloor, f) + "?" + Environment.NewLine + Environment.NewLine
                    + "The PC may freeze or restart: save and close your work first.", "Curve Optimizer test", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
                ShowTune(CoreTuner.ExtendBelow(f));
                UpdateTune();
            };

            _compareBtn.Click += (s, a) =>
            {
                string why = CoreTuner.CannotCompare();
                if (why != null) { ShowTune(why); return; }
                if (MessageBox.Show("Compare the results with 0?" + Environment.NewLine + Environment.NewLine + "It takes about 6 to 10 minutes, with every core busy and all results active together. Save your work first and leave the PC alone meanwhile.", "Curve Optimizer test", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
                ShowTune(CoreTuner.StartCompare());
                UpdateTune();
            };
            _start.Click += (s, a) => StartTune();
            _stop.Click += (s, a) => CoreTuner.Stop();
            _continue.Click += (s, a) => ShowTune(CoreTuner.Continue());
            _use.Click += (s, a) =>
            {
                string r = CoreTuner.UseResults();
                ShowTune(r);
                SettingsEvents.RaiseReplaced();
            };
            _clear.Click += (s, a) =>
            {
                if (MessageBox.Show("Clear the Curve Optimizer test results?", "CPU", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes) CoreTuner.ClearTune();
            };
            foreach (var tb in new[] { _scanSec, _allSec, _tuneMin, _tuneStep, _tuneMargin, _tuneFloor, _ycPath }) tb.LostFocus += (s, a) => { SaveChoices(); UpdateTune(); };
            foreach (var rb in new System.Windows.Controls.Primitives.ToggleButton[] { _modeFind, _modeVerify, _fromZero, _fromSettings, _refine, _useQuality, _finalCheck, _loadBuiltin, _loadYc }) rb.Click += (s, a) => { SaveChoices(); UpdateTune(); };

            LoadChoices();
            SettingsEvents.Replaced += LoadChoices;
            CoreTuner.Changed += () => Dispatcher.BeginInvoke(new Action(() => { UpdateTests(); UpdateTune(); }));
            _timer.Tick += (s, a) =>
            {
                if (Shell.OnScreen(this) || Shell.OnScreen(CoreStatsCard)) UpdateStats();
                if (Shell.OnScreen(this)) { UpdateTests(); UpdateTune(); }
            };
            _timer.Start();
            Task.Run(() => { string src; var r = PreferredCores.Ranking(out src); return Tuple.Create(r, src); })
                .ContinueWith(t => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (t.Status == TaskStatus.RanToCompletion) { _ranks = t.Result.Item1; _rankSource = t.Result.Item2; }
                    else _rankSource = "could not be read";
                    UpdateStats();
                })));
            UpdateStats();
            UpdateTests();
            UpdateTune();
            ReadQuality();
        }

        void ReadQuality()
        {
            _qualityBtn.IsEnabled = false;
            _qualityNote.Text = "Reading from the CPU...";
            Task.Run(() => ChipQuality.Read()).ContinueWith(t => Dispatcher.BeginInvoke(new Action(() =>
            {
                _qualityBtn.IsEnabled = true;
                if (!IntelCpu.IsIntel()) _qualityCard.Visibility = ChipQuality.NotOffered ? Visibility.Collapsed : Visibility.Visible;
                UpdateQuality();
            })));
        }

        void UpdateQuality()
        {
            var topo = CpuTopology.Cores;
            int big = CpuTopology.BigCacheCcd;
            var res = CoreTuner.Results;
            var scan = res.Scan ?? new List<CoreScanResult>();
            var tune = res.Tune;
            var rows = new List<string[]>();
            foreach (var c in topo)
            {
                var cq = ChipQuality.Cores.FirstOrDefault(x => x.Core == c.Index);
                var rank = _ranks.FirstOrDefault(r => r.Core == c.Index);
                var s1 = scan.FirstOrDefault(x => x.Core == c.Index);
                CoreTune ct = null;
                if (tune != null) lock (res) ct = tune.Cores.FirstOrDefault(x => x.Core == c.Index);
                rows.Add(new[]
                {
                    CoreName(c.Index, topo.Count),
                    (c.Ccd + 1) + (c.Ccd == big ? " V-Cache" : ""),
                    cq == null ? "-" : cq.Highest >= 0 ? cq.Highest.ToString(CultureInfo.InvariantCulture) : cq.Error ?? "-",
                    cq == null || cq.Highest < 0 ? "-" : "#" + cq.Rank,
                    cq == null ? "-" : Ghz(cq.EstMaxMhz),
                    rank == null ? "-" : "#" + rank.Position,
                    s1 == null ? "-" : Ghz(s1.MaxMhz),
                    ct == null ? "-" : ct.Done ? (ct.Final.HasValue ? ct.Final.Value.ToString(CultureInfo.InvariantCulture) + (ct.ReachedFloor ? " (reached the lowest value, may go lower)" : "") : "failed") : ct.PassedAt.HasValue ? "passed " + ct.Stable + " so far" : "starts at " + ct.Stable + ", not tested yet",
                    ""
                });
            }
            _quality.SetRows(rows);
            _qualityNote.Text = ChipQuality.Note + (ChipQuality.ReadAt == DateTime.MinValue ? "" : " Read " + ChipQuality.ReadAt.ToString("HH:mm") + ".")
                + (ChipQuality.Fused.Count > 0 ? Environment.NewLine + "Factory (fused) limits reported by the SMU, raw values, format not verified: " + string.Join("; ", ChipQuality.Fused) + "." : "");
        }

        static void Show(TextBlock t, string msg) { if (msg != null) { t.Text = msg; t.Foreground = Ui.Warn; } }
        void ShowTune(string msg) { if (msg != null) { Show(_tuneStatus, msg); _tuneMsgAt = DateTime.Now; } }

        static string Ghz(double mhz) { return double.IsNaN(mhz) ? "-" : (mhz / 1000).ToString("0.00", CultureInfo.InvariantCulture); }
        static string Deg(double v) { return double.IsNaN(v) ? "-" : v.ToString("0", CultureInfo.InvariantCulture) + " °C"; }
        static string Pct(double v) { return double.IsNaN(v) ? "-" : v.ToString("0", CultureInfo.InvariantCulture) + "%"; }
        static string W(double v) { return double.IsNaN(v) ? "-" : v.ToString("0.0", CultureInfo.InvariantCulture) + " W"; }

        static double D(TextBox t, double def, double min, double max)
        {
            double v;
            if (!double.TryParse((t.Text ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) || double.IsNaN(v)) v = def;
            return Math.Max(min, Math.Min(max, v));
        }

        void LoadChoices()
        {
            var s = _e.Settings;
            _scanSec.Text = s.CpuScanSecondsPerCore.ToString(CultureInfo.InvariantCulture);
            _allSec.Text = s.CpuAllCoreSeconds.ToString(CultureInfo.InvariantCulture);
            _tuneMin.Text = s.CpuTuneMinutes.ToString(CultureInfo.InvariantCulture);
            _tuneStep.Text = s.CpuTuneStep.ToString(CultureInfo.InvariantCulture);
            _tuneMargin.Text = s.CpuTuneMargin.ToString(CultureInfo.InvariantCulture);
            _tuneFloor.Text = s.CpuTuneFloor.ToString(CultureInfo.InvariantCulture);
            _refine.IsChecked = s.CpuTuneRefine;
            _useQuality.IsChecked = s.CpuTuneUseQuality;
            _finalCheck.IsChecked = s.CpuTuneFinalCheck;
            _modeFind.IsChecked = !s.CpuTuneVerifyOnly;
            _modeVerify.IsChecked = s.CpuTuneVerifyOnly;
            _fromZero.IsChecked = !s.CpuTuneFromSettings;
            _fromSettings.IsChecked = s.CpuTuneFromSettings;
            _loadBuiltin.IsChecked = s.CpuTuneLoad != "ycruncher";
            _loadYc.IsChecked = s.CpuTuneLoad == "ycruncher";
            _ycPath.Text = s.YCruncherExe ?? "";
        }

        void SaveChoices()
        {
            var s = _e.Settings;
            s.CpuScanSecondsPerCore = D(_scanSec, 30, 10, 300);
            s.CpuAllCoreSeconds = D(_allSec, 120, 20, 1800);
            s.CpuTuneMinutes = D(_tuneMin, 6, 0.5, 240);
            s.CpuTuneStep = (int)D(_tuneStep, 5, 1, 20);
            s.CpuTuneMargin = (int)D(_tuneMargin, 3, 0, 15);
            // '30' and '-30' both mean -30: make the value negative first, then keep it within the undervolt limit.
            s.CpuTuneFloor = Math.Max(s.UvFloor, -(int)Math.Abs(D(_tuneFloor, -50, -1000, 1000)));
            s.CpuTuneRefine = _refine.IsChecked == true;
            s.CpuTuneUseQuality = _useQuality.IsChecked == true;
            s.CpuTuneFinalCheck = _finalCheck.IsChecked == true;
            s.CpuTuneVerifyOnly = _modeVerify.IsChecked == true;
            s.CpuTuneFromSettings = _fromSettings.IsChecked == true;
            s.CpuTuneLoad = _loadYc.IsChecked == true ? "ycruncher" : "builtin";
            s.YCruncherExe = (_ycPath.Text ?? "").Trim().Trim('"');
            ConfigService.Save(s);
            // Show the values as stored (clamped), so the boxes match what the tests and the estimate use.
            _scanSec.Text = s.CpuScanSecondsPerCore.ToString(CultureInfo.InvariantCulture);
            _allSec.Text = s.CpuAllCoreSeconds.ToString(CultureInfo.InvariantCulture);
            _tuneMin.Text = s.CpuTuneMinutes.ToString(CultureInfo.InvariantCulture);
            _tuneStep.Text = s.CpuTuneStep.ToString(CultureInfo.InvariantCulture);
            _tuneMargin.Text = s.CpuTuneMargin.ToString(CultureInfo.InvariantCulture);
            _tuneFloor.Text = s.CpuTuneFloor.ToString(CultureInfo.InvariantCulture);
        }

        // Downloads y-cruncher on request, then selects its binary for this CPU as the test load.
        async void DownloadYCruncher()
        {
            if (_ycCts != null) { _ycCts.Cancel(); return; }
            if (_e.Settings.DryRun) { _ycStatus.Text = "Dry run is on, so nothing is downloaded. Turn dry run off first (the Curve Optimizer test needs it off anyway)."; return; }
            _ycCts = new System.Threading.CancellationTokenSource();
            _ycDownload.Content = "Cancel download";
            _ycStatus.Foreground = Ui.Muted;
            var ui = Dispatcher;
            try
            {
                string exe = await Task.Run(() => YCruncherDownload.Run(msg => ui.BeginInvoke(new Action(() => _ycStatus.Text = msg)), _ycCts.Token));
                _ycPath.Text = exe;
                _loadYc.IsChecked = true;
                SaveChoices();
                _ycStatus.Foreground = Ui.Good;
                _ycStatus.Text = "Ready: " + Path.GetFileName(exe) + " in " + Path.GetDirectoryName(exe) + ". The test now uses y-cruncher.";
            }
            catch (OperationCanceledException) { _ycStatus.Text = "Download cancelled."; }
            catch (Exception ex)
            {
                _ycStatus.Foreground = Ui.Bad;
                _ycStatus.Text = "Download failed: " + ex.Message;
                Log.Warn("y-cruncher download failed: " + ex.Message);
            }
            finally
            {
                _ycCts.Dispose();
                _ycCts = null;
                _ycDownload.Content = "Download y-cruncher";
            }
        }

        void Browse()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Choose a y-cruncher binary (Binaries folder)", Filter = "y-cruncher binary (*.exe)|*.exe" };
            try { if (File.Exists(_ycPath.Text)) dlg.InitialDirectory = Path.GetDirectoryName(_ycPath.Text); } catch { }
            if (dlg.ShowDialog() == true)
            {
                _ycPath.Text = dlg.FileName;
                _loadYc.IsChecked = true;
                SaveChoices();
            }
        }

        void StartTune()
        {
            SaveChoices();
            var s = _e.Settings;
            string ycBad = s.CpuTuneLoad == "ycruncher" ? YCruncherLoad.PathProblem(s.YCruncherExe) : null;
            if (ycBad != null) { ShowTune("Choose a y-cruncher binary on a local drive first (" + ycBad + "), or use the built-in load."); return; }
            string block = CoreTuner.CannotTune(s);
            if (block != null) { ShowTune(block); return; }
            var r = CoreTuner.Results.Tune;
            if (r != null && !r.Finished && MessageBox.Show("An unfinished test exists. Start a new one and drop its results? (Continue keeps it.)", "CPU", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            int n = CpuTopology.Cores.Count;
            if (MessageBox.Show("Start the Curve Optimizer test on " + n + " cores?" + Environment.NewLine + Environment.NewLine
                + "Each core is tested for " + s.CpuTuneMinutes + " min per step. The PC may freeze or restart: save and close your work first. Do not use the PC for heavy work meanwhile; light use is fine." + Environment.NewLine + Environment.NewLine
                + "Results are only used after you press 'Use these results'.", "Curve Optimizer test", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
            var setup = new TuneSession
            {
                Mode = s.CpuTuneVerifyOnly ? "verify" : "tune",
                MinutesPerStep = s.CpuTuneMinutes,
                Load = s.CpuTuneLoad,
                YCruncherExe = s.YCruncherExe,
                StepSize = s.CpuTuneStep,
                Refine = s.CpuTuneRefine,
                UseQuality = s.CpuTuneUseQuality && !s.CpuTuneVerifyOnly,
                FinalCheck = s.CpuTuneFinalCheck,
                Margin = s.CpuTuneMargin,
                Floor = s.CpuTuneFloor
            };
            ShowTune(CoreTuner.StartTune(setup, s.CpuTuneFromSettings));
            UpdateTune();
        }

        void UpdateStats()
        {
            var cores = CpuStats.Cores;
            var topo = CpuTopology.Cores;
            int big = CpuTopology.BigCacheCcd;
            int samples = cores.Count > 0 ? cores.Max(c => Math.Max(c.MhzSamples, c.LoadSamples)) : 0;
            _statHead.Text = "Since " + CpuStats.Since.ToString("HH:mm") + " (" + samples + " readings). Highest package power " + W(CpuStats.MaxPackageW) + ", hottest sensor " + Deg(CpuStats.MaxCpuTemp) + ".";
            var rows = new List<string[]>();
            foreach (var c in cores)
            {
                var t = c.Index < topo.Count ? topo[c.Index] : null;
                var rank = _ranks.FirstOrDefault(r => r.Core == c.Index);
                rows.Add(new[]
                {
                    CoreName(c.Index, cores.Count),
                    t == null ? "-" : (t.Ccd + 1) + (t.Ccd == big ? " V-Cache" : ""),
                    rank == null ? "-" : "#" + rank.Position + " (" + rank.Value + ")",
                    t == null ? "-" : string.Join(", ", t.Threads.Select(x => "CPU " + x)),
                    Ghz(c.NowMhz), Ghz(c.MinMhz), Ghz(c.AvgMhz), Ghz(c.MaxMhz), Deg(c.MaxTemp), Pct(c.AvgLoad), W(c.MaxWatts)
                });
            }
            _stats.SetRows(rows);
            _prefNote.Text = "Preferred cores: " + _rankSource + ". Clocks in GHz.";
            _threads.SetRows(CpuStats.Threads.Select(t => new[] { "CPU " + t.Cpu, CoreName(t.Core, cores.Count), Pct(t.NowLoad), Pct(t.AvgLoad), Pct(t.MaxLoad), "" }).ToList());
        }

        void UpdateTests()
        {
            bool busy = CoreTuner.Active;
            _scanBtn.IsEnabled = !busy;
            _allBtn.IsEnabled = !busy;
            _stopTests.IsEnabled = busy && !CoreTuner.LastJobIsTune && !CoreTuner.LastJobIsBoost;
            // The comparison has its own card with its status and Stop.
            if (CoreTuner.LastJobIsBoost) { _testStatus.Text = busy ? "The CPU boost comparison is running (below)." : ""; _testStatus.Foreground = Ui.Muted; }
            else if (CoreTuner.LastJob.Length > 0 && !CoreTuner.LastJobIsTune) { _testStatus.Text = CoreTuner.Status; _testStatus.Foreground = Ui.Text; }
            else if (busy) { _testStatus.Text = "The Curve Optimizer test is running (above)."; _testStatus.Foreground = Ui.Muted; }

            var res = CoreTuner.Results;
            var scan = res.Scan ?? new List<CoreScanResult>();
            var all = res.AllCore ?? new List<CoreScanResult>();
            var order = scan.Where(x => !double.IsNaN(x.AvgMhz)).OrderByDescending(x => x.AvgMhz).Select(x => x.Core).ToList();
            int n = Math.Max(scan.Count, all.Count);
            var rows = new List<string[]>();
            for (int i = 0; i < n; i++)
            {
                var s1 = scan.FirstOrDefault(x => x.Core == i);
                var a1 = all.FirstOrDefault(x => x.Core == i);
                int rank = order.IndexOf(i);
                string errs = string.Join("; ", new[] { s1 != null ? s1.Error : null, a1 != null ? a1.Error : null }.Where(x => !string.IsNullOrEmpty(x)));
                rows.Add(new[]
                {
                    CoreName(i, n),
                    s1 == null ? "-" : Ghz(s1.AvgMhz), s1 == null ? "-" : Ghz(s1.MaxMhz), rank < 0 ? "-" : "#" + (rank + 1),
                    s1 == null ? "-" : Deg(s1.MaxTemp), s1 == null ? "-" : W(s1.MaxWatts),
                    a1 == null ? "-" : Ghz(a1.AvgMhz), a1 == null ? "-" : Ghz(a1.MaxMhz), a1 == null ? "-" : Deg(a1.MaxTemp),
                    errs.Length == 0 ? (s1 != null || a1 != null ? "none" : "-") : errs
                });
            }
            _results.SetRows(rows);
            _resultHead.Text = (scan.Count > 0 ? "Single-core test " + res.ScanAt.ToString("yyyy-MM-dd HH:mm") + ". " : "No single-core test yet. ")
                + (all.Count > 0 ? "All-core test " + res.AllCoreAt.ToString("yyyy-MM-dd HH:mm") + (double.IsNaN(res.AllCorePackageW) ? "" : ", up to " + res.AllCorePackageW.ToString("0") + " W package") + "." : "No all-core test yet.")
                + " Clocks in GHz; readings every few seconds.";
        }

        void ShowCompare(TuneSession t)
        {
            var c = t == null ? null : t.Compare;
            _compareBtn.IsEnabled = !CoreTuner.Active && t != null && t.Finished && t.Cores.Any(x => x.Final < 0);
            _compareHead.Visibility = _compare.Visibility = c == null ? Visibility.Collapsed : Visibility.Visible;
            if (c == null) return;
            _compareHead.Text = "What the undervolt saves (" + c.At.ToString("yyyy-MM-dd HH:mm") + "). Every core busy: " + TuneRules.CompareText(c.AllZero, c.AllSet);
            Func<string, Func<LoadSample, double>, string, string, bool, string[]> row = (name, get, format, unit, percent) =>
            {
                Func<double, string> v = x => double.IsNaN(x) ? "-" : x.ToString(format, CultureInfo.InvariantCulture) + unit;
                double az = get(c.AllZero), aset = get(c.AllSet), fz = get(c.FewZero), fset = get(c.FewSet);
                return new[] { name, v(az), v(aset), TuneRules.Change(az, aset, format, unit, percent), v(fz), v(fset), TuneRules.Change(fz, fset, format, unit, percent) };
            };
            var rows = new List<string[]>
            {
                row("Power for the same work", s => s == c.AllSet ? TuneRules.SameWorkWatts(c.AllZero, s) : s == c.FewSet ? TuneRules.SameWorkWatts(c.FewZero, s) : s.Watts, "0.0", " W", true),
                row("Measured power", s => s.Watts, "0.0", " W", true),
                row("Temperature", s => s.Temp, "0.0", " °C", false),
                row("CPU clock", s => s.Mhz / 1000, "0.00", " GHz", true),
                row("Speed (work per second)", s => s.Speed, "0.0", "", true),
                row("CPU fan", s => s.Fan, "0", " rpm", false)
            };
            _compare.SetRows(rows);
        }

        static string QualityText(CoreTune c)
        {
            var q = ChipQuality.Cores.FirstOrDefault(x => x.Core == c.Core);
            return (q == null || q.Highest < 0 ? "-" : "#" + q.Rank) + (c.Best ? " best" : "");
        }

        void UpdateTune()
        {
            var t = CoreTuner.Results.Tune;
            bool tuning = CoreTuner.Active && CoreTuner.LastJobIsTune;
            _start.IsEnabled = !CoreTuner.Active;
            _stop.IsEnabled = tuning;
            _continue.IsEnabled = !CoreTuner.Active && t != null && !t.Finished;
            _use.IsEnabled = !CoreTuner.Active && t != null && t.Cores.Any(c => c.Final.HasValue);
            _clear.IsEnabled = !CoreTuner.Active && t != null;

            // The test's history is written by the test thread under this lock; copy it before reading.
            List<string> history = null;
            if (t != null) lock (CoreTuner.Results) history = t.History.ToList();

            var s = _e.Settings;
            int n = CpuTopology.Cores.Count;
            int floor = Math.Max(s.UvFloor, Math.Min(0, s.CpuTuneFloor)); // as the test will use it
            var best = s.CpuTuneUseQuality ? TuneRules.BestCores(CpuTopology.Cores.Select(c => ChipQuality.Cores.Where(q => q.Core == c.Index).Select(q => q.Highest).DefaultIfEmpty(-1).First()).ToList()) : new List<bool>();
            Func<int, bool> isBest = i => i < best.Count && best[i];
            double round = n * s.CpuTuneMinutes / 60.0;
            double check = s.CpuTuneFinalCheck ? Enumerable.Range(0, n).Sum(i => TuneRules.CheckMinutes(s.CpuTuneMinutes, isBest(i)) + 0.5) / 60.0 : 0;
            double most = check + Enumerable.Range(0, n).Sum(i => Math.Ceiling(-floor / (double)TuneRules.StepFor(s.CpuTuneStep, isBest(i)))) * s.CpuTuneMinutes / 60.0;
            _estimate.Text = "One round over " + n + " cores takes about " + round.ToString("0.0", CultureInfo.InvariantCulture) + " h"
                + (s.CpuTuneVerifyOnly ? "." : "; going from " + (s.CpuTuneFromSettings ? "your settings" : "0") + " all the way down to " + floor + (check > 0 ? " with the final check (" + check.ToString("0.0", CultureInfo.InvariantCulture) + " h)" : "") + " would take about " + most.ToString("0", CultureInfo.InvariantCulture) + " h, plus single steps after failures. Cores that fail early drop out, so it is usually much shorter. You can stop at any time and continue later.")
                + " The lowest value is limited to " + s.UvFloor + " (Tuning, Processor).";

            string why = CoreTuner.CannotTune(s);
            if (!tuning && (DateTime.Now - _tuneMsgAt).TotalSeconds < 20) { } // keep the message a button just showed
            else if (tuning) { _tuneStatus.Text = CoreTuner.Status; _tuneStatus.Foreground = Ui.Text; }
            else if (CoreTuner.Active) { _tuneStatus.Text = "A core test is running (below); start the Curve Optimizer test when it is done."; _tuneStatus.Foreground = Ui.Muted; }
            else if (t != null && t.WaitingAfterCrash) { _tuneStatus.Text = CoreTuner.Status.Length > 0 ? CoreTuner.Status : "Waiting after a crash: press Continue."; _tuneStatus.Foreground = Ui.Bad; }
            else if (why != null && (t == null || t.Finished)) { _tuneStatus.Text = why; _tuneStatus.Foreground = Ui.Warn; }
            else if (t != null && t.Finished) { _tuneStatus.Text = "Finished " + history.LastOrDefault(); _tuneStatus.Foreground = Ui.Text; }
            else if (t != null) { _tuneStatus.Text = "Stopped. Press Continue to go on where it stopped."; _tuneStatus.Foreground = Ui.Warn; }
            else _tuneStatus.Text = "";

            var rows = new List<string[]>();
            if (t != null)
            {
                var topo = CpuTopology.Cores;
                foreach (var c in t.Cores.OrderBy(x => x.Core))
                {
                    bool now = t.RunningCore == c.Core && tuning;
                    rows.Add(new[]
                    {
                        CoreName(c.Core, t.Cores.Count),
                        c.Core < topo.Count ? (topo[c.Core].Ccd + 1).ToString() : "-",
                        QualityText(c),
                        c.Stable.ToString(CultureInfo.InvariantCulture),
                        now ? t.RunningValue + " (" + Math.Max(0, t.RunningMinutes - (DateTime.Now - t.RunningSince).TotalMinutes).ToString("0.0") + " min left)" : "",
                        c.Tests.ToString(CultureInfo.InvariantCulture),
                        c.Done ? (c.Final.HasValue ? c.Final.Value.ToString(CultureInfo.InvariantCulture) + (c.Checked ? " (checked)" : t.FinalCheck && TuneRules.NeedsCheck(c) ? " (not checked yet)" : "") : "failed") : "searching",
                        c.Last ?? ""
                    });
                }
                // The history keeps the last 400 lines, so its count stops changing: compare the last line too.
                string last = history.LastOrDefault();
                if (history.Count != _logCount || !ReferenceEquals(last, _logLast))
                {
                    _logCount = history.Count;
                    _logLast = last;
                    _tuneLog.Text = string.Join(Environment.NewLine, history);
                    _tuneLog.ScrollToEnd();
                }
            }
            else if (_logCount != 0) { _logCount = 0; _logLast = null; _tuneLog.Text = ""; }
            _tuneTable.SetRows(rows);
            ShowCompare(t);

            var atFloor = CoreTuner.CoresAtFloor();
            bool canExtend = !CoreTuner.Active && atFloor.Count > 0;
            _floorCores.Text = atFloor.Count == 0 ? "No core has reached the lowest value without an error yet." : "Cores " + string.Join(", ", atFloor.Select(x => x + 1)) + " reached " + (t != null ? t.Floor.ToString(CultureInfo.InvariantCulture) : "the lowest value") + " without any error and may go lower. Test them further";
            _extendBtn.IsEnabled = canExtend;
            _extendFloor.IsEnabled = canExtend;
            if (string.IsNullOrWhiteSpace(_extendFloor.Text)) _extendFloor.Text = Math.Max(s.UvFloor, Math.Min(-31, t != null ? t.Floor - 20 : -50)).ToString(CultureInfo.InvariantCulture);
            if (Shell.OnScreen(this)) UpdateQuality();
        }
    }
}
