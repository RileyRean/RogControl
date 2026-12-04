using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RogControl.Services;

namespace RogControl
{
    // Display colour values. Index 0 is all channels together, 1 is red, 2 is green, 3 is blue.
    public class ColorValues
    {
        public bool Enabled { get; set; }
        public double[] Brightness { get; set; } = new double[4];
        public double[] Contrast { get; set; } = new double[] { 100, 100, 100, 100 };
        public double[] Gamma { get; set; } = new double[] { 1, 1, 1, 1 };

        public void Defaults()
        {
            for (int i = 0; i < 4; i++) { Brightness[i] = 0; Contrast[i] = 100; Gamma[i] = 1; }
        }

        // Repairs a file that has missing or wrongly sized lists.
        public void Fix()
        {
            if (Brightness == null || Brightness.Length != 4) Brightness = new double[4];
            if (Contrast == null || Contrast.Length != 4) Contrast = new double[] { 100, 100, 100, 100 };
            if (Gamma == null || Gamma.Length != 4) Gamma = new double[] { 1, 1, 1, 1 };
        }
    }

    // Sets the Windows gamma ramp of the main display. It works the same on AMD and NVIDIA because it uses the standard Windows call.
    public static class DisplayColorService
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Ramp
        {
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public ushort[] Red;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public ushort[] Green;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public ushort[] Blue;
        }

        [DllImport("user32.dll")]
        static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")]
        static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")]
        static extern bool SetDeviceGammaRamp(IntPtr hDC, ref Ramp ramp);

        public static ColorValues Values = new ColorValues();

