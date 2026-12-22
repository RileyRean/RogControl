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

        public Support MidFan, LocalDimming, Overdrive, Mux, Eco, FirmwareMode, ChargerType, Nvidia, Battery, Lighting, RateSwitching, SaverOnAc;
        public List<int> Rates = new List<int>();
        public DateTime At = DateTime.MinValue;

        // The last finished check; before the first one everything is Unknown. A finished check is never changed.
        public static SystemCheck Now { get { return _now; } }
        static volatile SystemCheck _now = new SystemCheck();

        // Raised on a pool thread after every check.
        public static event Action Changed;

        static readonly object Gate = new object();
        static Engine _e;
        static int _displayEvents;

        // Off the UI thread, so the check never delays the start.
        public static void Start(Engine e)
        {
            _e = e;
            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
            Task.Run(() => Run("at start"));
        }

        public static void Stop() { SystemEvents.DisplaySettingsChanged -= OnDisplayChanged; }

        // Another screen, resolution or refresh rate. Windows raises this several times in a row: only the last one counts.
        static async void OnDisplayChanged(object sender, EventArgs a)
        {
            int mine = Interlocked.Increment(ref _displayEvents);
            await Task.Delay(1500).ConfigureAwait(false);
            if (mine == Volatile.Read(ref _displayEvents)) Run(null);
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
                    if (why != null) Log.Info("Hardware check " + why + ": " + c.Summary());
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
                Func<uint, Support> has = id => SupportRules.FromFirmware(open, open ? acpi.DeviceGet(id) : int.MinValue);
                MidFan = has(AsusAcpi.DEV_MID_FAN_SPEED);
                LocalDimming = SupportRules.Any(has(DevMiniLed1), has(DevMiniLed2));
                Overdrive = SupportRules.FromFlag(open, open ? acpi.DeviceGet(DevOverdriveSupport) : int.MinValue);
                Mux = has(AsusAcpi.DEV_GPU_MUX);
                Eco = has(AsusAcpi.DEV_GPU_ECO);
                FirmwareMode = has(AsusAcpi.DEV_PERF_MODE);
                ChargerType = has(AsusAcpi.DEV_CHARGER_MODE);
            });
            Part("NVIDIA GPU", () => Nvidia = FindNvidia());
            Part("battery", () => Battery = e.Batt.Read().Present ? Support.Yes : Support.No);
            Part("keyboard", () =>
            {
                int all, lighting;
                KeyboardLightingService.Count(out all, out lighting);
                Lighting = SupportRules.Lighting(all, lighting);
            });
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

        // Looks for a display adapter of NVIDIA (PCI vendor 10DE) among the devices Windows knows. In Eco mode the GPU is switched
        // off and Windows does not list it as present, but it stays in this list, so Eco never makes it look missing.
        static Support FindNvidia()
        {
            using (var pci = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\PCI"))
            {
                if (pci == null) return Support.Unknown;
                foreach (var id in pci.GetSubKeyNames().Where(n => n.StartsWith("VEN_10DE", StringComparison.OrdinalIgnoreCase)))
                    using (var dev = pci.OpenSubKey(id))
                        foreach (var inst in dev == null ? new string[0] : dev.GetSubKeyNames())
                            using (var k = dev.OpenSubKey(inst))
                                if (k != null && string.Equals(k.GetValue("ClassGUID") as string, "{4d36e968-e325-11ce-bfc1-08002be10318}", StringComparison.OrdinalIgnoreCase)) return Support.Yes;
            }
            return Support.No;
        }

        public static string RatesText(List<int> rates)
        {
            return rates.Count == 0 ? "" : string.Join(", ", rates.OrderByDescending(r => r)) + " Hz";
        }

        // For the card 'What this laptop supports', in the order of the window. English names; the card translates them.
        public List<Row> Rows()
        {
            return new List<Row>
            {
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
                R("Keyboard lighting", Lighting)
            };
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
