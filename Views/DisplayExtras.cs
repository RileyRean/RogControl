using System;
using System.Diagnostics;
using System.Management;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RogControl.Services;

namespace RogControl
{
    // Adds the local dimming / overdrive card, the variable refresh rate card and the GPU mode (G-Sync) card to the Display section.
    public static class DisplayExtras
    {
        public static void Install(MainWindow w)
        {
            try
            {
                // After the section's own card (refresh rate, with its Apply bar), not inside it.
                var panel = GeneralExtras.FindPanel(w.txDisplayLive);
                if (panel == null) { Log.Warn("Display tab layout not recognised: local dimming and VRR cards not added"); return; }
                panel.Children.Add(new BacklightCard(w));
                panel.Children.Add(new VrrCard(w));
                // The GPU mode card is placed by SectionPlan (Graphics section).
            }
            catch (Exception ex) { Log.Error("Installing the display cards failed: " + ex); }
        }
    }

    // Checks whether this laptop has an ASUS Mini-LED (local dimming) control and offers to switch it, plus panel overdrive.
    // Endpoints as in G-Helper (Display/ScreenControl.cs): Mini-LED 0x0005001E (two states) or 0x0005002E (three states, newer models),
    // overdrive 0x00050019 when 0x00050020 reports support. A laptop without Mini-LED answers neither Mini-LED endpoint.
    // While Windows HDR is on, the panel ignores the dimming switch (reported by G-Helper users).
    public class BacklightCard : Border
    {
        const uint Miniled1 = 0x0005001E;
        const uint Miniled2 = 0x0005002E;
        const uint Overdrive = 0x00050019;
        const uint OverdriveSupport = 0x00050020;
        readonly MainWindow _w;
        readonly TextBlock _state = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        readonly TextBlock _panel = new TextBlock { Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        readonly TextBlock _note = Ui.Status();
        readonly WrapPanel _buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        readonly TextBlock _odState = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        readonly WrapPanel _odButtons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        uint _endpoint;

        public BacklightCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            var check = new Button { Content = "Check again" };
            check.Click += (s, a) => { Probe(); _note.Text = ""; };
            Child = Ui.Stack(
                Ui.Title("Local dimming and overdrive", check),
                Ui.Note("Mini-LED local dimming and panel overdrive, switched in the ASUS firmware like G-Helper does. While Windows HDR is on, the panel ignores the dimming switch."),
                _state,
                _buttons,
                _odState,
                _odButtons,
                Ui.Advanced(Ui.Stack(
                    _panel,
                    Ui.Note("A laptop without a Mini-LED panel does not answer the firmware's local dimming controls, so 'no local dimming' here means the panel has no dimming zones. While Windows HDR is on, the panel decides the dimming itself. Overdrive makes pixels switch faster (less blur, sometimes a little overshoot).")), "Screen details"),
                _note);

            Probe();
            Task.Run(() => PanelName()).ContinueWith(t =>
            {
                string name = t.Status == TaskStatus.RanToCompletion ? t.Result : "";
                Dispatcher.BeginInvoke(new Action(() => _panel.Text = name.Length > 0 ? "Screen reported by Windows: " + name : "Windows did not report the screen's name."));
            });
        }

        Button Btn(string text, Action click)
        {
            var b = new Button { Content = text };
            b.Click += (s, a) => click();
            return b;
        }

