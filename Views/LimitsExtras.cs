using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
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

    // General tab: when the undervolt and the power limits may be applied automatically (start delay and crash guard).
    public class StartupSafetyCard : Border
    {
        static readonly Brush Grey = UiExtras.Br("#A8A8A8");

        readonly MainWindow _w;
        readonly TextBox _box = new TextBox { Width = 54, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(2, 1, 4, 1) };
        readonly CheckBox _guard = new CheckBox { Content = "Crash guard: if the PC went down while undervolt or power limits were active, apply nothing automatically until I confirm", Margin = new Thickness(0, 10, 0, 0) };
        readonly TextBlock _alert = new TextBlock { Foreground = UiExtras.Br("#FF6E6E"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        readonly Button _clear = new Button { Content = "I checked my settings - allow automatic apply again", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        readonly TextBlock _status = new TextBlock { Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };

        public StartupSafetyCard(MainWindow w)
        {
            _w = w;
            UiExtras.CardStyle(this, new Thickness(0, 14, 0, 6));
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = "Safety: when undervolt and power limits are applied", FontSize = 15, FontWeight = FontWeights.SemiBold });
            stack.Children.Add(new TextBlock
            {
                Text = "Start delay: when 'apply automatically' is ticked for the Curve Optimizer (Advanced tab) or the power limits are switched on (Power limits tab), RogControl waits this many minutes after Windows - or RogControl, whichever started later - before it applies them. If a value ever crashes the PC, it then crashes later than the boot, which leaves time to open RogControl and turn it off. 0 applies them at once. After sleep they are applied again straight away. 'Apply now' buttons are never delayed.",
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
            stack.Children.Add(_guard);
            stack.Children.Add(new TextBlock
            {
                Text = "RogControl leaves a marker while values are active and removes it when it closes normally, also when Windows shuts down. A marker left over after a restart means the PC crashed, froze or was switched off with the power button while the values were active.",
                Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(22, 2, 0, 0)
            });
            stack.Children.Add(_alert);
            stack.Children.Add(_clear);
            stack.Children.Add(_status);
            Child = stack;

            _guard.Click += (s, a) =>
            {
                var st = _w.Engine.Settings;
                st.UvCrashGuard = _guard.IsChecked == true;
                ConfigService.Save(st);
                Log.Info("Crash guard " + (st.UvCrashGuard ? "on" : "off"));
                Refresh();
            };
            _clear.Click += (s, a) => { TuningGuard.Clear(); Refresh(); };
            _box.LostFocus += (s, a) => Commit();
            _box.KeyDown += (s, a) =>
            {
                if (a.Key != Key.Enter) return;
                Commit();
                Keyboard.ClearFocus();
            };
            _timer.Tick += (s, a) => { if (IsVisible) Refresh(); };
            _timer.Start();
            SettingsEvents.Replaced += Refresh;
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
            _guard.IsChecked = s.UvCrashGuard;
            bool suspect = TuningGuard.SuspectedCrash;
            _alert.Text = suspect
                ? "The PC went down while undervolt or power limits were active (" + TuningGuard.SuspectedAt.ToString("yyyy-MM-dd HH:mm") + ") and RogControl did not close normally."
                    + (s.UvCrashGuard ? " Nothing is applied automatically until you confirm. Make the Curve Optimizer values less negative or lower the limits first if the crash was not caused by something else." : " The crash guard is off, so the values are applied anyway.")
                : "";
            _alert.Visibility = suspect ? Visibility.Visible : Visibility.Collapsed;
            _clear.Visibility = suspect ? Visibility.Visible : Visibility.Collapsed;
            string uv = s.UvApplyOnStart && s.UvAck
                ? (_w.Engine.UvStartStatus.Length > 0 ? _w.Engine.UvStartStatus : "Undervolt at start is on.")
                : "Undervolt at start is off (Advanced tab).";
            string pl = PowerLimitStore.Data.Enabled ? " Power limits are on." : " Power limits are off.";
            _status.Text = "Counted from start: " + TuningGuard.MinutesSinceStart.ToString("0", CultureInfo.InvariantCulture) + " minutes. " + uv + pl;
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
            try { ConfigService.WriteAtomic(FilePath, JsonSerializer.Serialize(Data, new JsonSerializerOptions { WriteIndented = true })); }
            catch (Exception ex) { Log.Warn("Power limit settings could not be saved: " + ex.Message); }
        }
    }

    public class PlRow
    {
        public string Key, Title, Unit, Hint;
        public uint Id;                 // ASUS firmware endpoint (0 for SMU rows)
        public SmuLimit? Smu;           // AMD SMU limit (null for firmware rows)
        public int Min, Max, Def, Step = 1;

        public PlRow(string key, uint id, string title, string unit, int min, int max, int def, string hint)
        {
            Key = key; Id = id; Title = title; Unit = unit; Min = min; Max = max; Def = def; Hint = hint;
        }

        public PlRow(string key, SmuLimit smu, string title, string unit, int min, int max, int def, string hint)
        {
            Key = key; Smu = smu; Title = title; Unit = unit; Min = min; Max = max; Def = def; Hint = hint;
        }
    }

    // Power and temperature limits.
    // 1) ASUS firmware (ATKACPI), same endpoints and ranges as G-Helper. Only rows the firmware answers are shown.
    // 2) AMD SMU (like Universal x86 Tuning Utility / RyzenAdj): STAPM, fast and slow limit, Tctl, TDC and EDC. Only shown on supported Ryzen CPUs.
    // Nothing is written until a row is ticked and the master box is on; automatic writes follow the start delay and the crash guard.
    public class PowerLimitsView : StackPanel
    {
        static readonly Brush Grey = UiExtras.Br("#A8A8A8");
        const uint GpuBase = 0x00120099;

        static readonly PlRow[] AcpiRows =
        {
            new PlRow("A3", 0x001200A3, "CPU sustained power (SPL / PL1)", "W", 5, 150, 80, "The long-term CPU power limit."),
            new PlRow("A0", 0x001200A0, "CPU slow boost (sPPT / PL2)", "W", 5, 150, 80, "Boost above the sustained limit for a few minutes."),
            new PlRow("C1", 0x001200C1, "CPU fast boost (fPPT)", "W", 5, 150, 80, "Very short boost peaks."),
            new PlRow("B0", 0x001200B0, "CPU power (2022 models)", "W", 5, 100, 80, "Used by 2022 models instead of the three limits above."),
            new PlRow("B1", 0x001200B1, "Total power (2022 models)", "W", 5, 150, 80, "Total package power on 2022 models."),
            new PlRow("9E", 0x0012009E, "CPU temperature limit", "°C", 75, 97, 95, "Temperature at which the CPU starts to hold back."),
            new PlRow("98", 0x00120098, "NVIDIA GPU extra power (TGP above the base)", "W", 0, 75, 75, "Added to the fixed base power of the GPU (see 'Show what the firmware reports')."),
            new PlRow("C0", 0x001200C0, "NVIDIA GPU boost (Dynamic Boost)", "W", 5, 25, 25, "Extra power the GPU may borrow from the CPU budget."),
            new PlRow("C2", 0x001200C2, "NVIDIA GPU temperature target", "°C", 75, 87, 87, "Temperature at which the GPU starts to hold back."),
            new PlRow("9C", 0x0012009C, "GPU to CPU dynamic boost", "W", 0, 10, 10, "Power the CPU may borrow from the GPU (steps of 5 W).") { Step = 5 },
            new PlRow("9F", 0x0012009F, "Cross loading power (CPU + GPU)", "W", 0, 40, 40, "Shared power when CPU and GPU are both busy.")
        };

        static readonly PlRow[] SmuRows =
        {
            new PlRow("SMU_Stapm", SmuLimit.Stapm, "Sustained power (STAPM)", "W", 15, 200, 80, "Average CPU power over a long time window."),
            new PlRow("SMU_Fast", SmuLimit.Fast, "Fast power limit (PPT fast)", "W", 15, 200, 100, "Short boost power."),
            new PlRow("SMU_Slow", SmuLimit.Slow, "Slow power limit (PPT slow)", "W", 15, 200, 90, "Boost power for a few minutes."),
            new PlRow("SMU_Tctl", SmuLimit.Tctl, "CPU temperature limit (Tctl)", "°C", 60, 100, 95, "The CPU reduces clocks to stay below this temperature."),
            new PlRow("SMU_Tdc", SmuLimit.Tdc, "Sustained current (TDC)", "A", 30, 200, 120, "Long-term current limit of the CPU voltage regulator."),
            new PlRow("SMU_Edc", SmuLimit.Edc, "Peak current (EDC)", "A", 30, 250, 160, "Short peak current limit.")
        };

        readonly MainWindow _w;
        readonly CheckBox _on = new CheckBox { Content = "Apply the ticked limits (after the start delay, after sleep and every 5 minutes)", Margin = new Thickness(0, 10, 0, 6) };
        readonly StackPanel _acpiPanel = new StackPanel();
        readonly StackPanel _smuPanel = new StackPanel();
        readonly TextBlock _status = new TextBlock { Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        readonly List<PlRow> _shown = new List<PlRow>();
        readonly List<Action> _rowRefresh = new List<Action>();
        DateTime _last = DateTime.MinValue;
        bool _applied, _busy;

        public PowerLimitsView(MainWindow w)
        {
            _w = w;
            Margin = new Thickness(16);
            PowerLimitStore.Load();

            Children.Add(new TextBlock { Text = "Power limits", FontSize = 18, FontWeight = FontWeights.SemiBold });
            Children.Add(new TextBlock
            {
                Text = "Limits for CPU and GPU power and temperature. Higher limits mean more heat, more fan noise and more power drawn from the charger; keep within what your cooling and charger can handle. Armoury Crate or a change of firmware mode can put the values back, which is why they are re-applied every 5 minutes. Nothing is written in dry run or until you tick a row and the box below. The live power draw is on the Dashboard. Not yet verified on this laptop.",
                Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4)
            });

            _on.IsChecked = PowerLimitStore.Data.Enabled;
            _on.Click += (s, a) =>
            {
                PowerLimitStore.Data.Enabled = _on.IsChecked == true;
                PowerLimitStore.Save();
                _applied = false;
                _status.Text = PowerLimitStore.Data.Enabled ? "Limits will be applied at the next check (within 30 seconds, once the start delay has passed), or press Apply now." : "Limits are off. Values already sent stay until a restart or a mode change.";
            };
            Children.Add(_on);

            Children.Add(Head("ASUS firmware (same as G-Helper)"));
            Children.Add(_acpiPanel);
            var acpi = w.Engine.Acpi;
            if (acpi.TryOpen())
            {
                foreach (var r in AcpiRows)
                {
                    if (!acpi.IsSupported(r.Id)) continue;
                    _acpiPanel.Children.Add(MakeRow(r));
                    _shown.Add(r);
                }
            }
            if (_acpiPanel.Children.Count == 0) _acpiPanel.Children.Add(Note("The firmware did not answer any of these controls, or the ASUS driver could not be opened."));

            Children.Add(Head("AMD processor (SMU, like Universal x86 Tuning Utility) - EXPERIMENTAL"));
            Children.Add(Note("Sent straight to the CPU's System Management Unit, below the ASUS firmware. The firmware or a mode change may override these, and some laptops lock them; the result of each write is shown below. Leave them unticked unless the firmware limits above are not enough."));
            Children.Add(_smuPanel);
            _smuPanel.Children.Add(Note("Checking the CPU..."));
            Task.Run(() => RyzenSmu.Shared).ContinueWith(t => Dispatcher.BeginInvoke(new Action(BuildSmuRows)));

            var bar = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            var now = new Button { Content = "Apply now" };
            var read = new Button { Content = "Show what the firmware reports" };
            now.Click += async (s, a) =>
            {
                _last = DateTime.Now;
                _applied = true;
                bool dry = _w.Engine.Settings.DryRun;
                _status.Text = "Sending...";
                _status.Text = await Task.Run(() => Apply(dry));
            };
            read.Click += (s, a) => _status.Text = Report();
            bar.Children.Add(now);
            bar.Children.Add(read);
            Children.Add(bar);
            Children.Add(_status);

            _timer.Tick += async (s, a) => await Tick();
            _timer.Start();
            SettingsEvents.Replaced += () =>
            {
                _on.IsChecked = PowerLimitStore.Data.Enabled;
                foreach (var f in _rowRefresh) f();
                _applied = false;
            };
            w.Engine.Resumed += () => Dispatcher.BeginInvoke(new Action(() => _applied = false));
        }

        static TextBlock Head(string t) { return new TextBlock { Text = t, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 2) }; }
        static TextBlock Note(string t) { return new TextBlock { Text = t, Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) }; }

        void BuildSmuRows()
        {
            _smuPanel.Children.Clear();
            var smu = RyzenSmu.Shared;
            if (!smu.CanLimits)
            {
                _smuPanel.Children.Add(Note("Not available: " + (smu.Error.Length > 0 ? smu.Error : "this processor's SMU limits are not supported.")));
                return;
            }
            _smuPanel.Children.Add(Note("Found: " + smu.Describe() + "."));
            foreach (var r in SmuRows)
            {
                if (!smu.Supports(r.Smu.Value)) continue;
                _smuPanel.Children.Add(MakeRow(r));
                lock (_shown) _shown.Add(r);
            }
        }

        static PlEntry Entry(PlRow r)
        {
            PlEntry e;
            if (!PowerLimitStore.Data.Entries.TryGetValue(r.Key, out e))
            {
                e = new PlEntry { Use = false, Value = r.Def };
                PowerLimitStore.Data.Entries[r.Key] = e;
            }
            e.Value = Snap(r, e.Value);
            return e;
        }

        static int Snap(PlRow r, int v)
        {
            v = Math.Max(r.Min, Math.Min(r.Max, v));
            if (r.Step > 1) v = r.Min + (int)Math.Round((v - r.Min) / (double)r.Step) * r.Step;
            return Math.Max(r.Min, Math.Min(r.Max, v));
        }

        StackPanel MakeRow(PlRow r)
        {
            var e = Entry(r);
            var holder = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });

            var use = new CheckBox { Content = r.Title, IsChecked = e.Use, VerticalAlignment = VerticalAlignment.Center };
            var slider = new Slider { Minimum = r.Min, Maximum = r.Max, Value = e.Value, VerticalAlignment = VerticalAlignment.Center, TickFrequency = r.Step, IsSnapToTickEnabled = r.Step > 1 };
            var box = new TextBox { Width = 54, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(2, 1, 4, 1), Text = e.Value.ToString(CultureInfo.InvariantCulture) };
            var unit = new TextBlock { Text = r.Unit, Foreground = Grey, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
            bool loading = false;

            Action<int> set = v =>
            {
                v = Snap(r, v);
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
                int v = Snap(r, (int)Math.Round(d));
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

            _rowRefresh.Add(() =>
            {
                loading = true;
                use.IsChecked = e.Use;
                slider.Value = e.Value;
                box.Text = e.Value.ToString(CultureInfo.InvariantCulture);
                loading = false;
            });
            Grid.SetColumn(slider, 1);
            Grid.SetColumn(box, 2);
            Grid.SetColumn(unit, 3);
            row.Children.Add(use);
            row.Children.Add(slider);
            row.Children.Add(box);
            row.Children.Add(unit);
            holder.Children.Add(row);
            holder.Children.Add(new TextBlock { Text = r.Hint + " Range " + r.Min + " to " + r.Max + " " + r.Unit + ".", Foreground = Grey, FontSize = 11, Margin = new Thickness(22, 2, 0, 0) });
            return holder;
        }

        // Runs off the UI thread. Reads only the stored entries and the list of rows shown.
        string Apply(bool dry)
        {
            List<PlRow> rows;
            lock (_shown) rows = _shown.ToList();
            var acpi = _w.Engine.Acpi;
            var sb = new StringBuilder();
            int ticked = 0;
            bool sent = false;
            foreach (var r in rows)
            {
                PlEntry e;
                if (!PowerLimitStore.Data.Entries.TryGetValue(r.Key, out e) || !e.Use) continue;
                ticked++;
                int v = Snap(r, e.Value);
                if (dry)
                {
                    Log.Info("[DRYRUN] Would set " + r.Title + " to " + v + " " + r.Unit);
                    sb.Append(r.Title + " " + v + " " + r.Unit + ": dry run, not sent. ");
                    continue;
                }
                string answer;
                if (r.Smu.HasValue)
                {
                    var res = RyzenSmu.Shared.SetLimit(r.Smu.Value, v);
                    answer = RyzenSmu.Text(res);
                    sent |= res == SmuResult.Ok;
                }
                else
                {
                    if (!acpi.TryOpen()) { answer = "ASUS firmware not available"; }
                    else
                    {
                        int res = acpi.DeviceSet(r.Id, v);
                        answer = res == 1 ? "accepted" : "answer " + res;
                        sent |= res == 1;
                    }
                }
                Log.Info(r.Title + " set to " + v + " " + r.Unit + ": " + answer);
                sb.Append(r.Title + " " + v + " " + r.Unit + ": " + answer + ". ");
            }
            if (ticked == 0) return "Nothing is ticked.";
            if (sent) TuningGuard.Arm();
            return sb.ToString();
        }

        string Report()
        {
            var acpi = _w.Engine.Acpi;
            if (!acpi.TryOpen()) return "The ASUS firmware could not be opened.";
            var sb = new StringBuilder("Raw firmware answers (meaning not verified): ");
            foreach (var r in AcpiRows)
            {
                if (!acpi.IsSupported(r.Id)) continue;
                sb.Append(r.Key + " = " + acpi.DeviceGet(r.Id) + ";  ");
            }
            int baseW = acpi.DeviceGet(GpuBase);
            if (baseW > 0) sb.Append("GPU base power = " + baseW + " W;  ");
            var e = _w.Engine;
            if (!double.IsNaN(e.GpuLimitW)) sb.Append("NVIDIA driver power limit now " + e.GpuLimitW.ToString("0", CultureInfo.InvariantCulture) + " W. ");
            return sb.ToString();
        }

        async Task Tick()
        {
            var s = _w.Engine.Settings;
            if (_busy || !PowerLimitStore.Data.Enabled || s.DryRun) return;
            if (!TuningGuard.AutoAllowed(s.UvCrashGuard, s.UvStartDelayMinutes)) return;
            if (_applied && (DateTime.Now - _last).TotalMinutes < 5) return;
            _busy = true;
            try
            {
                _applied = true;
                _last = DateTime.Now;
                string r = await Task.Run(() => Apply(false));
                _status.Text = "Applied at " + DateTime.Now.ToString("HH:mm:ss") + ". " + r;
            }
            finally { _busy = false; }
        }
    }
}
