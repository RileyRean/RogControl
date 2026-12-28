using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace RogControl.Services
{
    // What this laptop and the screen in use can do. Read once at every start of RogControl (also the first one after setup),
    // again when Windows reports a display change, and with 'Check again' (Settings, App). It only reads: nothing is written to
    // the firmware, the keyboard or Windows, so it also runs in dry run. The views hide what is missing (Changed); a feature
    // that could not be checked stays visible. Hiding never changes a saved setting.
    // ATKACPI ids as in G-Helper (AsusACPI.cs), the same ones the cards use.
    public sealed class SystemCheck
    {
        public const uint DevMiniLed1 = 0x0005001E, DevMiniLed2 = 0x0005002E, DevOverdriveSupport = 0x00050020;

        public sealed class Row
        {
            public string Name;
            public Support State;
            public string Detail = "";
        }

        public Support Asus, Nvidia, Undervolt, PerCoreCurve, VoltageOffset, CpuLimits, MidFan, LocalDimming, Overdrive, Mux, Eco, FirmwareMode, ChargerType, Battery, Lighting, KeyboardLevel, RateSwitching, SaverOnAc;
        // Laptops of other makers (MakerLaptop.cs); all No on an ASUS one.
        public Support Maker, MakerFans, MakerModes, MakerFullFans, MakerBattery;
        public string MakerName = "";
        public Support IgpuMemory, OptimalBrightness, StatusLed, BootSound, TouchPad, RogKey;
        public List<int> Rates = new List<int>();
        public string Cpu = "", Gpus = "";
        public DateTime At = DateTime.MinValue;

        // The last finished check; before the first one everything is Unknown. A finished check is never changed.
        public static SystemCheck Now { get { return _now; } }
        static volatile SystemCheck _now = new SystemCheck();

        // Certainly no ASUS laptop, so nothing meant for its firmware or keyboard is sent. Also right before the first check is done.
        public static bool NoAsus { get { return PcInfo.Asus == Support.No && _now.Asus != Support.Yes; } }

        // Raised on a pool thread after every check.
        public static event Action Changed;

        static readonly object Gate = new object();
        static Engine _e;
        static int _displayEvents;
        static volatile bool _stopped;

        // Off the UI thread, so the check never delays the start.
        public static void Start(Engine e)
        {
            _e = e;
            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
            Task.Run(async () =>
            {
                Run("at start");
                // A laptop of another maker whose interface did not answer everything, for example WMI right after logon: once more.
                if (!e.Maker.Incomplete) return;
                await Task.Delay(30000).ConfigureAwait(false);
                if (!_stopped) Run("once more, because the laptop did not answer every call");
            });
        }

        public static void Stop() { _stopped = true; SystemEvents.DisplaySettingsChanged -= OnDisplayChanged; }

        // Another screen, resolution or refresh rate. Windows raises this several times in a row: only the last one counts.
        static async void OnDisplayChanged(object sender, EventArgs a)
        {
            int mine = Interlocked.Increment(ref _displayEvents);
            // At once for the log, because a rate that is back after a second is a blink too.
            Watch(false);
            await Task.Delay(1500).ConfigureAwait(false);
            if (mine != Volatile.Read(ref _displayEvents)) return;
            Watch(true);
            Run(null);
        }

        static void Watch(bool reported)
        {
            try { var e = _e; if (e != null && !_stopped) e.Display.Watch(reported); }
            catch (Exception ex) { Log.Debug("Screen change not read: " + ex.Message); }
        }

        // why = null: only the screen is read again, the rest is taken from the last check.
        public static void Run(string why)
        {
            var e = _e;
            if (e == null) return;
            try
            {
                lock (Gate)
                {
                    var old = _now;
                    var c = why == null ? (SystemCheck)old.MemberwiseClone() : new SystemCheck();
                    if (why != null) c.ReadLaptop(e);
                    c.ReadScreen(e);
                    c.At = DateTime.Now;
                    _now = c;
                    if (why != null) Log.Info("Hardware check " + why + " (" + (PcInfo.Desktop ? "desktop" : "laptop") + ", role " + PcInfo.Role + ", lid " + (PcInfo.Lid ? "yes" : "no") + "): " + c.Summary());
                    else if (!c.Rates.SequenceEqual(old.Rates)) Log.Info("Display changed: the main screen offers " + RatesText(c.Rates));
                }
            }
            catch (Exception ex) { Log.Warn("Hardware check failed: " + ex.Message); return; }
            var h = Changed;
            if (h == null) return;
            foreach (Action a in h.GetInvocationList())
            {
                try { a(); }
                catch (Exception ex) { Log.Warn("Hardware check: a view failed: " + ex.Message); }
            }
        }

        void ReadLaptop(Engine e)
        {
            // Each part on its own: one that fails stays Unknown.
            Part("firmware", () =>
            {
                var acpi = e.Acpi;
                bool open = acpi.TryOpen();
                Func<uint, Support> raw = id => SupportRules.FromFirmware(open, open ? acpi.DeviceGet(id) : int.MinValue);
                Asus = SupportRules.Asus(PcInfo.Maker, open, PcInfo.Desktop, PcInfo.Desktop ? SupportRules.Any(raw(AsusAcpi.DEV_PERF_MODE), raw(AsusAcpi.DEV_VIVO_MODE)) : Support.No);
                Func<uint, Support> has = id => SupportRules.WithAsus(Asus, raw(id));
                MidFan = has(AsusAcpi.DEV_MID_FAN_SPEED);
                LocalDimming = SupportRules.Any(has(DevMiniLed1), has(DevMiniLed2));
                Overdrive = SupportRules.WithAsus(Asus, SupportRules.FromFlag(open, open ? acpi.DeviceGet(DevOverdriveSupport) : int.MinValue));
                Mux = has(AsusAcpi.DEV_GPU_MUX);
                Eco = has(AsusAcpi.DEV_GPU_ECO);
                FirmwareMode = SupportRules.Any(has(AsusAcpi.DEV_PERF_MODE), has(AsusAcpi.DEV_VIVO_MODE));
                ChargerType = has(AsusAcpi.DEV_CHARGER_MODE);
                OptimalBrightness = has(AsusAcpi.DEV_OPTIMAL_BRIGHTNESS);
                StatusLed = has(AsusAcpi.DEV_STATUS_LED);
                BootSound = has(AsusAcpi.DEV_BOOT_SOUND);
                var vram = open ? acpi.DeviceGetBytes(AsusAcpi.DEV_VRAM) : null;
                IgpuMemory = SupportRules.WithAsus(Asus, vram == null ? Support.Unknown : VramOptions.Parse(vram).Values.Length > 0 ? Support.Yes : Support.No);
            });
            Part("other makers", () =>
            {
                // Failed calls count as No (a card would have nothing to show) and are logged; Start and 'Check again' look again.
                // These interfaces belong to laptops; the same makers also sell desktops and main boards.
                if (Asus == Support.No && !PcInfo.Desktop) e.Maker.Open(PcInfo.Ids, new MakerFirmware());
                var l = e.Maker.Laptop;
                Func<bool, Support> yes = v => v ? Support.Yes : Support.No;
                Maker = yes(l != null);
                MakerFans = yes(l != null && l.HasFans);
                MakerModes = yes(l != null && l.HasModes);
                MakerFullFans = yes(l != null && l.HasFullFans);
                MakerBattery = yes(l != null && l.BatteryLimits.Length > 0);
                MakerName = l == null ? "" : l.Brand;
            });
            Part("graphics", () =>
            {
                var g = GpuAdapters.Refresh();
                Nvidia = g.Nvidia;
                Gpus = string.Join(", ", g.Names);
            });
            Part("processor", () =>
            {
                Cpu = CpuTopology.Describe();
                var smu = RyzenSmu.Shared;
                bool amd = RyzenSmu.IsAmd();
                Undervolt = SupportRules.Smu(amd, smu.Ready, smu.CanCurve);
                // One offset per core, which the core tests need: only where the core numbers of the chip are certain.
                PerCoreCurve = Undervolt == Support.Yes && smu.PerCoreProblem != null ? Support.No : Undervolt;
                CpuLimits = SupportRules.Smu(amd, smu.Ready, smu.CanLimits);
                bool intel = IntelCpu.IsIntel();
                var cpu = intel ? IntelCpu.Shared : null;
                VoltageOffset = SupportRules.Smu(intel, intel && cpu.Ready, intel && cpu.CanUndervolt);
                if (intel) CpuLimits = SupportRules.Smu(true, cpu.Ready, cpu.CanLimits);
                if (intel && cpu.Name.Length > 0) Cpu = cpu.Name + ", " + Cpu;
                else if (smu.CpuName.Length > 0) Cpu = smu.CpuName + ", " + Cpu;
            });
            Part("battery", () => Battery = e.Batt.Read().Present ? Support.Yes : Support.No);
            Part("keyboard", () =>
            {
                int all, lighting;
                KeyboardLightingService.Count(out all, out lighting);
                Lighting = SupportRules.Lighting(Asus, all, lighting);
                // The backlight level goes through the same interface that reports the ROG key.
                RogKey = KeyboardLevel = SupportRules.RogKey(Asus, all, KeyboardLightingService.InputCount());
            });
            Part("touch pad", () => TouchPad = SupportRules.TouchPad(RogControl.Services.TouchPad.Present(), RogControl.Services.TouchPad.Enabled.HasValue, Battery));
            SaverOnAc = PowerNative.EnergySaverWorksOnAc ? Support.Yes : Support.No;
        }

        void ReadScreen(Engine e)
        {
            Rates = new List<int>();
            Part("screen", () =>
            {
                if (!e.Display.ReadModes(true)) return;
                Rates = e.Display.Rates.ToList();
            });
            RateSwitching = SupportRules.Switching(Rates);
        }

        static void Part(string what, Action read)
        {
            try { read(); }
            catch (Exception ex) { Log.Debug("Hardware check, " + what + ": " + ex.Message); }
        }

        public static string RatesText(List<int> rates)
        {
            return rates.Count == 0 ? "" : string.Join(", ", rates.OrderByDescending(r => r)) + " Hz";
        }

        // For the card 'What this laptop supports', in the order of the window. English names; the card translates them.
        public List<Row> Rows()
        {
            var rows = new List<Row>
            {
                R("Processor", Cpu.Length > 0 ? Support.Yes : Support.Unknown, Cpu),
                R("Graphics", Gpus.Length > 0 ? Support.Yes : Support.Unknown, Gpus),
                IntelCpu.IsIntel() ? R("Undervolt (voltage offset)", VoltageOffset) : R("Undervolt (Curve Optimizer)", Undervolt),
                R(IntelCpu.IsIntel() ? "Intel processor power limits" : "AMD processor power limits", CpuLimits),
                R("ASUS firmware", Asus),
                R("Refresh rate switching", RateSwitching, RatesText(Rates)),
                R("Energy saver while plugged in", SaverOnAc),
                R("ASUS firmware mode", FirmwareMode),
                R("NVIDIA GPU", Nvidia),
                R("Eco (NVIDIA GPU off)", Eco),
                R("GPU mode switch (MUX)", Mux),
                R("Third (mid) fan", MidFan),
                R("Local dimming (Mini-LED)", LocalDimming),
                R("Panel overdrive", Overdrive),
                R("Battery", Battery),
                R("USB-C charger detection", ChargerType),
                R("Keyboard lighting", Lighting),
                R("Keyboard light level", KeyboardLevel),
                R("Touch pad switch", TouchPad),
                R("ROG key", RogKey),
                R("Memory for the AMD graphics", IgpuMemory),
                R("Optimal display brightness", OptimalBrightness),
                R("Status LEDs", StatusLed),
                R("Boot sound", BootSound)
            };
            // On a PC that is not an ASUS laptop one row says so, instead of a list of the parts only ASUS laptops have.
            if (Asus == Support.No)
            {
                var asusOnly = new[] { "ASUS firmware mode", "Eco (NVIDIA GPU off)", "GPU mode switch (MUX)", "Third (mid) fan", "Local dimming (Mini-LED)", "Panel overdrive", "USB-C charger detection", "Keyboard lighting", "Keyboard light level", "ROG key", "Memory for the AMD graphics", "Optimal display brightness", "Status LEDs", "Boot sound" };
                rows.RemoveAll(r => asusOnly.Contains(r.Name) || (PcInfo.Desktop && r.Name == "Battery" && r.State == Support.No));
                if (Maker != Support.Yes) rows.Insert(5, R("Fan control", Support.No));
            }
            // Only where another maker's interface was found, so the list of an ASUS laptop stays as it is.
            if (Maker == Support.Yes)
                rows.InsertRange(5, new[]
                {
                    R("Laptop of another maker", Maker, MakerName),
                    R("Fan speeds from the laptop", MakerFans),
                    R("Laptop's own power modes", MakerModes),
                    R("Fans at full speed", MakerFullFans),
                    R("Battery limit of the laptop", MakerBattery)
                });
            return rows;
        }

        static Row R(string name, Support state, string detail = "") { return new Row { Name = name, State = state, Detail = detail }; }

        // One line for the log and the Diagnostics report.
        public string Summary()
        {
            if (At == DateTime.MinValue) return "not finished yet";
            Func<Support, string> names = st => { var l = Rows().Where(r => r.State == st).Select(r => r.Name + (r.Detail.Length > 0 ? " (" + r.Detail + ")" : "")).ToList(); return l.Count == 0 ? "none" : string.Join(", ", l); };
            return "available: " + names(Support.Yes) + "; not available (hidden): " + names(Support.No) + "; could not be checked: " + names(Support.Unknown);
        }
    }
}
