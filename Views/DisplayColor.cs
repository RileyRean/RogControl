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

        [DllImport("gdi32.dll")]
        static extern bool GetDeviceGammaRamp(IntPtr hDC, ref Ramp ramp);

        // Whether the main screen has its normal colours now, whoever changed them. Null: Windows does not say.
        public static bool? Normal()
        {
            IntPtr dc = GetDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) return null;
            try
            {
                var r = new Ramp { Red = new ushort[256], Green = new ushort[256], Blue = new ushort[256] };
                if (!GetDeviceGammaRamp(dc, ref r)) return null;
                return NowRules.NormalRamp(r.Red) && NowRules.NormalRamp(r.Green) && NowRules.NormalRamp(r.Blue);
            }
            finally { ReleaseDC(IntPtr.Zero, dc); }
        }

        public static ColorValues Values = new ColorValues();

        static string FilePath
        {
            get { return System.IO.Path.Combine(Log.Dir, "display-color.json"); }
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

        // Once, from MainWindow's constructor: before any card or the profile comparison reads Values, and whether or not the
        // colour page is ever opened. Applies the saved colours, keeps them applied and puts the normal ones back at exit.
        public static void Start(Engine e)
        {
            try
            {
                Load();
                if (Values.Enabled) Log.Info(e.Settings.DryRun ? "[DRYRUN] Would apply the display colour at startup" : "Display colour at startup: " + Apply(Values));
                // A game or a calibration loader can reset the ramp. Not logged: it runs every 30 s.
                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
                timer.Tick += (s, a) => { if (Values.Enabled && !e.Settings.DryRun) Apply(Values); };
                timer.Start();
                System.Windows.Application.Current.Exit += (s, a) => { if (Applied) ResetFor("exit", e.Settings.DryRun); };
            }
            catch (Exception ex) { Log.Error("Starting the display colour failed: " + ex); }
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

        // True while a ramp RogControl set is on the screen. Such a ramp is always reset, even in dry run,
        // because that only undoes RogControl's own earlier change.
        public static bool Applied { get; private set; }

        public static string Apply(ColorValues v)
        {
            string r = Set(v);
            if (r == "applied") Applied = true;
            return r;
        }

        public static string Reset()
        {
            string r = Set(new ColorValues());
            if (r == "applied") Applied = false;
            return r;
        }

        // Puts the normal colours back; in dry run only when RogControl applied a ramp itself.
        public static void ResetFor(string why, bool dry)
        {
            if (dry && !Applied) return;
            string r = Reset();
            Log.Info((dry ? "Dry run on, but undoing RogControl's own display colour (" : "Display colour reset (") + why + "): " + r);
        }

        static string Set(ColorValues v)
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
    }

    // Laptop, Screen and graphics: the display colours (kept applied by DisplayColorService.Start).
    public class DisplayColorCard : Border
    {
        readonly MainWindow _w;
        readonly CheckBox _on = Ui.Check("Use these display colour settings");
        readonly TextBlock _status = Ui.Status();
        readonly DispatcherTimer _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        readonly System.Collections.Generic.List<Action> _refreshers = new System.Collections.Generic.List<Action>();
        bool _loading;

        static ColorValues V { get { return DisplayColorService.Values; } }

        public DisplayColorCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            var reset = new Button { Content = "Reset all colour values" };

            _on.IsChecked = V.Enabled;
            _on.Click += (s, a) =>
            {
                V.Enabled = _on.IsChecked == true;
                DisplayColorService.Save();
                if (!V.Enabled) DisplayColorService.ResetFor("colour settings off", _w.Engine.Settings.DryRun);
                ApplyNow();
            };

            // All colours together is the usual control; the separate red, green and blue values are folded away.
            var all = Group("All colours", Ui.Text, 0);
            all.MaxWidth = 520;
            var grid = new StackPanel { Margin = new Thickness(0, 2, 0, 0) };
            grid.Children.Add(Group("Red", UiExtras.Br("#FF7A7A"), 1));
            grid.Children.Add(Group("Green", UiExtras.Br("#7AE08A"), 2));
            grid.Children.Add(Group("Blue", UiExtras.Br("#7AA8FF"), 3));

            Child = Ui.Stack(
                Ui.Title("Display colour", Ui.Danger(reset)),
                Ui.Note("Brightness, contrast and gamma of the main screen through the Windows gamma ramp (works the same on AMD and NVIDIA). Drag a slider or type a value and press Enter; nothing is applied while dry run is on."),
                Ui.AtOnce(),
                _on,
                Now.Line(DisplayColorService.Normal, v => v == null ? null : Loc.T(v == true ? "normal colours on the screen" : DisplayColorService.Applied ? "changed colours on the screen, set by RogControl" : "changed colours on the screen, set by another program"), 5, 50),
                all,
                Ui.Advanced(Ui.Stack(
                    grid,
                    Ui.Note("This cannot change the panel's colour gamut. A colour calibration profile loader or a fullscreen game can reset it; RogControl re-applies it every 30 seconds and puts the normal colours back when it exits. If Windows refuses a setting, it is too far from normal.")), "Red, green and blue separately"),
                _status);

            reset.Click += (s, a) =>
            {
                if (System.Windows.MessageBox.Show("Set brightness, contrast and gamma of all colours back to normal?", "Reset all colour values",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                V.Defaults();
                foreach (var r in _refreshers) r();
                DisplayColorService.Save();
                ApplyNow();
            };

            // Slider steps are saved and applied together once the slider rests for 150 ms, not one file write per step.
            _debounce.Tick += (s, a) => { _debounce.Stop(); DisplayColorService.Save(); ApplyNow(); };
            SettingsEvents.Replaced += () =>
            {
                _on.IsChecked = V.Enabled;
                foreach (var r in _refreshers) r();
                if (!V.Enabled) DisplayColorService.ResetFor("settings replaced", _w.Engine.Settings.DryRun);
                ApplyNow();
            };
        }

        StackPanel Group(string title, Brush color, int idx)
        {
            var p = new StackPanel { Margin = new Thickness(0, 6, 0, 6) };
            p.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Foreground = color });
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
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
            var label = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center };
            var slider = new Slider { Minimum = min, Maximum = max, Value = Math.Max(min, Math.Min(max, arr[idx])), VerticalAlignment = VerticalAlignment.Center };
            var value = new TextBox { Width = 58, HorizontalAlignment = HorizontalAlignment.Right, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(2, 1, 4, 1) };
            value.ToolTip = "Type a value from " + min.ToString(CultureInfo.InvariantCulture) + " to " + max.ToString(CultureInfo.InvariantCulture) + " and press Enter";
            string format = decimals == 0 ? "0" : "0.00";
            Action show = () => value.Text = arr[idx].ToString(format, CultureInfo.InvariantCulture);
            show();

            Action<double> set = v =>
            {
                v = Math.Max(min, Math.Min(max, v));
                arr[idx] = v;
                show();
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
                // 'NaN' and 'Infinity' parse as numbers but are not values: the box goes back to the current value.
                if (!double.TryParse(value.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) || double.IsNaN(v) || double.IsInfinity(v)) { show(); return; }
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
