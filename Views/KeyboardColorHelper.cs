using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using RogControl.Models;
using RogControl.Services;

namespace RogControl
{
    // Colour picker for the Keyboard lighting tab: hue/saturation wheel, brightness slider, presets, recent colours and favourites.
    // It writes into the existing hex box, so Apply lighting and Save all keep working, and it sends the colour live
    // while you drag (not in dry run, and only when lighting controls are ticked).
    public class KeyboardColorHelper : Border
    {
        const int Size = 170;
        const int MaxFavourites = 10;
        static readonly string[] Presets = { "FF0000", "FF6A00", "FFD800", "7FFF00", "00FF00", "00FFA0", "00FFFF", "0080FF", "0000FF", "7F00FF", "FF00FF", "FF0090", "FFFFFF", "FFB46B", "808080", "000000" };

        readonly MainWindow _w;
        readonly Grid _wheel = new Grid { Width = Size, Height = Size, Cursor = Cursors.Cross, Background = Brushes.Transparent };
        readonly Ellipse _dim = new Ellipse { Fill = Brushes.Black, Opacity = 0, IsHitTestVisible = false };
        readonly Canvas _marks = new Canvas { Width = Size, Height = Size, IsHitTestVisible = false };
        readonly Ellipse _marker = new Ellipse { Width = 14, Height = 14, Stroke = Brushes.White, StrokeThickness = 2, Fill = Brushes.Transparent };
        readonly Slider _val = new Slider { Minimum = 0, Maximum = 100, Width = Size, Value = 100, Margin = new Thickness(0, 8, 0, 0) };
        readonly Border _preview = new Border { Width = 54, Height = 54, CornerRadius = new CornerRadius(6), BorderBrush = UiExtras.Br("#555555"), BorderThickness = new Thickness(1) };
        readonly TextBlock _hexText = new TextBlock { FontFamily = new FontFamily("Consolas"), FontSize = 18, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        readonly WrapPanel _recent = new WrapPanel { MaxWidth = 260 };
        readonly WrapPanel _favs = new WrapPanel { MaxWidth = 260 };
        readonly TextBlock _note = new TextBlock { Foreground = UiExtras.Br("#A8A8A8"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), MaxWidth = 260 };
        readonly DispatcherTimer _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        readonly List<string> _recentHex = new List<string>();
        double _h, _s, _v = 1;
        bool _sync, _dragging, _applying, _again;

        public static void Install(MainWindow w)
        {
            try
            {
                var tabs = App.FindTabs(w);
                if (tabs == null) return;
                foreach (object o in tabs.Items)
                {
                    var ti = o as TabItem;
                    if (ti == null || !(ti.Header is string) || (string)ti.Header != "Keyboard lighting") continue;
                    var dock = ti.Content as DockPanel;
                    if (dock == null) return;
                    var sv = dock.Children.OfType<ScrollViewer>().FirstOrDefault();
                    var panel = sv != null ? sv.Content as StackPanel : null;
                    if (panel == null) return;
                    panel.Children.Insert(Math.Min(3, panel.Children.Count), new KeyboardColorHelper(w));
                    return;
                }
            }
            catch (Exception ex) { Log.Error("Installing the keyboard colour picker failed: " + ex); }
        }

        public KeyboardColorHelper(MainWindow w)
        {
            _w = w;
            Background = UiExtras.Br("#242424");
            BorderBrush = UiExtras.Br("#373737");
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(6);
            Padding = new Thickness(14, 10, 14, 12);
            Margin = new Thickness(0, 12, 0, 6);
            HorizontalAlignment = HorizontalAlignment.Left;

            _wheel.Children.Add(new Image { Source = MakeWheel(), Width = Size, Height = Size, IsHitTestVisible = false });
            _dim.Width = Size;
            _dim.Height = Size;
            _wheel.Children.Add(_dim);
            _marks.Children.Add(_marker);
            _wheel.Children.Add(_marks);

            var left = new StackPanel { Margin = new Thickness(0, 0, 18, 0) };
            left.Children.Add(_wheel);
            left.Children.Add(new TextBlock { Text = "Brightness of the colour", Foreground = UiExtras.Br("#A8A8A8"), FontSize = 12, Margin = new Thickness(0, 8, 0, 0) });
            left.Children.Add(_val);

            var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            top.Children.Add(_preview);
            top.Children.Add(_hexText);

            var presets = new WrapPanel { MaxWidth = 260 };
            foreach (var p in Presets) presets.Children.Add(Swatch(p));

            var favHead = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 6) };
            favHead.Children.Add(new TextBlock { Text = "Favourites", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            var save = new Button { Content = "Save this colour", Margin = new Thickness(12, 0, 0, 0), Padding = new Thickness(10, 3, 10, 3) };
            save.Click += (s, a) => SaveFavourite();
            favHead.Children.Add(save);

            var right = new StackPanel();
            right.Children.Add(top);
            right.Children.Add(new TextBlock { Text = "Presets", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
            right.Children.Add(presets);
            right.Children.Add(new TextBlock { Text = "Recent", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 6) });
            right.Children.Add(_recent);
            right.Children.Add(favHead);
            right.Children.Add(_favs);
            right.Children.Add(new TextBlock { Text = "Click a favourite to use it, right-click to remove it. Up to " + MaxFavourites + " are kept.", Foreground = UiExtras.Br("#A8A8A8"), FontSize = 11, TextWrapping = TextWrapping.Wrap, MaxWidth = 260 });
            right.Children.Add(_note);

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(left);
            row.Children.Add(right);
            var all = new StackPanel();
            all.Children.Add(new TextBlock { Text = "Colour picker", FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
            all.Children.Add(row);
            Child = all;

            _wheel.MouseLeftButtonDown += (s, a) => { _dragging = true; _wheel.CaptureMouse(); Pick(a.GetPosition(_wheel)); };
            _wheel.MouseMove += (s, a) => { if (_dragging) Pick(a.GetPosition(_wheel)); };
            _wheel.MouseLeftButtonUp += (s, a) =>
            {
                if (!_dragging) return;
                _dragging = false;
                _wheel.ReleaseMouseCapture();
                AddRecent(CurrentHex());
            };
            _val.ValueChanged += (s, a) => { if (_sync) return; _v = _val.Value / 100.0; Changed(true); };
            _w.tbKbColor.TextChanged += (s, a) => { if (!_sync) FromBox(); };
            _debounce.Tick += (s, a) => { _debounce.Stop(); ApplyLive(); };
            FromBox();
            RefreshFavs();
            SettingsEvents.Replaced += RefreshFavs;
        }

        // ---------- colour maths ----------
        static void Hsv(double h, double s, double v, out byte r, out byte g, out byte b)
        {
            h = ((h % 360) + 360) % 360;
            double c = v * s;
            double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
            double m = v - c;
            double rr, gg, bb;
            if (h < 60) { rr = c; gg = x; bb = 0; }
            else if (h < 120) { rr = x; gg = c; bb = 0; }
            else if (h < 180) { rr = 0; gg = c; bb = x; }
            else if (h < 240) { rr = 0; gg = x; bb = c; }
            else if (h < 300) { rr = x; gg = 0; bb = c; }
            else { rr = c; gg = 0; bb = x; }
            r = (byte)Math.Round((rr + m) * 255);
            g = (byte)Math.Round((gg + m) * 255);
            b = (byte)Math.Round((bb + m) * 255);
        }

        static void ToHsv(int r, int g, int b, out double h, out double s, out double v)
        {
            double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
            double max = Math.Max(rf, Math.Max(gf, bf));
            double min = Math.Min(rf, Math.Min(gf, bf));
            double d = max - min;
            v = max;
            s = max <= 0 ? 0 : d / max;
            if (d <= 0) h = 0;
            else if (max == rf) h = 60 * (((gf - bf) / d) % 6);
            else if (max == gf) h = 60 * ((bf - rf) / d + 2);
            else h = 60 * ((rf - gf) / d + 4);
            if (h < 0) h += 360;
        }

        static ImageSource MakeWheel()
        {
            var bmp = new WriteableBitmap(Size, Size, 96, 96, PixelFormats.Bgra32, null);
            var px = new byte[Size * Size * 4];
            double r0 = Size / 2.0;
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    double dx = x + 0.5 - r0, dy = y + 0.5 - r0;
                    double d = Math.Sqrt(dx * dx + dy * dy);
                    if (d > r0) continue;
                    double hue = (Math.Atan2(dy, dx) * 180.0 / Math.PI + 360.0) % 360.0;
                    byte r, g, b;
                    Hsv(hue, d / r0, 1.0, out r, out g, out b);
                    int i = (y * Size + x) * 4;
                    px[i] = b; px[i + 1] = g; px[i + 2] = r;
                    px[i + 3] = (byte)(255 * Math.Min(1.0, r0 - d));
                }
            }
            bmp.WritePixels(new Int32Rect(0, 0, Size, Size), px, Size * 4, 0);
            bmp.Freeze();
            return bmp;
        }

        string CurrentHex()
        {
            byte r, g, b;
            Hsv(_h, _s, _v, out r, out g, out b);
            return r.ToString("X2") + g.ToString("X2") + b.ToString("X2");
        }

        // ---------- interaction ----------
        void Pick(Point p)
        {
            double r0 = Size / 2.0;
            double dx = p.X - r0, dy = p.Y - r0;
            double d = Math.Sqrt(dx * dx + dy * dy);
            if (d > r0) { dx *= r0 / d; dy *= r0 / d; d = r0; }
            _h = (Math.Atan2(dy, dx) * 180.0 / Math.PI + 360.0) % 360.0;
            _s = d / r0;
            Changed(true);
        }

        void Changed(bool push)
        {
            byte r, g, b;
            Hsv(_h, _s, _v, out r, out g, out b);
            string hex = r.ToString("X2") + g.ToString("X2") + b.ToString("X2");
            double a = _h * Math.PI / 180.0;
            double rad = _s * Size / 2.0;
            Canvas.SetLeft(_marker, Size / 2.0 + Math.Cos(a) * rad - 7);
            Canvas.SetTop(_marker, Size / 2.0 + Math.Sin(a) * rad - 7);
            _dim.Opacity = 1 - _v;
            _preview.Background = new SolidColorBrush(Color.FromRgb(r, g, b));
            _hexText.Text = "#" + hex;
            if (push)
            {
                _sync = true;
                _w.tbKbColor.Text = hex;
                _sync = false;
                _debounce.Stop();
                _debounce.Start();
            }
        }

        // Takes the colour from a hex string; returns false when it is not a valid RRGGBB value.
        bool SetFromHex(string text)
        {
            string hex = (text ?? "").Trim().TrimStart('#');
            int rgb;
            if (hex.Length != 6 || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb)) return false;
            double h, s, v;
            ToHsv((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255, out h, out s, out v);
            if (v > 0) { _h = s > 0 ? h : _h; _s = s; }
            _v = v;
            _sync = true;
            _val.Value = _v * 100;
            _sync = false;
            return true;
        }

        void FromBox()
        {
            if (SetFromHex(_w.tbKbColor.Text)) Changed(false);
        }

        Border Swatch(string hex)
        {
            var b = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand,
                BorderBrush = UiExtras.Br("#555555"), BorderThickness = new Thickness(1), Background = UiExtras.Br("#" + hex), ToolTip = "#" + hex
            };
            b.MouseLeftButtonUp += (s, a) =>
            {
                if (!SetFromHex(hex)) return;
                Changed(true);
                AddRecent(hex);
            };
            return b;
        }

        void AddRecent(string hex)
        {
            _recentHex.Remove(hex);
            _recentHex.Insert(0, hex);
            if (_recentHex.Count > 8) _recentHex.RemoveAt(8);
            _recent.Children.Clear();
            foreach (var h in _recentHex) _recent.Children.Add(Swatch(h));
        }

        // ---------- favourites ----------
        static bool IsHex(string s)
        {
            int v;
            return s != null && s.Length == 6 && int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v);
        }