        void Probe()
        {
            _buttons.Children.Clear();
            _odButtons.Children.Clear();
            _odState.Text = "";
            var acpi = _w.Engine.Acpi;
            if (!acpi.TryOpen())
            {
                _state.Text = "The ASUS firmware could not be opened, so local dimming cannot be checked.";
                return;
            }
            int m1 = acpi.DeviceGet(Miniled1);
            int m2 = acpi.DeviceGet(Miniled2);
            if (m1 >= 0 && m1 != int.MinValue)
            {
                _endpoint = Miniled1;
                _state.Text = "Local dimming (Mini-LED) found: " + (m1 == 1 ? "ON (multi-zone)" : m1 == 0 ? "OFF (one zone)" : "the firmware reports " + m1);
                _buttons.Children.Add(Btn("Multi-zone (local dimming on)", () => Set(1, "multi-zone")));
                _buttons.Children.Add(Btn("One zone (local dimming off)", () => Set(0, "one zone")));
            }
            else if (m2 >= 0 && m2 != int.MinValue)
            {
                _endpoint = Miniled2;
                _state.Text = "Local dimming (Mini-LED) found: " + (m2 == 0 ? "ON (multi-zone)" : m2 == 1 ? "ON (multi-zone strong)" : m2 == 2 ? "OFF (one zone)" : "the firmware reports " + m2);
                _buttons.Children.Add(Btn("Multi-zone", () => Set(0, "multi-zone")));
                _buttons.Children.Add(Btn("Multi-zone strong", () => Set(1, "multi-zone strong")));
                _buttons.Children.Add(Btn("One zone (local dimming off)", () => Set(2, "one zone")));
            }
            else
            {
                _endpoint = 0;
                _state.Text = "No local dimming on this laptop: the firmware answered neither Mini-LED control (" + Raw(m1) + ", " + Raw(m2) + "). The panel has no dimming zones.";
            }

            if (acpi.DeviceGet(OverdriveSupport) == 1)
            {
                int od = acpi.DeviceGet(Overdrive);
                _odState.Text = "Panel overdrive: " + (od == 1 ? "ON" : od == 0 ? "OFF" : "the firmware reports " + Raw(od));
                _odButtons.Children.Add(Btn("Overdrive on", () => SetOverdrive(1)));
                _odButtons.Children.Add(Btn("Overdrive off", () => SetOverdrive(0)));
            }
            else _odState.Text = "Panel overdrive: not offered by this laptop's firmware.";
        }

        static string Raw(int v) { return v == int.MinValue ? "no answer" : v.ToString(); }

        void Set(int value, string what)
        {
            if (_endpoint == 0) return;
            if (_w.Engine.Settings.DryRun)
            {
                Log.Info("[DRYRUN] Would switch local dimming to " + what);
                _note.Text = "Dry run is ON: nothing was sent. Would switch local dimming to " + what + ".";
                return;
            }
            int r = _w.Engine.Acpi.DeviceSet(_endpoint, value);
            Log.Info("Local dimming " + what + ": firmware answered " + r);
            Probe();
            _note.Text = r == 1 ? "Sent." : "The firmware answered " + r + " (1 means accepted).";
        }

        void SetOverdrive(int value)
        {
            string what = value == 1 ? "on" : "off";
            if (_w.Engine.Settings.DryRun)
            {
                Log.Info("[DRYRUN] Would switch panel overdrive " + what);
                _note.Text = "Dry run is ON: nothing was sent. Would switch overdrive " + what + ".";
                return;
            }
            int r = _w.Engine.Acpi.DeviceSet(Overdrive, value);
            Log.Info("Panel overdrive " + what + ": firmware answered " + r);
            Probe();
            _note.Text = r == 1 ? "Sent." : "The firmware answered " + r + " (1 means accepted).";
        }

        static string Decode(ushort[] a)
        {
            if (a == null) return "";
            var sb = new StringBuilder();
            foreach (ushort c in a)
            {
                if (c == 0) break;
                sb.Append((char)c);
            }
            return sb.ToString();
        }

        static string PanelName()
        {
            try
            {
                using (var s = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM WmiMonitorID"))
                {
                    foreach (ManagementObject m in s.Get())
                    {
                        using (m)
                        {
                            string name = Decode(m["UserFriendlyName"] as ushort[]);
                            string maker = Decode(m["ManufacturerName"] as ushort[]);
                            string code = Decode(m["ProductCodeID"] as ushort[]);
                            string r = (maker + " " + name + " " + code).Trim();
                            if (r.Length > 0) return r;
                        }
                    }
                }
            }
            catch (Exception ex) { Log.Debug("Monitor name query failed: " + ex.Message); }
            return "";
        }
    }

    // GPU mode (MUX switch) as G-Helper does it (Gpu/GPUModeControl.cs): 0x00090016 = 0 is Ultimate (the NVIDIA GPU drives the
    // laptop screen, needed for G-Sync on it), 1 is Standard (Optimus: the AMD graphics drive the screen). 0x00090020 = 1 is Eco (NVIDIA off).
    // A MUX change needs a Windows restart.
    public class GpuModeCard : Border
    {
        readonly MainWindow _w;
        readonly TextBlock _state = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        readonly WrapPanel _buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        readonly TextBlock _note = Ui.Status();
        readonly CheckBox _guard = Ui.Check("If the NVIDIA GPU does not wake up from sleep in Ultimate mode, switch to Standard so the AMD graphics drive the screen");
        readonly CheckBox _guardRestart = Ui.Check("Then restart Windows at once (otherwise the AMD graphics take over at the next restart)", 22);
        readonly TextBlock _guardState = new TextBlock { Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap };
        readonly CheckBox _gamePref = Ui.Check("Games use the NVIDIA GPU (Windows graphics preference)");
        readonly TextBlock _gamePrefState = new TextBlock { Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap };

