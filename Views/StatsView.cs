using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using RogControl.Services;

namespace RogControl
{
    // Graphs of the measured values: live (the last hour, kept in memory) or a saved recording, with a cursor that shows
    // every value at one moment, and playback of recordings.
    public class StatsView : StackPanel
    {
        // Categorical series colours, fixed order (validated for colour-blind separation on the dark card surface).
        internal static readonly Brush[] Slots = { UiExtras.Br("#338CED"), UiExtras.Br("#E76624"), UiExtras.Br("#00A888"), UiExtras.Br("#D28E05") };
        static readonly int[] Ranges = { 5, 15, 30, 60, 0 };
        static readonly string[] RangeNames = { "5 minutes", "15 minutes", "30 minutes", "1 hour", "Everything" };
        static readonly double[] Speeds = { 1, 5, 20, 60 };

        readonly MainWindow _w;
        readonly Button _record = new Button { Content = "Start recording" };
        readonly Button _saveRecent = new Button { Content = "Save the last 30 minutes" };
        readonly ComboBox _source = new ComboBox { MinWidth = 260 };
        readonly ComboBox _range = new ComboBox { MinWidth = 120 };
        readonly CheckBox _auto = Ui.Check("Record automatically while a game or heavy work runs (stops a minute after it ends)");
        readonly TextBlock _status = Ui.Status();
        readonly TextBlock _recState = new TextBlock { Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap };

