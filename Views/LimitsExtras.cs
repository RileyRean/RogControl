using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RogControl.Services;

namespace RogControl
{
    // Installs the start-up safety card (General tab) and the Power limits tab.
    public static class LimitsExtras
    {
        public static void Install(MainWindow w)
        {
            try
            {
                var tabs = App.FindTabs(w);
                if (tabs == null) return;

                var general = FindTab(tabs, "General");
                var stack = general != null ? FindStack(general) : null;
                if (stack != null) stack.Children.Add(new StartupSafetyCard(w));
                else Log.Warn("General tab layout not recognised: start-up safety card not added");

                var item = new TabItem { Header = "Power limits", Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new PowerLimitsView(w) } };
                int at = IndexOf(tabs, "Power");
                tabs.Items.Insert(at >= 0 ? at + 1 : Math.Max(0, tabs.Items.Count - 1), item);
            }
            catch (Exception ex) { Log.Error("Installing the limits extras failed: " + ex); }
        }

        static int IndexOf(TabControl tabs, string header)
        {
            for (int i = 0; i < tabs.Items.Count; i++)
            {
                var ti = tabs.Items[i] as TabItem;
                if (ti != null && ti.Header is string && string.Equals((string)ti.Header, header, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        static TabItem FindTab(TabControl tabs, string header)
        {
            int i = IndexOf(tabs, header);
            return i >= 0 ? tabs.Items[i] as TabItem : null;
        }

        static StackPanel FindStack(TabItem ti)
        {
            object c = ti.Content;
            var sv = c as ScrollViewer;
            if (sv == null)
            {
                var dock = c as DockPanel;
                if (dock != null) sv = dock.Children.OfType<ScrollViewer>().FirstOrDefault();
            }
            if (sv != null) return sv.Content as StackPanel;
            return c as StackPanel;
        }
    }

    // General tab: how long after Windows has started the undervolt and the power limits may be applied.
    public class StartupSafetyCard : Border
    {
        static readonly Brush Grey = UiExtras.Br("#A8A8A8");

        readonly MainWindow _w;
        readonly TextBox _box = new TextBox { Width = 54, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(2, 1, 4, 1) };
        readonly TextBlock _status = new TextBlock { Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };

        public StartupSafetyCard(MainWindow w)
        {
            _w = w;
            UiExtras.CardStyle(this, new Thickness(0, 14, 0, 6));
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = "Safety: start delay for undervolt and power limits", FontSize = 15, FontWeight = FontWeights.SemiBold });
            stack.Children.Add(new TextBlock
            {
                Text = "When 'apply undervolt at start' is ticked in the Advanced tab, or power limits are switched on, RogControl waits this many minutes after Windows has started before it applies them. If a setting ever crashes the PC, it then crashes later than the boot, which leaves time to open RogControl and turn it off. 0 applies them at once. After sleep they are applied again straight away.",
                Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8)
            });

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = "Delay in minutes", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            row.Children.Add(_box);
            foreach (int m in new[] { 0, 3, 5, 10, 15, 30 })
            {
                int minutes = m;
                var b = new Button { Content = m == 0 ? "At once" : m + " min", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 3, 10, 3) };
                b.Click += (s, a) => SetMinutes(minutes);
                row.Children.Add(b);
            }
            stack.Children.Add(row);
            stack.Children.Add(_status);
            Child = stack;

            _box.LostFocus += (s, a) => Commit();
            _box.KeyDown += (s, a) =>
            {
                if (a.Key != Key.Enter) return;
                Commit();
                Keyboard.ClearFocus();
            };
            _timer.Tick += (s, a) => { if (IsVisible) Refresh(); };
            _timer.Start();
            Refresh();
        }

        void Commit()
        {
            int m;
            if (int.TryParse(_box.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out m)) SetMinutes(m);
            else Refresh();
        }

