using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using RogControl.Services;

namespace RogControl
{
    // Laptop and Automation: the extras G-Helper has under 'Extra' (its Extra.cs). Every switch here acts at once.

    // Settings the ASUS firmware keeps itself, in one card for each place (Views/Places.cs): memory for the AMD graphics,
    // display brightness, and lights and sound. A row the firmware does not answer is not shown.
    public class FirmwareExtrasCard : Border
    {
        public enum Part { Graphics, Screen, LightsAndSound }

        // Order of the list; the setting is the index minus 1 (-1 leave alone, 0 off, 1 on, 2 on battery only).
        static readonly string[] BrightnessChoices = { "Leave it alone", "Off", "On", "On battery only" };

        readonly MainWindow _w;
        readonly ComboBox _memory = new ComboBox { Width = 140, Margin = new Thickness(0, 0, 8, 0) };
        readonly Button _setMemory = new Button { Content = "Set" };
        readonly ComboBox _brightness = new ComboBox { Width = 180 };
        readonly CheckBox _bootSound = Ui.Check("Boot sound");
        readonly CheckBox _led = Ui.Check("Status LEDs");
        readonly StackPanel _memoryRow, _brightnessRow;
        readonly TextBlock _status = Ui.Status();
        VramOptions _options = new VramOptions();
        bool _loading;

        public FirmwareExtrasCard(MainWindow w, Part part)
        {
            _w = w;
            GeneralExtras.Style(this);
            foreach (var c in BrightnessChoices) _brightness.Items.Add(new ComboBoxItem { Content = c });
            _memoryRow = Ui.Stack(
                Ui.Row("Memory for the AMD graphics", _memory, _setMemory),
                Now.Line(() => new { InUse = GpuAdapters.AmdMemoryMb(), Firmware = Options() }, v => MemoryNow(v.InUse, v.Firmware)),
                Ui.Note("Taken from the laptop's RAM. Auto lets the firmware decide. It counts from the next restart."));
            _brightnessRow = Ui.Stack(
                Ui.Row("Optimal display brightness", _brightness),
                Now.Line(() => Firmware(AsusAcpi.DEV_OPTIMAL_BRIGHTNESS), v => Loc.T(NowRules.OnOff(v))),
                Ui.Note("The screen dims itself to save power, depending on what it shows."));
            _setMemory.Click += (s, a) => SetMemory();
            _brightness.SelectionChanged += (s, a) =>
            {
                if (_loading || _brightness.SelectedIndex < 0) return;
                _w.Engine.Settings.OptimalBrightness = _brightness.SelectedIndex - 1;
                _w.Engine.SettingsChanged();
            };
            _bootSound.Click += (s, a) => Switch(_bootSound, "Boot sound", AsusAcpi.DEV_BOOT_SOUND, 1);
            _led.Click += (s, a) => Switch(_led, "Status LEDs", AsusAcpi.DEV_STATUS_LED, 7);
            Child = part == Part.Graphics ? Ui.Stack(Ui.Title("AMD graphics"), _memoryRow, _status)
                : part == Part.Screen ? Ui.Stack(Ui.Title("Optimal brightness"), Ui.AtOnce(), _brightnessRow, _status)
                : Ui.Stack(Ui.Title("Lights and sound"), Ui.AtOnce(), _bootSound, _led,
                    Now.Line(() => new { Sound = Firmware(AsusAcpi.DEV_BOOT_SOUND), Led = Firmware(AsusAcpi.DEV_STATUS_LED) },
                        v => Loc.F("boot sound {0}, status LEDs {1}", Loc.T(NowRules.OnOff(v.Sound) ?? "not reported"), Loc.T(NowRules.OnOff(v.Led) ?? "not reported")), 5, 50),
                    _status);
            SettingsEvents.Replaced += Load;
            SystemCheck.Changed += () => Dispatcher.BeginInvoke(new Action(Load));
            Load();
        }

