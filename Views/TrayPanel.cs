using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RogControl.Services;
using StandbyCore;

namespace RogControl
{
    // The small panel above the clock: the mode, the temperatures and the switches people change most, without opening the
    // window. A left click on the tray icon opens it; clicking elsewhere or Esc closes it. The right-click menu stays.
    public class TrayPanel : Window
    {
        static TrayPanel _open;
        static DateTime _closedAt = DateTime.MinValue;
        readonly MainWindow _w;
        readonly TrayService _tray;
        readonly Border _head = new Border { Padding = new Thickness(20, 14, 20, 16), CornerRadius = new CornerRadius(10, 10, 0, 0) };
        readonly TextBlock _name = new TextBlock { FontSize = 34, FontWeight = FontWeights.Bold, Foreground = Ui.OnMode };
        readonly TextBlock _why = new TextBlock { FontSize = 15, FontWeight = FontWeights.Medium, Foreground = Ui.OnMode, TextWrapping = TextWrapping.Wrap };
        readonly TextBlock _cpu = Big(), _gpu = Big(), _fans = Big();
        readonly ComboBox _profile = new ComboBox(), _keys = new ComboBox();
        readonly CheckBox _energy = new CheckBox { Content = "Energy saver" }, _dry = new CheckBox { Content = "Dry run" };
        readonly TextBlock _dryText = new TextBlock { Foreground = Ui.Muted, FontSize = 14, TextWrapping = TextWrapping.Wrap };
        readonly TextBlock _memory = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        readonly Button _cleanMemory = new Button { Content = "Clean now", Margin = new Thickness(0), ToolTip = PcInfo.Words("Remove what Windows keeps of closed games and programs (Laptop, Memory)", "Remove what Windows keeps of closed games and programs (This PC, Memory)") };
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        FrameworkElement _fanCell;
        ColumnDefinition _fanColumn;
        readonly DockPanel _keysLine;
        bool _filling, _closing, _asking;

        // Opens the panel, or closes it when it is open. The click on the icon that takes the focus away has already closed it.
        public static void Toggle(MainWindow w, TrayService tray)
        {
            if (_open != null) { _open.CloseOnce(); return; }
            if ((DateTime.UtcNow - _closedAt).TotalMilliseconds < 400) return;
            _open = new TrayPanel(w, tray);
            _open.Show();
            _open.Activate();
        }