        public GpuModeCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            Child = Ui.Stack(
                Ui.Title("GPU mode and G-Sync (MUX switch)"),
                Ui.Note("Ultimate connects the laptop screen to the NVIDIA GPU (needed for G-Sync on it); Standard (Optimus) uses the AMD graphics."),
                _state,
                _buttons,
                GeneralExtras.Warning("A GPU mode change needs a Windows restart."),
                Ui.Section("Games and the NVIDIA GPU"),
                _gamePref,
                Ui.Note("In Standard mode the laptop screen is always connected to the AMD GPU (the NVIDIA GPU renders the game and its frames are copied over); for a laptop screen driven only by the NVIDIA GPU use Ultimate mode (restart needed)."),
                _gamePrefState,
                Ui.Advanced(Ui.Stack(
                    Ui.Note("Each game RogControl detects (Power section, Games and heavy work) gets 'High performance' in Settings > System > Display > Graphics, the same per-app setting Windows writes. A game picks its GPU when it starts, so the setting counts from the game's next start. Other options in that Windows value are kept."),
                    Ui.Note("RogControl writes each game once and only when the value differs; if you change a game's setting in Windows afterwards, your choice stays. Unticking this, or 'Hand control back to Windows', puts back the values from before. Nothing is written while dry run is on."),
                    Ui.Note("RogControl does not switch Eco or the MUX while a game runs, changes the refresh rate at most once when a game starts or ends, and waits 3 minutes after a game before Eco switches the NVIDIA GPU off.")), "How games get the NVIDIA GPU"),
                Ui.Section("NVIDIA wake fallback"),
                _guard,
                _guardRestart,
                _guardState,
                Ui.Advanced(Ui.Stack(
                    Ui.Note("In Ultimate mode the laptop screen hangs on the NVIDIA GPU. If its driver does not come back after sleep, the screen stays black and Windows restarts. The screen cannot be moved to the AMD graphics while Windows runs, but the GPU mode set now is used at the next start."),
                    Ui.Note("After every wake in Ultimate mode RogControl watches the NVIDIA GPU for 90 seconds: the NVIDIA driver must answer and drive the main screen. If it does not recover within about a minute, the GPU mode is set to Standard, so the restart that follows comes up on the AMD graphics. At start RogControl also looks in the Windows log for an unexpected shutdown shortly after a wake with NVIDIA display driver errors, and then sets Standard for the next start."),
                    Ui.Note("Standard (Optimus) still uses the NVIDIA GPU for games; only G-Sync on the laptop screen needs Ultimate. Switch back with the button above. Nothing is changed while dry run is on.")), "How the wake fallback works"),
                Ui.Advanced(Ui.Stack(
                    Ui.Note("G-Sync on the laptop screen needs Ultimate mode, because only then is the panel connected to the NVIDIA GPU; turn it on afterwards in the NVIDIA Control Panel (Display > Set up G-SYNC). In Standard mode the AMD graphics drive the screen; Adaptive-Sync / FreeSync is then set in AMD Software."),
                    Ui.Note("Ultimate uses more power on battery, and Eco mode (NVIDIA off, below) is not possible in Ultimate. External monitors on ports wired to the NVIDIA GPU keep G-Sync in both modes.")), "About G-Sync and the GPU modes"),
                _note);
            Probe();
            Shell.WhenShown(this, Probe);
            _guard.Click += (s, a) => SaveGuard();
            _guardRestart.Click += (s, a) => SaveGuard();
            _gamePref.Click += (s, a) => SaveGamePref();
            GpuPreference.Changed += () => Dispatcher.BeginInvoke(new Action(ShowGamePref));
            GpuWakeGuard.Changed += () => Dispatcher.BeginInvoke(new Action(() => { ShowGuard(); Probe(); }));
            SettingsEvents.Replaced += LoadGuard;
            LoadGuard();
        }

        void LoadGuard()
        {
            var s = _w.Engine.Settings;
            _guard.IsChecked = s.GpuWakeGuard;
            _guardRestart.IsChecked = s.GpuWakeGuardRestart;
            _guardRestart.IsEnabled = s.GpuWakeGuard;
            ShowGuard();
            ShowGamePref();
        }

