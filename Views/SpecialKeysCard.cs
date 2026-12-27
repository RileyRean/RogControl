using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RogControl.Services;

namespace RogControl
{
    // Laptop, Keyboard: Win key lock (every PC), touch pad (where there is one) and the ROG key (ASUS laptops). Acts at once.
    public class SpecialKeysCard : Border
    {
        static readonly string[] Actions = { RogKey.Leave, RogKey.Open, RogKey.Mode, RogKey.Screenshot, RogKey.Play, RogKey.Mute };

        readonly MainWindow _w;
        readonly ComboBox _win = Choices("Works normally", "Locked while a game runs", "Always locked");
        readonly ComboBox _rog = Choices("Leave it alone", "Open or hide RogControl", "Next power mode", "Take a screenshot", "Play or pause", "Mute the sound");
        readonly CheckBox _pad = Ui.Check("Touch pad on");
        readonly TextBlock _games = Ui.Status();
        readonly TextBlock _seen = Ui.Status();
        readonly TextBlock _status = Ui.Status();
        readonly StackPanel _padRow, _rogRow;
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        bool _loading, _busy;

        public SpecialKeysCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            _padRow = Ui.Stack(_pad);
            _rogRow = Ui.Stack(
                Ui.Row("ROG key", _rog),
                Ui.Note("Armoury Crate reacts to this key too while its services run. Stop them in Laptop, System if both open."),
                _seen);
            _win.SelectionChanged += (s, a) =>
            {
                if (_loading || _win.SelectedIndex < 0) return;
                _w.Engine.Settings.WinKeyLock = _win.SelectedIndex;
                Saved();
            };
            _rog.SelectionChanged += (s, a) =>
            {
                if (_loading || _rog.SelectedIndex < 0) return;
                _w.Engine.Settings.RogKeyAction = Actions[_rog.SelectedIndex];
                Saved();
            };
            _pad.Click += async (s, a) => await SetPad();
            Child = Ui.Stack(
                Ui.Title(PcInfo.Words("Special keys and touch pad", "Special keys")),
                Ui.AtOnce(),
                Ui.Note("Only what this PC has is shown."),
                Ui.Row("Win key", _win),
                Now.Line(() => WinKeyLock.On, v => Loc.T(v ? "locked" : "works normally"), 2),
                Ui.Note("Locked, it does nothing, also in shortcuts such as Win+D. Ctrl+Esc still opens Start."),
                _games, _padRow, _rogRow, _status);
            SettingsEvents.Replaced += Load;
            SystemCheck.Changed += () => Dispatcher.BeginInvoke(new Action(Load));
            RogKey.Pressed += () => Dispatcher.BeginInvoke(new Action(Texts));
            Loc.Changed += Texts;
            // The touch pad key on the keyboard changes the state too.
            _timer.Tick += (s, a) => ReadPad();
            IsVisibleChanged += (s, a) => { if (IsVisible) { ReadPad(); Texts(); _timer.Start(); } else _timer.Stop(); };
            Load();
        }

        static ComboBox Choices(params string[] items)
        {
            var c = new ComboBox { Width = 240 };
            foreach (var i in items) c.Items.Add(new ComboBoxItem { Content = i });
            return c;
        }

        void Load()
        {
            var s = _w.Engine.Settings;
            _loading = true;
            try
            {
                _win.SelectedIndex = s.WinKeyLock;
                _rog.SelectedIndex = Math.Max(0, Array.IndexOf(Actions, s.RogKeyAction));
                _padRow.Visibility = SystemCheck.Now.TouchPad == Support.No ? Visibility.Collapsed : Visibility.Visible;
                _rogRow.Visibility = SystemCheck.Now.RogKey == Support.No ? Visibility.Collapsed : Visibility.Visible;
            }
            finally { _loading = false; }
            ReadPad();
            Texts();
        }

        void Saved()
        {
            _w.Engine.SettingsChanged();
            _w.Engine.SpecialKeysNow();
            Texts();
        }

        void Texts()
        {
            var s = _w.Engine.Settings;
            _games.Text = s.WinKeyLock == 1 && !s.GameDetectionEnabled ? Loc.T("Games are not detected, so the Win key is never locked: in Automation, set the power mode under Gaming to Turbo.") : "";
            _seen.Text = s.RogKeyAction == RogKey.Leave ? "" : s.DryRun ? Loc.T("Dry run is on, so the key does nothing here yet.")
                : RogKey.LastPress.HasValue ? Loc.F("Last pressed at {0}.", RogKey.LastPress.Value.ToString("HH:mm:ss"))
                : Loc.T("Press the key to check it: the time appears here. Nothing appears if this laptop has no such key.");
        }

        void ReadPad()
        {
            if (_busy) return;
            bool? on = TouchPad.Enabled;
            _pad.IsChecked = on == true;
            _pad.IsEnabled = on.HasValue;
        }

        async Task SetPad()
        {
            bool on = _pad.IsChecked == true;
            if (_w.Engine.Settings.DryRun)
            {
                Log.Info("[DRYRUN] Would switch the touch pad " + (on ? "on" : "off"));
                ReadPad();
                _status.Text = Loc.T("Dry run is on, so nothing was changed.");
                return;
            }
            _busy = true;
            _pad.IsEnabled = false;
            try { _status.Text = await Task.Run(() => TouchPad.Set(on)) ? "" : Loc.T("The touch pad did not react. Use its key or Windows Settings."); }
            catch (Exception ex) { _status.Text = Loc.T("The touch pad did not react. Use its key or Windows Settings."); Log.Warn("Touch pad: " + ex.Message); }
            finally { _busy = false; ReadPad(); }
        }
    }
}
