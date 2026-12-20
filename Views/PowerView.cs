using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RogControl.Models;
using RogControl.Services;

namespace RogControl
{
    // Fills the Power tab (an empty TabItem in MainWindow.xaml) with the PowerView.
    public static class UiPatches
    {
        public static void Install(MainWindow w)
        {
            try
            {
                var tabs = App.FindTabs(w);
                if (tabs == null) return;
                foreach (object o in tabs.Items)
                {
                    var ti = o as TabItem;
                    if (ti == null) continue;
                    string h = ti.Header as string;
                    if (h == "Power") ti.Content = new PowerView(w);
                }
            }
            catch (Exception ex) { Log.Error("Installing the power view failed: " + ex); }
        }
    }

    public class PowerView : UserControl
    {
        static readonly string[] BoostItems = { "Don't change", "0 - Disabled", "1 - Enabled", "2 - Aggressive", "3 - Efficient enabled", "4 - Efficient aggressive" };
        static readonly string[] OvLabels = { "Don't change", "Best power efficiency", "Balanced", "Higher performance", "Best performance" };
        static readonly string[] OvValues = { "", "OVERLAY_SCHEME_MIN", "OVERLAY_SCHEME_NONE", "OVERLAY_SCHEME_HIGH", "OVERLAY_SCHEME_MAX" };

        readonly MainWindow _w;
        readonly Engine _e;
        readonly List<Action> _loads = new List<Action>();
        readonly List<Action> _saves = new List<Action>();
        readonly TextBlock _status = new TextBlock { Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        readonly TextBlock _live = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
        readonly TextBlock _check = Ui.Status();
        readonly Border[] _segs = new Border[4];
        readonly UserMode[] _segModes = { UserMode.Auto, UserMode.ForceSaver, UserMode.ForceBalanced, UserMode.ForcePerformance };
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };

        // Power profiles
        // The profile grid has three columns side by side: small minimum width so they fit a 900 px window (the grid stretches them).
        readonly ComboBox _bSaver = Combo(BoostItems, 100), _bBal = Combo(BoostItems, 100), _bPerf = Combo(BoostItems, 100);
        readonly ComboBox _oSaver = Combo(OvLabels, 100), _oBal = Combo(OvLabels, 100), _oPerf = Combo(OvLabels, 100);
        readonly CheckBox _chkOverlay = Ui.Check("Switch the Windows power mode with the profile (Best power efficiency / Balanced / Best performance)");
        readonly CheckBox _chkBoostOv = Ui.Check("Also write boost and CPU limits into the Windows power mode itself (needed when the power mode overrides the plan)");
        readonly CheckBox _chkFw = Ui.Check("Also set the ASUS firmware performance mode (Silent / Balanced / Turbo, same endpoint as G-Helper, experimental)");

        // Energy saver
        readonly CheckBox _chkEnergy = Ui.Check("Keep Windows energy saver on whenever no game runs, and off while a game runs");
        readonly CheckBox _chkEsSilent = Ui.Check("...but only in Silent (off in Balanced and Turbo)", 24);
        readonly TextBox _tbEsDelay = Ui.Number();
        readonly CheckBox _chkEsLoad = Ui.Check("Also keep it off during heavy work: the apps in the heavy-work list (Games and heavy work card), or sustained load above");
        readonly TextBox _tbEsCpu = Ui.Number(), _tbEsGpu = Ui.Number();
        readonly CheckBox _chkVisual = Ui.Check("Together with energy saver turn off transparency and animation effects (your own settings come back when energy saver goes off)");