        void SaveGamePref()
        {
            var s = _w.Engine.Settings;
            s.GameGpuPreference = _gamePref.IsChecked == true;
            ConfigService.Save(s);
            Log.Info("Games use the NVIDIA GPU (Windows graphics preference): " + (s.GameGpuPreference ? "on" : "off, earlier values are put back"));
            ShowGamePref();
        }

        void ShowGamePref()
        {
            var s = _w.Engine.Settings;
            _gamePref.IsChecked = s.GameGpuPreference;
            string st = GpuPreference.Status;
            _gamePrefState.Text = st.Length > 0 ? st
                : s.GameGpuPreference ? (s.GameDetectionEnabled ? "Set when a detected game runs." : "Game detection is off (Power section), so no game is set.")
                : "Off: Windows (or the NVIDIA app) decides which GPU a game uses.";
        }

        void SaveGuard()
        {
            var s = _w.Engine.Settings;
            s.GpuWakeGuard = _guard.IsChecked == true;
            s.GpuWakeGuardRestart = _guardRestart.IsChecked == true;
            _guardRestart.IsEnabled = s.GpuWakeGuard;
            ConfigService.Save(s);
        }

        void ShowGuard()
        {
            var last = GpuWakeGuard.Last;
            string history = last.Time > DateTime.MinValue
                ? "Last failed wake: " + last.Time.ToString("d MMM HH:mm") + " - " + last.Reason + (last.Switched ? " (switched to Standard)" : "") + "."
                : "No failed wake recorded.";
            _guardState.Text = (GpuWakeGuard.Status.Length > 0 ? GpuWakeGuard.Status + " " : "") + history;
        }

        void Probe()
        {
            _buttons.Children.Clear();
            var acpi = _w.Engine.Acpi;
            if (!acpi.TryOpen()) { _state.Text = "The ASUS firmware could not be opened."; return; }
            int mux = acpi.DeviceGet(AsusAcpi.DEV_GPU_MUX);
            int eco = acpi.DeviceGet(AsusAcpi.DEV_GPU_ECO);
            if (mux < 0 || mux == int.MinValue)
            {
                _state.Text = "No MUX switch reported by this laptop's firmware, so the GPU mode cannot be changed here." + (eco == 1 ? " The NVIDIA GPU is off (Eco)." : "");
                return;
            }
            if (mux == 0)
            {
                _state.Text = "Ultimate: the NVIDIA GPU drives the laptop screen. G-Sync on the laptop screen is possible.";
                var b = new Button { Content = "Switch to Standard (Optimus) - restart needed" };
                b.Click += (s, a) => Switch(1);
                _buttons.Children.Add(b);
            }
            else
            {
                _state.Text = (eco == 1 ? "Eco: the NVIDIA GPU is off" : "Standard (Optimus)") + ": the AMD graphics drive the laptop screen. G-Sync on the laptop screen is not available in this mode.";
                var b = new Button { Content = "Switch to Ultimate (G-Sync) - restart needed" };
                b.Click += (s, a) => Switch(0);
                _buttons.Children.Add(b);
            }
        }