        // Playback of a recording.
        readonly Button _play = new Button { Content = "Play" };
        readonly ComboBox _speed = new ComboBox { MinWidth = 70 };
        readonly Slider _seek = new Slider { Minimum = 0, Maximum = 1, MinWidth = 200, VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true };
        readonly TextBlock _posText = new TextBlock { Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        readonly FrameworkElement _replayRow;
        readonly DispatcherTimer _playTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        DateTime _playLast;
        bool _setting;

        // Shown only when the samples hold frame rates (FPS counter).
        readonly StackPanel _fps;
        // Hidden on a PC without readable fans, unless the samples (a recording from another PC) hold fan speeds.
        readonly StackPanel _fans = new StackPanel();
        readonly List<Chart> _charts = new List<Chart>();
        readonly TextBlock _atHead = new TextBlock { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        readonly TextBlock _atLine = new TextBlock { Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        readonly TextTable _cores = new TextTable("Core", "Clock", "Temperature", "Load");

        // What is shown.
        internal List<Sample> Data = new List<Sample>();
        bool _live = true;
        string _file = "";
        DateTime? _hover;
        // Pointer moves come far faster than the screen refreshes: the graphs follow the pointer at most about 30 times a second.
        readonly DispatcherTimer _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        bool _hoverPending;
        DateTime _pos;
        bool _filling;

        public StatsView(MainWindow w)
        {
            _w = w;
            foreach (var r in RangeNames) _range.Items.Add(r);
            foreach (var s in Speeds) _speed.Items.Add(s + "×");
            _speed.SelectedIndex = 1;

            var folder = new Button { Content = "Open recordings folder" };
            var delete = new Button { Content = "Delete this recording" };
            Children.Add(Ui.Card(Ui.Stack(
                Ui.Title("Recording", _record, _saveRecent),
                Ui.Note(PcInfo.Words("At every poll RogControl measures temperatures, clocks, load, power and fan speeds. The last hour is kept in memory. A recording saves every sample to a CSV file that also opens in Excel.", "At every poll RogControl measures temperatures, clocks, load and power. The last hour is kept in memory. A recording saves every sample to a CSV file that also opens in Excel.")),
                Ui.Row("Show", _source, _range),
                _replayRow = Ui.Row(null, _play, _speed, _seek, _posText),
                _auto,
                _recState,
                Ui.Advanced(Ui.Stack(
                    Ui.Note("Recordings are kept in %ProgramData%\\RogControl\\recordings as CSV: one line per sample with the time, the power mode, the game or heavy work, the temperatures, clocks, load, power, fan speeds, battery and every core's clock, temperature and load. Empty cells were not measured."),
                    Ui.Buttons(folder, Ui.Danger(delete))), "Recordings folder"),
                _status)));

            var charts = new StackPanel();
            AddChart(charts, "Temperatures", "°C", "0",
                new Series("CPU", s => s.CpuTemp), new Series("GPU", s => s.GpuTemp), new Series("Fan control", s => s.FanTemp));
            AddChart(charts, "CPU clock", "MHz", "0",
                new Series("Average core", s => s.CpuMhzAvg), new Series("Fastest core", s => s.CpuMhzMax));
            AddChart(charts, "Load", "%", "0",
                new Series("CPU", s => s.CpuLoad), new Series("GPU", s => s.GpuLoad));
            AddChart(charts, "Power", "W", "0.#",
                new Series("CPU package", s => s.CpuW), new Series("GPU", s => s.GpuW));
            _fps = new StackPanel();
            AddChart(_fps, "Frames per second", "FPS", "0",
                new Series("Average", s => s.Fps), new Series("1% low", s => s.FpsLow1));
            charts.Children.Add(_fps);
            charts.Children.Add(_fans);
            AddChart(_fans, "Fan speed", "RPM", "0",
                new Series("CPU fan", s => s.CpuFan), new Series("GPU fan", s => s.GpuFan), new Series("Mid fan", s => s.MidFan));
            Children.Add(Ui.Card(Ui.Stack(
                Ui.Title("Graphs"),
                Ui.Note("Point at a graph to see every value at that moment. For a recording, click a graph to move the playback there."),
                charts)));

            Children.Add(Ui.Card(Ui.Stack(_atHead, _atLine, _cores)));

            _record.Click += (s, a) =>
            {
                _status.Text = Recorder.Recording ? Recorder.Stop() : Recorder.Start();
                FillSources();
            };
            _saveRecent.Click += (s, a) => { _status.Text = Recorder.SaveRecent(30); FillSources(); };
            _auto.Click += (s, a) => { _w.Engine.Settings.StatsAutoRecord = _auto.IsChecked == true; ConfigService.Save(_w.Engine.Settings); };
            _range.SelectionChanged += (s, a) =>
            {
                if (_filling) return;
                _w.Engine.Settings.StatsRangeMinutes = Ranges[Math.Max(0, _range.SelectedIndex)];
                ConfigService.Save(_w.Engine.Settings);
                Redraw();
            };
            _source.SelectionChanged += (s, a) => { if (!_filling) Open(); };
            folder.Click += (s, a) =>
            {
                try
                {
                    System.IO.Directory.CreateDirectory(Recorder.Dir);
                    string exe = Proc.SystemExe("explorer.exe");
                    if (exe == null) { _status.Text = "explorer.exe not found. The recordings are in " + Recorder.Dir; return; }
                    using (Process.Start(new ProcessStartInfo(exe, "\"" + Recorder.Dir + "\"") { UseShellExecute = false })) { }
                }
                catch (Exception ex) { _status.Text = ex.Message; }
            };
            delete.Click += (s, a) =>
            {
                if (_live || _file.Length == 0) { _status.Text = "Choose a recording under 'Show' first."; return; }
                if (MessageBox.Show("Delete the recording '" + System.IO.Path.GetFileNameWithoutExtension(_file) + "'?", "Delete recording", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                _status.Text = Recorder.Delete(_file);
                _source.SelectedIndex = 0;
                FillSources();
            };
            _play.Click += (s, a) => { if (_playTimer.IsEnabled) Pause(); else Play(); };
            _playTimer.Tick += (s, a) => PlayTick();
            _hoverTimer.Tick += (s, a) => { if (_hoverPending) DrawHover(); else _hoverTimer.Stop(); };
            _seek.ValueChanged += (s, a) =>
            {
                if (_setting || Data.Count == 0) return;
                _pos = Data[0].Time.AddSeconds(_seek.Value);
                Redraw();
            };

            Recorder.Added += smp => { if (_live && Shell.OnScreen(this)) Refresh(); };
            Recorder.StateChanged += () => Dispatcher.BeginInvoke(new Action(() => { ShowRecordState(); FillSources(); }));
            SettingsEvents.Replaced += LoadChoices;
            Shell.WhenShown(this, () => { FillSources(); Refresh(); });
            LoadChoices();
            FillSources();
            Refresh();
        }

        void AddChart(StackPanel host, string title, string unit, string format, params Series[] series)
        {
            for (int i = 0; i < series.Length; i++) series[i].Color = Slots[i];
            var chart = new Chart(this, unit, format, series);
            var legend = new WrapPanel { Margin = new Thickness(0, 2, 0, 2) };
            foreach (var s in series)
            {
                var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 16, 0) };
                item.Children.Add(new Rectangle { Width = 14, Height = 3, RadiusX = 1.5, RadiusY = 1.5, Fill = s.Color, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
                s.Label = new TextBlock { Foreground = Ui.Text };
                item.Children.Add(s.Label);
                legend.Children.Add(item);
            }
            host.Children.Add(new TextBlock { Text = title + " (" + unit + ")", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 0) });
            host.Children.Add(legend);
            host.Children.Add(chart);
            _charts.Add(chart);
        }

        void LoadChoices()
        {
            var s = _w.Engine.Settings;
            _filling = true;
            _range.SelectedIndex = Math.Max(0, Array.IndexOf(Ranges, s.StatsRangeMinutes));
            _filling = false;
            _auto.IsChecked = s.StatsAutoRecord;
        }

        void FillSources()
        {
            _filling = true;
            try
            {
                string keep = _live ? "" : _file;
                _source.Items.Clear();
                _source.Items.Add(new ComboBoxItem { Content = "Live: last hour", Tag = "" });
                int sel = 0;
                foreach (var r in Recorder.List())
                {
                    string label = r.Name + "  (" + (r.Bytes / 1024 + 1) + " KB" + (Recorder.Recording && string.Equals(r.Path, Recorder.RecordingPath, StringComparison.OrdinalIgnoreCase) ? ", recording" : "") + ")";
                    _source.Items.Add(new ComboBoxItem { Content = label, Tag = r.Path });
                    if (string.Equals(r.Path, keep, StringComparison.OrdinalIgnoreCase)) sel = _source.Items.Count - 1;
                }
                if (!_live && sel == 0) { _live = true; _file = ""; Pause(); }
                _source.SelectedIndex = sel;
            }
            finally { _filling = false; }
            ShowRecordState();
        }

        void Open()
        {
            Pause();
            var item = _source.SelectedItem as ComboBoxItem;
            string path = item != null ? item.Tag as string ?? "" : "";
            _hover = null;
            if (path.Length == 0) { _live = true; _file = ""; Refresh(); return; }
            try
            {
                var data = Recorder.Load(path);
                if (data.Count == 0) { _status.Text = "The recording is empty."; return; }
                _live = false;
                _file = path;
                Data = data;
                _pos = data[data.Count - 1].Time;
                _setting = true;
                _seek.Maximum = Math.Max(1, (data[data.Count - 1].Time - data[0].Time).TotalSeconds);
                _seek.Value = _seek.Maximum;
                _setting = false;
                _status.Text = "Showing " + System.IO.Path.GetFileNameWithoutExtension(path) + ": " + data.Count + " samples, " + Dur(data[data.Count - 1].Time - data[0].Time) + ". Press Play to replay it from the start.";
                Redraw();
            }
            catch (Exception ex) { _status.Text = "Could not open the recording: " + ex.Message; }
        }

        void ShowRecordState()
        {
            _record.Content = Recorder.Recording ? "Stop recording" : "Start recording";
            _recState.Text = Recorder.Recording
                ? "Recording" + (Recorder.AutoStarted ? " (game or heavy work)" : "") + " since " + Recorder.RecordingStarted.ToString("HH:mm:ss") + ": " + Recorder.RecordingSamples + " samples in " + System.IO.Path.GetFileName(Recorder.RecordingPath) + "."
                : "Not recording.";
            _recState.Foreground = Recorder.Recording ? Ui.Warn : Ui.Muted;
            _replayRow.Visibility = _live ? Visibility.Collapsed : Visibility.Visible;
        }

        void Refresh()
        {
            if (_live) Data = Recorder.RecentSamples();
            ShowRecordState();
            Redraw();
        }

        // ---------- playback ----------

        void Play()
        {
            if (_live || Data.Count == 0) return;
            if (_pos >= Data[Data.Count - 1].Time) _pos = Data[0].Time;
            _playLast = DateTime.UtcNow;
            _playTimer.Start();
            _play.Content = "Pause";
        }

        void Pause()
        {
            _playTimer.Stop();
            _play.Content = "Play";
        }

        void PlayTick()
        {
            if (_live || Data.Count == 0) { Pause(); return; }
            var now = DateTime.UtcNow;
            double speed = Speeds[Math.Max(0, _speed.SelectedIndex)];
            _pos = _pos.AddSeconds((now - _playLast).TotalSeconds * speed);
            _playLast = now;
            if (_pos >= Data[Data.Count - 1].Time) { _pos = Data[Data.Count - 1].Time; Pause(); }
            Redraw();
        }

        // Moves the playback to a moment (click on a graph).
        internal void Seek(DateTime t)
        {
            if (_live || Data.Count == 0) return;
            _pos = t < Data[0].Time ? Data[0].Time : t > Data[Data.Count - 1].Time ? Data[Data.Count - 1].Time : t;
            Redraw();
        }

        internal void Hover(DateTime? t)
        {
            _hover = t;
            // Within 33 ms of the last redraw only the newest position is kept; the timer draws it. Leaving a graph (null) draws at once.
            if (_hoverTimer.IsEnabled && t.HasValue) { _hoverPending = true; return; }
            DrawHover();
            _hoverTimer.Start();
        }

        void DrawHover()
        {
            _hoverPending = false;
            foreach (var c in _charts) c.InvalidateVisual();
            ShowValues();
        }

        // ---------- what the graphs show ----------

        // The time span drawn: for live data it ends now; for a recording at the playback position (or the whole file).
        internal void Window(out DateTime start, out DateTime end)
        {
            int minutes = Ranges[Math.Max(0, _range.SelectedIndex)];
            if (Data.Count == 0) { end = DateTime.Now; start = end.AddMinutes(-Math.Max(1, minutes)); return; }
            DateTime first = Data[0].Time, last = Data[Data.Count - 1].Time;
            end = _live ? (DateTime.Now > last ? DateTime.Now : last) : minutes == 0 ? last : _pos;
            start = minutes == 0 ? first : end.AddMinutes(-minutes);
            if (minutes != 0 && !_live && start < first) { start = first; end = first.AddMinutes(minutes); }
            if (end <= start) end = start.AddSeconds(1);
        }

        // The moment the values below the graphs belong to: the pointer, the playback position, or the newest sample.
        internal DateTime? CursorTime()
        {
            if (_hover.HasValue) return _hover;
            if (!_live && Data.Count > 0) return _pos;
            return null;
        }

        internal Sample At(DateTime t)
        {
            if (Data.Count == 0) return null;
            int lo = 0, hi = Data.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (Data[mid].Time < t) lo = mid + 1; else hi = mid;
            }
            if (lo > 0 && (t - Data[lo - 1].Time) < (Data[lo].Time - t)) lo--;
            return Data[lo];
        }

        void Redraw()
        {
            if (!_live && Data.Count > 0)
            {
                _setting = true;
                _seek.Value = (_pos - Data[0].Time).TotalSeconds;
                _setting = false;
                _posText.Text = _pos.ToString("HH:mm:ss") + "  (" + Dur(_pos - Data[0].Time) + " of " + Dur(Data[Data.Count - 1].Time - Data[0].Time) + ")";
            }
            _fps.Visibility = Data.Any(x => !double.IsNaN(x.Fps)) ? Visibility.Visible : Visibility.Collapsed;
            HideMissing();
            foreach (var c in _charts) c.InvalidateVisual();
            ShowValues();
        }

        // What this PC does not have and the shown samples hold no value for.
        void HideMissing()
        {
            var now = SystemCheck.Now;
            _fans.Visibility = now.Asus == Support.No && now.MakerFans != Support.Yes && !Data.Any(x => !double.IsNaN(x.CpuFan) || !double.IsNaN(x.GpuFan) || !double.IsNaN(x.MidFan)) ? Visibility.Collapsed : Visibility.Visible;
            foreach (var c in _charts)
                foreach (var se in c.Series)
                {
                    bool fan = se.Name == "Fan control", gpu = se.Name == "GPU" || se.Name == "GPU fan";
                    if (!fan && !gpu) continue;
                    se.Hidden = (fan ? now.Asus : now.Nvidia) == Support.No && !Data.Any(x => !double.IsNaN(se.Get(x)));
                    ((UIElement)se.Label.Parent).Visibility = se.Hidden ? Visibility.Collapsed : Visibility.Visible;
                }
        }

        void ShowValues()
        {
            var t = CursorTime();
            var s = t.HasValue ? At(t.Value) : Data.LastOrDefault();
            foreach (var c in _charts)
                foreach (var se in c.Series)
                {
                    se.Label.Text = se.Name + "  " + (s == null ? "–" : c.Format(se.Get(s)));
                    // No third fan here: its entry shows only for a recording that has values for it.
                    if (se.Name == "Mid fan")
                        ((UIElement)se.Label.Parent).Visibility = SystemCheck.Now.MidFan == Support.No && (s == null || double.IsNaN(se.Get(s))) ? Visibility.Collapsed : Visibility.Visible;
                }
            if (s == null)
            {
                _atHead.Text = "No samples yet.";
                _atLine.Text = "";
                _cores.SetRows(new List<string[]>());
                return;
            }
            _atHead.Text = (t.HasValue ? "Values at " : "Latest values, ") + s.Time.ToString("HH:mm:ss") + (s.Time.Date != DateTime.Today ? " on " + s.Time.ToString("d MMM yyyy") : "");
            _atLine.Text = (s.Mode.Length > 0 ? s.Mode : "Mode unknown") + (s.Busy.Length > 0 ? ", running " + s.Busy : "")
                + (double.IsNaN(s.Battery) ? "" : ", battery " + s.Battery.ToString("0") + "%");
            var rows = new List<string[]>();
            for (int i = 0; i < s.CoreMhz.Length; i++)
                rows.Add(new[]
                {
                    "Core " + (i + 1),
                    double.IsNaN(s.CoreMhz[i]) ? "–" : s.CoreMhz[i].ToString("0") + " MHz",
                    i < s.CoreTemp.Length && !double.IsNaN(s.CoreTemp[i]) ? s.CoreTemp[i].ToString("0") + " °C" : "–",
                    i < s.CoreLoad.Length && !double.IsNaN(s.CoreLoad[i]) ? s.CoreLoad[i].ToString("0") + " %" : "–"
                });
            _cores.SetRows(rows);
        }

        static string Dur(TimeSpan d)
        {
            return d.TotalHours >= 1 ? ((int)d.TotalHours) + ":" + d.ToString("mm\\:ss") : d.ToString("m\\:ss");
        }
    }

    internal sealed class Series
    {
        public readonly string Name;
        public readonly Func<Sample, double> Get;
        public Brush Color;
        public TextBlock Label;
        // Not on this PC and without a value (StatsView.HideMissing).
        public bool Hidden;
        public Series(string name, Func<Sample, double> get) { Name = name; Get = get; }
    }

    // One line chart with a single y axis. Lines break where samples are missing or more than 20 s apart.
    internal sealed class Chart : FrameworkElement
    {
        static readonly Brush GridBrush = UiExtras.Br("#434953");
        static readonly Brush Surface = UiExtras.Br("#2D3137");
        static readonly Pen GridPen = Freeze(new Pen(GridBrush, 1));
        static readonly Pen CursorPen = Freeze(new Pen(UiExtras.Br("#98A2B0"), 1));
        static readonly Typeface Face = new Typeface(Ui.Font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        const double Left = 52, Right = 8, Top = 6, Bottom = 20;
        static readonly TimeSpan Gap = TimeSpan.FromSeconds(20);

        readonly StatsView _owner;
        readonly string _unit, _format;
        public readonly Series[] Series;

        public Chart(StatsView owner, string unit, string format, Series[] series)
        {
            _owner = owner;
            _unit = unit;
            _format = format;
            Series = series;
            Height = 130;
            ClipToBounds = true;
            Cursor = Cursors.Cross;
        }

        static Pen Freeze(Pen p) { p.Freeze(); return p; }

        public string Format(double v) { return double.IsNaN(v) ? "–" : v.ToString(_format, CultureInfo.CurrentCulture) + " " + _unit; }

        FormattedText Text(string s, Brush b)
        {
            return new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 11, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            double pw = w - Left - Right, ph = h - Top - Bottom;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
            if (pw < 20 || ph < 20) return;
            DateTime start, end;
            _owner.Window(out start, out end);
            var data = _owner.Data;
            int i0 = First(data, start), i1 = First(data, end.AddTicks(1)) - 1;
            if (i0 > 0) i0--;
            if (i1 < data.Count - 1) i1++;
            double span = (end - start).TotalSeconds;

            double lo = double.MaxValue, hi = double.MinValue;
            for (int i = Math.Max(0, i0); i <= i1 && i < data.Count; i++)
                foreach (var s in Series)
                {
                    double v = s.Get(data[i]);
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    if (v < lo) lo = v;
                    if (v > hi) hi = v;
                }
            if (lo == double.MaxValue)
            {
                var t = Text("No data in this time span", Ui.Muted);
                dc.DrawText(t, new Point(Left + (pw - t.Width) / 2, Top + (ph - t.Height) / 2));
                DrawTimes(dc, start, end, pw, h);
                return;
            }
            bool positive = lo >= 0;
            // A flat line (or one only a rounding error high) gets a padded range, so the grid step cannot drop below the values' precision.
            if (hi - lo < 1e-9 * Math.Max(1, Math.Abs(hi))) { double pad = Math.Max(1, Math.Abs(hi) * 1e-3); lo -= pad; hi += pad; }
            double step = Nice((hi - lo) / 3);
            if (step <= 0) step = 1;
            double ymin = Math.Floor(lo / step) * step, ymax = Math.Ceiling(hi / step) * step;
            if (ymax - ymin < step) ymax = ymin + step;
            if (positive && ymin < 0) ymin = 0;
            Func<double, double> Y = v => Top + ph - (v - ymin) / (ymax - ymin) * ph;
            Func<DateTime, double> X = t => Left + (t - start).TotalSeconds / span * pw;

            // Integer count: adding a tiny step to a large value may not change it.
            int lines = (int)Math.Min(50, Math.Round((ymax - ymin) / step));
            for (int k = 0; k <= lines; k++)
            {
                double g = ymin + k * step;
                double y = Math.Round(Y(g)) + 0.5;
                dc.DrawLine(GridPen, new Point(Left, y), new Point(Left + pw, y));
                var t = Text(g.ToString(step < 1 ? "0.#" : "0", CultureInfo.CurrentCulture), Ui.Muted);
                dc.DrawText(t, new Point(Left - 6 - t.Width, y - t.Height / 2));
            }
            DrawTimes(dc, start, end, pw, h);

            dc.PushClip(new RectangleGeometry(new Rect(Left, 0, pw, h)));
            foreach (var s in Series) DrawLine(dc, s, data, i0, i1, X, Y, pw);
            var cur = _owner.CursorTime();
            if (cur.HasValue && cur.Value >= start && cur.Value <= end)
            {
                var smp = _owner.At(cur.Value);
                double x = Math.Round(X(cur.Value)) + 0.5;
                dc.DrawLine(CursorPen, new Point(x, Top), new Point(x, Top + ph));
                if (smp != null && Math.Abs((smp.Time - cur.Value).TotalSeconds) < Gap.TotalSeconds)
                    foreach (var s in Series)
                    {
                        double v = s.Get(smp);
                        if (double.IsNaN(v)) continue;
                        var p = new Point(X(smp.Time), Y(v));
                        dc.DrawEllipse(s.Color, new Pen(Surface, 2), p, 4, 4);
                    }
            }
            dc.Pop();
            // The values next to the pointer, on the graph being pointed at (the others show the line and dots).
            if (_mouse.HasValue && cur.HasValue && cur.Value >= start && cur.Value <= end) DrawTip(dc, _owner.At(cur.Value), _mouse.Value, w, h);
        }

        static readonly Brush TipBack = Freeze(new SolidColorBrush(Color.FromArgb(0xF2, 0x16, 0x18, 0x1B)));
        static readonly Pen TipEdge = Freeze(new Pen(UiExtras.Br("#808895"), 1));

        static Brush Freeze(Brush b) { b.Freeze(); return b; }

        // A small box beside the pointer: the sample's time, then each series with its colour, name and value.
        void DrawTip(DrawingContext dc, Sample smp, Point mouse, double w, double h)
        {
            if (smp == null) return;
            var lines = new List<Tuple<Brush, FormattedText>>();
            lines.Add(Tuple.Create((Brush)null, Text(smp.Time.ToString("HH:mm:ss"), Ui.Muted)));
            foreach (var s in Series) if (!s.Hidden) lines.Add(Tuple.Create(s.Color, Text(s.Name + "  " + Format(s.Get(smp)), Ui.Text)));
            const double pad = 7, swatch = 12, gap = 2;
            double tw = lines.Max(l => l.Item2.Width + (l.Item1 != null ? swatch + 5 : 0));
            double th = lines.Sum(l => l.Item2.Height + gap) - gap;
            double bw = tw + pad * 2, bh = th + pad * 2;
            // Right and below the pointer; to the left or above when there is no room.
            double bx = mouse.X + 14, by = mouse.Y + 12;
            if (bx + bw > w - 2) bx = mouse.X - 14 - bw;
            if (by + bh > h - 2) by = Math.Max(2, h - 2 - bh);
            if (bx < 2) bx = 2;
            dc.DrawRoundedRectangle(TipBack, TipEdge, new Rect(Math.Round(bx) + 0.5, Math.Round(by) + 0.5, Math.Round(bw), Math.Round(bh)), 5, 5);
            double y = by + pad;
            foreach (var l in lines)
            {
                double x = bx + pad;
                if (l.Item1 != null)
                {
                    dc.DrawRoundedRectangle(l.Item1, null, new Rect(x, y + l.Item2.Height / 2 - 1.5, swatch, 3), 1.5, 1.5);
                    x += swatch + 5;
                }
                dc.DrawText(l.Item2, new Point(x, y));
                y += l.Item2.Height + gap;
            }
        }

        void DrawTimes(DrawingContext dc, DateTime start, DateTime end, double pw, double h)
        {
            string fmt = (end - start).TotalMinutes > 10 ? "HH:mm" : "HH:mm:ss";
            for (int k = 0; k <= 2; k++)
            {
                var t = start.AddSeconds((end - start).TotalSeconds * k / 2);
                var ft = Text(t.ToString(fmt), Ui.Muted);
                double x = Left + pw * k / 2 - (k == 0 ? 0 : k == 2 ? ft.Width : ft.Width / 2);
                dc.DrawText(ft, new Point(x, h - Bottom + 4));
            }
        }

        // Draws a series as a 2 px line. With more samples than pixels, each pixel column keeps its lowest and highest value
        // so short peaks stay visible.
        void DrawLine(DrawingContext dc, Series s, List<Sample> data, int i0, int i1, Func<DateTime, double> X, Func<double, double> Y, double pw)
        {
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                bool open = false;
                DateTime prev = DateTime.MinValue;
                int lastCol = int.MinValue;
                double cMin = 0, cMax = 0;
                DateTime cMinT = DateTime.MinValue, cMaxT = DateTime.MinValue;
                bool dense = i1 - i0 > pw * 2;
                Action flush = () =>
                {
                    if (lastCol == int.MinValue) return;
                    var a = cMinT <= cMaxT ? new Point(X(cMinT), Y(cMin)) : new Point(X(cMaxT), Y(cMax));
                    var b = cMinT <= cMaxT ? new Point(X(cMaxT), Y(cMax)) : new Point(X(cMinT), Y(cMin));
                    if (!open) { ctx.BeginFigure(a, false, false); open = true; } else ctx.LineTo(a, true, true);
                    if (cMin != cMax) ctx.LineTo(b, true, true);
                };
                for (int i = Math.Max(0, i0); i <= i1 && i < data.Count; i++)
                {
                    var smp = data[i];
                    double v = s.Get(smp);
                    bool broken = double.IsNaN(v) || (prev != DateTime.MinValue && smp.Time - prev > Gap);
                    if (broken)
                    {
                        if (dense) flush();
                        lastCol = int.MinValue;
                        open = false;
                        if (double.IsNaN(v)) { prev = DateTime.MinValue; continue; }
                    }
                    prev = smp.Time;
                    if (!dense)
                    {
                        var p = new Point(X(smp.Time), Y(v));
                        if (!open) { ctx.BeginFigure(p, false, false); open = true; } else ctx.LineTo(p, true, true);
                        continue;
                    }
                    int col = (int)X(smp.Time);
                    if (col != lastCol)
                    {
                        flush();
                        lastCol = col;
                        cMin = cMax = v;
                        cMinT = cMaxT = smp.Time;
                    }
                    else
                    {
                        if (v < cMin) { cMin = v; cMinT = smp.Time; }
                        if (v > cMax) { cMax = v; cMaxT = smp.Time; }
                    }
                }
                if (dense) flush();
            }
            geo.Freeze();
            var pen = new Pen(s.Color, 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            dc.DrawGeometry(null, pen, geo);
        }

        static int First(List<Sample> data, DateTime t)
        {
            int lo = 0, hi = data.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (data[mid].Time < t) lo = mid + 1; else hi = mid;
            }
            return lo;
        }

        static double Nice(double raw)
        {
            if (raw <= 0 || double.IsNaN(raw)) return 1;
            double mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
            double n = raw / mag;
            return (n <= 1 ? 1 : n <= 2 ? 2 : n <= 5 ? 5 : 10) * mag;
        }

        DateTime TimeAt(double x)
        {
            DateTime start, end;
            _owner.Window(out start, out end);
            double f = Math.Max(0, Math.Min(1, (x - Left) / Math.Max(1, ActualWidth - Left - Right)));
            return start.AddSeconds((end - start).TotalSeconds * f);
        }

        Point? _mouse;

        protected override void OnMouseMove(MouseEventArgs e) { _mouse = e.GetPosition(this); _owner.Hover(TimeAt(_mouse.Value.X)); }
        protected override void OnMouseLeave(MouseEventArgs e) { _mouse = null; _owner.Hover(null); }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { _owner.Seek(TimeAt(e.GetPosition(this).X)); e.Handled = true; }
    }
}