        TrayPanel(MainWindow w, TrayService tray)
        {
            _w = w;
            _tray = tray;
            Title = "RogControl";
            Width = 360;
            SizeToContent = SizeToContent.Height;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = true;
            FontFamily = Ui.Font;
            FontSize = 15;
            Foreground = Ui.Text;
            UseLayoutRounding = true;

            _head.Child = Ui.Stack(_name, _why);
            var now = new Grid { Margin = new Thickness(0, 14, 0, 12) };
            var values = new[] { Tuple.Create("CPU", _cpu), Tuple.Create("GPU", _gpu), Tuple.Create("Fans", _fans) };
            for (int i = 0; i < 3; i++)
            {
                now.ColumnDefinitions.Add(new ColumnDefinition());
                var cell = Ui.Stack(new TextBlock { Text = values[i].Item1, Foreground = Ui.Muted, FontSize = 14 }, values[i].Item2);
                Grid.SetColumn(cell, i);
                now.Children.Add(cell);
                if (i == 2) { _fanCell = cell; _fanColumn = now.ColumnDefinitions[i]; }
            }

            foreach (var k in new[] { Tuple.Create("Leave as it is", FnKeyService.Unchanged), Tuple.Create("Plain F keys (for games)", FnKeyService.PlainFKeys), Tuple.Create("Laptop functions", FnKeyService.SystemKeys) })
                _keys.Items.Add(new ComboBoxItem { Content = k.Item1, Tag = k.Item2 });
            _keys.SelectionChanged += (s, a) =>
            {
                var item = _keys.SelectedItem as ComboBoxItem;
                if (!_filling && item != null) _tray.SetFnKeys((string)item.Tag);
            };
            // As in ProfilePicker: a profile loads (after the question) only when the list closes on another one or with Enter.
            // After the popup has closed, so the question does not open over a closing list.
            _profile.DropDownClosed += (s, a) => Dispatcher.BeginInvoke(new Action(LoadChosen));
            _profile.PreviewKeyDown += (s, a) =>
            {
                // With the list open, Enter closes it and DropDownClosed loads.
                if (a.Key == Key.Enter && !_profile.IsDropDownOpen) { a.Handled = true; LoadChosen(); }
            };
            _profile.IsKeyboardFocusWithinChanged += (s, a) =>
            {
                if ((bool)a.NewValue) return;
                Dispatcher.BeginInvoke(new Action(() => { if (!_closing && !_asking && !_profile.IsKeyboardFocusWithin && !_profile.IsDropDownOpen && Chosen() != null) FillProfiles(); }));
            };
            _energy.Click += (s, a) => { _tray.ToggleEnergySaver(); Refresh(); };
            _dry.Click += (s, a) =>
            {
                // The question takes the focus: keep the panel open under it.
                _asking = true;
                try { _w.ToggleDryRun(); }
                finally { _asking = false; }
                Refresh();
            };

            var open = Ui.Primary(new Button { Content = "Open RogControl" });
            open.Click += (s, a) => { CloseOnce(); _w.ShowFromTray(); };
            var exit = new Button { Content = "Exit" };
            exit.Click += (s, a) => { CloseOnce(); _w.ExitApp(); };
            var foot = new DockPanel { Margin = new Thickness(0, 14, 0, 0), LastChildFill = false };
            open.Margin = exit.Margin = new Thickness(0);
            DockPanel.SetDock(exit, Dock.Right);
            foot.Children.Add(exit);
            foot.Children.Add(open);

            _cleanMemory.Click += async (s, a) =>
            {
                _cleanMemory.IsEnabled = false;
                bool dry = _w.Engine.Settings.DryRun;
                try { await System.Threading.Tasks.Task.Run(() => StandbyService.CleanNow(_w.Engine, "asked for in the tray panel", dry)); }
                finally { _cleanMemory.IsEnabled = true; }
                if (!_closing) Refresh();
            };
            var memory = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            DockPanel.SetDock(_cleanMemory, Dock.Right);
            memory.Children.Add(_cleanMemory);
            memory.Children.Add(_memory);

            _energy.Margin = new Thickness(0, 12, 0, 6);
            _dry.Margin = new Thickness(0, 6, 0, 2);
            _dryText.Margin = new Thickness(50, 0, 0, 0);
            var body = Ui.Stack(new ModeSelector(w, Refresh, small: true), now, Line("Profile", _profile), _keysLine = Line("F1-F12", _keys), memory, _energy, _dry, _dryText, foot);
            body.Margin = new Thickness(20, 16, 20, 18);
            Content = new Border
            {
                CornerRadius = new CornerRadius(11), BorderBrush = UiExtras.Br("#434953"), BorderThickness = new Thickness(1), Background = UiExtras.Br("#24272C"),
                Child = Ui.Stack(_head, body)
            };

            FillProfiles();
            Refresh();
            _timer.Tick += (s, a) => Refresh();
            _timer.Start();
            SizeChanged += (s, a) => Place();
            Loaded += (s, a) => Place();
            Deactivated += (s, a) => { if (!_asking) CloseOnce(); };
            PreviewKeyDown += (s, a) => { if (a.Key == Key.Escape) { a.Handled = true; CloseOnce(); } };
            // Closing takes the focus away, which would close it a second time.
            Closing += (s, a) => _closing = true;
            Closed += (s, a) => { _timer.Stop(); _open = null; _closedAt = DateTime.UtcNow; };
            Loc.Apply(this);
        }

        static TextBlock Big() { return new TextBlock { FontSize = 22, FontWeight = FontWeights.SemiBold }; }

        static DockPanel Line(string label, ComboBox box)
        {
            var d = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            box.Width = 220;
            System.Windows.Automation.AutomationProperties.SetName(box, label);
            DockPanel.SetDock(box, Dock.Right);
            d.Children.Add(box);
            d.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            return d;
        }