        List<string> FavList()
        {
            var s = _w.Engine.Settings;
            if (s.SavedColors == null) s.SavedColors = new List<string>();
            return s.SavedColors;
        }

        void RefreshFavs()
        {
            _favs.Children.Clear();
            foreach (string hex in FavList())
            {
                if (!IsHex(hex)) continue;
                string h = hex;
                var b = Swatch(h);
                b.ToolTip = "#" + h + " (right-click to remove)";
                b.MouseRightButtonUp += (s, a) => { RemoveFavourite(h); a.Handled = true; };
                _favs.Children.Add(b);
            }
        }

        void SaveFavourite()
        {
            var list = FavList();
            string hex = CurrentHex();
            if (list.Any(x => string.Equals(x, hex, StringComparison.OrdinalIgnoreCase)))
            {
                _note.Text = "#" + hex + " is already in your favourites.";
                return;
            }
            if (list.Count >= MaxFavourites)
            {
                _note.Text = "You already have " + MaxFavourites + " favourites. Right-click one to remove it first.";
                return;
            }
            list.Add(hex);
            ConfigService.Save(_w.Engine.Settings);
            RefreshFavs();
            _note.Text = "Saved #" + hex + " as favourite " + list.Count + ".";
        }

        void RemoveFavourite(string hex)
        {
            var list = FavList();
            list.RemoveAll(x => string.Equals(x, hex, StringComparison.OrdinalIgnoreCase));
            ConfigService.Save(_w.Engine.Settings);
            RefreshFavs();
            _note.Text = "Removed #" + hex + " from your favourites.";
        }

