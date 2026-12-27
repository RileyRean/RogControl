using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RogControl.Models;
using RogControl.Services;

namespace RogControl
{
    // Tuning, Fans on a laptop of another maker (Services/MakerControl.cs): what the laptop reports, the tick that allows
    // RogControl to send anything to it, its power modes and full fan speed. The ticks wait for the bar at the bottom.
    public class MakerCard : Border
    {
        readonly MainWindow _w;
        readonly TextBlock _name = new TextBlock { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        readonly TextBlock _now = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6) };
        readonly CheckBox _allow = Ui.Check("Let RogControl control this laptop");
        readonly CheckBox _follow = Ui.Check("The laptop's own power mode follows Silent, Balanced and Turbo", 24);
        readonly TextBlock _intro = Ui.Note("The commands come from open-source projects for this brand. Nobody has confirmed them with RogControl on a real laptop yet, so nothing is sent until you allow it. Close the maker's own app first, or both change the same settings.");
        readonly TextBlock _followNote = Ui.Note("Sent only when the mode changes, so the laptop's own key keeps working. On battery, Turbo uses the laptop's balanced mode.");
        // The end depends on whether this laptop tells its mode and takes it back (MakerControl.EarlierComesBack).
        readonly TextBlock _earlierNote = Ui.Note("When you switch this off or close RogControl, the laptop's earlier mode comes back. A mode you picked on the laptop since then stays.");
        readonly TextBlock _balancedNote = Ui.Note("When you switch this off or close RogControl, the laptop's balanced mode is set, because RogControl cannot set its earlier mode again. If the laptop reports its mode, a mode you picked on it since then stays.");
        readonly Button _full = new Button { Content = "Fans at full speed" };
        readonly StackPanel _fullRow;
        readonly TextBlock _modeNow;
        readonly TextBlock _status = Ui.Status();
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        bool _busy;