        // Automatic switching
        readonly CheckBox _chkAuto = Ui.Check("Enable the automatic power manager (Auto mode; when off, Auto changes nothing and Silent, Balanced and Turbo apply only when picked)");
        readonly ComboBox _cmbIdle = Combo(new[] { "Silent (saves power)", "Balanced" });
        readonly CheckBox _chkBatt = Ui.Check("Use Silent while on battery");
        readonly CheckBox _chkLow = Ui.Check("Use Silent when a low-wattage charger is connected");
        readonly TextBox _tbLowW = Ui.Number();
        readonly CheckBox _chkUsbC = Ui.Check("A USB-C charger always counts as low-wattage (read from the ASUS firmware)");
        readonly CheckBox _chkFb = Ui.Check("If Windows does not report the wattage, detect a weak charger when the battery drains while plugged in");
        readonly CheckBox _chkFbGame = Ui.Check("...but never use that detection while a game is running", 24);
        readonly CheckBox _chkGame = Ui.Check("Detect games (Steam libraries, extra folders, manual list)");
        readonly CheckBox _chkGpu = Ui.Check("GPU load above the threshold means Turbo");
        readonly TextBox _tbGpu = Ui.Number();
        readonly CheckBox _chkCpu = Ui.Check("Sustained CPU load above the threshold means Turbo (CPU-heavy games such as Stellaris)");
        readonly TextBox _tbCpu = Ui.Number();
        readonly TextBox _tbToIdle = Ui.Number();
        readonly TextBox _tbToPerf = Ui.Number();
        readonly CheckBox _chkNoCap = Ui.Check("Never limit the CPU in Silent while a game is running (uses the Turbo settings instead)");

        // Windows CPU limits and Eco
        readonly CheckBox _chkCap = Ui.Check("Windows CPU limits: cap the maximum processor state and set the energy preference (does not touch CPU power limits)");
        readonly TextBox _tbCapS = Ui.Number(), _tbEppS = Ui.Number(), _tbCapP = Ui.Number(), _tbEppP = Ui.Number();