        AppSettings BuildSettings()
        {
            var cur = _w.Engine.Settings;
            var t = new AppSettings();
            byte r, g, b;
            Hsv(_h, _s, _v, out r, out g, out b);
            t.KeyboardLightingEnabled = true;
            t.KeyboardR = r; t.KeyboardG = g; t.KeyboardB = b;
            t.KeyboardLightingMode = _w.rbKbBreathing.IsChecked == true ? "breathing" : _w.rbKbCycle.IsChecked == true ? "cycle" : _w.rbKbRainbow.IsChecked == true ? "rainbow" : _w.rbKbStrobe.IsChecked == true ? "strobe" : "static";
            t.KeyboardSpeed = cur.KeyboardSpeed;
            t.KeyboardSetBrightness = _w.chkKbBright.IsChecked == true;
            t.KeyboardBrightness = (int)_w.slKbBright.Value;
            return t;
        }

        async void ApplyLive()
        {
            if (_w.chkKb.IsChecked != true) { _note.Text = "Tick 'Enable keyboard lighting controls' to send colours live."; return; }
            if (_w.Engine.Settings.DryRun) { _note.Text = "DRY RUN is on - nothing is sent to the keyboard. The colour is saved with Apply lighting and sent when dry run is turned off."; return; }
            if (_applying) { _again = true; return; }
            _applying = true;
            try
            {
                do
                {
                    _again = false;
                    var t = BuildSettings();
                    string result = await Task.Run(() => _w.Kb.Apply(t));
                    _w.txKbStatus.Text = result;
                    _note.Text = "Sent " + DateTime.Now.ToString("HH:mm:ss") + " - press Apply lighting or Save all to keep this colour after a restart.";
                } while (_again);
            }
            catch (Exception ex) { _note.Text = "Live send failed: " + ex.Message; }
            finally { _applying = false; }
        }
    }
}
