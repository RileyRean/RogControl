using System;
using System.Collections.Concurrent;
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
    // Tuning, Safety: when the undervolt and the power limits may be applied automatically (start delay and crash guard).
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
                Ui.Title("Start delay and crash guard"),
                Ui.AtOnce(),
                Ui.Note("Automatic undervolt and power-limit writes wait this long after Windows or RogControl started, so a value that crashes the PC crashes after the boot and leaves time to turn it off. The buttons that send at once are never delayed."),
                row,
                _guard,
                _alert,
                _answers,
                _pass,
                _passOk,
                _whea,
                Ui.Advanced(Ui.Stack(
                    Ui.Note(IntelCpu.IsIntel() ? "Start delay: when 'apply automatically' is ticked for the undervolt (Tuning, Processor), or limits or the GPU undervolt curve are switched on, RogControl waits this many minutes after Windows or RogControl started, whichever came later, before it applies them. 0 applies them at once. After sleep they are applied again straight away."
                        : "Start delay: when 'apply automatically' is ticked for the Curve Optimizer (Tuning, Processor), or limits or the GPU undervolt curve are switched on, RogControl waits this many minutes after Windows - or RogControl, whichever started later - before it applies them. 0 applies them at once. After sleep they are applied again straight away."),
                    Ui.Note("Crash guard: RogControl leaves a marker while values it sent are active. The CPU keeps undervolt values and power limits until Windows restarts, also after RogControl closed, so the marker stays until they are set back or the PC restarts. After a restart RogControl reads in the Windows log whether the PC had shut down normally and, if not, what Windows recorded."),
                    Ui.Note(IntelCpu.IsIntel() ? "After a graphics driver blue screen the values are applied again once, with a notice. After any other crash or a second one within 7 days they wait for your answer. A freeze or a sudden restart leaves no reason in the log, and a too low undervolt often looks like that."
                        : "After a graphics driver blue screen the values are applied again once, with a notice. After any other crash, a second one within 7 days, or a crash during the Curve Optimizer test they wait for your answer. A freeze or a sudden restart leaves no reason in the log, and a too low undervolt often looks like that."),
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
            Shell.WhenShown(this, Refresh);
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
            string pl = " " + Loc.T(PowerLimitStore.Data.On(false) ? "Processor limits are on." : "Processor limits are off.") + " " + Loc.T(PowerLimitStore.Data.On(true) ? "GPU limits are on." : "GPU limits are off.");
            _status.Text = "Counted from start: " + TuningGuard.MinutesSinceStart.ToString("0", CultureInfo.InvariantCulture) + " minutes. " + uv + pl;
        }
    }

    public static class PowerLimitStore
    {
        // The limits in use (saved in power-limits.json).
        public static PlFile Data = new PlFile();
        // What the rows show: changes wait here until Apply in the bar at the bottom copies them into Data.
        public static PlFile Draft = new PlFile();

        public static void ResetDraft() { Data.CopyTo(Draft); }

        // A raised NVIDIA clock offset is in use.
        public static bool OffsetRaised { get { return Data.On(true) && Data.Entries.Any(x => (x.Key == "NV_Core" || x.Key == "NV_Mem") && x.Value != null && x.Value.Use && x.Value.Value > 0); } }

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
                d.GpuEnabled = d.On(true);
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
    //    Desktop Ryzen: PPT, TDC, EDC and Tctl. Intel: PL1 and PL2.
    // Nothing is written until a row and the switch of its side are on; automatic writes follow the start delay and the crash guard.
    // The view itself is the processor's card (Tuning, Processor). The GPU's rows are in GpuCard, ClockLimit, CoreOffset and
    // MemoryCard, which Views/Places.cs and Views/GpuCurveCard.cs put on Tuning, NVIDIA GPU.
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
            new PlRow("98", 0x00120098, "NVIDIA GPU extra power (TGP above the base)", "W", 0, 75, 75, "Added to the fixed base power of the GPU (Tuning, Processor, 'Show what the firmware reports')."),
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
                new PlRow("NV_Core", 0u, ExtraRules.CoreOffsetName, "MHz", NvClockRules.CoreMin, NvClockRules.CoreMax(gpu), 0, "Added to the core clock at every voltage step; the voltage itself is not changed.") { Step = 5 },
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

        // Desktop processors (SocketAM4 and AM5): one power limit. The upper ends depend on the model (DesktopCeilings).
        static readonly PlRow[] DesktopRows =
        {
            new PlRow("SMU_Ppt", SmuLimit.Ppt, "Processor power (PPT)", "W", DesktopCeilings.MinPptW, 230, 88, "The most power the whole processor may draw."),
            new PlRow("SMU_Tctl", SmuLimit.Tctl, "CPU temperature limit (Tctl)", "°C", 60, 95, 95, "The CPU reduces clocks to stay below this temperature."),
            new PlRow("SMU_Tdc", SmuLimit.Tdc, "Sustained current (TDC)", "A", DesktopCeilings.MinTdcA, 310, 125, "Long-term current limit of the CPU voltage regulator. A low value throttles the CPU."),
            new PlRow("SMU_Edc", SmuLimit.Edc, "Peak current (EDC)", "A", DesktopCeilings.MinEdcA, 310, 125, "Short peak current limit. A low value throttles the CPU.")
        };

        // Intel processors (Services/IntelCpu.cs). The ranges depend on the model (IntelRules.Highest).
        const string Pl1 = "INT_PL1", Pl2 = "INT_PL2";

        static PlRow[] IntelRows(IntelCpu cpu)
        {
            var now = cpu.MakerLimits ?? cpu.Highest;
            return new[]
            {
                new PlRow(Pl1, 0u, "Sustained power (PL1)", "W", IntelRules.MinW, cpu.Highest.Pl1, now.Pl1, "Average CPU power over a longer time. Keep it at or below the boost power."),
                new PlRow(Pl2, 0u, "Boost power (PL2)", "W", IntelRules.MinW, cpu.Highest.Pl2, now.Pl2, "CPU power for short bursts. Keep it at or above the sustained power.")
            };
        }

        static bool IsIntel(PlRow r) { return r.Key == Pl1 || r.Key == Pl2; }
        // Sent to the processor itself and not to the ASUS firmware.
        static bool Direct(PlRow r) { return r.Smu.HasValue || IsIntel(r); }

        readonly bool _intel = IntelCpu.IsIntel();
        readonly MainWindow _w;
        readonly CheckBox _on = Ui.Check("Use these limits (sent after the start delay, after sleep and every 5 minutes)");
        readonly CheckBox _gpuOn = Ui.Check("Use these limits, the clock limit and the clock offsets, but not the undervolt curve (sent after the start delay and after sleep)");
        readonly StackPanel _acpiPanel = new StackPanel();
        readonly StackPanel _gpuPanel = new StackPanel();
        readonly StackPanel _smuPanel = new StackPanel();
        readonly TextBlock _status = Ui.Status(), _gpuStatus = Ui.Status();
        // The parts for Tuning, NVIDIA GPU. The clock rows are empty without an NVIDIA GPU.
        // An offset was switched off without the user.
        public event Action OffsetsDropped;
        public Border GpuCard { get; private set; }
        public Border MemoryCard { get; private set; }
        public readonly StackPanel ClockLimit = new StackPanel(), CoreOffset = new StackPanel();
        readonly StackPanel _memory = new StackPanel();
        // Shown at the clocks while the switch on the card above is off.
        readonly TextBlock _limitOff = SwitchedOff(), _coreOff = SwitchedOff(), _memoryOff = SwitchedOff();
        const string ClocksOnlyTitle = "GPU clock settings";
        static TextBlock SwitchedOff() { return new TextBlock { Text = "Not used yet: the switch on the card 'GPU power and temperature' is off.", Foreground = Ui.Warn, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) }; }
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        readonly List<PlRow> _shown = new List<PlRow>();
        readonly List<Action> _rowRefresh = new List<Action>();
        readonly Dictionary<string, Slider> _sliders = new Dictionary<string, Slider>();
        readonly Dictionary<string, TextBlock> _hints = new Dictionary<string, TextBlock>();
        readonly StackPanel _smuRows = new StackPanel();
        readonly CheckBox _showSmu = Ui.Check("Show and send the SMU limits anyway");
        bool _firmwareCpuLimits;
        readonly bool _asusFirmware;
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
        // One setting for both offsets, so its box is shown at each of them.
        readonly List<CheckBox> _clockAcks = new List<CheckBox>();

        public PowerLimitsView(MainWindow w)
        {
            _w = w;
            PowerLimitStore.Load();
            PowerLimitStore.ResetDraft();

            _on.Click += (s, a) => PowerLimitStore.Draft.Switch(false, _on.IsChecked == true);
            _gpuOn.Click += (s, a) => { PowerLimitStore.Draft.Switch(true, _gpuOn.IsChecked == true); ShowSwitches(); };
            PendingBar.Register(this);

            // RogControl was restarted within the same Windows start: the driver still has the clocks sent before.
            if (TuningGuard.LimitsActive) NvInUse();
            GpuDriverWatch.Restarted += DriverRestarted;

            var acpi = w.Engine.Acpi;
            // The driver also opens on a desktop with an ASUS main board; that is no ASUS laptop, so its firmware is never asked or
            // written there, unless it answers the power modes of one (the rule of SystemCheck).
            _asusFirmware = acpi.TryOpen() && (!SystemCheck.NoAsus || (PcInfo.Desktop && (acpi.IsSupported(AsusAcpi.DEV_PERF_MODE) || acpi.IsSupported(AsusAcpi.DEV_VIVO_MODE))));
            if (_asusFirmware)
            {
                var lim = AsusModelLimits.For(PcInfo.Model);
                _asusLimits = lim;
                bool hasGpuBoost = acpi.IsSupported(0x001200C0);
                foreach (var proto in AcpiRows)
                {
                    if (!acpi.IsSupported(proto.Id)) continue;
                    if (proto.Key == "B0" && hasGpuBoost) continue;
                    var r = Fit(Copy(proto), lim);
                    (PlFile.IsGpu(r.Key) ? _gpuPanel : _acpiPanel).Children.Add(MakeRow(r));
                    _shown.Add(r);
                }
                _firmwareCpuLimits = acpi.IsSupported(0x001200A0);
            }
            // On a PC without ASUS firmware the rows below are the only ones, so nothing is said about it.
            bool asus = _asusFirmware || PcInfo.Asus != Support.No;
            if (_acpiPanel.Children.Count == 0 && asus) _acpiPanel.Children.Add(Ui.Note("The firmware did not answer any of these controls, or the ASUS driver could not be opened."));

            bool nvidia = GpuAdapters.Now.Nvidia == Support.Yes;
            if (nvidia)
            {
                CoreOffset.Children.Add(ClockRisk());
                _memory.Children.Add(ClockRisk());
                foreach (var r in NvRows(NvidiaClocks.Name))
                {
                    (r.Key == "NV_Limit" ? ClockLimit : r.Key == "NV_Core" ? CoreOffset : _memory).Children.Add(MakeRow(r));
                    _shown.Add(r);
                }
                ClockLimit.Children.Add(_limitOff);
                CoreOffset.Children.Add(_coreOff);
                _memory.Children.Add(_memoryOff);
            }

            _smuPanel.Children.Add(Ui.Note("Checking the CPU..."));
            Task.Run(() =>
            {
                var smu = RyzenSmu.Shared;
                if (smu.CanLimits) { var first = smu.Ceiling; }
                var pm = smu.CanLimits ? smu.ReadPmLimits() : null;
                // Opened here, off the UI thread.
                if (_intel) { var open = IntelCpu.Shared; }
                int gpuMax = GpuMaxPowerW();
                // A desktop card has its own power limit; on a laptop the firmware rows do that.
                var card = PcInfo.Desktop && nvidia ? NvidiaPower.Read() : null;
                int baseW = _asusFirmware ? _w.Engine.Acpi.DeviceGet(GpuBase) : -1;
                Dispatcher.BeginInvoke(new Action(() => { _pm = pm; FitGpuRow(gpuMax, baseW); AddCardPower(card); if (_intel) BuildIntelRows(); else BuildSmuRows(); }));
            });

            var read = new Button { Content = "Show what the firmware reports" };
            read.Click += (s, a) => _status.Text = Report();
            if (!asus) read.Visibility = Visibility.Collapsed;
            string warning = PcInfo.Words("Higher limits mean more heat, more fan noise and more power drawn from the charger; keep within what your cooling and charger can handle.",
                "Higher limits mean more heat, more fan noise and more power drawn; keep within what your cooling, main board and power supply can handle.");
            // Without ASUS firmware these are the only limits, so they stand open on the card.
            var direct = Ui.Stack(
                Ui.Note(_intel ? "Sent straight to the processor, the way Universal x86 Tuning Utility does it. The ranges stop at its highest preset for the kind of processor, or at what the maker had set. " + PcInfo.Words("Many laptops have a second limit in their firmware; the lower one counts.", "The main board can have a limit of its own; the lower one counts.")
                    : asus ? "Sent straight to the CPU's System Management Unit, below the ASUS firmware. G-Helper only uses these when the firmware has no CPU limits of its own; on this laptop the firmware limits above are the normal way, and both at once can fight each other. The ranges stop at Universal x86 Tuning Utility's highest preset for this CPU family."
                    : "Sent straight to the CPU's System Management Unit, the way Universal x86 Tuning Utility does it. The ranges stop at its highest preset for this processor."),
                _smuPanel);

            Children.Add(Ui.Card(Ui.Stack(
                Ui.Title("Processor power limits", SendButton(false)),
                Ui.Note("Nothing is written in dry run, or until a limit and the switch below are on."),
                GeneralExtras.Warning(warning),
                _on,
                _acpiPanel,
                asus ? Ui.Advanced(direct, _intel ? "Intel processor limits (PL1 and PL2)" : "AMD processor limits (SMU, like Universal x86 Tuning Utility)", SmuActive, true) : (UIElement)direct,
                !asus ? new StackPanel() : (UIElement)Ui.Advanced(Ui.Note("The limits above go to the ASUS firmware, the same way as in G-Helper. Armoury Crate or a change of firmware mode can put the values back, which is why they are re-applied every 5 minutes while the switch above is on. The live CPU and GPU power draw is on Home. 'Show what the firmware reports' lists the raw firmware values and the NVIDIA driver's power limit."),
                    "About these limits"),
                Ui.Buttons(read),
                _status)));

            // A laptop of another maker has no such rows: the card only switches the clocks on the cards below it.
            bool clocksOnly = !asus && !PcInfo.Desktop && _gpuPanel.Children.Count == 0;
            if (clocksOnly)
            {
                _gpuOn.Content = "Use the clock settings below (sent after the start delay and after sleep)";
                foreach (var t in new[] { _limitOff, _coreOff, _memoryOff }) t.Text = "Not used yet: the switch on the card '" + ClocksOnlyTitle + "' is off.";
            }
            else if (_gpuPanel.Children.Count == 0 && !PcInfo.Desktop) _gpuPanel.Children.Add(Ui.Note("The firmware offers no power or temperature limits for the GPU."));
            GpuCard = Ui.Card(Ui.Stack(
                Ui.Title(clocksOnly ? ClocksOnlyTitle : "GPU power and temperature", SendButton(true)),
                Ui.Note(NvidiaClocks.Name.Length > 0 ? NvidiaClocks.Name : "NVIDIA GPU"),
                clocksOnly ? new StackPanel() : (UIElement)GeneralExtras.Warning(warning),
                _gpuOn,
                _gpuPanel,
                _gpuStatus));
            MemoryCard = Ui.Card(Ui.Stack(
                Ui.Title("GPU memory clock", true),
                _memory));
            MemoryCard.Visibility = nvidia ? Visibility.Visible : Visibility.Collapsed;
            ShowSwitches();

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
            w.Engine.Resumed += () => Dispatcher.BeginInvoke(new Action(() => { _applied = false; _nvSent = ""; _sent.Clear(); ReadAgain(); }));
        }

        UIElement ClockRisk()
        {
            var box = Ui.Check("I understand that raised clock offsets can crash games, the graphics driver or this PC");
            box.IsChecked = _w.Engine.Settings.GpuClockAck;
            _clockAcks.Add(box);
            box.Click += (s, a) =>
            {
                var st = _w.Engine.Settings;
                st.GpuClockAck = box.IsChecked == true;
                foreach (var b in _clockAcks) b.IsChecked = st.GpuClockAck;
                ConfigService.Save(st);
                Log.Info("NVIDIA clock offsets: risk box " + (st.GpuClockAck ? "ticked" : "cleared, raised offsets go back to 0"));
                var _ = Tick();
            };
            return Ui.Stack(Ui.Note(SystemCheck.NoAsus ? "Raise the clock offsets in small steps and test each one in a game: too much crashes the graphics driver or the PC. The clocks are sent once, not every 5 minutes, and a restart clears them."
                : "Raise the clock offsets in small steps and test each one in a game: too much crashes the graphics driver or the PC. The clocks are sent once, not every 5 minutes, and Eco or a restart clears them."), box);
        }

        // Sends the limits of one side in use.
        Button SendButton(bool gpu)
        {
            var b = new Button { Content = "Send now", ToolTip = "Sends the limits in use at once, without waiting for the start delay" };
            b.Click += async (s, a) => await SendNow(gpu);
            return b;
        }

        public async Task SendNow(bool gpu)
        {
            var status = gpu ? _gpuStatus : _status;
            // One apply at a time: the 30 s timer may be sending right now.
            if (_busy) { status.Text = Loc.T("Already sending, try again in a moment."); return; }
            if (Changes().Count > 0) { status.Text = Loc.T("Press Apply at the bottom first; this button sends the limits in use."); return; }
            if (!PowerLimitStore.Data.On(gpu)) { status.Text = Loc.T("Nothing was sent: the switch for these limits is off."); return; }
            // A crash now would count against the processor value under test.
            if (CoreTuner.Active) { status.Text = Loc.T("Nothing was sent: a processor test is running (Tuning, Core tests). Stop it first."); return; }
            _busy = true;
            try
            {
                // The other side still waits for its own turn at the next check.
                if (!PowerLimitStore.Data.On(!gpu)) _applied = true;
                if (_applied) _last = DateTime.Now;
                bool dry = _w.Engine.Settings.DryRun;
                var snap = Snapshot(!gpu, gpu);
                status.Text = Loc.T("Sending...");
                if (gpu) _nvSent = NvKey(snap);
                await Task.Run(() => Send(dry, snap, gpu));
                status.Text = gpu ? snap.GpuText : snap.CpuText;
                ReadAgain();
            }
            finally { _busy = false; }
        }

        void ShowSwitches()
        {
            _on.IsChecked = PowerLimitStore.Draft.On(false);
            bool gpu = PowerLimitStore.Draft.On(true);
            _gpuOn.IsChecked = gpu;
            Action<TextBlock, string> off = (t, key) => t.Visibility = !gpu && Used(key) ? Visibility.Visible : Visibility.Collapsed;
            off(_limitOff, "NV_Limit"); off(_coreOff, "NV_Core"); off(_memoryOff, "NV_Mem");
        }

        static bool Used(string key) { PlEntry e; return PowerLimitStore.Draft.Entries.TryGetValue(key, out e) && e != null && e.Use; }

        // The choice of Views/GpuCurveCard.cs: whether the core clock offset is used.
        public bool CoreOffsetUsed
        {
            get { return Used("NV_Core"); }
            set
            {
                PlEntry e;
                if (!PowerLimitStore.Draft.Entries.TryGetValue("NV_Core", out e) || e == null) return;
                e.Use = value;
                ShowDraft();
            }
        }

        // ---------- the bar at the bottom ----------

        void ShowDraft()
        {
            ShowSwitches();
            _showSmu.IsChecked = PowerLimitStore.Draft.ShowSmu;
            _smuRows.Visibility = SmuShown ? Visibility.Visible : Visibility.Collapsed;
            foreach (var f in _rowRefresh) f();
        }

        public List<PendingChange> Changes()
        {
            var list = new List<PendingChange>();
            PlFile d = PowerLimitStore.Draft, u = PowerLimitStore.Data;
            foreach (bool gpu in new[] { false, true })
                if (d.On(gpu) != u.On(gpu)) list.Add(new PendingChange { Name = gpu ? "GPU limits and clocks" : "Processor power limits", Old = u.On(gpu) ? "On" : "Off", New = d.On(gpu) ? "On" : "Off" });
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
            if (!SmuShown) rows = rows.Where(r => !Direct(r)).ToList();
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
            return e != null && e.Use && (ExtraRules.ClockHeld(key, e.Value, s.GpuClockAck, s.UvCrashGuard) || (key == "NV_Core" || key == "NV_Mem") && e.Value > 0 && _w.Engine.GpuPower.HoldsTuning != null);
        }

        string HeldText
        {
            get
            {
                var s = _w.Engine.Settings;
                if (s.GpuClockAck && s.UvCrashGuard && _w.Engine.GpuPower.HoldsTuning != null) return _w.Engine.GpuPower.HoldsTuning;
                return Loc.T(s.GpuClockAck ? "Raised NVIDIA clock offsets need the crash guard: turn it on in Tuning, Safety."
                    : "Raised NVIDIA clock offsets need the box about the risk: tick it in Tuning, NVIDIA GPU.");
            }
        }

        // The ticked clocks are in the driver, or may be.
        void NvInUse()
        {
            if (!PowerLimitStore.Data.On(true)) return;
            foreach (var x in PowerLimitStore.Data.Entries.Where(x => x.Value != null && x.Value.Use && x.Key.StartsWith("NV_", StringComparison.Ordinal))) _nvActive.Add(x.Key);
        }

        // UI thread. Windows restarted the graphics driver while a raised offset was active: it is switched off here, and the next
        // tick sets it back to 0.
        void DriverRestarted()
        {
            bool any = false;
            foreach (var file in new[] { PowerLimitStore.Data, PowerLimitStore.Draft })
                foreach (var x in file.Entries.Where(x => (x.Key == "NV_Core" || x.Key == "NV_Mem") && x.Value != null && x.Value.Use && x.Value.Value > 0)) { x.Value.Use = false; any |= file == PowerLimitStore.Data; }
            // The driver may have dropped the other values too, such as a clock limit: all of them are sent again.
            _nvSent = "";
            if (!any) return;
            PowerLimitStore.Save();
            ShowDraft();
            var h = OffsetsDropped;
            if (h != null) h();
            _gpuStatus.Text = Loc.T(GpuDriverWatch.ByTest ? "The raised NVIDIA clock offsets were switched off, because the GPU test found an error. Use lower ones." : "The raised NVIDIA clock offsets were switched off, because Windows restarted the graphics driver while they were active. Use lower ones.");
            var _ = Tick();
        }

        // The limits go to the laptop at the next check: at once, unless the start delay or the crash guard still holds them back.
        public void Apply()
        {
            // Clocks an earlier run of RogControl may have sent: switched off now, they are set back too.
            if (!_busy && !_w.Engine.Settings.DryRun) NvInUse();
            PowerLimitStore.Draft.CopyTo(PowerLimitStore.Data);
            PowerLimitStore.Save();
            _applied = false;
            foreach (bool gpu in new[] { false, true })
                (gpu ? _gpuStatus : _status).Text = Loc.T(!PowerLimitStore.Data.On(gpu) ? "Limits are off. Values already sent stay until a restart or a mode change."
                    : _w.Engine.Settings.DryRun ? "Saved. Dry run is on, so nothing was sent."
                    : "Saved. The limits are sent as soon as the start delay and the crash guard allow it.");
            var _ = Tick();
        }

        public void Discard()
        {
            PowerLimitStore.ResetDraft();
            ShowDraft();
        }

        // Whether the maximum of the row 'GPU extra power' has been worked out. Until then the general range could be too high for
        // this GPU, so the row is not sent (Snapshot) and Tick asks again while the GPU is on.
        // _gpuRowNever: the driver answered, but the laptop names no base power, so asking again does not help.
        bool _gpuRowKnown, _gpuRowNever, _fitting;
        DateTime _gpuRowNext = DateTime.MinValue;
        const string GpuRowWaits = "NVIDIA GPU extra power is not sent yet: its highest value is known only when the NVIDIA GPU is on and tells its power limit.",
            GpuRowNoBase = "This laptop does not report its base power, so the value is not sent.";
        string GpuRowText { get { return Loc.T(_gpuRowNever ? GpuRowNoBase : GpuRowWaits); } }
        AsusModelLimits.Limits _asusLimits = new AsusModelLimits.Limits();
        // The highest extra GPU power once the driver has told its limit, null until then: AsusLimitRules refuses the row. Read by Send off the UI thread, so in one object.
        volatile object _gpuExtra;

        // The ranges of this model where G-Helper knows lower ones.
        static PlRow Fit(PlRow r, AsusModelLimits.Limits lim)
        {
            var range = AsusLimitRules.For(r.Id, lim);
            if (range.HasValue) r.Max = Math.Min(r.Max, range.Value.Max);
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
                if (double.TryParse(o.Split('\n')[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= 25 && v <= AsusLimitRules.HighestGpuW) return (int)v;
            }
            catch { }
            return -1;
        }

        // G-Helper (Fans.cs InitGPUPower): extra TGP range = NVIDIA maximum - base TGP - the 25 W of Dynamic Boost.
        void FitGpuRow(int gpuMax, int baseW)
        {
            PlRow r;
            lock (_shown) r = _shown.FirstOrDefault(x => x.Key == "98");
            if (r == null) return;
            // Unknown whether the driver's maximum is a raised one.
            if (!_w.Engine.GpuPower.Known) gpuMax = -1;
            if (gpuMax <= 0 || baseW <= 0)
            {
                _gpuRowNever = gpuMax > 0;
                TextBlock waits;
                if (_hints.TryGetValue("98", out waits)) Translated(waits, () => GpuRowText);
                return;
            }
            // While the power limit is raised, the driver's maximum is higher than the one this row was made for.
            int factory = _w.Engine.GpuPower.FactoryMaxW;
            if (factory > 0) gpuMax = Math.Min(gpuMax, factory);
            int boost = _asusLimits.GpuBoost;
            int max = AsusLimitRules.GpuExtra(gpuMax, baseW, boost, factory);
            _gpuExtra = max;
            r.Max = max;
            r.Def = Math.Min(r.Def, max);
            Slider sl;
            if (_sliders.TryGetValue("98", out sl)) sl.Maximum = Math.Max(sl.Minimum, max);
            TextBlock hint;
            if (_hints.TryGetValue("98", out hint))
                Translated(hint, () => Loc.F("Added to the fixed base power of {0} W. The NVIDIA driver allows at most {1} W, of which {2} W are Dynamic Boost, so 0 to {3} W here.", baseW, gpuMax, boost, max));
            PlEntry e;
            if (PowerLimitStore.Draft.Entries.TryGetValue("98", out e) && e.Value > max) e.Value = max;
            if (PowerLimitStore.Data.Entries.TryGetValue("98", out e) && e.Value > max) { e.Value = max; PowerLimitStore.Save(); }
            _gpuRowKnown = true;
            _applied = false;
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
                : smu.Desktop ? "The limits the CPU works with now are not shown. A restart brings the BIOS settings back."
                : "The CPU's current limits could not be read from its PM table."));
            if (smu.Desktop) _smuPanel.Children.Add(Ui.Note("The main board can allow more than the ranges below. Leave a limit off to keep the main board's own."));
            foreach (var proto in smu.Desktop ? DesktopRows : SmuRows)
            {
                if (!smu.Supports(proto.Smu.Value)) continue;
                var r = Copy(proto);
                r.Max = Math.Min(r.Max, smu.Highest(r.Smu.Value));
                // On a desktop the rows' own values are those of a 65 W processor: ticking a limit never raises the power by itself.
                r.Def = Math.Min(r.Def, r.Max);
                if (_pm != null && !PowerLimitStore.Data.Entries.ContainsKey(r.Key))
                {
                    double now = r.Smu == SmuLimit.Stapm ? _pm.Stapm : r.Smu == SmuLimit.Slow ? _pm.Slow : r.Smu == SmuLimit.Fast ? _pm.Fast : r.Smu == SmuLimit.Tctl ? _pm.Tctl : double.NaN;
                    if (!double.IsNaN(now) && now >= r.Min && now <= r.Max) r.Def = (int)Math.Round(now);
                }
                _smuRows.Children.Add(MakeRow(r));
                lock (_shown) _shown.Add(r);
            }
            FinishDirectRows();
        }

        void BuildIntelRows()
        {
            _smuPanel.Children.Clear();
            var cpu = IntelCpu.Shared;
            if (!cpu.CanLimits)
            {
                _smuPanel.Children.Add(Ui.Note("Not available: " + (cpu.Error.Length > 0 ? cpu.Error : "this processor did not tell its power limits.")));
                return;
            }
            _smuPanel.Children.Add(Ui.Note("Found: " + cpu.Name + "." + (cpu.MakerLimits.HasValue ? " It had PL1 " + cpu.MakerLimits.Value.Pl1 + " W and PL2 " + cpu.MakerLimits.Value.Pl2 + " W before RogControl changed anything." : "")));
            foreach (var r in IntelRows(cpu))
            {
                r.Def = Snap(r, r.Def);
                _smuRows.Children.Add(MakeRow(r));
                lock (_shown) _shown.Add(r);
            }
            FinishDirectRows();
        }

        // The power limit of a desktop card (Services/NvidiaPower.cs). null: the driver has none.
        void AddCardPower(NvPowerRange? card)
        {
            if (card == null)
            {
                if (PcInfo.Desktop && _gpuPanel.Children.Count == 0) _gpuPanel.Children.Add(Ui.Note("The graphics driver offers no power limit for this card."));
                return;
            }
            var r = new PlRow("NV_Power", 0u, "NVIDIA power limit", "W", card.Value.Min, card.Value.Max, card.Value.Default, "The most power the graphics card may draw. The range comes from the card.");
            _gpuPanel.Children.Add(MakeRow(r));
            lock (_shown) _shown.Add(r);
        }

        void FinishDirectRows()
        {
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

        // A sentence with values in it, written again when the language changes (Loc only knows whole texts).
        readonly Dictionary<TextBlock, Func<string>> _translated = new Dictionary<TextBlock, Func<string>>();
        void Translated(TextBlock t, Func<string> text)
        {
            if (_translated.Count == 0) Loc.Changed += () => { foreach (var x in _translated) x.Key.Text = x.Value(); };
            _translated[t] = text;
            t.Text = text();
        }

        // ---------- the value of each limit now ----------

        // What the laptop last accepted from RogControl, for the limits nobody can read back. Sleep and Eco can clear them.
        readonly ConcurrentDictionary<string, int> _sent = new ConcurrentDictionary<string, int>();
        readonly List<Action> _readNow = new List<Action>();
        readonly object _pmGate = new object();
        RyzenSmu.PmLimits _pmNow;
        DateTime _pmAt = DateTime.MinValue;

        // The limits the processor works with. All rows of a page ask at about the same time, so one reading serves them.
        RyzenSmu.PmLimits Processor()
        {
            lock (_pmGate)
            {
                if (_intel || CoreTuner.Active) return null;
                if (DateTime.UtcNow - _pmAt < TimeSpan.FromSeconds(5)) return _pmNow;
                _pmNow = RyzenSmu.Shared.CanLimits ? RyzenSmu.Shared.ReadPmLimits() : null;
                _pmAt = DateTime.UtcNow;
                return _pmNow;
            }
        }

        // On the UI thread: every row reads its value again.
        void ReadAgain()
        {
            lock (_pmGate) _pmAt = DateTime.MinValue;
            foreach (var f in _readNow) f();
        }

        // Off the UI thread. The value in use, as text made on the UI thread; null = nobody reports it.
        Func<string> ValueNow(PlRow r)
        {
            Func<double?, Func<string>> value = v => v == null || double.IsNaN(v.Value) || v <= 0 ? null : (Func<string>)(() => v.Value.ToString("0", CultureInfo.InvariantCulture) + " " + r.Unit);
            if (IsIntel(r))
            {
                var l = IntelCpu.Shared.LimitsNow();
                return value(l == null ? (double?)null : r.Key == Pl1 ? l.Value.Pl1 : l.Value.Pl2);
            }
            if (r.Key == "NV_Power") return value(NvidiaPower.LimitNow());
            if (r.Key == "NV_Core" || r.Key == "NV_Mem")
            {
                if (GpuOff()) return () => Loc.T("the GPU is off (Eco)");
                // Asking wakes a sleeping GPU.
                if (!_w.Engine.GpuOk || _w.Engine.GpuUtil <= 0) return () => Loc.T("shown while the GPU works");
                if (r.Key == "NV_Core" && NvidiaClocks.CurveInUse) return () => Loc.T("set by the undervolt curve");
                var o = NvidiaClocks.OffsetsNow();
                if (o == null) return null;
                int mhz = o[r.Key == "NV_Core" ? 0 : 1];
                return () => (mhz > 0 ? "+" : "") + mhz.ToString(CultureInfo.InvariantCulture) + " MHz";
            }
            if (IsNv(r)) return null;
            // The processor's own table is what counts, whoever set it: the ASUS firmware hands its limits to the processor.
            bool sustained = r.Key == "A3" || r.Smu == SmuLimit.Stapm, slow = r.Key == "A0" || r.Smu == SmuLimit.Slow, fast = r.Key == "C1" || r.Smu == SmuLimit.Fast, tctl = r.Key == "9E" || r.Smu == SmuLimit.Tctl;
            if (sustained || slow || fast || tctl)
            {
                var pm = Processor();
                var now = pm == null ? null : value(sustained ? pm.Stapm : slow ? pm.Slow : fast ? pm.Fast : pm.Tctl);
                if (now != null) return now;
            }
            if (r.Smu.HasValue) return null;
            var acpi = _w.Engine.Acpi;
            int? answer = _asusFirmware && acpi.TryOpen() ? NowRules.Limit(acpi.DeviceGet(r.Id), r.Min, r.Max, r.Key == "98") : null;
            double total = r.Key == "98" ? _w.Engine.GpuLimitW : double.NaN;
            if (double.IsNaN(total)) return answer == null ? null : (Func<string>)(() => answer + " " + r.Unit);
            string w = total.ToString("0", CultureInfo.InvariantCulture);
            return () => answer == null ? Loc.F("{0} W for the whole GPU", w) : Loc.F("{0} {1}, {2} W for the whole GPU", answer, r.Unit, w);
        }

        UIElement NowLine(PlRow r)
        {
            var t = new TextBlock { Text = Loc.F("Now: {0}", Loc.T("Checking...")), FontSize = 14, Margin = new Thickness(50, 2, 0, 0), TextWrapping = TextWrapping.Wrap };
            _readNow.Add(Now.Watch(t, () => ValueNow(r), now =>
            {
                int sent;
                string text = now != null ? now() : _sent.TryGetValue(r.Key, out sent) ? Loc.F("not reported, last sent {0} {1}", sent, r.Unit) : Loc.T("not reported");
                t.Text = Loc.F("Now: {0}", text);
            }, 15));
            return t;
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
            // The core offset is switched by the choice above it (Views/GpuCurveCard.cs).
            FrameworkElement head = r.Key == "NV_Core" ? new TextBlock { Text = r.Title, VerticalAlignment = VerticalAlignment.Center } : (FrameworkElement)use;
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
            use.Click += (s, a) => { e.Use = use.IsChecked == true; ShowSwitches(); };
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
            row.Children.Add(head);
            row.Children.Add(slider);
            row.Children.Add(box);
            row.Children.Add(unit);
            holder.Children.Add(row);
            holder.Children.Add(NowLine(r));
            var hintBlock = new TextBlock { Foreground = Ui.Muted, FontSize = 14, Margin = new Thickness(50, 2, 0, 0), TextWrapping = TextWrapping.Wrap };
            _hints[r.Key] = hintBlock;
            Translated(hintBlock, () => Loc.T(r.Hint) + " " + Loc.F("Range {0} to {1} {2}.", r.Min, r.Max, r.Unit));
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
            public bool Cpu, Gpu;       // which sides are sent
            public string CpuText = "", GpuText = "";   // the answers, written by Send
        }

        PlSnapshot Snapshot(bool cpu, bool gpu)
        {
            List<PlRow> rows;
            lock (_shown) rows = _shown.Where(r => PlFile.IsGpu(r.Key) ? gpu : cpu).ToList();
            // SMU limits are only sent when they are shown (no firmware CPU limits, or 'show anyway' is ticked).
            if (!SmuActive) rows = rows.Where(r => !Direct(r)).ToList();
            var entries = new Dictionary<string, PlEntry>();
            string held = "", waits = "";
            foreach (var kv in PowerLimitStore.Data.Entries)
            {
                if (kv.Value == null) continue;
                if (!(PlFile.IsGpu(kv.Key) ? gpu : cpu)) continue;
                bool hold = Held(kv.Key, kv.Value);
                if (hold) held = HeldText + " ";
                if (kv.Key == "98" && kv.Value.Use && !_gpuRowKnown && rows.Any(r => r.Key == "98")) { hold = true; waits = GpuRowText + " "; }
                entries[kv.Key] = new PlEntry { Use = kv.Value.Use && !hold, Value = kv.Value.Value };
            }
            return new PlSnapshot { Rows = rows, Entries = entries, Held = held + waits, Cpu = cpu, Gpu = gpu };
        }

        // Runs off the UI thread. Reads only the snapshot taken on the UI thread.
        // withNv: send the NVIDIA clocks too. The answers are in the snapshot's texts.
        void Send(bool dry, PlSnapshot snap, bool withNv)
        {
            var rows = snap.Rows;
            var cpuText = new StringBuilder();
            var gpuText = new StringBuilder(snap.Held);
            string order = CheckOrder(rows, snap.Entries);
            if (order != null)
            {
                Log.Warn("Processor power limits not sent: " + order);
                cpuText.Append("Nothing was sent: " + order);
                // The GPU's limits have nothing to do with it.
                rows = rows.Where(r => PlFile.IsGpu(r.Key)).ToList();
                snap.Cpu = false;
            }
            SendRows(dry, snap, rows, withNv, cpuText, gpuText);
            snap.CpuText = cpuText.Length > 0 ? cpuText.ToString() : Loc.T("Nothing is ticked.");
            snap.GpuText = gpuText.Length > 0 ? gpuText.ToString() : Loc.T("Nothing is ticked.");
        }

        void SendRows(bool dry, PlSnapshot snap, List<PlRow> rows, bool withNv, StringBuilder cpuText, StringBuilder gpuText)
        {
            var acpi = _w.Engine.Acpi;
            var ticked = rows.Where(r => { PlEntry x; return snap.Entries.TryGetValue(r.Key, out x) && x.Use; }).ToList();
            if (ticked.Count == 0) return;
            // Asked before the new values are noted. The watch switches the raised offsets off at the next tick.
            if (withNv && !dry && GpuDriverWatch.Found())
            {
                _applied = false;
                _nvSent = "";
                foreach (var t in new[] { cpuText, gpuText }) t.Append("Nothing was sent: Windows has just restarted the graphics driver.");
                return;
            }
            // Armed before the first write: a crash during or right after it must be put down to these limits.
            bool before = TuningGuard.LimitsActive, maybeSent = false;
            if (!dry && !TuningGuard.LimitsSending(PlFile.Merge(TuningGuard.LimitsText, string.Join(", ", ticked.Select(r => r.Title + " " + Snap(r, snap.Entries[r.Key].Value) + " " + r.Unit)), snap.Cpu, snap.Gpu)))
            {
                // Tried again at the next check.
                _applied = false;
                if (withNv) _nvSent = "";
                bool zero = withNv && SendZeroOffsets(snap, gpuText);
                foreach (bool gpu in ticked.Select(r => PlFile.IsGpu(r.Key)).Distinct()) (gpu ? gpuText : cpuText).Append((gpu && zero ? "Nothing else was sent: " : "Nothing was sent: ") + Loc.T(TuningGuard.NoMarker) + ".");
                return;
            }
            if (withNv) _nvZero = "";
            if (withNv && !dry) maybeSent |= SendNv(snap, gpuText);
            foreach (var r in ticked)
            {
                if (IsNv(r) && !dry) continue;
                var sb = PlFile.IsGpu(r.Key) ? gpuText : cpuText;
                var e = snap.Entries[r.Key];
                int v = Snap(r, e.Value);
                if (dry)
                {
                    Log.Info("[DRYRUN] Would set " + r.Title + " to " + v + " " + r.Unit);
                    sb.Append(r.Title + " " + v + " " + r.Unit + ": dry run, not sent. ");
                    continue;
                }
                string answer;
                if (IsIntel(r))
                {
                    // Both limits are in one register and go together; the first ticked row sends them.
                    if (ticked.First(IsIntel) != r) continue;
                    var both = ticked.Where(IsIntel).ToList();
                    Func<string, int?> watts = k => both.Where(x => x.Key == k).Select(x => (int?)Snap(x, snap.Entries[k].Value)).FirstOrDefault();
                    bool sent;
                    answer = IntelCpu.Shared.SetLimits(watts(Pl1), watts(Pl2), out sent);
                    maybeSent |= sent;
                    string words = string.Join(", ", both.Select(x => x.Title + " " + watts(x.Key) + " W"));
                    Log.Info(words + ": " + answer);
                    sb.Append(words + ": " + answer + ". ");
                    continue;
                }
                if (r.Smu.HasValue)
                {
                    var res = RyzenSmu.Shared.SetLimit(r.Smu.Value, v);
                    answer = RyzenSmu.Text(res);
                    maybeSent |= !RyzenSmu.LimitNotSent(r.Smu.Value, res);
                    if (res == SmuResult.Ok) _sent[r.Key] = v;
                }
                else
                {
                    // The last check before the firmware: refused, never clamped.
                    if (!AsusLimitRules.Allowed(r.Id, v, _asusLimits, (int?)_gpuExtra)) { answer = "refused, outside the range of this laptop"; }
                    else if (!_asusFirmware || !acpi.TryOpen()) { answer = "ASUS firmware not available"; }
                    else
                    {
                        int res = acpi.DeviceSet(r.Id, v);
                        maybeSent = true;
                        answer = res == 1 ? "accepted" : "answer " + res;
                        if (res == 1) _sent[r.Key] = v;
                    }
                }
                Log.Info(r.Title + " set to " + v + " " + r.Unit + ": " + answer);
                sb.Append(r.Title + " " + v + " " + r.Unit + ": " + answer + ". ");
            }
            // Every limit was refused: a crash from now on has nothing to do with them.
            if (!dry && !before && !maybeSent) TuningGuard.LimitsNotSent();
        }

        // The offsets of 0 sent without the marker, and when. Not sent again at every check: each write wakes the GPU.
        string _nvZero = "";
        DateTime _nvZeroAt = DateTime.MinValue;

        // Without the crash guard's marker only a clock offset back to 0 is sent. True when the driver was asked.
        bool SendZeroOffsets(PlSnapshot snap, StringBuilder sb)
        {
            var zero = new PlSnapshot { Rows = snap.Rows, Entries = snap.Entries.Where(x => { int? v = NvValue(snap, x.Key); return v.HasValue && PowerRules.WithoutMarker(x.Key, v.Value); }).ToDictionary(x => x.Key, x => x.Value) };
            string key = NvKey(zero);
            if (key.Length == 0 || (key == _nvZero && !(_nvFailed && DateTime.UtcNow - _nvZeroAt >= TimeSpan.FromMinutes(5)))) return false;
            if (!SendNv(zero, sb)) return false;
            _nvZero = key;
            _nvZeroAt = DateTime.UtcNow;
            if (_nvFailed) return true;
            // At 0 there is nothing left to set back, and a crash from now on has nothing to do with them.
            foreach (var k in zero.Entries.Keys) _nvActive.Remove(k);
            if (!_nvActive.Contains("NV_Core") && !_nvActive.Contains("NV_Mem")) TuningGuard.ClocksReset();
            return true;
        }

        static int? NvValue(PlSnapshot snap, string key)
        {
            var r = snap.Rows.FirstOrDefault(x => x.Key == key);
            PlEntry e;
            return r != null && snap.Entries.TryGetValue(key, out e) && e.Use ? Snap(r, e.Value) : (int?)null;
        }

        static string NvKey(PlSnapshot snap)
        {
            var on = new[] { "NV_Limit", "NV_Core", "NV_Mem", "NV_Power" }.Select(k => new { k, v = NvValue(snap, k) }).Where(x => x.v.HasValue).ToList();
            return string.Join(" ", on.Select(x => x.k + "=" + x.v));
        }

        // Off the UI thread; only one send runs at a time (_busy). True when the driver may have taken a value.
        bool SendNv(PlSnapshot snap, StringBuilder sb)
        {
            int? limit = NvValue(snap, "NV_Limit"), core = NvValue(snap, "NV_Core"), mem = NvValue(snap, "NV_Mem"), power = NvValue(snap, "NV_Power");
            if (core.HasValue && NvidiaClocks.CurveInUse)
            {
                core = null;
                sb.Append(ExtraRules.CoreOffsetName + ": not sent, because the GPU undervolt curve sets the core clocks. ");
            }
            if (!limit.HasValue && !core.HasValue && !mem.HasValue && !power.HasValue) return false;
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
                string answer = NvidiaClocks.SetLimit(limit);
                if (answer == "accepted") _sent["NV_Limit"] = limit.Value;
                say("NVIDIA core clock limit " + limit + " MHz", answer);
            }
            if (power.HasValue)
            {
                _nvActive.Add("NV_Power");
                say("NVIDIA power limit " + power + " W", NvidiaPower.SetLimit(power));
            }
            return true;
        }

        bool GpuOff()
        {
            var acpi = _w.Engine.Acpi;
            return _w.Engine.Power.DgpuOff || (!SystemCheck.NoAsus && acpi.IsOpen && acpi.DeviceGet(AsusAcpi.DEV_GPU_ECO) == 1);
        }

        // Clocks that are in the driver but switched off here go back to the default. Undoing RogControl's own write, so also in
        // dry run and while the limits are off.
        void ResetNv(HashSet<string> keep)
        {
            var gone = _nvActive.Where(k => !keep.Contains(k)).ToList();
            if (gone.Count == 0) return;
            bool core = gone.Contains("NV_Core"), mem = gone.Contains("NV_Mem"), limit = gone.Contains("NV_Limit"), power = gone.Contains("NV_Power");
            // What did not go back stays on the list and is tried again.
            bool offsetsBack = true, limitBack = true, powerBack = true;
            // Eco has cleared them already.
            if (GpuOff()) { if (limit) { NvidiaClocks.ForgetLimit(); int old; _sent.TryRemove("NV_Limit", out old); } }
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
                    int old;
                    if (limitBack) _sent.TryRemove("NV_Limit", out old);
                }
                if (power)
                {
                    string answer = NvidiaPower.SetLimit(null);
                    Log.Info("NVIDIA power limit back to the card's own: " + answer);
                    powerBack = answer == "accepted";
                }
            }
            foreach (var k in gone) if (k == "NV_Limit" ? limitBack : k == "NV_Power" ? powerBack : offsetsBack) _nvActive.Remove(k);
            // A crash or driver restart from now on has nothing to do with them.
            if (!_nvActive.Contains("NV_Core") && !_nvActive.Contains("NV_Mem")) TuningGuard.ClocksReset();
            _nvResetFailed = offsetsBack && limitBack && powerBack ? DateTime.MinValue : DateTime.UtcNow;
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
            foreach (var chain in new[] { new[] { "A3", "A0", "C1" }, new[] { "SMU_Stapm", "SMU_Slow", "SMU_Fast" }, new[] { Pl1, Pl2 } })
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

        // The NVIDIA driver gave no answer at start (Eco, no driver yet): asked again while the GPU is on, at most every 5 minutes.
        // Beside the sending, which leaves the row out until then.
        async Task FitGpuRowLater()
        {
            if (!_asusFirmware || _gpuRowKnown || _gpuRowNever || _fitting || DateTime.UtcNow < _gpuRowNext || !_w.Engine.GpuOk || _w.Engine.Power.DgpuOff) return;
            lock (_shown) if (_shown.All(x => x.Key != "98")) return;
            _gpuRowNext = DateTime.UtcNow.AddMinutes(5);
            _fitting = true;
            try
            {
                int max = -1, baseW = -1;
                await Task.Run(() => { max = GpuMaxPowerW(); baseW = _w.Engine.Acpi.DeviceGet(GpuBase); });
                FitGpuRow(max, baseW);
            }
            catch (Exception ex) { Log.Warn("NVIDIA GPU extra power: " + ex.Message); }
            finally { _fitting = false; }
        }

        async Task Tick()
        {
            var s = _w.Engine.Settings;
            if (_busy) return;
            var _ = FitGpuRowLater();
            bool cpu = PowerLimitStore.Data.On(false), gpu = PowerLimitStore.Data.On(true);
            if (_nvActive.Count > 0)
            {
                var keep = new HashSet<string>(PowerLimitStore.Data.Entries.Where(x => gpu && x.Value != null && x.Value.Use && !Held(x.Key, x.Value)).Select(x => x.Key));
                if (_nvActive.Any(k => !keep.Contains(k)) && DateTime.UtcNow - _nvResetFailed >= TimeSpan.FromMinutes(5))
                {
                    _busy = true;
                    try { await Task.Run(() => ResetNv(keep)); }
                    finally { _busy = false; }
                }
            }
            if (!gpu) _nvSent = "";
            if ((!cpu && !gpu) || s.DryRun) return;
            if (!TuningGuard.LimitsAllowed(s.UvCrashGuard, s.UvStartDelayMinutes)) return;
            var snap = Snapshot(cpu, gpu);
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
                await Task.Run(() => Send(false, snap, withNv));
                string at = DateTime.Now.ToString("HH:mm:ss") + ". ";
                if (cpu) _status.Text = Loc.T("Checked at") + " " + at + snap.CpuText;
                if (gpu) _gpuStatus.Text = Loc.T("Checked at") + " " + at + snap.GpuText;
                ReadAgain();
            }
            finally { _busy = false; }
        }
    }
}