        // Games and heavy work
        readonly TextBox _tbSteam = new TextBox { VerticalContentAlignment = VerticalAlignment.Center };
        readonly TextBox _tbFolders = new TextBox { Height = 70, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        readonly TextBox _tbManual = new TextBox { Height = 60, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        readonly TextBox _tbIgnore = new TextBox { Height = 70, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        readonly CheckBox _chkHeavy = Ui.Check("Detect heavy work: benchmarks, rendering, encoding and stress tests (list under 'Heavy-work list')");
        readonly TextBox _tbHeavy = new TextBox { Height = 110, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        readonly CheckBox _chkInstall = Ui.Check("Detect installations and updates (installers, Windows Update, winget) while they work, so they do not lag");
        readonly TextBox _tbInstall = new TextBox { Height = 110, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        readonly TextBox _tbInstalled = new TextBox { Height = 140, IsReadOnly = true, TextWrapping = TextWrapping.NoWrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        public PowerView(MainWindow w)
        {
            _w = w;
            _e = w.Engine;
            var root = new StackPanel { Margin = new Thickness(18) };
            root.Children.Add(BuildMode());
            root.Children.Add(BuildProfiles());
            root.Children.Add(BuildEnergySaver());
            root.Children.Add(BuildAuto());
            root.Children.Add(BuildExtras());
            root.Children.Add(BuildGames());

            var barRow = new StackPanel { Orientation = Orientation.Horizontal };
            var applyAll = new Button { Content = "Apply all power settings", Margin = new Thickness(0, 0, 8, 0) };
            applyAll.Click += (s, a) => { foreach (var f in _saves) f(); Commit("All power", _status); };
            var revert = new Button { Content = "Revert unsaved changes" };
            revert.Click += (s, a) => { foreach (var f in _loads) f(); _status.Text = "Reverted to the saved values"; };
            barRow.Children.Add(applyAll);
            barRow.Children.Add(revert);
            barRow.Children.Add(_status);
            var bar = new Border
            {
                Background = UiExtras.Br("#242424"), BorderBrush = UiExtras.Br("#373737"),
                BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(18, 6, 18, 6), Child = barRow
            };
            var dock = new DockPanel();
            DockPanel.SetDock(bar, Dock.Bottom);
            dock.Children.Add(bar);
            dock.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root });
            Content = dock;

            foreach (var f in _loads) f();
            SettingsEvents.Replaced += () => { foreach (var f in _loads) f(); };
            // The engine went back to Auto (power manager switched off): the dashboard's mode buttons follow.
            _e.ModeReset += () => Dispatcher.BeginInvoke(new Action(() => { _w.SetMode(_e.Mode); UpdateLive(); }));
            _timer.Tick += (s, a) => { if (Shell.OnScreen(this)) UpdateLive(); };
            _timer.Start();
            UpdateLive();
        }

        // ---------- helpers ----------
        static ComboBox Combo(string[] items, double minWidth = 170)
        {
            var c = new ComboBox { MinWidth = minWidth, Margin = new Thickness(0, 2, 8, 2) };
            foreach (var i in items) c.Items.Add(i);
            return c;
        }

        // A unit or connecting word after a number box ("W", "%", "min").
        static TextBlock Unit(string t)
        {
            return new TextBlock { Text = t, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        }

        // A label above a text box.
        static TextBlock Label(string t)
        {
            return new TextBlock { Text = t, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 3) };
        }

        static StackPanel Indent(StackPanel row, double left)
        {
            row.Margin = new Thickness(left, 3, 0, 3);
            return row;
        }

        static void Put(Grid g, UIElement el, int row, int col)
        {
            Grid.SetRow(el, row);
            Grid.SetColumn(el, col);
            g.Children.Add(el);
        }

        static int PI(TextBox t, int def, int min, int max)
        {
            int v;
            if (!int.TryParse(t.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return def;
            return Math.Max(min, Math.Min(max, v));
        }

        // A typed number of minutes: 'NaN', 'Infinity' and other non-finite values keep the default; the result is 0..max.
        static double PD(TextBox t, double def, double max = 240)
        {
            double v;
            if (!double.TryParse(t.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) || double.IsNaN(v) || double.IsInfinity(v)) return def;
            return Math.Max(0, Math.Min(max, v));
        }

        static List<string> Lines(TextBox t)
        {
            return t.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        }

        static void SetBoost(ComboBox c, bool write, int value)
        {
            c.SelectedIndex = write ? Math.Max(0, Math.Min(4, value)) + 1 : 0;
        }

        // A value that is not in the list (set in settings.json or by a profile) shows as a 'Custom' item; it is
        // replaced or removed on every load, so an older custom value never stays in the list.
        static void SetOv(ComboBox c, string value)
        {
            string v = value ?? "";
            int idx = Array.IndexOf(OvValues, v);
            while (c.Items.Count > OvLabels.Length) c.Items.RemoveAt(c.Items.Count - 1);
            c.Tag = null;
            if (idx < 0)
            {
                c.Tag = v;
                c.Items.Add("Custom: " + v);
                idx = OvLabels.Length;
            }
            c.SelectedIndex = idx;
        }

        static string GetOv(ComboBox c)
        {
            int i = c.SelectedIndex;
            if (i >= 0 && i < OvValues.Length) return OvValues[i];
            return c.Tag as string ?? "";
        }

        // A settings card: title with Apply and Revert on the right, a short note, then the body (main settings first,
        // Advanced sections last) and the card's own status line last. The bar at the bottom has 'Apply all' and its status.
        Border Card(string title, string hint, UIElement body, Action save, Action load)
        {
            var apply = new Button { Content = "Apply" };
            var revert = new Button { Content = "Revert", ToolTip = "Put back the saved values of this card (unsaved changes are lost)" };
            var status = Ui.Status();
            apply.Click += (s, a) => { save(); Commit(title, status); };
            revert.Click += (s, a) => { load(); status.Text = "Reverted to the saved values " + DateTime.Now.ToString("HH:mm:ss"); };
            _saves.Add(save);
            _loads.Add(load);
            return Ui.Card(Ui.Stack(Ui.Title(title, apply, revert), string.IsNullOrEmpty(hint) ? null : Ui.Note(hint), body, status));
        }

        void Commit(string what, TextBlock status)
        {
            _e.SettingsChanged();
            _e.ReapplyPower();
            status.Text = what + " settings applied " + DateTime.Now.ToString("HH:mm:ss") + (_e.Settings.DryRun ? " (dry run: only logged)" : "");
            Log.Info("Power: " + what + " settings saved and applied");
        }

        // ---------- mode buttons and live status ----------
        Border Seg(string text, UserMode m)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(22, 10, 22, 10), Margin = new Thickness(0, 0, 8, 0),
                Cursor = Cursors.Hand, BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent,
                Child = new TextBlock { Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold }
            };
            b.MouseLeftButtonUp += (s, a) => { _w.SetMode(m); UpdateLive(); };
            Ui.Clickable(b, "Mode " + text, () => { _w.SetMode(m); UpdateLive(); });
            return b;
        }

        Border BuildMode()
        {
            var reapply = new Button { Content = "Re-apply power now" };
            reapply.Click += (s, a) => { _e.ReapplyPower(); _check.Text = "Re-applying power settings " + DateTime.Now.ToString("HH:mm:ss"); Log.Info("Re-applying power settings now"); };
            var check = new Button { Content = "Check boost in Windows" };
            check.Click += CheckBoost;

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            string[] names = { "Auto", "Silent", "Balanced", "Turbo" };
            for (int i = 0; i < 4; i++) { _segs[i] = Seg(names[i], _segModes[i]); row.Children.Add(_segs[i]); }

            return Ui.Card(Ui.Stack(
                Ui.Title("Mode", reapply, check),
                Ui.Note("Auto switches by itself (battery, charger, games, CPU and GPU load) while the power manager is on; Silent, Balanced and Turbo stay until you pick Auto again or switch the power manager off. The outlined button is the profile running now."),
                row,
                _live,
                _check));
        }

        async void CheckBoost(object sender, RoutedEventArgs a)
        {
            _check.Text = "Reading from Windows...";
            try { _check.Text = await Task.Run(() => _e.Power.BoostReadback()); }
            catch (Exception ex) { _check.Text = "Failed: " + ex.Message; }
        }

        void UpdateLive()
        {
            try
            {
                var e = _e;
                for (int i = 0; i < 4; i++)
                {
                    bool sel = e.Mode == _segModes[i];
                    _segs[i].Background = sel ? Ui.Accent : UiExtras.Br("#33363F");
                    PState ps = i == 1 ? PState.Saver : i == 2 ? PState.Balanced : i == 3 ? PState.Performance : PState.Unknown;
                    bool running = ps != PState.Unknown && e.Power.Current == ps;
                    _segs[i].BorderBrush = running ? Ui.Text : Brushes.Transparent;
                }
                string cpu = double.IsNaN(e.Power.CpuAverage) ? "n/a" : e.Power.CpuAverage.ToString("0") + "%";
                _live.Text = "Running now: " + PowerManager.Label(e.Power.Current) + (e.Settings.DryRun ? "   (DRY RUN - nothing is written)" : "") + Environment.NewLine
                    + "Why: " + e.PowerReason + Environment.NewLine
                    + "CPU load (smoothed) " + cpu + "    GPU " + (e.GpuOk ? e.GpuUtil + "%" : "n/a") + "    Game: " + (e.Game ?? "none") + "    Heavy work: " + (e.Heavy ?? "none")
                    + (e.Settings.UseEnergySaver ? Environment.NewLine + "Energy saver: " + e.Power.EnergySaverStatus : "");
            }
            catch { }
        }

        // ---------- profiles ----------
        Border BuildProfiles()
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            for (int i = 0; i < 3; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int r = 0; r < 4; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            string[] heads = { "Silent (saver)", "Balanced", "Turbo (performance)" };
            for (int i = 0; i < 3; i++) Put(grid, new TextBlock { Text = heads[i], FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) }, 0, i + 1);
            Put(grid, new TextBlock { Text = "CPU boost", Margin = new Thickness(0, 7, 0, 0) }, 1, 0);
            Put(grid, _bSaver, 1, 1); Put(grid, _bBal, 1, 2); Put(grid, _bPerf, 1, 3);
            Put(grid, new TextBlock { Text = "Windows power mode", Margin = new Thickness(0, 7, 0, 0) }, 2, 0);
            Put(grid, _oSaver, 2, 1); Put(grid, _oBal, 2, 2); Put(grid, _oPerf, 2, 3);
            Put(grid, new TextBlock { Text = "ASUS firmware mode", Margin = new Thickness(0, 7, 0, 0) }, 3, 0);
            string[] fw = { "Silent", "Balanced", "Turbo" };
            for (int i = 0; i < 3; i++) Put(grid, new TextBlock { Text = fw[i], Foreground = Ui.Muted, Margin = new Thickness(0, 7, 0, 0) }, 3, i + 1);

            var body = Ui.Stack(
                grid,
                _chkOverlay,
                _chkFw,
                Ui.Advanced(Ui.Stack(
                    _chkBoostOv,
                    Ui.Note("Boost: 'Don't change' leaves the Windows value alone, so Silent can never switch boost off unless you choose 0 here. Windows boost values: 0 disabled, 1 enabled, 2 aggressive, 3 efficient enabled, 4 efficient aggressive.")),
                    "Power mode and boost details"));

            Action load = () =>
            {
                var s = _e.Settings;
                SetBoost(_bSaver, s.SaverBoostWrite, s.SaverBoostMode);
                SetBoost(_bBal, s.BalancedBoostWrite, s.BalancedBoostMode);
                SetBoost(_bPerf, s.PerformanceBoostWrite, s.PerformanceBoostMode);
                SetOv(_oSaver, s.SaverOverlay); SetOv(_oBal, s.BalancedOverlay); SetOv(_oPerf, s.PerformanceOverlay);
                _chkOverlay.IsChecked = s.UseOverlay; _chkBoostOv.IsChecked = s.WriteBoostToOverlay;
                _chkFw.IsChecked = s.FirmwareModeEnabled;
            };
            Action save = () =>
            {
                var s = _e.Settings;
                s.SaverBoostWrite = _bSaver.SelectedIndex > 0; if (_bSaver.SelectedIndex > 0) s.SaverBoostMode = _bSaver.SelectedIndex - 1;
                s.BalancedBoostWrite = _bBal.SelectedIndex > 0; if (_bBal.SelectedIndex > 0) s.BalancedBoostMode = _bBal.SelectedIndex - 1;
                s.PerformanceBoostWrite = _bPerf.SelectedIndex > 0; if (_bPerf.SelectedIndex > 0) s.PerformanceBoostMode = _bPerf.SelectedIndex - 1;
                s.SaverOverlay = GetOv(_oSaver); s.BalancedOverlay = GetOv(_oBal); s.PerformanceOverlay = GetOv(_oPerf);
                s.UseOverlay = _chkOverlay.IsChecked == true; s.WriteBoostToOverlay = _chkBoostOv.IsChecked == true;
                s.FirmwareModeEnabled = _chkFw.IsChecked == true;
            };
            return Card("Power profiles", "What Silent, Balanced and Turbo set; 'Don't change' leaves the Windows value alone. Saved app profiles (all settings) are in the General section. Nothing is written while dry run is on.", body, save, load);
        }

        // ---------- energy saver ----------
        Border BuildEnergySaver()
        {
            var body = Ui.Stack(
                _chkEnergy,
                _chkEsSilent,
                Ui.Advanced(Ui.Stack(
                    Ui.Row("Turn it on after a game ends (also after RogControl starts)", _tbEsDelay, Unit("min")),
                    _chkEsLoad,
                    Indent(Ui.Row("CPU", _tbEsCpu, Unit("%"), Unit("or GPU"), _tbEsGpu, Unit("%")), 24),
                    _chkVisual,
                    Ui.Note("Energy saver is set two ways: the power plan's energy saver threshold goes to 100% (Windows then keeps energy saver on all the time, plugged in and on battery) and the Energy saver switch in Quick Settings is turned on at once. While a game runs the threshold is 0% and the switch is off. Heavy work (the listed apps, or load above the values for about half a minute) counts like a game here, and also for Auto (Turbo). If you switch energy saver by hand, RogControl leaves it until the next change.")),
                    "Delay, heavy work and visual effects"));

            Action load = () =>
            {
                var s = _e.Settings;
                _chkEnergy.IsChecked = s.UseEnergySaver;
                _chkVisual.IsChecked = s.SaverVisualEffects;
                _chkEsSilent.IsChecked = s.EnergySaverOnlyInSilent;
                _chkEsLoad.IsChecked = s.EnergySaverOffOnLoad;
                _tbEsCpu.Text = s.EnergySaverCpuLoad.ToString(CultureInfo.InvariantCulture);
                _tbEsGpu.Text = s.EnergySaverGpuLoad.ToString(CultureInfo.InvariantCulture);
                _tbEsDelay.Text = s.EnergySaverDelayMinutes.ToString(CultureInfo.InvariantCulture);
            };
            Action save = () =>
            {
                var s = _e.Settings;
                s.UseEnergySaver = _chkEnergy.IsChecked == true;
                s.SaverVisualEffects = _chkVisual.IsChecked == true;
                s.EnergySaverOnlyInSilent = _chkEsSilent.IsChecked == true;
                s.EnergySaverOffOnLoad = _chkEsLoad.IsChecked == true;
                s.EnergySaverCpuLoad = PI(_tbEsCpu, 50, 5, 100);
                s.EnergySaverGpuLoad = PI(_tbEsGpu, 50, 5, 100);
                s.EnergySaverDelayMinutes = Math.Min(120, PD(_tbEsDelay, 2));
            };
            return Card("Energy saver", "Windows energy saver stays on while nothing busy runs and goes off for games and heavy work. Plugged in, it needs Windows 11 24H2 or later.", body, save, load);
        }

        // ---------- automatic switching ----------
        Border BuildAuto()
        {
            var body = Ui.Stack(
                _chkAuto,
                Ui.Row("When nothing needs performance, use", _cmbIdle),
                _chkBatt,
                _chkLow,
                _chkGame,
                _chkGpu,
                _chkCpu,
                _chkNoCap,
                Ui.Advanced(Ui.Stack(
                    Ui.Row("GPU load threshold", _tbGpu, Unit("%")),
                    Ui.Row("CPU load threshold", _tbCpu, Unit("%")),
                    Ui.Row("Go to Turbo after the load starts", _tbToPerf, Unit("min")),
                    Ui.Row("Go back to the idle profile after the load is gone", _tbToIdle, Unit("min"))),
                    "Load thresholds and delays"),
                Ui.Advanced(Ui.Stack(
                    Ui.Row("A charger counts as low-wattage below", _tbLowW, Unit("W")),
                    _chkUsbC,
                    _chkFb,
                    _chkFbGame),
                    "Charger detection"));

            Action load = () =>
            {
                var s = _e.Settings;
                _chkAuto.IsChecked = s.PowerManagerEnabled;
                _cmbIdle.SelectedIndex = string.Equals(s.AutoIdleProfile, "balanced", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                _chkBatt.IsChecked = s.SaverOnBattery; _chkLow.IsChecked = s.SaverOnLowCharger;
                _tbLowW.Text = s.LowChargerWatts.ToString(CultureInfo.InvariantCulture);
                _chkUsbC.IsChecked = s.UsbCCountsAsLow; _chkFb.IsChecked = s.LowChargerFallback; _chkFbGame.IsChecked = s.FallbackNotInGame;
                _chkGame.IsChecked = s.GameDetectionEnabled;
                _chkGpu.IsChecked = s.UseGpuThreshold; _tbGpu.Text = s.GpuThresholdPercent.ToString(CultureInfo.InvariantCulture);
                _chkCpu.IsChecked = s.UseCpuThreshold; _tbCpu.Text = s.CpuThresholdPercent.ToString(CultureInfo.InvariantCulture);
                _tbToIdle.Text = s.EnterSaverAfterMinutes.ToString(CultureInfo.InvariantCulture);
                _tbToPerf.Text = s.EnterPerformanceAfterMinutes.ToString(CultureInfo.InvariantCulture);
                _chkNoCap.IsChecked = s.NoCapInGame;
            };
            Action save = () =>
            {
                var s = _e.Settings;
                s.PowerManagerEnabled = _chkAuto.IsChecked == true;
                s.AutoIdleProfile = _cmbIdle.SelectedIndex == 1 ? "balanced" : "silent";
                s.SaverOnBattery = _chkBatt.IsChecked == true; s.SaverOnLowCharger = _chkLow.IsChecked == true;
                s.LowChargerWatts = PI(_tbLowW, 120, 10, 400);
                s.UsbCCountsAsLow = _chkUsbC.IsChecked == true; s.LowChargerFallback = _chkFb.IsChecked == true; s.FallbackNotInGame = _chkFbGame.IsChecked == true;
                s.GameDetectionEnabled = _chkGame.IsChecked == true;
                s.UseGpuThreshold = _chkGpu.IsChecked == true; s.GpuThresholdPercent = PI(_tbGpu, 38, 1, 100);
                s.UseCpuThreshold = _chkCpu.IsChecked == true; s.CpuThresholdPercent = PI(_tbCpu, 35, 1, 100);
                s.EnterSaverAfterMinutes = PD(_tbToIdle, 2); s.EnterPerformanceAfterMinutes = PD(_tbToPerf, 0.2);
                s.NoCapInGame = _chkNoCap.IsChecked == true;
            };
            return Card("Automatic switching", "Used in Auto mode. Battery and a low-wattage charger always win over the load triggers. Switching the power manager off goes back to Auto and puts boost, CPU limits, the power mode and the NVIDIA GPU back.", body, save, load);
        }

        // ---------- Windows CPU limits (Eco mode is in the Graphics section) ----------
        Border BuildExtras()
        {
            var body = Ui.Stack(
                _chkCap,
                Ui.Advanced(Ui.Stack(
                    Ui.Row("Silent: maximum processor state", _tbCapS, Unit("%")),
                    Ui.Row("Silent: energy preference (100 = efficiency)", _tbEppS),
                    Ui.Row("Balanced and Turbo: maximum processor state", _tbCapP, Unit("%")),
                    Ui.Row("Balanced and Turbo: energy preference (0 = performance)", _tbEppP)),
                    "CPU limit values"));
            Action load = () =>
            {
                var s = _e.Settings;
                _chkCap.IsChecked = s.SaverCpuCap;
                _tbCapS.Text = s.SaverMaxCpuPercent.ToString(CultureInfo.InvariantCulture); _tbEppS.Text = s.SaverEpp.ToString(CultureInfo.InvariantCulture);
                _tbCapP.Text = s.PerformanceMaxCpuPercent.ToString(CultureInfo.InvariantCulture); _tbEppP.Text = s.PerformanceEpp.ToString(CultureInfo.InvariantCulture);
            };
            Action save = () =>
            {
                var s = _e.Settings;
                s.SaverCpuCap = _chkCap.IsChecked == true;
                s.SaverMaxCpuPercent = PI(_tbCapS, 60, 5, 100); s.SaverEpp = PI(_tbEppS, 100, 0, 100);
                s.PerformanceMaxCpuPercent = PI(_tbCapP, 100, 5, 100); s.PerformanceEpp = PI(_tbEppP, 33, 0, 100);
            };
            return Card("Windows CPU limits (optional)", "Off by default. A CPU cap slows the whole PC, so leave it off unless you need it.", body, save, load);
        }

        // ---------- games ----------
        Border BuildGames()
        {
            var resetHeavy = new Button { Content = "Default heavy-work list" };
            resetHeavy.Click += (s, a) => _tbHeavy.Text = string.Join(Environment.NewLine, AppSettings.DefaultHeavy());
            var resetInstall = new Button { Content = "Default installation list" };
            resetInstall.Click += (s, a) => _tbInstall.Text = string.Join(Environment.NewLine, AppSettings.DefaultInstall());
            var rescan = new Button { Content = "Rescan Steam games", ToolTip = "Looks in the Steam folder typed above (Apply saves it for game detection)" };
            var installedFold = Ui.Advanced(_tbInstalled, "Installed Steam games found (read-only)");
            var rescanStatus = Ui.Status();
            rescan.Click += async (s, a) =>
            {
                // Scans the folder as typed, without saving it; detection uses it only after Apply. When it is the saved
                // folder the detector is refreshed as well.
                string typed = _tbSteam.Text.Trim();
                bool saved = string.Equals(typed, (_e.Settings.SteamPath ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
                rescan.IsEnabled = false;
                rescanStatus.Text = "Scanning " + (typed.Length == 0 ? "(no Steam folder)" : typed) + "...";
                try
                {
                    List<string> games;
                    if (saved) { var st = _e.Settings; await Task.Run(() => _e.Games.Configure(st, true)); games = _e.Games.Installed; }
                    else games = await Task.Run(() => { List<string> r, g; GameDetector.ScanSteam(typed, out r, out g); return g; });
                    ShowInstalled(games);
                    installedFold.IsExpanded = true;
                    rescanStatus.Text = games.Count + (games.Count == 1 ? " game" : " games") + " found " + DateTime.Now.ToString("HH:mm:ss")
                        + (saved ? "" : ". This folder is not saved yet: press Apply on this card to use it for game detection.");
                }
                catch (Exception ex) { rescanStatus.Text = "Scan failed: " + ex.Message; }
                finally { rescan.IsEnabled = true; }
            };

            var body = Ui.Stack(
                Label("Steam folder"),
                _tbSteam,
                Label("Manual game processes (one per line, without .exe, for example stellaris)"),
                _tbManual,
                _chkHeavy,
                _chkInstall,
                Ui.Buttons(rescan),
                rescanStatus,
                Ui.Advanced(Ui.Stack(
                    Label("Extra game folders (one per line: Epic, GOG and so on)"),
                    _tbFolders,
                    Label("Ignored processes (never count as a game, for example Wallpaper Engine)"),
                    _tbIgnore),
                    "Extra game folders and ignored processes"),
                Ui.Advanced(Ui.Stack(
                    Ui.Note("One process name per line, without .exe; a name ending in * matches every name that starts with it. While one of these runs, Auto uses Turbo and energy saver stays off, like for a game. The gaming refresh rate is not used for them."),
                    _tbHeavy,
                    Ui.Buttons(resetHeavy)),
                    "Heavy-work list"),
                Ui.Advanced(Ui.Stack(
                    Ui.Note("One process name per line, without .exe: x* starts with, *x ends with, *x* contains. A listed process counts only while it works (5 % of one CPU core or 2 MB/s of disk I/O) and for one minute after, because installer services stay loaded after they finish. While one works, Auto uses Turbo and energy saver stays off, like for heavy work; it does not start a statistics recording."),
                    _tbInstall,
                    Ui.Buttons(resetInstall)),
                    "Installation list"),
                installedFold);
            Action load = () =>
            {
                var s = _e.Settings;
                _tbSteam.Text = s.SteamPath;
                _tbFolders.Text = string.Join(Environment.NewLine, s.ExtraGameFolders);
                _tbManual.Text = string.Join(Environment.NewLine, s.ManualProcesses);
                _tbIgnore.Text = string.Join(Environment.NewLine, s.IgnoredProcesses);
                _chkHeavy.IsChecked = s.HeavyAppDetection;
                _tbHeavy.Text = string.Join(Environment.NewLine, s.HeavyProcesses);
                _chkInstall.IsChecked = s.InstallDetection;
                _tbInstall.Text = string.Join(Environment.NewLine, s.InstallProcesses);
                ShowInstalled();
            };
            Action save = () =>
            {
                var s = _e.Settings;
                s.SteamPath = _tbSteam.Text.Trim();
                s.ExtraGameFolders = Lines(_tbFolders); s.ManualProcesses = Lines(_tbManual); s.IgnoredProcesses = Lines(_tbIgnore);
                s.HeavyAppDetection = _chkHeavy.IsChecked == true;
                s.HeavyProcesses = Lines(_tbHeavy);
                s.InstallDetection = _chkInstall.IsChecked == true;
                s.InstallProcesses = Lines(_tbInstall);
            };
            return Card("Games and heavy work", "Where to look for games. A game in the manual list always counts as a game while its process runs.", body, save, load);
        }

        void ShowInstalled(List<string> games = null)
        {
            games = games ?? _e.Games.Installed;
            _tbInstalled.Text = games.Count == 0
                ? "None found - check the Steam folder path"
                : string.Join(Environment.NewLine, games);
        }
    }
}