        async void Switch(int mux)
        {
            string what = mux == 0 ? "Ultimate (NVIDIA GPU drives the screen)" : "Standard (Optimus)";
            var e = _w.Engine;
            if (e.Settings.DryRun)
            {
                Log.Info("[DRYRUN] Would switch the GPU mode to " + what);
                _note.Text = "Dry run is ON: nothing was sent. Would switch to " + what + ".";
                return;
            }
            var ok = MessageBox.Show("Switch the GPU mode to " + what + "?\n\nThe change takes effect after a Windows restart. Save your work first.", "GPU mode", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (ok != MessageBoxResult.Yes) return;
            var acpi = e.Acpi;
            bool ecoOff = false;
            if (mux == 0)
            {
                _buttons.IsEnabled = false;
                _note.Text = "Checking Eco mode...";
                // Off the UI thread: the Eco write and the wait for the NVIDIA GPU to come back.
                (bool Was, bool Still, int Answer) eco;
                try
                {
                    eco = await Task.Run(() =>
                    {
                        if (acpi.DeviceGet(AsusAcpi.DEV_GPU_ECO) != 1) return (false, false, 0);
                        int res = acpi.DeviceSet(AsusAcpi.DEV_GPU_ECO, 0);
                        System.Threading.Thread.Sleep(500);
                        return (true, acpi.DeviceGet(AsusAcpi.DEV_GPU_ECO) == 1, res);
                    });
                }
                catch (Exception ex) { _note.Text = "Eco mode could not be checked: " + ex.Message + ". The GPU mode was not changed."; return; }
                finally { _buttons.IsEnabled = true; }
                _note.Text = "";
                if (eco.Still)
                {
                    _note.Text = "The NVIDIA GPU could not be switched on (answer " + eco.Answer + "), so Ultimate was not set. Close apps that use the GPU mode and try again.";
                    return;
                }
                if (eco.Was) { ecoOff = true; e.Power.DgpuOff = false; Log.Info("Eco mode turned off before the switch to Ultimate (answer " + eco.Answer + ")"); }
            }
            int r = acpi.DeviceSet(AsusAcpi.DEV_GPU_MUX, mux);
            Log.Info("GPU mode (MUX) set to " + what + ": firmware answered " + r);
            if (r != 1)
            {
                _note.Text = "The firmware answered " + r + " (1 means accepted). " + (ecoOff ? "Eco mode was already turned off (the NVIDIA GPU is on); the GPU mode was not changed." : "Nothing else was changed.");
                return;
            }
            _note.Text = "Accepted. Restart Windows to finish the switch.";
            var restart = MessageBox.Show("The GPU mode changes at the next restart.\n\nRestart Windows now?", "GPU mode", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (restart == MessageBoxResult.Yes)
            {
                try
                {
                    string exe = Proc.SystemExe("shutdown.exe");
                    if (exe == null) _note.Text = "Accepted. shutdown.exe was not found: restart Windows yourself.";
                    else using (Process.Start(new ProcessStartInfo(exe, "/r /t 5") { UseShellExecute = false, CreateNoWindow = true })) { }
                }
                catch (Exception ex) { _note.Text = "Restart failed: " + ex.Message + ". Restart Windows yourself."; }
            }
        }
    }

    // Variable refresh rate: the Windows switch RogControl can manage, plus shortcuts to the places where G-Sync and FreeSync are set.
    public class VrrCard : Border
    {
        readonly MainWindow _w;
        readonly CheckBox _vrr = Ui.Check("Keep the Windows variable refresh rate setting turned on");
        readonly TextBlock _status = Ui.Status();

        public VrrCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            var now = new Button { Content = "Check / apply now" };
            var gfx = new Button { Content = "Windows graphics settings" };
            var disp = new Button { Content = "Windows display settings" };
            now.Click += async (s, a) =>
            {
                Save();
                var st = _w.Engine.Settings;
                string r = await Task.Run(() => _w.Engine.Vrr.CheckNow(st, st.DryRun));
                _status.Text = "Windows setting now: " + r;
            };
            gfx.Click += (s, a) => Open("ms-settings:display-advancedgraphics");
            disp.Click += (s, a) => Open("ms-settings:display");
            Child = Ui.Stack(
                Ui.Title("Variable refresh rate (G-Sync / FreeSync)", now),
                Ui.Note("The Windows switch lets windowed and borderless games use variable refresh. Games already running may need a restart after a change."),
                _vrr,
                Ui.Buttons(gfx, disp),
                Ui.Advanced(Ui.Note("The driver setting itself is G-Sync in the NVIDIA Control Panel or FreeSync / Adaptive-Sync in AMD Software; RogControl cannot change those because that needs vendor interfaces that are not verified here. On the laptop screen G-Sync needs Ultimate GPU mode (Graphics section)."), "About G-Sync and FreeSync"),
                _status);

            _vrr.Click += (s, a) => Save();
            // The checkbox is reloaded only at start and when settings are replaced; scrolling back only refreshes the status.
            Shell.WhenShown(this, ShowStatus);
            SettingsEvents.Replaced += Load;
            Load();
        }

        void Load()
        {
            _vrr.IsChecked = _w.Engine.Settings.VrrEnsure;
            ShowStatus();
        }

        void ShowStatus() { _status.Text = "Windows setting now: " + _w.Engine.Vrr.Status; }

        void Save()
        {
            _w.Engine.Settings.VrrEnsure = _vrr.IsChecked == true;
            _w.Engine.SettingsChanged();
        }

        // Through the user's own desktop shell, not as administrator.
        static void Open(string uri) { OpenLink.Open(uri); }
    }
}
