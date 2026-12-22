using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RogControl.Models;
using RogControl.Services;

namespace RogControl
{
    public partial class MainWindow : Window
    {
        public Engine Engine { get; private set; }
        public bool Exiting;
        readonly DispatcherTimer _timer = new DispatcherTimer();
        bool _busy, _tickAgain;
        int _logLen;
        readonly KeyboardLightingService _kb = new KeyboardLightingService();

        public MainWindow()
        {
            InitializeComponent();
            Engine = new Engine();
            LoadToUi();
            tbLog.Text = Log.Dump();
            _logLen = tbLog.Text.Length;
            Log.Line += OnLog;
            _timer.Tick += async (s, e) => await TickAsync(false);
            _timer.Interval = TimeSpan.FromSeconds(Math.Max(1, Engine.Settings.PollSeconds));
            _timer.Start();
            StateChanged += (s, e) => UpdateMaxState();
            Engine.Resumed += () => Dispatcher.BeginInvoke(new Action(() => ApplyKeyboardLater("after wake")));
            // The fan service switched fan or mid-fan writes off after failures: untick them so 'Save all' does not switch them on again.
            // Only the two checkboxes, so curve edits not yet applied are kept.
            Engine.Fans.SafetyDisabled += () => Dispatcher.BeginInvoke(new Action(() =>
            {
                chkFanWrite.IsChecked = Engine.Settings.FanWritesEnabled;
                chkMid.IsChecked = Engine.Settings.MidFanEnabled;
            }));
            ApplyKeyboardLater("at startup");
            var _ = TickAsync();
        }

        public void ShowFromTray() { Show(); WindowState = WindowState.Normal; Activate(); }

        public void ReapplyNow() { BtnReapply_Click(null, null); }

        public void ExitApp()
        {
            Exiting = true;
            _timer.Stop();
            Application.Current.Shutdown();
        }

        public void SetMode(UserMode m)
        {
            Engine.Mode = m;
            rbAuto.IsChecked = m == UserMode.Auto;
            rbPerf.IsChecked = m == UserMode.ForcePerformance;
            rbSaver.IsChecked = m == UserMode.ForceSaver;
            Log.Info("Mode set to " + m);
            var _ = TickAsync();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!Exiting)
            {
                e.Cancel = true;
                if (Engine.Settings.CloseToTray) Hide();
                else ExitApp();
                return;
            }
            base.OnClosing(e);
        }

        void UpdateMaxState()
        {
            bool max = WindowState == WindowState.Maximized;
            var t = SystemParameters.WindowResizeBorderThickness;
            Root.Margin = max ? new Thickness(t.Left, t.Top, t.Right, t.Bottom) : new Thickness(0);
            btnMax.Content = max ? "\uE923" : "\uE922";
            btnMax.ToolTip = max ? "Restore" : "Maximize";
        }

        void BtnMin_Click(object sender, RoutedEventArgs e)
        {
            if (Engine.Settings.CloseToTray) Hide();
            else WindowState = WindowState.Minimized;
        }
        void BtnMax_Click(object sender, RoutedEventArgs e) { WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; }
        void BtnClose_Click(object sender, RoutedEventArgs e) { Close(); }
        void BtnExit_Click(object sender, RoutedEventArgs e) { ExitApp(); }