        static Visibility Shown(Support s) { return s == Support.No ? Visibility.Collapsed : Visibility.Visible; }

        // null: the firmware does not say.
        int? Firmware(uint id)
        {
            var acpi = _w.Engine.Acpi;
            int v = acpi.TryOpen() ? acpi.DeviceGet(id) : -1;
            return v >= 0 ? v : (int?)null;
        }

        VramOptions Options()
        {
            var acpi = _w.Engine.Acpi;
            return VramOptions.Parse(acpi.TryOpen() ? acpi.DeviceGetBytes(AsusAcpi.DEV_VRAM) : null);
        }

        // The size in use since the last start, and the one after the next restart when the firmware names another.
        static string MemoryNow(long? inUse, VramOptions firmware)
        {
            if (inUse == null) return firmware.Current > 0 ? Loc.F("{0} set in the firmware", firmware.Label(firmware.Current)) : null;
            var next = NowRules.MemoryNext(inUse, firmware.Current, firmware.UnitMb);
            return next == null ? Loc.F("{0} in use", NowRules.Memory(inUse.Value)) : Loc.F("{0} in use, {1} from the next restart", NowRules.Memory(inUse.Value), NowRules.Memory(next.Value));
        }

        void Load()
        {
            var c = SystemCheck.Now;
            var acpi = _w.Engine.Acpi;
            bool open = acpi.TryOpen();
            _loading = true;
            try
            {
                _memoryRow.Visibility = Shown(c.IgpuMemory);
                _brightnessRow.Visibility = Shown(c.OptimalBrightness);
                _bootSound.Visibility = Shown(c.BootSound);
                _led.Visibility = Shown(c.StatusLed);
                _brightness.SelectedIndex = _w.Engine.Settings.OptimalBrightness + 1;
                _bootSound.IsChecked = open && acpi.DeviceGet(AsusAcpi.DEV_BOOT_SOUND) == 1;
                _led.IsChecked = open && acpi.DeviceGet(AsusAcpi.DEV_STATUS_LED) > 0;
                _bootSound.IsEnabled = _led.IsEnabled = open;

                _options = Options();
                _memory.Items.Clear();
                foreach (int v in _options.Values) _memory.Items.Add(new ComboBoxItem { Content = _options.Label(v) });
                // Some firmware answers 0 for the current value; then the one RogControl sent last counts, as in G-Helper.
                int now = _options.Current != 0 ? _options.Current : _w.Engine.Settings.IgpuMemory;
                _memory.SelectedIndex = Array.IndexOf(_options.Values, now);
                _memory.IsEnabled = _setMemory.IsEnabled = _options.Values.Length > 0;
            }
            finally { _loading = false; }
        }

