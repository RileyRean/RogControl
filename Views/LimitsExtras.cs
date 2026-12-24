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
    // Tuning, Undervolt: when the undervolt and the power limits may be applied automatically (start delay and crash guard).
    public class StartupSafetyCard : Border
    {
        readonly MainWindow _w;
        readonly TextBox _box = Ui.Number();
        readonly CheckBox _guard = Ui.Check("Crash guard: if the PC went down while undervolt or power limits were active, do not apply them automatically until I answer");
        readonly TextBlock _alert = new TextBlock { Foreground = Ui.Bad, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        // The answers to a suspected crash. Both let the values apply again; without an answer they stay off.
        readonly Button _other = new Button { Content = "It was something else, apply again", Margin = new Thickness(0) };
        readonly Button _changed = new Button { Content = "I changed the values, apply again", Margin = new Thickness(8, 0, 0, 0) };
        readonly StackPanel _answers = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        // A crash that was let pass, and processor errors without a crash.
        readonly TextBlock _pass = new TextBlock { Foreground = Ui.Warn, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        readonly Button _passOk = new Button { Content = "OK, hide this", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        readonly TextBlock _whea = new TextBlock { Foreground = Ui.Warn, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        readonly TextBlock _history = Ui.Note("");
        readonly TextBlock _status = Ui.Status();
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };

        public StartupSafetyCard(MainWindow w)
        {
            _w = w;
            // Same look as Ui.Card (this card is a Border itself so a section can hold it directly).
            GeneralExtras.Style(this);

            var row = Ui.Row("Start delay", _box, new TextBlock { Text = "min", Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            foreach (int m in new[] { 0, 3, 5, 10, 15, 30 })
            {
                int minutes = m;
                var b = new Button { Content = m == 0 ? "At once" : m + " min", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(10, 3, 10, 3) };
                b.Click += (s, a) => SetMinutes(minutes);
                row.Children.Add(b);
            }

            _answers.Children.Add(_other);
            _answers.Children.Add(_changed);

            Child = Ui.Stack(
                Ui.Title("Start-up safety for undervolt and power limits"),
                Ui.Note("Automatic undervolt and power-limit writes wait this long after Windows or RogControl started, so a value that crashes the PC crashes after the boot and leaves time to turn it off. The buttons that send at once are never delayed."),
                row,
                _guard,
                _alert,
                _answers,
                _pass,
                _passOk,
                _whea,
                Ui.Advanced(Ui.Stack(
                    Ui.Note("Start delay: when 'apply automatically' is ticked for the Curve Optimizer (above) or the power limits are switched on (Power limits), RogControl waits this many minutes after Windows - or RogControl, whichever started later - before it applies them. 0 applies them at once. After sleep they are applied again straight away."),
                    Ui.Note("Crash guard: RogControl leaves a marker while values it sent are active. The CPU keeps undervolt values and power limits until Windows restarts, also after RogControl closed, so the marker stays until they are set back or the PC restarts. After a restart RogControl reads in the Windows log whether the PC had shut down normally and, if not, what Windows recorded."),
                    Ui.Note("After a graphics driver blue screen the values are applied again once, with a notice. After any other crash, a second one within 7 days, or a crash during the Curve Optimizer test they wait for your answer. A freeze or a sudden restart leaves no reason in the log, and a too low undervolt often looks like that."),
                    _history),
                    "How the start delay and crash guard work"),
                _status);

            _guard.Click += (s, a) =>
            {
                var st = _w.Engine.Settings;
                st.UvCrashGuard = _guard.IsChecked == true;
                ConfigService.Save(st);
                Log.Info("Crash guard " + (st.UvCrashGuard ? "on" : "off"));
                Refresh();
            };
            _other.Click += (s, a) => { TuningGuard.Clear("other"); Refresh(); };
            _changed.Click += (s, a) => { TuningGuard.Clear("changed"); Refresh(); };
            _passOk.Click += (s, a) => { TuningGuard.ClosePassNotice(); Refresh(); };
            _box.LostFocus += (s, a) => Commit();
            _box.KeyDown += (s, a) =>
            {
                if (a.Key != Key.Enter) return;
                Commit();
                Keyboard.ClearFocus();
            };
            _timer.Tick += (s, a) => { if (Shell.OnScreen(this)) Refresh(); };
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
            var crash = TuningGuard.Suspect;
            _alert.Text = crash == null ? "" : CrashText.Suspect(crash) + " " + Loc.T(s.UvCrashGuard
                ? "They are not applied automatically until you answer. If you are not sure, make the undervolt less negative first."
                : "The crash guard is off, so the values are applied anyway.");
            _alert.Visibility = _answers.Visibility = crash != null ? Visibility.Visible : Visibility.Collapsed;
            var pass = crash == null ? TuningGuard.PassNotice : null;
            _pass.Text = pass == null ? "" : CrashText.Pass(pass);
            _pass.Visibility = _passOk.Visibility = pass != null ? Visibility.Visible : Visibility.Collapsed;
            _whea.Text = WheaWatch.Warning ? CrashText.Whea : "";
            _whea.Visibility = WheaWatch.Warning ? Visibility.Visible : Visibility.Collapsed;
            _history.Text = CrashText.History(TuningGuard.History);
            string uv = s.UvApplyOnStart && s.UvAck
                ? (_w.Engine.UvStartStatus.Length > 0 ? _w.Engine.UvStartStatus : "Undervolt at start is on.")
                : "Undervolt at start is off.";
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
        // Show (and send) the SMU limits even though the firmware has its own CPU limits (A0). Off by default, as in G-Helper.
        public bool ShowSmu { get; set; }
        public Dictionary<string, PlEntry> Entries { get; set; } = new Dictionary<string, PlEntry>();
    }

    public static class PowerLimitStore
    {
        // The limits in use (saved in power-limits.json).
        public static PlFile Data = new PlFile();
        // What the rows show: changes wait here until Apply in the bar at the bottom copies them into Data.
        public static PlFile Draft = new PlFile();

        public static void ResetDraft() { Copy(Data, Draft); }

        // Copies the limits of one file into another; entries only the target has are switched off.
        public static void Copy(PlFile from, PlFile to)
        {
            to.Enabled = from.Enabled;
            to.ShowSmu = from.ShowSmu;
            foreach (var kv in to.Entries) if (kv.Value != null && !from.Entries.ContainsKey(kv.Key)) kv.Value.Use = false;
            foreach (var kv in from.Entries)
            {
                if (kv.Value == null) continue;
                PlEntry e;
                if (!to.Entries.TryGetValue(kv.Key, out e) || e == null) to.Entries[kv.Key] = e = new PlEntry();
                e.Use = kv.Value.Use;
                e.Value = kv.Value.Value;
            }
        }

        static string FilePath
        {
            get { return System.IO.Path.Combine(Log.Dir, "power-limits.json"); }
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
    // Nothing is written until a row and the main switch are on; automatic writes follow the start delay and the crash guard.
    public class PowerLimitsView : StackPanel, IPendingSource
    {
        const uint GpuBase = 0x00120099;

        static readonly PlRow[] AcpiRows =
        {
            // Ranges are G-Helper's (AsusACPI.cs MinTotal/MaxTotal 5..150, MaxCPU 100, CPU temp 75..97, GPU boost 5..25, GPU temp 75..87,
            // GPU to CPU 0..10 in 5 W steps, cross loading 0..40). G-Helper raises some of them for 'G614' models because it takes them for
            // Intel HX laptops (175 W, 103 C, 125 W); RogControl keeps the general values for this AMD laptop.
            new PlRow("A3", 0x001200A3, "CPU sustained power (SPL / PL1)", "W", 5, 150, 80, "The long-term CPU power limit. Keep it at or below the slow boost."),
            new PlRow("A0", 0x001200A0, "CPU slow boost (sPPT / PL2)", "W", 5, 150, 80, "Boost above the sustained limit for a few minutes. Keep it between the sustained limit and the fast boost."),
            new PlRow("C1", 0x001200C1, "CPU fast boost (fPPT)", "W", 5, 150, 80, "Very short boost peaks. Keep it at or above the slow boost."),
            // Only on laptops without an NVIDIA GPU (G-Helper writes it only for 'all AMD' models).
            new PlRow("B0", 0x001200B0, "CPU power (all-AMD models)", "W", 5, 100, 80, "Used by laptops without an NVIDIA GPU instead of the fast boost."),
            new PlRow("9E", 0x0012009E, "CPU temperature limit", "°C", 75, 97, 95, "Temperature at which the CPU starts to hold back."),
            // The real maximum is worked out at start like G-Helper does: the NVIDIA maximum power limit minus the base and minus 25 W of Dynamic Boost.
            new PlRow("98", 0x00120098, "NVIDIA GPU extra power (TGP above the base)", "W", 0, 75, 75, "Added to the fixed base power of the GPU (see 'Show what the firmware reports')."),
            new PlRow("C0", 0x001200C0, "NVIDIA GPU boost (Dynamic Boost)", "W", 5, 25, 25, "Extra power the GPU may borrow from the CPU budget."),
            new PlRow("C2", 0x001200C2, "NVIDIA GPU temperature target", "°C", 75, 87, 87, "Temperature at which the GPU starts to hold back."),
            new PlRow("9C", 0x0012009C, "GPU to CPU dynamic boost", "W", 0, 10, 10, "Power the CPU may borrow from the GPU (steps of 5 W).") { Step = 5 },
            new PlRow("9F", 0x0012009F, "Cross loading power (CPU + GPU)", "W", 0, 40, 40, "Shared power when CPU and GPU are both busy.")
        };

        // NVIDIA clocks (Services/NvidiaClocks.cs). MHz, never a voltage. The upper ends depend on the GPU (NvClockRules).
        static PlRow[] NvRows(string gpu)
        {
            return new[]
            {
                new PlRow("NV_Limit", 0u, "NVIDIA core clock limit", "MHz", NvClockRules.LimitMin, NvClockRules.LimitMax, NvClockRules.LimitMax, "The GPU never clocks higher than this. Off means no limit.") { Step = 5 },
                new PlRow("NV_Core", 0u, ExtraRules.CoreOffsetName, "MHz", NvClockRules.CoreMin, NvClockRules.CoreMax(gpu), 0, "Added to the core clock at every voltage step; the voltage itself is not changed. Not used while the GPU undervolt curve is on.") { Step = 5 },
                new PlRow("NV_Mem", 0u, ExtraRules.MemoryOffsetName, "MHz", NvClockRules.MemoryMin, NvClockRules.MemoryMax(gpu), 0, "Added to the memory clock.") { Step = 5 }
            };
        }

        static bool IsNv(PlRow r) { return r.Key.StartsWith("NV_", StringComparison.Ordinal); }

        static readonly PlRow[] SmuRows =
        {
            // Upper ends are Universal x86 Tuning Utility's highest preset for Dragon Range and Fire Range ('Extreme': STAPM and slow 125 W,
            // fast 145 W, Tctl 95 C, VRM current 240 A). Defaults are what the CPU reports now (PM table), otherwise UXTU's 'Performance' preset.
            new PlRow("SMU_Stapm", SmuLimit.Stapm, "Sustained power (STAPM)", "W", 15, 125, 100, "Average CPU power over a long time window. Keep it at or below the slow limit."),
            new PlRow("SMU_Slow", SmuLimit.Slow, "Slow power limit (PPT slow)", "W", 15, 125, 100, "Boost power for a few minutes. Keep it between STAPM and the fast limit."),
            new PlRow("SMU_Fast", SmuLimit.Fast, "Fast power limit (PPT fast)", "W", 15, 145, 120, "Short boost power. Keep it at or above the slow limit."),
            new PlRow("SMU_Tctl", SmuLimit.Tctl, "CPU temperature limit (Tctl)", "°C", 60, 95, 95, "The CPU reduces clocks to stay below this temperature."),
            new PlRow("SMU_Tdc", SmuLimit.Tdc, "Sustained current (TDC)", "A", 150, 240, 240, "Long-term current limit of the CPU voltage regulator. A low value throttles the CPU."),
            new PlRow("SMU_Edc", SmuLimit.Edc, "Peak current (EDC)", "A", 150, 240, 240, "Short peak current limit. A low value throttles the CPU.")
        };

        readonly MainWindow _w;
        readonly CheckBox _on = Ui.Check("Use these limits (sent after the start delay, after sleep and every 5 minutes)");
        readonly StackPanel _acpiPanel = new StackPanel();
        readonly StackPanel _gpuPanel = new StackPanel();
        readonly StackPanel _smuPanel = new StackPanel();
        readonly TextBlock _status = Ui.Status();
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        readonly List<PlRow> _shown = new List<PlRow>();
        readonly List<Action> _rowRefresh = new List<Action>();
        readonly Dictionary<string, Slider> _sliders = new Dictionary<string, Slider>();
        readonly Dictionary<string, TextBlock> _hints = new Dictionary<string, TextBlock>();
        readonly StackPanel _smuRows = new StackPanel();
        readonly CheckBox _showSmu = Ui.Check("Show and send the SMU limits anyway");
        bool _firmwareCpuLimits;
        RyzenSmu.PmLimits _pm;
        DateTime _last = DateTime.MinValue;
        bool _applied, _busy;
        // The NVIDIA clocks last sent ("" = none). They are sent once and not every 5 minutes, because each write wakes a sleeping GPU:
        // again after sleep, after Eco and when they change.
        string _nvSent = "";
        // The last send did not work; tried again after 5 minutes.
        volatile bool _nvFailed;
        // Which of them are in the driver now, so switching one off can set it back.
        readonly HashSet<string> _nvActive = new HashSet<string>();
        DateTime _nvResetFailed = DateTime.MinValue;
        readonly CheckBox _clockAck = Ui.Check("I understand that raised clock offsets can crash games, the graphics driver or this PC");

        public PowerLimitsView(MainWindow w)
        {
            _w = w;
            PowerLimitStore.Load();
            PowerLimitStore.ResetDraft();

            _on.IsChecked = PowerLimitStore.Draft.Enabled;
            _on.Click += (s, a) => PowerLimitStore.Draft.Enabled = _on.IsChecked == true;
            PendingBar.Register(this);

            // RogControl was restarted within the same Windows start: the driver still has the clocks sent before.
            if (TuningGuard.LimitsActive) NvInUse();
            _clockAck.IsChecked = w.Engine.Settings.GpuClockAck;
            _clockAck.Click += (s, a) =>
            {
                var st = _w.Engine.Settings;
                st.GpuClockAck = _clockAck.IsChecked == true;
                ConfigService.Save(st);
                Log.Info("NVIDIA clock offsets: risk box " + (st.GpuClockAck ? "ticked" : "cleared, raised offsets go back to 0"));
                var _ = Tick();
            };
            GpuDriverWatch.Restarted += DriverRestarted;

            var acpi = w.Engine.Acpi;
            if (acpi.TryOpen())
            {
                var lim = AsusModelLimits.For(PcInfo.Model);
                _gpuBoostMax = lim.GpuBoost;
                bool hasGpuBoost = acpi.IsSupported(0x001200C0);
                foreach (var proto in AcpiRows)
                {
                    if (!acpi.IsSupported(proto.Id)) continue;
                    if (proto.Key == "B0" && hasGpuBoost) continue;
                    var r = Fit(Copy(proto), lim);
                    (r.Title.StartsWith("NVIDIA", StringComparison.Ordinal) ? _gpuPanel : _acpiPanel).Children.Add(MakeRow(r));
                    _shown.Add(r);
                }
                _firmwareCpuLimits = acpi.IsSupported(0x001200A0);
            }
            if (_acpiPanel.Children.Count == 0) _acpiPanel.Children.Add(Ui.Note("The firmware did not answer any of these controls, or the ASUS driver could not be opened."));

            if (GpuAdapters.Now.Nvidia == Support.Yes)
                foreach (var r in NvRows(NvidiaClocks.Name)) { _gpuPanel.Children.Add(MakeRow(r)); _shown.Add(r); }
            var gpuTitle = Ui.Section(NvidiaClocks.Name.Length > 0 ? NvidiaClocks.Name : "NVIDIA GPU");
            var gpuNote = Ui.Note("Raise the clock offsets in small steps and test each one in a game: too much crashes the graphics driver or the PC. The clocks are sent once, not every 5 minutes, and Eco or a restart clears them.");
            gpuTitle.Visibility = gpuNote.Visibility = _gpuPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _clockAck.Visibility = GpuAdapters.Now.Nvidia == Support.Yes ? Visibility.Visible : Visibility.Collapsed;

            _smuPanel.Children.Add(Ui.Note("Checking the CPU..."));
            Task.Run(() =>
            {
                var smu = RyzenSmu.Shared;
                if (smu.CanLimits) { var first = smu.Ceiling; }
                var pm = smu.CanLimits ? smu.ReadPmLimits() : null;
                int gpuMax = GpuMaxPowerW();
                int baseW = _w.Engine.Acpi.IsOpen ? _w.Engine.Acpi.DeviceGet(GpuBase) : -1;
                Dispatcher.BeginInvoke(new Action(() => { _pm = pm; FitGpuRow(gpuMax, baseW); BuildSmuRows(); }));
            });

            var now = new Button { Content = "Send now", ToolTip = "Sends the limits in use at once, without waiting for the start delay" };
            var read = new Button { Content = "Show what the firmware reports" };
            now.Click += async (s, a) =>
            {
                // One apply at a time: the 30 s timer may be sending right now.
                if (_busy) { _status.Text = "Already sending, try again in a moment."; return; }
                if (Changes().Count > 0) { _status.Text = "Press Apply at the bottom first; this button sends the limits in use."; return; }
                _busy = true;
                try
                {
                    _last = DateTime.Now;
                    _applied = true;
                    bool dry = _w.Engine.Settings.DryRun;
                    var snap = Snapshot();
                    _status.Text = "Sending...";
                    _nvSent = NvKey(snap);
                    _status.Text = await Task.Run(() => Send(dry, snap, true));
                }
                finally { _busy = false; }
            };
            read.Click += (s, a) => _status.Text = Report();

            Children.Add(Ui.Card(Ui.Stack(
                Ui.Title("Power limits", now),
                Ui.Note("CPU and GPU power and temperature limits. Nothing is written in dry run, or until a limit and the switch below are on."),
                new TextBlock
                {
                    Text = "Higher limits mean more heat, more fan noise and more power drawn from the charger; keep within what your cooling and charger can handle. Not yet verified on this laptop.",
                    Foreground = Ui.Warn, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4)
                },
                _on,
                Ui.Section("ASUS firmware (same as G-Helper)"),
                _acpiPanel,
                gpuTitle,
                gpuNote,
                _clockAck,
                _gpuPanel,
                Ui.Advanced(Ui.Stack(
                    Ui.Note("Sent straight to the CPU's System Management Unit, below the ASUS firmware. G-Helper only uses these when the firmware has no CPU limits of its own; on this laptop the firmware limits above are the normal way, and both at once can fight each other. The ranges stop at Universal x86 Tuning Utility's highest preset for this CPU family."),
                    _smuPanel),
                    "AMD processor limits (SMU, like Universal x86 Tuning Utility, experimental)", SmuActive),
                Ui.Advanced(Ui.Note("Armoury Crate or a change of firmware mode can put the values back, which is why they are re-applied every 5 minutes while the switch above is on. The live CPU and GPU power draw is on Home. 'Show what the firmware reports' lists the raw firmware values and the NVIDIA driver's power limit."),
                    "About these limits"),
                Ui.Buttons(read),
                _status)));

            _timer.Tick += async (s, a) => await Tick();
            _timer.Start();
            SettingsEvents.Replaced += () =>
            {
                PowerLimitStore.ResetDraft();
                ShowDraft();
                _applied = false;
                var _ = Tick();
            };
            // The undervolt curve is gone from the driver, so the core offset has to be sent again.
            w.Engine.GpuCurve.Released += () => Dispatcher.BeginInvoke(new Action(() => _nvSent = ""));
            w.Engine.Resumed += () => Dispatcher.BeginInvoke(new Action(() => { _applied = false; _nvSent = ""; }));
        }

        // ---------- the bar at the bottom ----------

        void ShowDraft()
        {
            _on.IsChecked = PowerLimitStore.Draft.Enabled;
            _showSmu.IsChecked = PowerLimitStore.Draft.ShowSmu;
            _smuRows.Visibility = SmuShown ? Visibility.Visible : Visibility.Collapsed;
            foreach (var f in _rowRefresh) f();
        }

        public List<PendingChange> Changes()
        {
            var list = new List<PendingChange>();
            PlFile d = PowerLimitStore.Draft, u = PowerLimitStore.Data;
            if (d.Enabled != u.Enabled) list.Add(new PendingChange { Name = "Power limits", Old = u.Enabled ? "On" : "Off", New = d.Enabled ? "On" : "Off" });
            if (d.ShowSmu != u.ShowSmu) list.Add(new PendingChange { Name = "SMU limits", Old = u.ShowSmu ? "On" : "Off", New = d.ShowSmu ? "On" : "Off" });
            List<PlRow> rows;
            lock (_shown) rows = _shown.ToList();
            foreach (var r in rows)
            {
                PlEntry n, o;
                if (!d.Entries.TryGetValue(r.Key, out n) || n == null) continue;
                u.Entries.TryGetValue(r.Key, out o);
                bool was = o != null && o.Use;
                int before = o == null ? r.Def : Snap(r, o.Value);
                // The value of a limit that is off changes nothing, but it is kept once something is applied.
                if (n.Use == was && (n.Value == before || !n.Use)) continue;
                list.Add(new PendingChange { Name = r.Title, Old = was ? before + " " + r.Unit : "Off", New = n.Use ? n.Value + " " + r.Unit : "Off" });
            }
            return list;
        }

        public string Problem()
        {
            List<PlRow> rows;
            lock (_shown) rows = _shown.ToList();
            if (!SmuShown) rows = rows.Where(r => !r.Smu.HasValue).ToList();
            string order = CheckOrder(rows, PowerLimitStore.Draft.Entries);
            if (order != null) return Loc.T("Power limits must rise from sustained to slow to fast.");
            // Only for an offset changed now: one from a profile is held back too, but does not block other changes.
            foreach (var x in PowerLimitStore.Draft.Entries.Where(x => Held(x.Key, x.Value)))
            {
                PlEntry o;
                if (PowerLimitStore.Data.Entries.TryGetValue(x.Key, out o) && o != null && o.Use && o.Value == x.Value.Value) continue;
                return HeldText;
            }
            return null;
        }

        // A raised offset without the box about the risk or without the crash guard is not sent.
        bool Held(string key, PlEntry e)
        {
            var s = _w.Engine.Settings;
            return e != null && e.Use && ExtraRules.ClockHeld(key, e.Value, s.GpuClockAck, s.UvCrashGuard);
        }

        string HeldText
        {
            get
            {
                return Loc.T(_w.Engine.Settings.GpuClockAck ? "Raised NVIDIA clock offsets need the crash guard: turn it on in Tuning, Undervolt, Start-up safety."
                    : "Raised NVIDIA clock offsets need the box about the risk: tick it in Tuning, Power limits.");
            }
        }

        // The ticked clocks are in the driver, or may be.
        void NvInUse()
        {
            if (!PowerLimitStore.Data.Enabled) return;
            foreach (var x in PowerLimitStore.Data.Entries.Where(x => x.Value != null && x.Value.Use && x.Key.StartsWith("NV_", StringComparison.Ordinal))) _nvActive.Add(x.Key);
        }

        // UI thread. Windows restarted the graphics driver while a raised offset was active: it is switched off here, and the next
        // tick sets it back to 0.
        void DriverRestarted()
        {
            bool any = false;
            foreach (var file in new[] { PowerLimitStore.Data, PowerLimitStore.Draft })
                foreach (var x in file.Entries.Where(x => (x.Key == "NV_Core" || x.Key == "NV_Mem") && x.Value != null && x.Value.Use && x.Value.Value > 0)) { x.Value.Use = false; any |= file == PowerLimitStore.Data; }
            if (!any) return;
            PowerLimitStore.Save();
            ShowDraft();
            _status.Text = Loc.T("The raised NVIDIA clock offsets were switched off, because Windows restarted the graphics driver while they were active. Use lower ones.");
            var _ = Tick();
        }

        // The limits go to the laptop at the next check: at once, unless the start delay or the crash guard still holds them back.
        public void Apply()
        {
            // Clocks an earlier run of RogControl may have sent: switched off now, they are set back too.
            if (!_busy && !_w.Engine.Settings.DryRun) NvInUse();
            PowerLimitStore.Copy(PowerLimitStore.Draft, PowerLimitStore.Data);
            PowerLimitStore.Save();
            _applied = false;
            _status.Text = !PowerLimitStore.Data.Enabled ? "Limits are off. Values already sent stay until a restart or a mode change."
                : _w.Engine.Settings.DryRun ? "Saved. Dry run is on, so nothing was sent."
                : "Saved. The limits are sent as soon as the start delay and the crash guard allow it.";
            var _ = Tick();
        }

        public void Discard()
        {
            PowerLimitStore.ResetDraft();
            ShowDraft();
        }

        int _gpuBoostMax = 25;

        // The ranges of this model where G-Helper knows lower ones.
        static PlRow Fit(PlRow r, AsusModelLimits.Limits lim)
        {
            int max = r.Key == "A3" || r.Key == "A0" || r.Key == "C1" ? lim.Total : r.Key == "9F" ? lim.CrossLoad : r.Key == "C0" ? lim.GpuBoost : r.Max;
            r.Max = Math.Min(r.Max, max);
            r.Def = Math.Min(r.Def, r.Max);
            return r;
        }

        static PlRow Copy(PlRow p)
        {
            var r = p.Smu.HasValue ? new PlRow(p.Key, p.Smu.Value, p.Title, p.Unit, p.Min, p.Max, p.Def, p.Hint) : new PlRow(p.Key, p.Id, p.Title, p.Unit, p.Min, p.Max, p.Def, p.Hint);
            r.Step = p.Step;
            return r;
        }

        // The NVIDIA driver's highest allowed power limit in watts (nvidia-smi power.max_limit, as G-Helper reads it), or -1.
        static int GpuMaxPowerW()
        {
            if (GpuAdapters.Now.Nvidia == Support.No) return -1;
            try
            {
                string o;
                if (Proc.Run("nvidia-smi", "--query-gpu=power.max_limit --format=csv,noheader,nounits", out o, 5000) != 0) return -1;
                double v;
                if (double.TryParse(o.Split('\n')[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= 50 && v <= 250) return (int)v;
            }
            catch { }
            return -1;
        }

        // G-Helper (Fans.cs InitGPUPower): extra TGP range = NVIDIA maximum - base TGP - the 25 W of Dynamic Boost.
        void FitGpuRow(int gpuMax, int baseW)
        {
            PlRow r;
            lock (_shown) r = _shown.FirstOrDefault(x => x.Key == "98");
            if (r == null || gpuMax <= 0 || baseW <= 0) return;
            int max = Math.Max(0, gpuMax - baseW - _gpuBoostMax);
            r.Max = max;
            r.Def = Math.Min(r.Def, max);
            Slider sl;
            if (_sliders.TryGetValue("98", out sl)) sl.Maximum = Math.Max(sl.Minimum, max);
            TextBlock hint;
            if (_hints.TryGetValue("98", out hint))
                hint.Text = "Added to the fixed base power of " + baseW + " W. The NVIDIA driver allows at most " + gpuMax + " W, of which " + _gpuBoostMax + " W are Dynamic Boost, so 0 to " + max + " W here.";
            PlEntry e;
            if (PowerLimitStore.Draft.Entries.TryGetValue("98", out e) && e.Value > max) e.Value = max;
            if (PowerLimitStore.Data.Entries.TryGetValue("98", out e) && e.Value > max) { e.Value = max; PowerLimitStore.Save(); }
            foreach (var f in _rowRefresh) f();
        }

        // Shown follows the switch as it stands in the window, active the one in use.
        bool SmuShown { get { return !_firmwareCpuLimits || PowerLimitStore.Draft.ShowSmu; } }
        bool SmuActive { get { return !_firmwareCpuLimits || PowerLimitStore.Data.ShowSmu; } }

        void BuildSmuRows()
        {
            _smuPanel.Children.Clear();
            var smu = RyzenSmu.Shared;
            if (!smu.CanLimits)
            {
                _smuPanel.Children.Add(Ui.Note("Not available: " + (smu.Error.Length > 0 ? smu.Error : "this processor's SMU limits are not supported.")));
                return;
            }
            _smuPanel.Children.Add(Ui.Note("Found: " + smu.Describe() + "."));
            _smuPanel.Children.Add(Ui.Note(_pm != null
                ? "The CPU works with these limits now (read from its PM table, version 0x" + _pm.Version.ToString("X6") + "): STAPM " + _pm.Stapm.ToString("0") + " W, slow " + _pm.Slow.ToString("0") + " W, fast " + _pm.Fast.ToString("0") + " W, Tctl " + _pm.Tctl.ToString("0") + " \u00B0C."
                : "The CPU's current limits could not be read from its PM table."));
            foreach (var proto in SmuRows)
            {
                if (!smu.Supports(proto.Smu.Value)) continue;
                var r = Copy(proto);
                r.Max = Math.Min(r.Max, smu.Ceiling.Of(r.Smu.Value));
                r.Def = Math.Min(r.Def, r.Max);
                if (_pm != null && !PowerLimitStore.Data.Entries.ContainsKey(r.Key))
                {
                    double now = r.Smu == SmuLimit.Stapm ? _pm.Stapm : r.Smu == SmuLimit.Slow ? _pm.Slow : r.Smu == SmuLimit.Fast ? _pm.Fast : r.Smu == SmuLimit.Tctl ? _pm.Tctl : double.NaN;
                    if (!double.IsNaN(now) && now >= r.Min && now <= r.Max) r.Def = (int)Math.Round(now);
                }
                _smuRows.Children.Add(MakeRow(r));
                lock (_shown) _shown.Add(r);
            }
            if (_firmwareCpuLimits)
            {
                _smuPanel.Children.Add(Ui.Note("Hidden and not sent, because the firmware limits above already control the CPU power (G-Helper does the same)."));
                _showSmu.IsChecked = PowerLimitStore.Draft.ShowSmu;
                _showSmu.Click += (s, a) =>
                {
                    PowerLimitStore.Draft.ShowSmu = _showSmu.IsChecked == true;
                    _smuRows.Visibility = SmuShown ? Visibility.Visible : Visibility.Collapsed;
                };
                _smuPanel.Children.Add(_showSmu);
            }
            _smuRows.Visibility = SmuShown ? Visibility.Visible : Visibility.Collapsed;
            _smuPanel.Children.Add(_smuRows);
        }

        // The row's entry in the draft. ResetDraft changes entries in place, so a row can hold on to its own.
        static PlEntry Entry(PlRow r)
        {
            PlEntry e;
            if (!PowerLimitStore.Draft.Entries.TryGetValue(r.Key, out e))
            {
                e = new PlEntry { Use = false, Value = r.Def };
                PowerLimitStore.Draft.Entries[r.Key] = e;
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
            var holder = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });

            var use = new CheckBox { Content = r.Title, IsChecked = e.Use, VerticalAlignment = VerticalAlignment.Center };
            var slider = new Slider { Minimum = r.Min, Maximum = r.Max, Value = e.Value, VerticalAlignment = VerticalAlignment.Center, TickFrequency = r.Step, IsSnapToTickEnabled = r.Step > 1 };
            _sliders[r.Key] = slider;
            var box = Ui.Number();
            box.Margin = new Thickness(10, 2, 6, 2);
            box.VerticalAlignment = VerticalAlignment.Center;
            box.Text = e.Value.ToString(CultureInfo.InvariantCulture);
            var unit = new TextBlock { Text = r.Unit, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center };
            bool loading = false;

            Action<int> set = v =>
            {
                v = Snap(r, v);
                e.Value = v;
                box.Text = v.ToString(CultureInfo.InvariantCulture);
            };
            use.Click += (s, a) => e.Use = use.IsChecked == true;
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
            var hintBlock = new TextBlock { Text = r.Hint + " Range " + r.Min + " to " + r.Max + " " + r.Unit + ".", Foreground = Ui.Muted, FontSize = 14, Margin = new Thickness(50, 2, 0, 0), TextWrapping = TextWrapping.Wrap };
            _hints[r.Key] = hintBlock;
            holder.Children.Add(hintBlock);
            return holder;
        }

        // What Apply sends, copied on the UI thread: the rows shown (SMU rows only while they are active) and a copy of
        // their stored entries, so 'Apply' in the bar cannot change the dictionary while Apply reads it.
        sealed class PlSnapshot
        {
            public List<PlRow> Rows;
            public Dictionary<string, PlEntry> Entries;
            public string Held = "";    // why a raised clock offset is left out
        }

        PlSnapshot Snapshot()
        {
            List<PlRow> rows;
            lock (_shown) rows = _shown.ToList();
            // SMU limits are only sent when they are shown (no firmware CPU limits, or 'show anyway' is ticked).
            if (!SmuActive) rows = rows.Where(r => !r.Smu.HasValue).ToList();
            var entries = new Dictionary<string, PlEntry>();
            string held = "";
            foreach (var kv in PowerLimitStore.Data.Entries)
            {
                if (kv.Value == null) continue;
                bool hold = Held(kv.Key, kv.Value);
                if (hold) held = HeldText + " ";
                entries[kv.Key] = new PlEntry { Use = kv.Value.Use && !hold, Value = kv.Value.Value };
            }
            return new PlSnapshot { Rows = rows, Entries = entries, Held = held };
        }

        // Runs off the UI thread. Reads only the snapshot taken on the UI thread.
        // withNv: send the NVIDIA clocks too.
        string Send(bool dry, PlSnapshot snap, bool withNv)
        {
            var rows = snap.Rows;
            string order = CheckOrder(rows, snap.Entries);
            if (order != null)
            {
                Log.Warn("Power limits not sent: " + order);
                return "Nothing was sent: " + order;
            }
            var acpi = _w.Engine.Acpi;
            var sb = new StringBuilder(snap.Held);
            var ticked = rows.Where(r => { PlEntry x; return snap.Entries.TryGetValue(r.Key, out x) && x.Use; }).ToList();
            if (ticked.Count == 0) return snap.Held.Length > 0 ? snap.Held : "Nothing is ticked.";
            // Asked before the new values are noted. The watch switches the raised offsets off at the next tick.
            if (withNv && !dry && GpuDriverWatch.Found())
            {
                _applied = false;
                _nvSent = "";
                return "Nothing was sent: Windows has just restarted the graphics driver.";
            }
            // Armed before the first write: a crash during or right after it must be put down to these limits.
            bool before = TuningGuard.LimitsActive, maybeSent = false;
            if (!dry) TuningGuard.LimitsSending(string.Join(", ", ticked.Select(r => r.Title + " " + Snap(r, snap.Entries[r.Key].Value) + " " + r.Unit)));
            if (withNv && !dry) maybeSent |= SendNv(snap, sb);
            foreach (var r in ticked)
            {
                if (IsNv(r) && !dry) continue;
                var e = snap.Entries[r.Key];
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
                    maybeSent |= !RyzenSmu.LimitNotSent(r.Smu.Value, res);
                }
                else
                {
                    if (!acpi.TryOpen()) { answer = "ASUS firmware not available"; }
                    else
                    {
                        int res = acpi.DeviceSet(r.Id, v);
                        maybeSent = true;
                        answer = res == 1 ? "accepted" : "answer " + res;
                    }
                }
                Log.Info(r.Title + " set to " + v + " " + r.Unit + ": " + answer);
                sb.Append(r.Title + " " + v + " " + r.Unit + ": " + answer + ". ");
            }
            // Every limit was refused: a crash from now on has nothing to do with them.
            if (!dry && !before && !maybeSent) TuningGuard.LimitsNotSent();
            return sb.ToString();
        }

        static int? NvValue(PlSnapshot snap, string key)
        {
            var r = snap.Rows.FirstOrDefault(x => x.Key == key);
            PlEntry e;
            return r != null && snap.Entries.TryGetValue(key, out e) && e.Use ? Snap(r, e.Value) : (int?)null;
        }

        static string NvKey(PlSnapshot snap)
        {
            var on = new[] { "NV_Limit", "NV_Core", "NV_Mem" }.Select(k => new { k, v = NvValue(snap, k) }).Where(x => x.v.HasValue).ToList();
            return string.Join(" ", on.Select(x => x.k + "=" + x.v));
        }

        // Off the UI thread; only one send runs at a time (_busy). True when the driver may have taken a value.
        bool SendNv(PlSnapshot snap, StringBuilder sb)
        {
            int? limit = NvValue(snap, "NV_Limit"), core = NvValue(snap, "NV_Core"), mem = NvValue(snap, "NV_Mem");
            if (core.HasValue && NvidiaClocks.CurveInUse)
            {
                core = null;
                sb.Append(ExtraRules.CoreOffsetName + ": not sent, because the GPU undervolt curve sets the core clocks. ");
            }
            if (!limit.HasValue && !core.HasValue && !mem.HasValue) return false;
            if (GpuOff()) { sb.Append("NVIDIA clocks: the GPU is off (Eco), they are sent when it is on. "); return false; }
            _nvFailed = false;
            Action<string, string> say = (what, answer) => { _nvFailed |= answer != "accepted"; Log.Info(what + ": " + answer); sb.Append(what + ": " + answer + ". "); };
            if (core.HasValue || mem.HasValue)
            {
                if (core.HasValue) _nvActive.Add("NV_Core");
                if (mem.HasValue) _nvActive.Add("NV_Mem");
                say("NVIDIA clock offsets, core " + (core.HasValue ? core + " MHz" : "unchanged") + ", memory " + (mem.HasValue ? mem + " MHz" : "unchanged"), NvidiaClocks.SetOffsets(core, mem));
            }
            if (limit.HasValue)
            {
                _nvActive.Add("NV_Limit");
                say("NVIDIA core clock limit " + limit + " MHz", NvidiaClocks.SetLimit(limit));
            }
            return true;
        }

        bool GpuOff()
        {
            var acpi = _w.Engine.Acpi;
            return _w.Engine.Power.DgpuOff || (acpi.IsOpen && acpi.DeviceGet(AsusAcpi.DEV_GPU_ECO) == 1);
        }

        // Clocks that are in the driver but switched off here go back to the default. Undoing RogControl's own write, so also in
        // dry run and while the limits are off.
        void ResetNv(HashSet<string> keep)
        {
            var gone = _nvActive.Where(k => !keep.Contains(k)).ToList();
            if (gone.Count == 0) return;
            bool core = gone.Contains("NV_Core"), mem = gone.Contains("NV_Mem"), limit = gone.Contains("NV_Limit");
            // What did not go back stays on the list and is tried again.
            bool offsetsBack = true, limitBack = true;
            // Eco has cleared them already.
            if (GpuOff()) { if (limit) NvidiaClocks.ForgetLimit(); }
            else
            {
                if (core || mem)
                {
                    string answer = NvidiaClocks.SetOffsets(core ? 0 : (int?)null, mem ? 0 : (int?)null);
                    Log.Info("NVIDIA clock offsets back to 0: " + answer);
                    // "nothing to set": the undervolt curve has replaced the core offset.
                    offsetsBack = answer == "accepted" || answer == "nothing to set";
                }
                if (limit)
                {
                    string answer = NvidiaClocks.SetLimit(null);
                    Log.Info("NVIDIA core clock limit removed: " + answer);
                    limitBack = answer == "accepted";
                }
            }
            foreach (var k in gone) if (k == "NV_Limit" ? limitBack : offsetsBack) _nvActive.Remove(k);
            // A crash or driver restart from now on has nothing to do with them.
            if (!_nvActive.Contains("NV_Core") && !_nvActive.Contains("NV_Mem")) TuningGuard.ClocksReset();
            _nvResetFailed = offsetsBack && limitBack ? DateTime.MinValue : DateTime.UtcNow;
        }

        // Sustained <= slow <= fast, among the ticked limits. A fast limit below the sustained one makes the CPU's power
        // management contradict itself, so such a set is refused as a whole.
        static string CheckOrder(List<PlRow> rows, Dictionary<string, PlEntry> entries)
        {
            Func<string, int?> val = key =>
            {
                var r = rows.FirstOrDefault(x => x.Key == key);
                PlEntry e;
                if (r == null || !entries.TryGetValue(key, out e) || !e.Use) return null;
                return Snap(r, e.Value);
            };
            foreach (var chain in new[] { new[] { "A3", "A0", "C1" }, new[] { "SMU_Stapm", "SMU_Slow", "SMU_Fast" } })
            {
                var vals = chain.Select(k => new { k, v = val(k) }).Where(x => x.v.HasValue).ToList();
                for (int i = 1; i < vals.Count; i++)
                    if (vals[i].v < vals[i - 1].v)
                        return "the limits must rise from sustained to slow to fast (" + string.Join(" <= ", vals.Select(x => x.k + " " + x.v + " W")) + ").";
            }
            return null;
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
            if (_busy) return;
            bool on = PowerLimitStore.Data.Enabled;
            if (_nvActive.Count > 0)
            {
                var keep = new HashSet<string>(PowerLimitStore.Data.Entries.Where(x => on && x.Value != null && x.Value.Use && !Held(x.Key, x.Value)).Select(x => x.Key));
                if (_nvActive.Any(k => !keep.Contains(k)) && DateTime.UtcNow - _nvResetFailed >= TimeSpan.FromMinutes(5))
                {
                    _busy = true;
                    try { await Task.Run(() => ResetNv(keep)); }
                    finally { _busy = false; }
                }
            }
            if (!on) _nvSent = "";
            if (!on || s.DryRun) return;
            if (!TuningGuard.LimitsAllowed(s.UvCrashGuard, s.UvStartDelayMinutes)) return;
            var snap = Snapshot();
            string nv = NvKey(snap);
            bool withNv = false;
            if (nv.Length == 0 || GpuOff()) _nvSent = "";
            else withNv = nv != _nvSent || (_nvFailed && (DateTime.Now - _last).TotalMinutes >= 5);
            // A crash now would count against the processor value under test.
            if (CoreTuner.Active) withNv = false;
            if (_applied && !withNv && (DateTime.Now - _last).TotalMinutes < 5) return;
            _busy = true;
            try
            {
                _applied = true;
                _last = DateTime.Now;
                if (withNv) _nvSent = nv;
                string r = await Task.Run(() => Send(false, snap, withNv));
                _status.Text = (r.StartsWith("Nothing", StringComparison.Ordinal) ? "Checked at " : "Applied at ") + DateTime.Now.ToString("HH:mm:ss") + ". " + r;
            }
            finally { _busy = false; }
        }
    }
}