        public MakerCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            _full.Click += async (s, a) => await Full();
            _fullRow = Ui.Stack(
                Ui.Buttons(_full),
                Ui.Note("Works at once and only until you press it again or close RogControl. RogControl never makes the fans slower than the laptop wants."));
            _modeNow = Now.Line(() => _w.Engine.Maker.ModeNow(), v => v == null ? null : Loc.T(v == MakerMode.Quiet ? "Silent" : v == MakerMode.Balanced ? "Balanced" : "Turbo"), 5, 74);
            Child = Ui.Stack(
                Ui.Title("Power mode and fans of this laptop", true),
                _intro, _name, _now, _allow, _follow, _modeNow, _followNote, _earlierNote, _balancedNote, _fullRow, _status);
            _allow.Click += (s, a) => Enable();
            SettingsEvents.Collecting += s => { s.MakerControl = _allow.IsChecked == true; s.MakerModeFollow = _follow.IsChecked == true; };
            SettingsEvents.Reloading += Load;
            SystemCheck.Changed += () => Dispatcher.BeginInvoke(new Action(Show));
            Loc.Changed += Show;
            _timer.Tick += (s, a) => { if (Shell.OnScreen(this)) Show(); };
            _timer.Start();
            Shell.WhenShown(this, Show);
            Load();
        }

        void Load()
        {
            var s = _w.Engine.Settings;
            _allow.IsChecked = s.MakerControl;
            _follow.IsChecked = s.MakerModeFollow;
            Enable();
            Show();
        }

        void Enable() { _follow.IsEnabled = _allow.IsChecked == true; }

        void Show()
        {
            var m = _w.Engine.Maker;
            var l = m.Laptop;
            if (l == null) return;
            // Lenovo keeps the name people know in the family; its model is a type number.
            string model = l is MakerLenovo && PcInfo.Family.Length > 0 ? PcInfo.Family + " (" + PcInfo.Model + ")" : PcInfo.Model;
            _name.Text = model.IndexOf(l.Brand, StringComparison.OrdinalIgnoreCase) >= 0 ? model : l.Brand + " " + model;
            var f = m.Fans;
            var parts = new List<string>();
            if (f.Cpu >= 0) parts.Add(Loc.F("CPU fan {0} rpm", NowText.Rpm(f.Cpu)));
            if (f.Gpu >= 0) parts.Add(Loc.F("GPU fan {0} rpm", NowText.Rpm(f.Gpu)));
            if (f.Mid >= 0) parts.Add(Loc.F("Mid fan {0} rpm", NowText.Rpm(f.Mid)));
            _now.Text = parts.Count > 0 ? string.Join(", ", parts) : Loc.T("This laptop does not report its fan speeds.");
            // Every row only when this laptop has the part; without any part to control there is nothing to allow either.
            _now.Visibility = l.HasFans ? Visibility.Visible : Visibility.Collapsed;
            _allow.Visibility = _intro.Visibility = l.CanControl ? Visibility.Visible : Visibility.Collapsed;
            _earlierNote.Visibility = l.HasModes && m.EarlierComesBack ? Visibility.Visible : Visibility.Collapsed;
            _balancedNote.Visibility = l.HasModes && !m.EarlierComesBack ? Visibility.Visible : Visibility.Collapsed;
            _follow.Visibility = _followNote.Visibility = _modeNow.Visibility = l.HasModes ? Visibility.Visible : Visibility.Collapsed;
            _fullRow.Visibility = l.HasFullFans ? Visibility.Visible : Visibility.Collapsed;
            // The tick counts once it is applied; full speed can always be ended.
            _full.IsEnabled = !_busy && (m.FullFansOn || _w.Engine.Settings.MakerControl);
            _full.Content = Loc.T(m.FullFansOn ? "Fans back to normal" : "Fans at full speed");
            _status.Text = _allow.Visibility != Visibility.Visible ? Loc.T("For this model RogControl knows no safe command yet, so it only shows readings.")
                : string.Join(" ", new[] { m.ModeStatus, m.FanStatus }.Where(t => t.Length > 0).Distinct().Select(Loc.T));
        }

        async Task Full()
        {
            var e = _w.Engine;
            bool on = !e.Maker.FullFansOn;
            _busy = true;
            Show();
            try { await Task.Run(() => e.Maker.SetFullFans(on, e.Settings, e.Settings.DryRun)); }
            catch (Exception ex) { Log.Error("Fans at full speed: " + ex); }
            finally { _busy = false; Show(); }
        }
    }

    // Laptop, Battery and sleep on a laptop of another maker: the battery limit its firmware offers.
    public class MakerBatteryCard : Border
    {
        readonly MainWindow _w;
        readonly ComboBox _limit = new ComboBox { MinWidth = 260 };
        readonly TextBlock _hint = Ui.Status();
        readonly TextBlock _status = Ui.Status();
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        // The setting behind each line of the list; 0 = leave it alone.
        int[] _values = { 0 };

        public MakerBatteryCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            Child = Ui.Stack(
                Ui.Title("Battery limit of this laptop", true),
                Ui.Note("Charging less than full makes the battery last longer over the years. The laptop keeps the limit by itself, also without RogControl, until you choose no limit."),
                Ui.Row("Charge up to", _limit),
                Now.Line(() => _w.Engine.Maker.BatteryLimitNow(), v => v < 0 ? null : v == 100 ? Loc.T("no limit") : v + " %"),
                _hint, _status);
            SettingsEvents.Collecting += s => { if (_limit.SelectedIndex >= 0 && _values.Length > 1) s.MakerBatteryLimit = _values[_limit.SelectedIndex]; };
            SettingsEvents.Reloading += Load;
            // A check that found the same limits leaves a choice that is not applied yet alone.
            SystemCheck.Changed += () => Dispatcher.BeginInvoke(new Action(() => { if (Limits().SequenceEqual(_values)) Show(); else Load(); }));
            _timer.Tick += (s, a) => { if (Shell.OnScreen(this)) Show(); };
            _timer.Start();
            Shell.WhenShown(this, Show);
            Load();
        }

        int[] Limits()
        {
            var l = _w.Engine.Maker.Laptop;
            return new[] { 0 }.Concat(l == null ? new int[0] : l.BatteryLimits).ToArray();
        }

        void Load()
        {
            var l = _w.Engine.Maker.Laptop;
            var values = Limits();
            if (!values.SequenceEqual(_values) || _limit.Items.Count == 0)
            {
                _values = values;
                _limit.Items.Clear();
                foreach (int v in values)
                    _limit.Items.Add(new ComboBoxItem { Content = v == 0 ? "Leave it alone" : v == 100 ? "100 % (no limit)" : l.FixedLimit ? "The laptop's own limit (conservation mode)" : v + " %" });
            }
            _limit.SelectedIndex = Math.Max(0, Array.IndexOf(values, _w.Engine.Settings.MakerBatteryLimit));
            Show();
        }

        void Show()
        {
            _hint.Text = _w.Engine.Settings.MakerControl ? "" : Loc.T("Allow RogControl to control this laptop first (Tuning, Fans).");
            _status.Text = Loc.T(_w.Engine.Maker.BatteryStatus);
        }
    }
}