        void OnLog(string line)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                tbLog.AppendText(line + Environment.NewLine);
                // Running length: reading tbLog.Text builds the whole string, so it is read only when trimming.
                _logLen += line.Length + Environment.NewLine.Length;
                if (_logLen > 60000)
                {
                    string all = tbLog.Text;
                    if (all.Length > 60000) { all = all.Substring(30000); tbLog.Text = all; }
                    _logLen = all.Length;
                }
                tbLog.ScrollToEnd();
            }));
        }

        // A tick asked for while one runs (mode change, Apply) is not dropped: one more tick runs right after it.
        // The poll timer passes false, so a slow tick is skipped as before instead of making the ticks run back to back.
        async Task TickAsync(bool request = true)
        {
            if (_busy) { if (request) _tickAgain = true; return; }
            _busy = true;
            try
            {
                do
                {
                    _tickAgain = false;
                    try { await Engine.TickAsync(); Refresh(); }
                    catch (Exception ex) { Log.Error("Tick failed: " + ex.Message); }
                } while (_tickAgain);
            }
            finally { _busy = false; }
        }

        static string T(double v) { return double.IsNaN(v) ? "n/a" : v.ToString("0") + " \u00B0C"; }

        static string At(DateTime t) { return t == DateTime.MinValue ? "not yet" : t.ToString("HH:mm:ss"); }

        string FanText(int pct, int rpm)
        {
            var s = Engine.Settings;
            string r = rpm >= 0 ? rpm + " RPM" : null;
            if (!s.FanLinkEnabled || double.IsNaN(Engine.Fans.EffectiveTemp)) return r ?? "firmware";
            bool live = s.FanWritesEnabled && !s.DryRun && SelfTestGate.FanOk();
            return pct + "%" + (live ? "" : " (preview)") + (r != null ? " / " + r : "");
        }

        string MidText()
        {
            var e = Engine;
            if (!e.MidSupported) return "none";
            string r = e.MidFanRpm >= 0 ? e.MidFanRpm + " RPM" : "n/a";
            if (e.Settings.MidFanEnabled && e.Settings.FanLinkEnabled && e.Fans.MidPct > 0) r = e.Fans.MidPct + "% / " + r;
            return r;
        }

        void ApplyKeyboardLater(string why)
        {
            var s = Engine.Settings;
            if (!s.KeyboardLightingEnabled || !s.KeyboardApplyOnStart) return;
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            t.Tick += async (a, b) =>
            {
                t.Stop();
                var cur = Engine.Settings;
                if (!cur.KeyboardLightingEnabled) return;
                if (cur.DryRun) { Log.Info("[DRYRUN] Would re-apply keyboard lighting " + why); return; }
                // The HID search and writes can take a while: off the UI thread.
                string r;
                try { r = await Task.Run(() => { KeyboardLightingService.Forget(); return _kb.Apply(cur); }); }
                catch (Exception ex) { r = "Keyboard lighting failed: " + ex.Message; }
                txKbStatus.Text = r;
                Log.Info("Keyboard lighting re-applied " + why + ": " + r);
            };
            t.Start();
        }

        void Refresh()
        {
            var e = Engine; var b = e.Battery;
            tvCpuTemp.Text = T(e.CpuTemp);
            tvGpuTemp.Text = e.Power.DgpuOff ? "off (Eco)" : e.GpuOk ? T(e.GpuTemp) : "n/a";
            tvEffTemp.Text = T(e.Fans.EffectiveTemp);
            tvGpuLoad.Text = e.Power.DgpuOff ? "off (Eco)" : e.GpuOk ? e.GpuUtil + "%" : "n/a";
            tvCpuFan.Text = FanText(e.Fans.CpuPct, e.CpuFanRpm);
            tvGpuFan.Text = FanText(e.Fans.GpuPct, e.GpuFanRpm);
            tvMidFan.Text = MidText();
            tvHz.Text = e.Settings.DisplayEnabled && e.Display.CurrentHz > 0 ? e.Display.CurrentHz + " Hz" : "n/a";
            tvCharger.Text = !e.ChargerNow.OnAc ? "battery" : e.ChargerNow.UsbC ? "USB-C" : e.ChargerNow.ChargerMode == 1 ? "barrel" : "AC";
            tvBatt.Text = b.Present ? b.Percent + "%  " + (b.OnAc ? "AC" : "battery") : "none";
            tvBattHealth.Text = b.Present && b.DesignMwh > 0 ? b.HealthPercent.ToString("0.0") + "%" : "n/a";
            tvPState.Text = e.Power.Current == PState.Unknown ? "..." : ModeName(e.Power.Current);
            txChargerInfo.Text = "Charger: " + e.ChargerNow.Text + (e.ChargerNow.IsLow && e.Settings.SaverOnLowCharger ? "  -> LOW-WATTAGE, saver mode" : "");
            txGame.Text = "Running games: " + (e.Game ?? "none detected") + "   (watching " + e.Games.RootCount + " folders, " + e.Games.Installed.Count + " Steam games installed)";
            txPower.Text = "Power state: " + (e.Power.Current == PState.Unknown ? "starting..." : ModeName(e.Power.Current)) + (e.Settings.DryRun ? "  (dry run - not applied)" : "");
            txPowerWhy.Text = e.PowerReason;
            txCharge.Text = e.ChargeStatus;
            txFan.Text = "Fans: " + e.FanStatus;
            txEnforce.Text = "Last applied: power settings " + At(e.Power.AppliedAt) + ", charge limit " + At(e.Charge.AppliedAt)
                + (e.Settings.EnforceMinutes > 0 ? "   (re-check every " + e.Settings.EnforceMinutes + " min)" : "   (re-check off)");
            // Without a design capacity the health cannot be worked out (HealthPercent is then 0).
            txHealth.Text = "Battery health: " + (b.DesignMwh > 0 ? b.HealthPercent.ToString("0.0") + "%" : "n/a (design capacity not reported)");
            txCap.Text = "Design capacity: " + b.DesignMwh.ToString("0") + " mWh  (~" + b.ToMah(b.DesignMwh).ToString("0") + " mAh)";
            txCap2.Text = "Full-charge capacity now: " + b.FullMwh.ToString("0") + " mWh  (~" + b.ToMah(b.FullMwh).ToString("0") + " mAh)";
            txCycles.Text = "Cycle count: " + (b.CycleCount >= 0 ? b.CycleCount.ToString() : "not reported");
            var last = e.Settings.LastCalibration;
            double days = last == DateTime.MinValue ? double.MaxValue : (DateTime.Now - last).TotalDays;
            txCalib.Text = days > e.Settings.CalibrationReminderDays
                ? "Calibration due (" + (last == DateTime.MinValue ? "never done" : (int)days + " days ago") + "). Optional: it recalibrates the gauge, it does not restore capacity."
                : "";
            txFanLive.Text = e.FanStatus;
            txMidInfo.Text = e.MidSupported ? "This laptop has a third fan (reads " + (e.MidFanRpm >= 0 ? e.MidFanRpm + " RPM" : "n/a") + ")." : "No third fan answered on this laptop, so these settings are ignored.";
            txDisplayLive.Text = e.Settings.DisplayEnabled ? "Screen: " + e.Display.Status : "Refresh-rate switching is off.";
        }

        // The profile names used everywhere else (mode bar, tray): Silent, Balanced, Turbo.
        static string ModeName(PState p)
        {
            return p == PState.Saver ? "Silent" : p == PState.Balanced ? "Balanced" : p == PState.Performance ? "Turbo" : "n/a";
        }

        void LoadToUi()
        {
            chkDry.IsChecked = Engine.Settings.DryRun;
            LoadDisplay(); LoadBattery(); LoadFans(); LoadKb(); LoadGeneral();
        }

        void LoadDisplay()
        {
            var s = Engine.Settings;
            chkDisplay.IsChecked = s.DisplayEnabled;
            tbHzNormal.Text = s.HzNormal.ToString(); tbHzGaming.Text = s.HzGaming.ToString();
            tbHzBattery.Text = s.HzOnBattery.ToString(); tbHzLow.Text = s.HzLowCharger.ToString();
        }

        void LoadBattery()
        {
            var s = Engine.Settings;
            chkLimit.IsChecked = s.ChargeLimitEnabled; slLimit.Value = s.ChargeLimitPercent;
            // The slider snaps and keeps 60..80, so the label shows what it holds (what Save writes), not the raw setting.
            txLimitVal.Text = (int)slLimit.Value + "%";
            tbPlug.Text = s.PluggedMinutesBeforeLimit.ToString();
            chkChargeBypass.IsChecked = s.ChargeBypassTest;
            // Never hidden while the test is bypassed.
            if (s.ChargeBypassTest) exBattAdvanced.IsExpanded = true;
            tbCalDays.Text = s.CalibrationReminderDays.ToString();
        }

        void LoadFans()
        {
            var s = Engine.Settings;
            chkFan.IsChecked = s.FanLinkEnabled; chkFanWrite.IsChecked = s.FanWritesEnabled;
            tbSafety.Text = s.FanSafetyTemp.ToString();
            tbCpuCurve.Text = CurveText(s.CpuFanCurve);
            tbGpuCurve.Text = CurveText(s.GpuFanCurve);
            chkMid.IsChecked = s.MidFanEnabled;
            cbMidSource.SelectedIndex = s.MidFanSource == "gpu" ? 1 : s.MidFanSource == "max" ? 2 : 0;
            tbMidCurve.Text = CurveText(s.MidFanCurve);
        }

        void LoadKb()
        {
            var s = Engine.Settings;
            chkKb.IsChecked = s.KeyboardLightingEnabled;
            tbKbColor.Text = s.KeyboardR.ToString("X2") + s.KeyboardG.ToString("X2") + s.KeyboardB.ToString("X2");
            rbKbBreathing.IsChecked = s.KeyboardLightingMode == "breathing";
            rbKbCycle.IsChecked = s.KeyboardLightingMode == "cycle";
            rbKbRainbow.IsChecked = s.KeyboardLightingMode == "rainbow";
            rbKbStrobe.IsChecked = s.KeyboardLightingMode == "strobe";
            rbKbStatic.IsChecked = !(rbKbBreathing.IsChecked == true || rbKbCycle.IsChecked == true || rbKbRainbow.IsChecked == true || rbKbStrobe.IsChecked == true);
            chkKbBright.IsChecked = s.KeyboardSetBrightness;
            slKbBright.Value = Math.Max(0, Math.Min(3, s.KeyboardBrightness));
            txKbBrightVal.Text = ((int)slKbBright.Value).ToString();
            chkKbStart.IsChecked = s.KeyboardApplyOnStart;
        }

        void LoadGeneral()
        {
            var s = Engine.Settings;
            chkStartWin.IsChecked = s.StartWithWindows; chkStartMin.IsChecked = s.StartMinimized;
            chkCloseTray.IsChecked = s.CloseToTray;
            tbPoll.Text = s.PollSeconds.ToString();
            tbEnforce.Text = s.EnforceMinutes.ToString();
            btnMin.ToolTip = s.CloseToTray ? "Minimize to tray" : "Minimize";
        }

        static int I(TextBox t, int def, int min, int max)
        {
            int v;
            if (!int.TryParse(t.Text.Trim(), out v)) return def;
            return Math.Max(min, Math.Min(max, v));
        }

        static List<FanPoint> Curve(TextBox t, List<FanPoint> fallback)
        {
            return ParseCurve(t.Text) ?? fallback;
        }

        // The fan curve text format: one 'temp,percent' per line (',', ';' or a space between), temperature 0..110 °C and
        // percent 0..100 (clamped), sorted by temperature; lines that do not parse are skipped. Fewer than two points: null
        // (Apply then keeps the saved curve). The graph editor (Views/FanCurveEditor.cs) uses the same rules.
        internal static List<FanPoint> ParseCurve(string text)
        {
            var list = new List<FanPoint>();
            foreach (var l in (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0))
            {
                var p = l.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                int a, b;
                if (p.Length == 2 && int.TryParse(p[0], out a) && int.TryParse(p[1], out b))
                    list.Add(new FanPoint { Temp = Math.Max(0, Math.Min(110, a)), Percent = Math.Max(0, Math.Min(100, b)) });
            }
            return list.Count >= 2 ? list.OrderBy(x => x.Temp).ToList() : null;
        }

        internal static string CurveText(IEnumerable<FanPoint> curve)
        {
            return string.Join(Environment.NewLine, curve.Select(p => p.Temp + "," + p.Percent));
        }

        static bool TryHex(string text, out int r, out int g, out int b)
        {
            r = g = b = 0;
            string hex = (text ?? "").Trim().TrimStart('#');
            int rgb;
            if (hex.Length != 6 || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb)) return false;
            r = (rgb >> 16) & 255; g = (rgb >> 8) & 255; b = rgb & 255;
            return true;
        }

        void TbKbColor_Changed(object sender, TextChangedEventArgs e)
        {
            if (bdKbSwatch == null) return;
            int r, g, b;
            if (TryHex(tbKbColor.Text, out r, out g, out b))
                bdKbSwatch.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb((byte)r, (byte)g, (byte)b));
        }

        void SlKbBright_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (txKbBrightVal != null) txKbBrightVal.Text = ((int)slKbBright.Value).ToString();
        }

        void SaveDisplay(AppSettings s)
        {
            s.DisplayEnabled = chkDisplay.IsChecked == true;
            s.HzNormal = I(tbHzNormal, 0, 0, 1000); s.HzGaming = I(tbHzGaming, 0, 0, 1000);
            s.HzOnBattery = I(tbHzBattery, 60, 0, 1000); s.HzLowCharger = I(tbHzLow, 60, 0, 1000);
        }

        void SaveBattery(AppSettings s)
        {
            s.ChargeLimitEnabled = chkLimit.IsChecked == true; s.ChargeLimitPercent = (int)slLimit.Value;
            s.PluggedMinutesBeforeLimit = I(tbPlug, 30, 0, 100000);
            s.ChargeBypassTest = chkChargeBypass.IsChecked == true;
            s.CalibrationReminderDays = I(tbCalDays, 90, 1, 3650);
        }

        void SaveFans(AppSettings s)
        {
            s.FanLinkEnabled = chkFan.IsChecked == true; s.FanWritesEnabled = chkFanWrite.IsChecked == true;
            s.FanSafetyTemp = I(tbSafety, 88, 60, 105);
            s.CpuFanCurve = Curve(tbCpuCurve, s.CpuFanCurve); s.GpuFanCurve = Curve(tbGpuCurve, s.GpuFanCurve);
            s.MidFanEnabled = chkMid.IsChecked == true;
            s.MidFanSource = cbMidSource.SelectedIndex == 1 ? "gpu" : cbMidSource.SelectedIndex == 2 ? "max" : "cpu";
            s.MidFanCurve = Curve(tbMidCurve, s.MidFanCurve);
        }

        void SaveKb(AppSettings s)
        {
            s.KeyboardLightingEnabled = chkKb.IsChecked == true;
            int r, g, b;
            if (TryHex(tbKbColor.Text, out r, out g, out b)) { s.KeyboardR = r; s.KeyboardG = g; s.KeyboardB = b; }
            s.KeyboardLightingMode = rbKbBreathing.IsChecked == true ? "breathing" : rbKbCycle.IsChecked == true ? "cycle" : rbKbRainbow.IsChecked == true ? "rainbow" : rbKbStrobe.IsChecked == true ? "strobe" : "static";
            s.KeyboardSetBrightness = chkKbBright.IsChecked == true;
            s.KeyboardBrightness = (int)slKbBright.Value;
            s.KeyboardApplyOnStart = chkKbStart.IsChecked == true;
        }

        void SaveGeneral(AppSettings s)
        {
            bool oldStart = s.StartWithWindows;
            s.StartWithWindows = chkStartWin.IsChecked == true; s.StartMinimized = chkStartMin.IsChecked == true;
            s.CloseToTray = chkCloseTray.IsChecked == true;
            s.PollSeconds = I(tbPoll, 3, 1, 60);
            s.EnforceMinutes = I(tbEnforce, 10, 0, 1440);
            _timer.Interval = TimeSpan.FromSeconds(s.PollSeconds);
            if (oldStart != s.StartWithWindows) StartupService.Set(s.StartWithWindows);
        }

        void FinishSave(string what, TextBlock status, Action reload)
        {
            Engine.SettingsChanged();
            reload();
            if (status != null) status.Text = what + " applied " + DateTime.Now.ToString("HH:mm:ss");
            Log.Info(what + " settings saved and applied");
            var _ = TickAsync();
        }

        // Saves the Display, Battery, Fans, Keyboard and General sections and, through SettingsEvents.SavingAll, the Power modes,
        // Games, Windows CPU limits and Graphics cards. Not the Curve Optimizer, function keys or update settings: they keep
        // their own buttons (power limits save as they are changed).
        void BtnSave_Click(object sender, RoutedEventArgs ev)
        {
            var s = Engine.Settings;
            SaveDisplay(s); SaveBattery(s); SaveFans(s); SaveKb(s); SaveGeneral(s);
            SettingsEvents.RaiseSavingAll();
            Engine.ReapplyPower();
            FinishSave("All", null, LoadToUi);
            string at = "Saved with 'Save all' " + DateTime.Now.ToString("HH:mm:ss");
            foreach (var t in new[] { txDisplaySaved, txBattSaved, txFansSaved, txGeneralSaved }) t.Text = at;
            SettingsEvents.RaiseSavedAll(at);
            // A short confirmation on the button itself.
            btnSave.Content = "Saved \u2713";
            var back = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            back.Tick += (o, a) => { back.Stop(); btnSave.Content = "Save all"; };
            back.Start();
        }

        void BtnApplyDisplay_Click(object sender, RoutedEventArgs e)
        {
            SaveDisplay(Engine.Settings);
            FinishSave("Display", txDisplaySaved, LoadDisplay);
        }

        void BtnApplyBatt_Click(object sender, RoutedEventArgs e)
        {
            SaveBattery(Engine.Settings);
            FinishSave("Battery", txBattSaved, LoadBattery);
        }

        void BtnApplyFans_Click(object sender, RoutedEventArgs e)
        {
            SaveFans(Engine.Settings);
            FinishSave("Fan", txFansSaved, LoadFans);
        }

        void BtnApplyGeneral_Click(object sender, RoutedEventArgs e)
        {
            SaveGeneral(Engine.Settings);
            FinishSave("General", txGeneralSaved, LoadGeneral);
        }

        void BtnReapply_Click(object sender, RoutedEventArgs e)
        {
            Engine.ReapplyAll();
            ApplyKeyboardLater("manually");
            Log.Info("Re-applying all settings now");
            var _ = TickAsync();
        }

        void BtnApplyLimit_Click(object sender, RoutedEventArgs e)
        {
            var s = Engine.Settings;
            s.ChargeLimitEnabled = true;
            chkLimit.IsChecked = true;
            s.ChargeLimitPercent = (int)slLimit.Value;
            s.ChargeBypassTest = chkChargeBypass.IsChecked == true;
            ConfigService.Save(s);
            if (!s.ChargeBypassTest && !SelfTestGate.ChargeOk(s))
            {
                txApplyStatus.Text = "Locked: run the battery write test in the Diagnostics and log section, or tick the bypass box in the advanced settings below.";
                return;
            }
            Engine.Charge.ApplyOverride = true;
            Engine.Charge.FullOverride = false;
            Engine.Charge.Calibrating = false;
            Engine.Charge.Reset();
            txApplyStatus.Text = (s.DryRun ? "Dry run is ON - nothing is written to the laptop. " : "")
                + (Engine.Battery.OnAc ? "Applying the " + s.ChargeLimitPercent + "% limit now." : "On battery - the " + s.ChargeLimitPercent + "% limit is applied as soon as you plug in.");
            Log.Info("Apply limit now: " + s.ChargeLimitPercent + "% (bypass test: " + s.ChargeBypassTest + ")");
            var _ = TickAsync();
        }

        void BtnReset_Click(object sender, RoutedEventArgs e)
        {
            // Curve Optimizer offsets RogControl sent in this session (UserVector is set only by real writes). The defaults switch
            // the undervolt off, which by itself would leave them on the CPU until the next restart, so they are set back to 0.
            var sent = UndervoltService.UserVector;
            // TuningGuard also knows offsets sent before an app restart in the same Windows start (UserVector is empty then).
            bool uvOn = (Engine.Undervolt.AppliedAt != DateTime.MinValue && sent != null && sent.Any(v => v != 0)) || TuningGuard.CurveActive;
            var answer = System.Windows.MessageBox.Show("Reset ALL settings to defaults?\n\n"
                + "The settings for power, display, display colour, charge limit, fans, keyboard lighting, undervolt and startup go back to their defaults, and the power limits are switched off "
                + "(limits already sent stay until the next restart). "
                + (uvOn ? "The Curve Optimizer offsets RogControl applied are set back to 0 now. " : "")
                + "Saved profiles and self-test results are kept. Dry run is turned back on.", "Reset to defaults", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;
            var s = Engine.Settings;
            if (uvOn)
            {
                // Undoing RogControl's own write, so it is sent even in dry run (logged). Setting 0 reads no setting, so the
                // pool thread gets its own settings object and the defaults can overwrite the live one meanwhile.
                var uv = Engine.Undervolt;
                var own = new AppSettings();
                Task.Run(() => Log.Info("Reset to defaults, Curve Optimizer back to 0: " + uv.Reset(own, false)));
            }
            bool hadStart = s.StartWithWindows;
            var def = new AppSettings();
            // SettingsVersion is kept: its default (0) would run the one-time settings upgrade again at the next start.
            foreach (var p in typeof(AppSettings).GetProperties())
                if (p.CanWrite && p.Name != nameof(AppSettings.SettingsVersion)) p.SetValue(s, p.GetValue(def));
            if (hadStart) StartupService.Set(false);
            // Power limits and display colour live in their own files; switch them off as well.
            PowerLimitStore.Data.Enabled = false;
            foreach (var pe in PowerLimitStore.Data.Entries.Values) pe.Use = false;
            PowerLimitStore.Save();
            bool colourWasOn = DisplayColorService.Values.Enabled;
            DisplayColorService.Values.Enabled = false;
            DisplayColorService.Values.Defaults();
            DisplayColorService.Save();
            if (colourWasOn) DisplayColorService.ResetFor("settings reset to defaults", s.DryRun);
            _timer.Interval = TimeSpan.FromSeconds(Math.Max(1, s.PollSeconds));
            Engine.SettingsChanged();
            Engine.ReapplyAll();
            Log.Info("All settings reset to defaults");
            ReloadAllSettings("after reset");
        }

        // Turning dry run off asks first, because RogControl then writes to the laptop.
        void ChkDry_Click(object sender, RoutedEventArgs e)
        {
            bool on = chkDry.IsChecked == true;
            if (!on && !ConfirmDryRunOff()) { chkDry.IsChecked = true; return; }
            SetDryRun(on);
        }

        // Also used by the tray menu, so both places ask the same question once.
        public static bool ConfirmDryRunOff()
        {
            return MessageBox.Show(Loc.T("Turn dry run off?") + Environment.NewLine + Environment.NewLine
                + Loc.T("RogControl will then write to the laptop: power settings, fans, charge limit, display, keyboard and the other settings you chose."),
                Loc.T("RogControl - dry run"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        }

        public void SetDryRun(bool on)
        {
            chkDry.IsChecked = on;
            Engine.Settings.DryRun = on;
            ConfigService.Save(Engine.Settings);
            Engine.Charge.Reset();
            Engine.Display.Reset();
            Log.Info("Dry run " + (Engine.Settings.DryRun ? "ON" : "OFF"));
            // The saved keyboard colour was held back during dry run; send it now.
            if (!Engine.Settings.DryRun && Engine.Settings.KeyboardLightingEnabled)
            {
                var cur = Engine.Settings;
                System.Threading.Tasks.Task.Run(() => _kb.Apply(cur)).ContinueWith(t => Dispatcher.BeginInvoke(new Action(() =>
                {
                    txKbStatus.Text = t.Status == System.Threading.Tasks.TaskStatus.RanToCompletion ? t.Result : "Keyboard lighting failed: " + t.Exception?.GetBaseException().Message;
                    Log.Info("Keyboard lighting sent after dry run was turned off: " + txKbStatus.Text);
                })));
            }
        }

        void Mode_Checked(object sender, RoutedEventArgs e)
        {
            if (Engine == null) return;
            UserMode m = rbPerf.IsChecked == true ? UserMode.ForcePerformance : rbSaver.IsChecked == true ? UserMode.ForceSaver : UserMode.Auto;
            if (m == Engine.Mode) return;
            Engine.Mode = m;
            Log.Info("Mode set to " + m);
            var _ = TickAsync();
        }

        void SlLimit_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (txLimitVal != null) txLimitVal.Text = (int)slLimit.Value + "%";
        }

        void BtnFull_Click(object sender, RoutedEventArgs e) { Engine.FullChargeNow(); var _ = TickAsync(); }
        void BtnCal_Click(object sender, RoutedEventArgs e)
        {
            Engine.Charge.StartCalibration();
            Log.Info("Calibration started: for best results use the laptop on battery down to ~20%, then plug in and charge to 100% uninterrupted.");
            System.Windows.MessageBox.Show("Limit lifted to 100%.\n\nOptional: run on battery to ~20% first, then plug in and let it reach 100% without unplugging. The date is saved automatically when 100% is reached.\n\nThis recalibrates the battery gauge; it does not restore lost capacity.", "Calibration");
            var _ = TickAsync();
        }

        // Read-only: looks for the keyboard and changes no setting (the controls' values are not taken over).
        async void BtnKbTest_Click(object sender, RoutedEventArgs e)
        {
            txKbStatus.Text = "Testing...";
            try { txKbStatus.Text = await Task.Run(() => _kb.Test()); }
            catch (Exception ex) { txKbStatus.Text = "Test failed: " + ex.Message; }
            Log.Info("Keyboard lighting test: " + txKbStatus.Text);
        }

        async void BtnKbApply_Click(object sender, RoutedEventArgs e)
        {
            SaveKb(Engine.Settings);
            ConfigService.Save(Engine.Settings);
            if (!Engine.Settings.KeyboardLightingEnabled) { txKbStatus.Text = "Keyboard lighting controls are disabled."; return; }
            // Like every other write: nothing goes to the keyboard while dry run is on. The colour is saved and sent when dry run is turned off.
            if (Engine.Settings.DryRun)
            {
                txKbStatus.Text = "Dry run is ON: the colour is saved but not sent. It is sent when you turn dry run off.";
                Log.Info("[DRYRUN] Would apply keyboard lighting " + Engine.Settings.KeyboardLightingMode + " #" + Engine.Settings.KeyboardR.ToString("X2") + Engine.Settings.KeyboardG.ToString("X2") + Engine.Settings.KeyboardB.ToString("X2"));
                return;
            }
            var cur = Engine.Settings;
            txKbStatus.Text = "Sending...";
            try { txKbStatus.Text = await Task.Run(() => _kb.Apply(cur)); }
            catch (Exception ex) { txKbStatus.Text = "Keyboard lighting failed: " + ex.Message; }
            Log.Info("Keyboard lighting apply: " + txKbStatus.Text);
        }
    }
}
