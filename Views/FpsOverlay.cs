using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using RogControl.Services;

namespace RogControl
{
    // The FPS counter over the game: a small window on top that clicks pass through and that never takes the focus. It is a
    // window of its own, so it shows over borderless and windowed games but not over exclusive full screen.
    public sealed class FpsOverlay : Window
    {
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        static extern IntPtr SetWindowLongPtr(IntPtr h, int index, IntPtr value);
        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
        [DllImport("user32.dll")]
        static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr h, out Rect r);
        [StructLayout(LayoutKind.Sequential)]
        struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }

        const int ExStyle = -20;
        const long Transparent = 0x20, ToolWindow = 0x80, NoActivate = 0x08000000;
        const uint NoSize = 1, NoActivateFlag = 0x10;
        const int Gap = 12;

        static Engine _e;
        static FpsOverlay _win;
        static DispatcherTimer _timer;

        readonly TextBlock _fps = new TextBlock { FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Ui.Text };
        readonly TextBlock _more = new TextBlock { FontSize = 14, Foreground = Ui.Text };

        FpsOverlay()
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            FontFamily = Ui.Font;
            Title = "RogControl FPS";
            Content = new Border { Background = UiExtras.Br("#B0111315"), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 5, 10, 7), Child = Ui.Stack(_fps, _more) };
            SourceInitialized += (s, a) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                SetWindowLongPtr(h, ExStyle, new IntPtr(GetWindowLongPtr(h, ExStyle).ToInt64() | Transparent | ToolWindow | NoActivate));
            };
        }

        public static void Init(Engine e)
        {
            _e = e;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _timer.Tick += (s, a) => Update();
            _timer.Start();
        }

        static void Update()
        {
            try
            {
                var s = _e.Settings;
                var r = s.FpsCounter && s.FpsOverlay && FpsMonitor.GameInFront ? FpsMonitor.Now() : new FpsReading();
                if (!r.Ok) { if (_win != null) _win.Hide(); return; }
                if (_win == null) _win = new FpsOverlay();
                _win.Show(r, s.FpsOverlaySensors, s.FpsOverlayCorner);
            }
            catch (Exception ex)
            {
                _timer.Stop();
                Log.Warn("The FPS display over the game was stopped: " + ex.Message);
            }
        }

        static string Part(string name, double temp, double watts, double load)
        {
            string t = (double.IsNaN(load) ? "" : "  " + load.ToString("0") + " %") + (double.IsNaN(temp) ? "" : "  " + temp.ToString("0") + " °C") + (double.IsNaN(watts) ? "" : "  " + watts.ToString("0") + " W");
            return t.Length == 0 ? "" : Environment.NewLine + name + t;
        }

        void Show(FpsReading r, bool sensors, int corner)
        {
            _fps.Text = r.Fps.ToString("0") + " FPS";
            _more.Text = Loc.T("1% low") + "  " + r.Low1.ToString("0") + "   " + r.FrameMs.ToString("0.0") + " ms"
                + (sensors ? Part("CPU", _e.CpuTemp, _e.Cpu.PackageW, _e.Cpu.TotalLoad) + Part("GPU", _e.GpuTemp, _e.GpuPowerW, _e.GpuOk ? _e.GpuUtil : double.NaN) : "");
            if (!IsVisible) Show();
            UpdateLayout();
            // In screen pixels, on the screen the game is on.
            var h = new WindowInteropHelper(this).Handle;
            var m = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            Rect me;
            if (!GetMonitorInfoW(MonitorFromWindow(GetForegroundWindow(), 2), ref m) || !GetWindowRect(h, out me)) return;
            int x = corner % 2 == 0 ? m.Monitor.Left + Gap : m.Monitor.Right - (me.Right - me.Left) - Gap;
            int y = corner < 2 ? m.Monitor.Top + Gap : m.Monitor.Bottom - (me.Bottom - me.Top) - Gap;
            // Topmost again each time: a game that comes to the front can cover it.
            SetWindowPos(h, new IntPtr(-1), x, y, 0, 0, NoSize | NoActivateFlag);
        }
    }

    // History, Graphs: the FPS counter's settings and its reading now. Every choice is saved at once.
    public class FpsCard : Border
    {
        readonly Engine _e;
        readonly CheckBox _on = Ui.Check("Count frames per second while a game runs");
        readonly CheckBox _show = Ui.Check("Show them over the game");
        readonly CheckBox _sensors = Ui.Check("With load, temperature and power of the CPU and GPU", 24);
        readonly ComboBox _corner = new ComboBox { MinWidth = 160 };
        readonly Panel _cornerRow;
        readonly TextBlock _status = Ui.Status();
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        bool _loading;

        public FpsCard(MainWindow w)
        {
            _e = w.Engine;
            GeneralExtras.Style(this);
            foreach (var c in new[] { "Top left", "Top right", "Bottom left", "Bottom right" }) _corner.Items.Add(c);
            _cornerRow = Ui.Row("Corner", _corner);
            _cornerRow.Margin = new Thickness(24, 3, 0, 3);
            foreach (var c in new[] { _on, _show, _sensors }) c.Click += (s, a) => Save();
            _corner.SelectionChanged += (s, a) => { if (!_loading) Save(); };
            Child = Ui.Stack(
                Ui.Title("FPS counter"),
                Ui.Note("Average and 1% low (the slowest 1% of the frames of the last 30 seconds). They also go into the graphs above and into recordings, so you can compare an undervolt or a power limit in the same scene."),
                Ui.AtOnce(),
                _on, _show, _sensors, _cornerRow, _status,
                Ui.Note("The numbers come from Windows; nothing is put into the game. Over the game they show in borderless and windowed mode, not in exclusive full screen. Only games RogControl detects are counted (Automation, Which programs are games)."));
            SettingsEvents.Replaced += Load;
            _timer.Tick += (s, a) => { if (Shell.OnScreen(this)) ShowState(); };
            _timer.Start();
            Load();
        }

        void Load()
        {
            _loading = true;
            var s = _e.Settings;
            _on.IsChecked = s.FpsCounter; _show.IsChecked = s.FpsOverlay; _sensors.IsChecked = s.FpsOverlaySensors;
            _corner.SelectedIndex = s.FpsOverlayCorner;
            _loading = false;
            ShowState();
        }

        void Save()
        {
            var s = _e.Settings;
            s.FpsCounter = _on.IsChecked == true; s.FpsOverlay = _show.IsChecked == true; s.FpsOverlaySensors = _sensors.IsChecked == true;
            s.FpsOverlayCorner = Math.Max(0, _corner.SelectedIndex);
            ConfigService.Save(s);
            ShowState();
        }

        void ShowState()
        {
            var s = _e.Settings;
            _show.IsEnabled = s.FpsCounter;
            _sensors.IsEnabled = _cornerRow.IsEnabled = s.FpsCounter && s.FpsOverlay;
            var r = s.FpsCounter ? FpsMonitor.Now() : new FpsReading();
            _status.Text = !s.FpsCounter ? "" : !s.GameDetectionEnabled ? Loc.T("Game detection is off, so nothing is counted.")
                : FpsMonitor.Error.Length > 0 ? Loc.F("Windows did not start the counter: {0}", FpsMonitor.Error)
                : r.Ok ? Loc.F("Now: {0} FPS, 1% low {1}.", r.Fps.ToString("0"), r.Low1.ToString("0"))
                : Loc.T(FpsMonitor.Running ? "A game runs, but it draws no frames right now." : "Waiting for a game.");
        }
    }
}