        void SetMemory()
        {
            if (_memory.SelectedIndex < 0 || _memory.SelectedIndex >= _options.Values.Length) return;
            int v = _options.Values[_memory.SelectedIndex];
            string label = _options.Label(v);
            if (_w.Engine.Settings.DryRun) { Log.Info("[DRYRUN] Would set the memory for the AMD graphics to " + label); _status.Text = Loc.T("Dry run is on, so nothing was changed."); return; }
            if (MessageBox.Show(Loc.F("Reserve {0} of the RAM for the AMD graphics? Windows and programs have that much less, and it counts from the next restart.", label),
                Loc.T("Memory for the AMD graphics"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            int r = _w.Engine.Acpi.DeviceSet(AsusAcpi.DEV_VRAM, v);
            Log.Info("Memory for the AMD graphics set to " + label + " (" + v + "): firmware answered " + r);
            if (r == 1) { _w.Engine.Settings.IgpuMemory = v; _w.Engine.SettingsChanged(); }
            _status.Text = r == 1 ? Loc.T("Saved. Restart the laptop to use it.") : Loc.F("The firmware did not accept it (answer {0}).", r);
        }

        void Switch(CheckBox box, string name, uint id, int onValue)
        {
            bool on = box.IsChecked == true;
            if (_w.Engine.Settings.DryRun)
            {
                box.IsChecked = !on;
                Log.Info("[DRYRUN] Would switch " + name + " " + (on ? "on" : "off"));
                _status.Text = Loc.T("Dry run is on, so nothing was changed.");
                return;
            }
            int r = _w.Engine.Acpi.DeviceSet(id, on ? onValue : 0);
            Log.Info(name + " switched " + (on ? "on" : "off") + ": firmware answered " + r);
            _status.Text = r == 1 ? "" : Loc.F("The firmware did not accept it (answer {0}).", r);
            if (r != 1) box.IsChecked = !on;
        }
    }

    // Laptop, Battery and sleep: what Windows does with the lid closed and while it sleeps (Services/WindowsPower.cs).
    public class SleepLidCard : Border
    {
        readonly MainWindow _w;
        readonly CheckBox _lid = Ui.Check("Keep running with the lid closed while plugged in with an external screen");
        readonly CheckBox _network = Ui.Check(PcInfo.Words("No network while the laptop sleeps (Modern Standby)", "No network while the PC sleeps (Modern Standby)"));
        readonly CheckBox _link = Ui.Check("No PCIe power saving while plugged in");
        readonly TextBox _hibernate = Ui.Number();
        readonly Button _setHibernate = new Button { Content = "Set" };
        readonly TextBlock _status = Ui.Status();
        bool _busy;

        public SleepLidCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            _lid.Click += (s, a) =>
            {
                _w.Engine.Settings.ClamshellMode = _lid.IsChecked == true;
                _w.Engine.SettingsChanged();
            };
            // Windows' usual values, for when the user's own are the same as what the box switches on.
            _network.Click += async (s, a) => await Toggle(_network, WindowsPower.StandbyNetwork, 0, 1, 2);
            _link.Click += async (s, a) => await Toggle(_link, WindowsPower.LinkState, null, 2, null);
            _setHibernate.Click += async (s, a) => await SetHibernate();
            var hibernate = Ui.Row("Hibernate after sleeping on battery for", _hibernate, new TextBlock { Text = "minutes (0 = never)", Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) }, _setHibernate);
            var lidNow = Now.Line(() => WindowsPower.Read(WindowsPower.Lid), v => v == null ? null : Loc.F("closing the lid does: {0}", Now.Plan(v, NowRules.Lid)), 5, 50);
            var hibernateNow = Now.Line(() => WindowsPower.Read(WindowsPower.HibernateAfter), v => v == null ? null : v[1] == 0 ? Loc.T("never") : Loc.F("after {0} minutes", v[1] / 60));
            UIElement[] portable = { _lid, hibernate,
                Ui.Note("Lid: without an external screen, or on battery, your own lid action applies. It also comes back when RogControl closes."),
                Ui.Note("Hibernation writes the memory to the drive and uses no battery at all. It has to be available in Windows."), lidNow, hibernateNow };
            // Network while asleep: only with Modern Standby. An ASUS laptop keeps the row, as before.
            Func<SystemCheck, bool> network = c => PcInfo.ModernStandby || c.Asus != Support.No;
            Child = Ui.Stack(
                Ui.Title(PcInfo.Desktop || !PcInfo.Lid ? "Sleep" : "Sleep and lid"),
                Ui.AtOnce(),
                Ui.Note("They change the active Windows power plan. Unticking a box, or 'Hand control back to Windows', brings your own values back."),
                Ui.Note("To keep the PC from falling asleep for now, use Keep awake at the bottom of the left menu or in the tray panel."),
                _lid,
                lidNow,
                Parts.When(_network, network),
                Parts.When(Now.Line(() => WindowsPower.Read(WindowsPower.StandbyNetwork), v => Now.Plan(v, NowRules.StandbyNetwork), 5, 50), network),
                _link,
                Now.Line(() => WindowsPower.Read(WindowsPower.LinkState), v => Now.Plan(v, NowRules.LinkState), 5, 50),
                hibernate,
                hibernateNow,
                Ui.Advanced(Ui.Stack(
                    portable[2],
                    Parts.When(Ui.Note(PcInfo.Words("Network: saves battery during sleep, but mail and downloads wait until you wake the laptop.", "Network: saves power during sleep, but mail and downloads wait until you wake the PC.")), network),
                    Ui.Note("PCIe: can help against stutter or a drive that drops out, and uses a little more power."),
                    portable[3]), "What these do"),
                _status);
            // A desktop has no lid. With a UPS it can still run on battery, but it does not sleep on it.
            if (PcInfo.Desktop) foreach (var x in portable) x.Visibility = Visibility.Collapsed;
            // Handhelds and tablets: a battery, but no lid.
            else if (!PcInfo.Lid) _lid.Visibility = lidNow.Visibility = portable[2].Visibility = Visibility.Collapsed;
            SettingsEvents.Replaced += Load;
            Load();
        }

        void Load()
        {
            _lid.IsChecked = _w.Engine.Settings.ClamshellMode;
            var n = WindowsPower.Read(WindowsPower.StandbyNetwork);
            _network.IsEnabled = n != null;
            _network.IsChecked = n != null && n[0] == 0 && n[1] == 0;
            var l = WindowsPower.Read(WindowsPower.LinkState);
            _link.IsEnabled = l != null;
            _link.IsChecked = l != null && l[0] == 0;
            var h = WindowsPower.Read(WindowsPower.HibernateAfter);
            _hibernate.IsEnabled = _setHibernate.IsEnabled = h != null;
            _hibernate.Text = h == null ? "" : (h[1] / 60).ToString(CultureInfo.InvariantCulture);
        }

        // Ticked: 0 for plugged in, and for battery too when dcOn is given. Unticked: the user's own values, or the usual ones when
        // those would leave the box ticked.
        async Task Toggle(CheckBox box, WindowsPower.Item item, int? dcOn, int acOff, int? dcOff)
        {
            bool on = box.IsChecked == true;
            await Work(item.Setting + " " + (on ? "off" : "back"), () =>
            {
                if (on) return WindowsPower.Write(item, 0, dcOn);
                bool ok = !WindowsPower.Changed(item) || WindowsPower.Restore(item);
                var now = WindowsPower.Read(item);
                bool still = now != null && now[0] == 0 && (!dcOn.HasValue || now[1] == 0);
                return still ? WindowsPower.Write(item, acOff, dcOff) : ok;
            });
        }

        async Task SetHibernate()
        {
            int m;
            if (!int.TryParse((_hibernate.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out m) || m < 0 || m > 1440) { _status.Text = Loc.T("Type 0 to 1440 minutes."); return; }
            await Work("hibernate on battery after " + m + " min", () => WindowsPower.Write(WindowsPower.HibernateAfter, null, m * 60));
        }

        async Task Work(string what, Func<bool> change)
        {
            if (_busy) { Load(); return; }
            if (_w.Engine.Settings.DryRun) { Log.Info("[DRYRUN] Would change the Windows power plan: " + what); Load(); _status.Text = Loc.T("Dry run is on, so nothing was changed."); return; }
            _busy = true;
            try { _status.Text = await Task.Run(change) ? Loc.T("Done.") : Loc.T("Windows did not accept it. The log has the details."); }
            finally { _busy = false; Load(); }
        }
    }

    // Laptop, System, Services: ASUS' background services, stopped or started as a group (Services/ServiceControl.cs).
    public class AsusServicesCard : Border
    {
        readonly MainWindow _w;
        readonly TextBlock _state = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        readonly TextBlock _names = Ui.Note("");
        readonly Button _stop = new Button { Content = "Stop them" };
        readonly Button _start = new Button { Content = "Start them" };
        List<string> _running;
        int _installed;
        string _error;

        public AsusServicesCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            _stop.Click += async (s, a) =>
            {
                if (!Dry("stop and disable the ASUS services") && MessageBox.Show(
                    Loc.T("Stop and disable the ASUS services? They stay off after a restart, until you press 'Start them'. Armoury Crate and MyASUS stop working, and some Fn keys may too. RogControl does not need them."),
                    Loc.T("ASUS services"), MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes) await Run(AsusServices.StopAll);
            };
            _start.Click += async (s, a) => { if (!Dry("start the ASUS services")) await Run(AsusServices.StartAll); };
            Child = Ui.Stack(
                Ui.Title("ASUS services"),
                Ui.Note("Background programs of Armoury Crate and MyASUS. Armoury Crate can overwrite what RogControl sets; stopping its services prevents that."),
                _state,
                Ui.Buttons(_stop, _start),
                Ui.Advanced(_names, "Which ones are running"));
            Loc.Changed += Show;
            var _ = Run(null);
        }

        bool Dry(string what)
        {
            if (!_w.Engine.Settings.DryRun) return false;
            Log.Info("[DRYRUN] Would " + what);
            _state.Text = Loc.T("Dry run is on, so nothing was changed.");
            return true;
        }

        async Task Run(Action change)
        {
            _stop.IsEnabled = _start.IsEnabled = false;
            _state.Text = Loc.T(change == null ? "Checking..." : "Working...");
            _error = null;
            try
            {
                await Task.Run(() =>
                {
                    if (change != null) change();
                    _running = AsusServices.Running(out _installed);
                });
            }
            catch (Exception ex) { _error = ex.Message; Log.Warn("ASUS services: " + ex.Message); }
            Show();
        }

        void Show()
        {
            bool known = _error == null && _running != null;
            _stop.IsEnabled = known && _running.Count > 0;
            _start.IsEnabled = known && _running.Count < _installed;
            _names.Text = known && _running.Count > 0 ? string.Join(", ", _running) : Loc.T("None");
            _state.Text = _error != null ? Loc.F("Windows did not answer: {0}", _error)
                : _running == null ? Loc.T("Checking...")
                : _installed == 0 ? Loc.T("No ASUS services are installed.")
                : Loc.F("Running: {0} of {1}", _running.Count, _installed);
        }
    }

    // Automation, What each mode does: what makes it easier for Eco to switch the NVIDIA GPU off (Services/PowerManager.cs ApplyGpu).
    public class EcoHelpers : StackPanel
    {
        readonly MainWindow _w;
        readonly CheckBox _close = Ui.Check("Close programs that use the NVIDIA GPU");
        readonly CheckBox _services = Ui.Check("Stop NVIDIA's services while the GPU is off");

        public EcoHelpers(MainWindow w)
        {
            _w = w;
            _close.Click += (s, a) => { _w.Engine.Settings.EcoCloseGpuApps = _close.IsChecked == true; _w.Engine.SettingsChanged(); };
            _services.Click += (s, a) => { _w.Engine.Settings.EcoStopNvServices = _services.IsChecked == true; _w.Engine.SettingsChanged(); };
            foreach (var part in new UIElement[]
            {
                Ui.Note("Eco can fail while something still uses the GPU. Both choices are saved at once and count from the next switch to Eco."),
                _close,
                GeneralExtras.Warning("Programs are asked to close and ended after 3 seconds, so unsaved work in them is lost."),
                _services,
                Ui.Note("They start again a few seconds after the GPU is back on.")
            }) Children.Add(part);
            SettingsEvents.Replaced += Load;
            Load();
        }

        void Load()
        {
            _close.IsChecked = _w.Engine.Settings.EcoCloseGpuApps;
            _services.IsChecked = _w.Engine.Settings.EcoStopNvServices;
        }
    }
}