        void SetMinutes(int m)
        {
            m = Math.Max(0, Math.Min(240, m));
            var s = _w.Engine.Settings;
            s.UvStartDelayMinutes = m;
            ConfigService.Save(s);
            Log.Info("Start delay for undervolt and power limits set to " + m + " minutes");
            Refresh();
        }

        void Refresh()
        {
            var s = _w.Engine.Settings;
            if (!_box.IsKeyboardFocused) _box.Text = s.UvStartDelayMinutes.ToString(CultureInfo.InvariantCulture);
            double up = Environment.TickCount64 / 60000.0;
            string uv = s.UvApplyOnStart && s.UvAck
                ? (_w.Engine.UvStartStatus.Length > 0 ? _w.Engine.UvStartStatus : "Undervolt at start is on.")
                : "Undervolt at start is off or not acknowledged in the Advanced tab, so nothing waits.";
            _status.Text = "Windows has been running for " + up.ToString("0", CultureInfo.InvariantCulture) + " minutes. " + uv;
        }
    }

    public class PlEntry
    {
        public bool Use { get; set; }
        public int Value { get; set; }
    }

    public class PlFile
    {
        public bool Enabled { get; set; }
        public Dictionary<string, PlEntry> Entries { get; set; } = new Dictionary<string, PlEntry>();
    }

    public static class PowerLimitStore
    {
        public static PlFile Data = new PlFile();

        static string FilePath
        {
            get { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RogControl", "power-limits.json"); }
        }

        public static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                var d = JsonSerializer.Deserialize<PlFile>(File.ReadAllText(FilePath));
                if (d == null) return;
                if (d.Entries == null) d.Entries = new Dictionary<string, PlEntry>();
                Data = d;
            }
            catch (Exception ex) { Log.Warn("Power limit settings could not be read: " + ex.Message); }
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, JsonSerializer.Serialize(Data, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) { Log.Warn("Power limit settings could not be saved: " + ex.Message); }
        }
    }

    public class PlRow
    {
        public string Key, Title, Unit, Hint;
        public uint Id;
        public int Min, Max, Def;

        public PlRow(string key, uint id, string title, string unit, int min, int max, int def, string hint)
        {
            Key = key; Id = id; Title = title; Unit = unit; Min = min; Max = max; Def = def; Hint = hint;
        }
    }

    // Power and temperature limits through the ASUS firmware, with the same endpoints and ranges as G-Helper.
    // Only rows the firmware answers are shown. Nothing is written until a row is ticked and the master box is on.
    public class PowerLimitsView : StackPanel
    {
        static readonly Brush Grey = UiExtras.Br("#A8A8A8");

        static readonly PlRow[] Rows =
        {
            new PlRow("A3", 0x001200A3, "CPU sustained power (SPL / PL1)", "W", 5, 100, 80, "The long-term CPU power limit."),
            new PlRow("A0", 0x001200A0, "CPU slow boost (sPPT / PL2)", "W", 5, 150, 80, "Short boost above the sustained limit."),
            new PlRow("C1", 0x001200C1, "CPU fast boost (fPPT)", "W", 5, 150, 80, "Very short boost peaks."),
            new PlRow("B0", 0x001200B0, "CPU power (2022 models)", "W", 5, 100, 80, "Used by 2022 models instead of the three limits above."),
            new PlRow("B1", 0x001200B1, "Total power (2022 models)", "W", 5, 150, 80, "Total package power on 2022 models."),
            new PlRow("C0", 0x001200C0, "NVIDIA GPU boost (Dynamic Boost)", "W", 5, 25, 25, "Extra power the GPU may borrow."),
            new PlRow("C2", 0x001200C2, "NVIDIA GPU temperature target", "\u00B0C", 75, 87, 87, "Temperature at which the GPU starts to hold back."),
            new PlRow("9E", 0x0012009E, "CPU temperature limit", "\u00B0C", 75, 97, 95, "Temperature at which the CPU starts to hold back.")
        };

        readonly MainWindow _w;
        readonly CheckBox _on = new CheckBox { Content = "Apply the ticked limits (after the start delay, after sleep and every 5 minutes)", Margin = new Thickness(0, 10, 0, 6) };
        readonly TextBlock _status = new TextBlock { Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        DateTime _last = DateTime.MinValue;
        bool _applied;
        int _shown;

        public PowerLimitsView(MainWindow w)
        {
            _w = w;
            Margin = new Thickness(16);
            PowerLimitStore.Load();

            Children.Add(new TextBlock { Text = "Power limits", FontSize = 18, FontWeight = FontWeights.SemiBold });
            Children.Add(new TextBlock
            {
                Text = "Limits for CPU and GPU power and temperature, written to the ASUS firmware the same way G-Helper does. Higher limits mean more heat, more fan noise and more power drawn from the charger; keep within what your cooling and charger can handle. Armoury Crate or a change of firmware mode can put the values back, which is why they are re-applied every 5 minutes. Ranges are G-Helper's defaults; models with an Intel HX CPU may allow more. Nothing is written in dry run or until you tick a row and the box below. Not yet verified on this laptop.",
                Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4)
            });

            _on.IsChecked = PowerLimitStore.Data.Enabled;
            _on.Click += (s, a) =>
            {
                PowerLimitStore.Data.Enabled = _on.IsChecked == true;
                PowerLimitStore.Save();
                _applied = false;
                _status.Text = PowerLimitStore.Data.Enabled ? "Limits will be applied at the next check (within 30 seconds), or press Apply now." : "Limits are off. Values already sent stay in the firmware until a restart or a mode change.";
            };
            Children.Add(_on);

            var acpi = w.Engine.Acpi;
            if (acpi.TryOpen())
            {
                foreach (var r in Rows)
                {
                    if (!acpi.IsSupported(r.Id)) continue;
                    AddRow(r);
                    _shown++;
                }
            }
            if (_shown == 0)
            {
                Children.Add(new TextBlock
                {
                    Text = "The firmware did not answer any of these controls, or the ASUS driver could not be opened. Nothing can be set here on this laptop.",
                    Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0)
                });
            }

            var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            var now = new Button { Content = "Apply now" };
            var read = new Button { Content = "Show what the firmware reports" };
            now.Click += (s, a) =>
            {
                _last = DateTime.Now;
                _applied = true;
                _status.Text = Apply(_w.Engine.Settings.DryRun);
            };
            read.Click += (s, a) => _status.Text = Report();
            bar.Children.Add(now);
            bar.Children.Add(read);
            Children.Add(bar);
            Children.Add(_status);

            _timer.Tick += (s, a) => Tick();
            _timer.Start();
            w.Engine.Resumed += () => Dispatcher.BeginInvoke(new Action(() => _applied = false));
        }

        PlEntry Entry(PlRow r)
        {
            PlEntry e;
            if (!PowerLimitStore.Data.Entries.TryGetValue(r.Key, out e))
            {
                e = new PlEntry { Use = false, Value = r.Def };
                PowerLimitStore.Data.Entries[r.Key] = e;
            }
            e.Value = Math.Max(r.Min, Math.Min(r.Max, e.Value));
            return e;
        }

        void AddRow(PlRow r)
        {
            var e = Entry(r);
            var holder = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });

            var use = new CheckBox { Content = r.Title, IsChecked = e.Use, VerticalAlignment = VerticalAlignment.Center };
            var slider = new Slider { Minimum = r.Min, Maximum = r.Max, Value = e.Value, VerticalAlignment = VerticalAlignment.Center };
            var box = new TextBox { Width = 54, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(2, 1, 4, 1), Text = e.Value.ToString(CultureInfo.InvariantCulture) };
            var unit = new TextBlock { Text = r.Unit, Foreground = Grey, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
            bool loading = false;

            Action<int> set = v =>
            {
                v = Math.Max(r.Min, Math.Min(r.Max, v));
                e.Value = v;
                box.Text = v.ToString(CultureInfo.InvariantCulture);
                PowerLimitStore.Save();
                _applied = false;
            };
            use.Click += (s, a) =>
            {
                e.Use = use.IsChecked == true;
                PowerLimitStore.Save();
                _applied = false;
            };
            slider.ValueChanged += (s, a) =>
            {
                if (loading) return;
                set((int)Math.Round(slider.Value));
            };
            Action commit = () =>
            {
                double d;
                if (!double.TryParse(box.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out d)) { box.Text = e.Value.ToString(CultureInfo.InvariantCulture); return; }
                int v = Math.Max(r.Min, Math.Min(r.Max, (int)Math.Round(d)));
                loading = true;
                slider.Value = v;
                loading = false;
                set(v);
            };
            box.LostFocus += (s, a) => commit();
            box.KeyDown += (s, a) =>
            {
                if (a.Key != Key.Enter) return;
                commit();
                Keyboard.ClearFocus();
            };

            Grid.SetColumn(slider, 1);
            Grid.SetColumn(box, 2);
            Grid.SetColumn(unit, 3);
            row.Children.Add(use);
            row.Children.Add(slider);
            row.Children.Add(box);
            row.Children.Add(unit);
            holder.Children.Add(row);
            holder.Children.Add(new TextBlock { Text = r.Hint + " Range " + r.Min + " to " + r.Max + " " + r.Unit + ".", Foreground = Grey, FontSize = 11, Margin = new Thickness(22, 2, 0, 0) });
            Children.Add(holder);
        }

        string Apply(bool dry)
        {
            var acpi = _w.Engine.Acpi;
            if (!acpi.TryOpen()) return "The ASUS firmware could not be opened.";
            var sb = new StringBuilder();
            int ticked = 0;
            foreach (var r in Rows)
            {
                PlEntry e;
                if (!PowerLimitStore.Data.Entries.TryGetValue(r.Key, out e) || !e.Use) continue;
                if (!acpi.IsSupported(r.Id)) continue;
                ticked++;
                int v = Math.Max(r.Min, Math.Min(r.Max, e.Value));
                if (dry)
                {
                    Log.Info("[DRYRUN] Would set " + r.Title + " to " + v + " " + r.Unit);
                    sb.Append(r.Title + " " + v + " " + r.Unit + ": dry run, not sent. ");
                    continue;
                }
                int res = acpi.DeviceSet(r.Id, v);
                Log.Info(r.Title + " set to " + v + " " + r.Unit + ": firmware answered " + res);
                sb.Append(r.Title + " " + v + " " + r.Unit + ": " + (res == 1 ? "accepted" : "answer " + res) + ". ");
            }
            if (ticked == 0) return "Nothing is ticked.";
            return sb.ToString();
        }

        string Report()
        {
            var acpi = _w.Engine.Acpi;
            if (!acpi.TryOpen()) return "The ASUS firmware could not be opened.";
            var sb = new StringBuilder("Raw firmware answers (meaning not verified): ");
            foreach (var r in Rows)
            {
                if (!acpi.IsSupported(r.Id)) continue;
                sb.Append(r.Key + " = " + acpi.DeviceGet(r.Id) + ";  ");
            }
            return sb.ToString();
        }

        void Tick()
        {
            if (!PowerLimitStore.Data.Enabled || _w.Engine.Settings.DryRun) return;
            double up = Environment.TickCount64 / 60000.0;
            if (up < _w.Engine.Settings.UvStartDelayMinutes) return;
            if (_applied && (DateTime.Now - _last).TotalMinutes < 5) return;
            _applied = true;
            _last = DateTime.Now;
            string r = Apply(false);
            _status.Text = "Applied at " + DateTime.Now.ToString("HH:mm:ss") + ". " + r;
        }
    }
}