        static string FilePath
        {
            get { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RogControl", "display-color.json"); }
        }

        public static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                var v = JsonSerializer.Deserialize<ColorValues>(File.ReadAllText(FilePath));
                if (v == null) return;
                v.Fix();
                Values = v;
            }
            catch (Exception ex) { Log.Warn("Display colour settings could not be read: " + ex.Message); }
        }

        public static void Save()
        {
            try { ConfigService.WriteAtomic(FilePath, JsonSerializer.Serialize(Values, new JsonSerializerOptions { WriteIndented = true })); }
            catch (Exception ex) { Log.Warn("Display colour settings could not be saved: " + ex.Message); }
        }

        static Ramp Build(ColorValues v)
        {
            var r = new Ramp { Red = new ushort[256], Green = new ushort[256], Blue = new ushort[256] };
            for (int ch = 1; ch <= 3; ch++)
            {
                ushort[] arr = ch == 1 ? r.Red : ch == 2 ? r.Green : r.Blue;
                double b = (v.Brightness[0] + v.Brightness[ch]) / 100.0;
                double k = (v.Contrast[0] / 100.0) * (v.Contrast[ch] / 100.0);
                double g = Math.Max(0.4, Math.Min(2.5, v.Gamma[0] * v.Gamma[ch]));
                double prev = 0;
                for (int i = 0; i < 256; i++)
                {
                    double y = Math.Pow(i / 255.0, 1.0 / g);
                    y = (y - 0.5) * k + 0.5 + b;
                    y = Math.Max(prev, Math.Max(0, Math.Min(1, y)));
                    prev = y;
                    arr[i] = (ushort)Math.Round(y * 65535.0);
                }
            }
            return r;
        }

        public static string Apply(ColorValues v)
        {
            IntPtr dc = IntPtr.Zero;
            try
            {
                dc = GetDC(IntPtr.Zero);
                if (dc == IntPtr.Zero) return "failed: no display context";
                var ramp = Build(v);
                return SetDeviceGammaRamp(dc, ref ramp) ? "applied" : "refused by Windows (the values are too far from normal)";
            }
            catch (Exception ex) { return "failed: " + ex.Message; }
            finally { if (dc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, dc); }
        }

        public static void Reset() { Apply(new ColorValues()); }
    }

    // Adds the display colour card to the end of the Display tab and keeps the colours applied.
    public static class DisplayColorExtras
    {
        public static void Install(MainWindow w)
        {
            try
            {
                var panel = w.txDisplayLive.Parent as StackPanel;
                if (panel == null) { Log.Warn("Display tab layout not recognised: display colour card not added"); return; }
                DisplayColorService.Load();
                panel.Children.Add(new DisplayColorCard(w));

                var v = DisplayColorService.Values;
                if (v.Enabled && !w.Engine.Settings.DryRun) Log.Info("Display colour at startup: " + DisplayColorService.Apply(v));

                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
                timer.Tick += (s, a) =>
                {
                    if (DisplayColorService.Values.Enabled && !w.Engine.Settings.DryRun) DisplayColorService.Apply(DisplayColorService.Values);
                };
                timer.Start();

                System.Windows.Application.Current.Exit += (s, a) =>
                {
                    if (DisplayColorService.Values.Enabled && !w.Engine.Settings.DryRun) DisplayColorService.Reset();
                };
            }
            catch (Exception ex) { Log.Error("Installing the display colour card failed: " + ex); }
        }
    }

    public class DisplayColorCard : Border
    {
        static readonly Brush Grey = UiExtras.Br("#A8A8A8");

        readonly MainWindow _w;
        readonly CheckBox _on = new CheckBox { Content = "Use these display colour settings" };
        readonly TextBlock _status = new TextBlock { Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        readonly DispatcherTimer _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        readonly System.Collections.Generic.List<Action> _refreshers = new System.Collections.Generic.List<Action>();
        bool _loading;

        static ColorValues V { get { return DisplayColorService.Values; } }

        public DisplayColorCard(MainWindow w)
        {
            _w = w;
            UiExtras.CardStyle(this, new Thickness(0, 14, 0, 6));
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = "Display colour", FontSize = 15, FontWeight = FontWeights.SemiBold });
            stack.Children.Add(new TextBlock
            {
                Text = "Brightness, contrast and gamma for all colours together and for red, green and blue separately. Drag a slider or type a number in its box and press Enter. It changes the Windows gamma ramp of the main screen, so it works the same on AMD and NVIDIA graphics. It cannot change the panel's colour gamut. A colour calibration profile loader or a fullscreen game can reset it; RogControl re-applies it every 30 seconds and puts the normal colours back when it exits. If Windows refuses a setting, it is too far from normal. Nothing is applied while dry run is on.",
                Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6)
            });

            _on.IsChecked = V.Enabled;
            _on.Click += (s, a) =>
            {
                V.Enabled = _on.IsChecked == true;
                DisplayColorService.Save();
                if (!V.Enabled && !_w.Engine.Settings.DryRun) DisplayColorService.Reset();
                ApplyNow();
            };
            stack.Children.Add(_on);

            var grid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 6, 0, 0) };
            grid.Children.Add(Group("All colours", "#E6E6E6", 0));
            grid.Children.Add(Group("Red", "#FF7A7A", 1));
            grid.Children.Add(Group("Green", "#7AE08A", 2));
            grid.Children.Add(Group("Blue", "#7AA8FF", 3));
            stack.Children.Add(grid);

            var reset = new Button { Content = "Reset all colour values", HorizontalAlignment = HorizontalAlignment.Left };
            reset.Click += (s, a) =>
            {
                V.Defaults();
                foreach (var r in _refreshers) r();
                DisplayColorService.Save();
                ApplyNow();
            };
            stack.Children.Add(reset);
            stack.Children.Add(_status);
            Child = stack;

            _debounce.Tick += (s, a) => { _debounce.Stop(); ApplyNow(); };
            SettingsEvents.Replaced += () =>
            {
                _on.IsChecked = V.Enabled;
                foreach (var r in _refreshers) r();
                if (!V.Enabled && !_w.Engine.Settings.DryRun) DisplayColorService.Reset();
                ApplyNow();
            };
        }

        StackPanel Group(string title, string color, int idx)
        {
            var p = new StackPanel { Margin = new Thickness(0, 6, 16, 6) };
            p.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Foreground = UiExtras.Br(color) });
            bool all = idx == 0;
            AddSlider(p, "Brightness", all ? -30 : -20, all ? 30 : 20, 1, 0, V.Brightness, idx);
            AddSlider(p, "Contrast", all ? 70 : 80, all ? 130 : 120, 1, 0, V.Contrast, idx);
            AddSlider(p, "Gamma", all ? 0.6 : 0.8, all ? 1.6 : 1.2, 0.05, 2, V.Gamma, idx);
            return p;
        }

        // Slider plus a box you can type into. A typed value is clamped to the slider range and may have decimals.
        void AddSlider(Panel host, string title, double min, double max, double tick, int decimals, double[] arr, int idx)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
            var label = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center };
            var slider = new Slider { Minimum = min, Maximum = max, Value = Math.Max(min, Math.Min(max, arr[idx])), VerticalAlignment = VerticalAlignment.Center };
            var value = new TextBox { Width = 54, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(2, 1, 4, 1) };
            value.ToolTip = "Type a value from " + min.ToString(CultureInfo.InvariantCulture) + " to " + max.ToString(CultureInfo.InvariantCulture) + " and press Enter";
            string format = decimals == 0 ? "0" : "0.00";
            Action show = () => value.Text = arr[idx].ToString(format, CultureInfo.InvariantCulture);
            show();

            Action<double> set = v =>
            {
                v = Math.Max(min, Math.Min(max, v));
                arr[idx] = v;
                show();
                DisplayColorService.Save();
                _debounce.Stop();
                _debounce.Start();
            };
            slider.ValueChanged += (s, a) =>
            {
                if (_loading) return;
                set(Math.Round(slider.Value / tick) * tick);
            };
            Action commit = () =>
            {
                double v;
                if (!double.TryParse(value.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) { show(); return; }
                v = Math.Max(min, Math.Min(max, v));
                _loading = true;
                slider.Value = v;
                _loading = false;
                set(v);
            };
            value.LostFocus += (s, a) => commit();
            value.KeyDown += (s, a) =>
            {
                if (a.Key != Key.Enter) return;
                commit();
                Keyboard.ClearFocus();
            };
            _refreshers.Add(() =>
            {
                _loading = true;
                slider.Value = Math.Max(min, Math.Min(max, arr[idx]));
                _loading = false;
                show();
            });
            Grid.SetColumn(slider, 1);
            Grid.SetColumn(value, 2);
            row.Children.Add(label);
            row.Children.Add(slider);
            row.Children.Add(value);
            host.Children.Add(row);
        }

        void ApplyNow()
        {
            if (!V.Enabled) { _status.Text = "Colour settings are off; the normal colours are used."; return; }
            if (_w.Engine.Settings.DryRun) { _status.Text = "Dry run is ON: the values are saved but not applied."; return; }
            string r = DisplayColorService.Apply(V);
            _status.Text = "Colour " + r + " at " + DateTime.Now.ToString("HH:mm:ss");
            Log.Info("Display colour " + r);
        }
    }
}