        // Bottom right of the screen's free area, next to the clock.
        void Place()
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - ActualWidth - 12;
            Top = Math.Max(area.Top, area.Bottom - ActualHeight - 12);
        }

        void CloseOnce()
        {
            if (_closing) return;
            _closing = true;
            Close();
        }

        // The selected profile when it is not the active one, else null.
        string Chosen()
        {
            var item = _profile.SelectedItem as ComboBoxItem;
            string n = item == null ? null : item.Tag as string;
            return n == null || string.Equals(n, _w.Engine.Settings.ActiveProfile, StringComparison.OrdinalIgnoreCase) ? null : n;
        }

        void LoadChosen()
        {
            // Closing the panel (Esc, a click elsewhere) also closes the list: that is not a choice.
            if (_closing || _filling || _asking) return;
            string n = Chosen();
            if (n == null) return;
            // The question takes the focus: keep the panel open under it.
            _asking = true;
            try { _tray.AskLoadProfile(n); }
            finally { _asking = false; }
            if (_closing) return;
            FillProfiles();
            Refresh();
        }

        // The list with the active profile selected.
        void FillProfiles()
        {
            _filling = true;
            try
            {
                _profile.Items.Clear();
                string active = _w.Engine.Settings.ActiveProfile ?? "";
                var names = ProfileStore.Names();
                if (names.Count == 0 || !names.Exists(n => string.Equals(n, active, StringComparison.OrdinalIgnoreCase)))
                    _profile.Items.Add(new ComboBoxItem { Content = Loc.T(names.Count == 0 ? "No profiles saved" : "None in use"), IsSelected = true });
                foreach (var n in names) _profile.Items.Add(new ComboBoxItem { Content = n, Tag = n, IsSelected = string.Equals(n, active, StringComparison.OrdinalIgnoreCase) });
                _profile.IsEnabled = names.Count > 0;
            }
            finally { _filling = false; }
        }

        void Refresh()
        {
            var e = _w.Engine;
            var s = e.Settings;
            _filling = true;
            try
            {
                _head.Background = Ui.ModeFill(NowText.Off(e) ? PState.Unknown : e.Power.Current);
                _name.Text = NowText.ModeName(e);
                _why.Text = NowText.Why(e);
                _cpu.Text = NowText.Temp(e.CpuTemp);
                _gpu.Text = e.Power.DgpuOff ? Loc.T("Off") : NowText.Gpu(e, out _);
                // Not for parts this PC does not have.
                var c = SystemCheck.Now;
                bool fans = !FanRules.NoReadings(c.Asus, c.MakerFans);
                _fanCell.Visibility = fans ? Visibility.Visible : Visibility.Collapsed;
                _fanColumn.Width = fans ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
                _keysLine.Visibility = c.Asus != Support.No ? Visibility.Visible : Visibility.Collapsed;
                _energy.Visibility = EnergySaverRules.CannotWork(PowerNative.EnergySaverWorksOnAc, c.Battery, PcInfo.Desktop) ? Visibility.Collapsed : Visibility.Visible;
                int rpm = Math.Max(e.CpuFanRpm, e.GpuFanRpm);
                _fans.Text = rpm < 0 ? "–" : NowText.Rpm(rpm);
                var m = StandbyMemory.Read();
                _memory.Text = Loc.F("Memory: {0} kept by Windows", m.Ok ? MemoryMapRules.Size(m.StandbyMb << 20) : "–");
                _energy.IsChecked = s.UseEnergySaver;
                _dry.IsChecked = s.DryRun;
                _dryText.Text = Loc.T(NowText.DryRun(s.DryRun));
                _dryText.Foreground = s.DryRun ? Ui.Warn : Ui.Muted;
                string keys = FnKeyService.Normalize(s.FnKeysMode);
                foreach (ComboBoxItem i in _keys.Items) if ((string)i.Tag == keys) i.IsSelected = true;
            }
            finally { _filling = false; }
        }
    }
}
