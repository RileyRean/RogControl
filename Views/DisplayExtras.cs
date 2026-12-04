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
    // Adds the local dimming card and the variable refresh rate card to the Display tab.
    public static class DisplayExtras
    {
        public static void Install(MainWindow w)
        {
            try
            {
                var panel = w.txDisplayLive.Parent as StackPanel;
                if (panel == null) { Log.Warn("Display tab layout not recognised: local dimming and VRR cards not added"); return; }
                panel.Children.Add(new BacklightCard(w));
                panel.Children.Add(new VrrCard(w));
            }
            catch (Exception ex) { Log.Error("Installing the display cards failed: " + ex); }
        }
    }

    // Checks whether this laptop has an ASUS Mini-LED (local dimming) control and offers to switch it.
    // G-Helper uses the same endpoint 0x0005001E; a laptop without Mini-LED does not answer it.
    // While Windows HDR is on, the panel ignores the switch (reported by G-Helper users).
    public class BacklightCard : Border
    {
        const uint Miniled = 0x0005001E;
        static readonly Brush Grey = UiExtras.Br("#A8A8A8");

        readonly MainWindow _w;
        readonly TextBlock _state = new TextBlock { FontSize = 15, TextWrapping = TextWrapping.Wrap };
        readonly TextBlock _panel = new TextBlock { Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        readonly TextBlock _note = new TextBlock { Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        readonly StackPanel _buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };

        public BacklightCard(MainWindow w)
        {
            _w = w;
            UiExtras.CardStyle(this, new Thickness(0, 14, 0, 6));
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = "Backlight and local dimming", FontSize = 15, FontWeight = FontWeights.SemiBold });
            stack.Children.Add(_state);
            stack.Children.Add(_panel);

            var on = new Button { Content = "Local dimming on (multi-zone)" };
            var off = new Button { Content = "Local dimming off (single zone)" };
            var check = new Button { Content = "Check again" };
            on.Click += (s, a) => Set(1);
            off.Click += (s, a) => Set(0);
            check.Click += (s, a) => { Probe(); _note.Text = ""; };
            _buttons.Children.Add(on);
            _buttons.Children.Add(off);
            _buttons.Children.Add(check);
            stack.Children.Add(_buttons);

            _note.Text = "";
            stack.Children.Add(_note);
            stack.Children.Add(new TextBlock
            {
                Text = "This reads the same ASUS firmware control as G-Helper. A laptop without a Mini-LED panel does not answer it. While Windows HDR is on, the panel decides the dimming itself and ignores this switch. The extra 'strong' mode of some models is not supported here.",
                Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0)
            });
            Child = stack;

            Probe();
            Task.Run(() => PanelName()).ContinueWith(t =>
            {
                string name = t.Status == TaskStatus.RanToCompletion ? t.Result : "";
                Dispatcher.BeginInvoke(new Action(() => _panel.Text = name.Length > 0 ? "Screen reported by Windows: " + name : ""));
            });
        }

        void Probe()
        {
            var acpi = _w.Engine.Acpi;
            if (!acpi.TryOpen())
            {
                _state.Text = "The ASUS firmware could not be opened, so local dimming cannot be checked.";
                _buttons.Visibility = Visibility.Collapsed;
                return;
            }
            int v = acpi.DeviceGet(Miniled);
            if (v == int.MinValue || v < 0)
            {
                _state.Text = "No local dimming control found on this laptop (the firmware answered " + (v == int.MinValue ? "nothing" : v.ToString()) + "). The panel probably has no dimming zones.";
                _buttons.Visibility = Visibility.Collapsed;
                return;
            }
            _state.Text = "Local dimming: " + (v == 1 ? "ON (multi-zone)" : v == 0 ? "OFF (single zone)" : "the firmware reports the value " + v);
            _buttons.Visibility = Visibility.Visible;
        }

        void Set(int value)
        {
            string what = value == 1 ? "on (multi-zone)" : "off (single zone)";
            if (_w.Engine.Settings.DryRun)
            {
                Log.Info("[DRYRUN] Would switch local dimming " + what);
                _note.Text = "Dry run is ON: nothing was sent. Would switch local dimming " + what + ".";
                return;
            }
            int r = _w.Engine.Acpi.DeviceSet(Miniled, value);
            Log.Info("Local dimming " + what + ": firmware answered " + r);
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
                        string name = Decode(m["UserFriendlyName"] as ushort[]);
                        string maker = Decode(m["ManufacturerName"] as ushort[]);
                        string code = Decode(m["ProductCodeID"] as ushort[]);
                        string r = (maker + " " + name + " " + code).Trim();
                        if (r.Length > 0) return r;
                    }
                }
            }
            catch (Exception ex) { Log.Debug("Monitor name query failed: " + ex.Message); }
            return "";
        }
    }

    // Variable refresh rate: the Windows switch RogControl can manage, plus shortcuts to the places where G-Sync and FreeSync are set.
    public class VrrCard : Border
    {
        static readonly Brush Grey = UiExtras.Br("#A8A8A8");

        readonly MainWindow _w;
        readonly CheckBox _vrr = new CheckBox { Content = "Keep the Windows variable refresh rate setting turned on" };
        readonly TextBlock _status = new TextBlock { Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };

        public VrrCard(MainWindow w)
        {
            _w = w;
            UiExtras.CardStyle(this, new Thickness(0, 14, 0, 6));
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = "Variable refresh rate (G-Sync / FreeSync)", FontSize = 15, FontWeight = FontWeights.SemiBold });
            stack.Children.Add(_vrr);
            stack.Children.Add(_status);

            var bar = new StackPanel { Orientation = Orientation.Horizontal };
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
            bar.Children.Add(now);
            bar.Children.Add(gfx);
            bar.Children.Add(disp);
            stack.Children.Add(bar);

            stack.Children.Add(new TextBlock
            {
                Text = "RogControl manages only the Windows switch. G-Sync (NVIDIA) and FreeSync / Adaptive-Sync (AMD) are turned on in the NVIDIA Control Panel or AMD Software; RogControl cannot read or change them yet because that needs vendor interfaces that are not verified here. On most gaming laptops G-Sync also needs the GPU mode in which the NVIDIA GPU drives the screen directly. Games already running may need a restart after a change.",
                Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0)
            });
            Child = stack;

            _vrr.Click += (s, a) => Save();
            IsVisibleChanged += (s, a) => { if (IsVisible) Load(); };
            Load();
        }

        void Load()
        {
            _vrr.IsChecked = _w.Engine.Settings.VrrEnsure;
            _status.Text = "Windows setting now: " + _w.Engine.Vrr.Status;
        }

        void Save()
        {
            _w.Engine.Settings.VrrEnsure = _vrr.IsChecked == true;
            _w.Engine.SettingsChanged();
        }

        static void Open(string uri)
        {
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Warn("Could not open " + uri + ": " + ex.Message); }
        }
    }
}
