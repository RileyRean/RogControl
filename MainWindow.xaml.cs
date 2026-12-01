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
        bool _busy;
        readonly KeyboardLightingService _kb = new KeyboardLightingService();

        public MainWindow()
        {
            InitializeComponent();
            Engine = new Engine();
            LoadToUi();
            tbLog.Text = Log.Dump();
            Log.Line += OnLog;
            _timer.Tick += async (s, e) => await TickAsync();
            _timer.Interval = TimeSpan.FromSeconds(Math.Max(1, Engine.Settings.PollSeconds));
            _timer.Start();
            Engine.Resumed += () => Dispatcher.BeginInvoke(new Action(() => ApplyKeyboardLater("after wake")));
            ApplyKeyboardLater("at startup");
            var _ = TickAsync();
        }

        public void ShowFromTray() { Show(); WindowState = WindowState.Normal; Activate(); }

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
            if (!Exiting) { e.Cancel = true; Hide(); return; }
            base.OnClosing(e);
        }

        void OnLog(string line)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                tbLog.AppendText(line + Environment.NewLine);
                if (tbLog.Text.Length > 60000) tbLog.Text = tbLog.Text.Substring(30000);
                tbLog.ScrollToEnd();
            }));
        }

        async Task TickAsync()
        {
            if (_busy) return;
            _busy = true;
            try { await Engine.TickAsync(); Refresh(); }
            catch (Exception ex) { Log.Error("Tick failed: " + ex.Message); }
            finally { _busy = false; }
        }

        static string T(double v) { return double.IsNaN(v) ? "n/a" : v.ToString("0") + " C"; }

        static string At(DateTime t) { return t == DateTime.MinValue ? "not yet" : t.ToString("HH:mm:ss"); }

        string FanText(int pct)
        {
            var s = Engine.Settings;
            if (!s.FanLinkEnabled || double.IsNaN(Engine.Fans.EffectiveTemp)) return "firmware";
            bool live = s.FanWritesEnabled && !s.DryRun && SelfTestGate.FanOk();
            return pct + "%" + (live ? "" : " (preview)");
        }

        void ApplyKeyboardLater(string why)
        {
            var s = Engine.Settings;
            if (!s.KeyboardLightingEnabled || !s.KeyboardApplyOnStart) return;
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            t.Tick += (a, b) =>
            {
                t.Stop();
                var cur = Engine.Settings;
                if (!cur.KeyboardLightingEnabled) return;
                if (cur.DryRun) { Log.Info("[DRYRUN] Would re-apply keyboard lighting " + why); return; }
                string r = _kb.Apply(cur);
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
            tvCpuFan.Text = FanText(e.Fans.CpuPct);
            tvGpuFan.Text = FanText(e.Fans.GpuPct);
            tvBatt.Text = b.Present ? b.Percent + "%  " + (b.OnAc ? "AC" : "battery") : "none";
            tvBattHealth.Text = b.Present ? b.HealthPercent.ToString("0.0") + "%" : "n/a";
            tvPState.Text = e.Power.Current == PState.Unknown ? "..." : e.Power.Current.ToString();
            txChargerInfo.Text = "Charger: " + e.ChargerNow.Text + (e.ChargerNow.IsLow && e.Settings.SaverOnLowCharger ? "  -> LOW-WATTAGE, saver mode" : "");
            txGame.Text = "Running games: " + (e.Game ?? "none detected") + "   (watching " + e.Games.RootCount + " folders, " + e.Games.Installed.Count + " Steam games installed)";
            txPower.Text = "Power state: " + e.Power.Current + (e.Settings.DryRun ? "  (dry run - not applied)" : "");
            txPowerWhy.Text = e.PowerReason;
            txCharge.Text = e.ChargeStatus;
            txFan.Text = "Fans: " + e.FanStatus;
            txEnforce.Text = "Last applied: power settings " + At(e.Power.AppliedAt) + ", charge limit " + At(e.Charge.AppliedAt)
                + (e.Settings.EnforceMinutes > 0 ? "   (re-check every " + e.Settings.EnforceMinutes + " min)" : "   (re-check off)");
            txHealth.Text = "Battery health: " + b.HealthPercent.ToString("0.0") + "%";
            txCap.Text = "Design capacity: " + b.DesignMwh.ToString("0") + " mWh  (~" + b.ToMah(b.DesignMwh).ToString("0") + " mAh)";
            txCap2.Text = "Full-charge capacity now: " + b.FullMwh.ToString("0") + " mWh  (~" + b.ToMah(b.FullMwh).ToString("0") + " mAh)";
            txCycles.Text = "Cycle count: " + (b.CycleCount >= 0 ? b.CycleCount.ToString() : "not reported");
            var last = e.Settings.LastCalibration;
            double days = last == DateTime.MinValue ? double.MaxValue : (DateTime.Now - last).TotalDays;
            txCalib.Text = days > e.Settings.CalibrationReminderDays
                ? "Calibration due (" + (last == DateTime.MinValue ? "never done" : (int)days + " days ago") + "). Optional: it recalibrates the gauge, it does not restore capacity."
                : "";
            txFanLive.Text = e.FanStatus;
        }

        void LoadToUi()
        {
            var s = Engine.Settings;
            chkDry.IsChecked = s.DryRun;
            chkPower.IsChecked = s.PowerManagerEnabled; chkSaverBatt.IsChecked = s.SaverOnBattery;
            chkLowCharger.IsChecked = s.SaverOnLowCharger; tbLowW.Text = s.LowChargerWatts.ToString();
            chkEco.IsChecked = s.EcoInSaver;
            chkGpuThr.IsChecked = s.UseGpuThreshold; chkGameDet.IsChecked = s.GameDetectionEnabled;
            tbThr.Text = s.GpuThresholdPercent.ToString();
            tbSaverDelay.Text = s.EnterSaverAfterMinutes.ToString(CultureInfo.InvariantCulture);
            tbPerfDelay.Text = s.EnterPerformanceAfterMinutes.ToString(CultureInfo.InvariantCulture);
            tbBoostSaver.Text = s.SaverBoostMode.ToString(); tbBoostPerf.Text = s.PerformanceBoostMode.ToString();
            chkOverlay.IsChecked = s.UseOverlay; chkEnergy.IsChecked = s.UseEnergySaver;
            tbOvSaver.Text = s.SaverOverlay; tbOvPerf.Text = s.PerformanceOverlay;
            tbSteam.Text = s.SteamPath;
            tbFolders.Text = string.Join(Environment.NewLine, s.ExtraGameFolders);
            tbManual.Text = string.Join(Environment.NewLine, s.ManualProcesses);
            tbIgnore.Text = string.Join(Environment.NewLine, s.IgnoredProcesses);
            chkLimit.IsChecked = s.ChargeLimitEnabled; slLimit.Value = s.ChargeLimitPercent;
            txLimitVal.Text = s.ChargeLimitPercent + "%";
            tbPlug.Text = s.PluggedMinutesBeforeLimit.ToString(); tbDevId.Text = s.AsusBatteryLimitDeviceId;
            chkChargeBypass.IsChecked = s.ChargeBypassTest;
            tbCalDays.Text = s.CalibrationReminderDays.ToString();
            chkFan.IsChecked = s.FanLinkEnabled; chkFanWrite.IsChecked = s.FanWritesEnabled;
            tbSafety.Text = s.FanSafetyTemp.ToString();
            tbCpuCurve.Text = string.Join(Environment.NewLine, s.CpuFanCurve.Select(p => p.Temp + "," + p.Percent));
            tbGpuCurve.Text = string.Join(Environment.NewLine, s.GpuFanCurve.Select(p => p.Temp + "," + p.Percent));
            chkKb.IsChecked = s.KeyboardLightingEnabled;
            tbKbColor.Text = s.KeyboardR.ToString("X2") + s.KeyboardG.ToString("X2") + s.KeyboardB.ToString("X2");
            rbKbBreathing.IsChecked = s.KeyboardLightingMode == "breathing";
            rbKbCycle.IsChecked = s.KeyboardLightingMode == "cycle";
            rbKbRainbow.IsChecked = s.KeyboardLightingMode == "rainbow";
            rbKbStrobe.IsChecked = s.KeyboardLightingMode == "strobe";
            rbKbStatic.IsChecked = !(rbKbBreathing.IsChecked == true || rbKbCycle.IsChecked == true || rbKbRainbow.IsChecked == true || rbKbStrobe.IsChecked == true);
            chkStartWin.IsChecked = s.StartWithWindows; chkStartMin.IsChecked = s.StartMinimized;
            tbPoll.Text = s.PollSeconds.ToString();
            tbEnforce.Text = s.EnforceMinutes.ToString();
            chkKbStart.IsChecked = s.KeyboardApplyOnStart;
            ShowInstalled();
        }

        static int I(TextBox t, int def, int min, int max)
        {
            int v;
            if (!int.TryParse(t.Text.Trim(), out v)) return def;
            return Math.Max(min, Math.Min(max, v));
        }

        static double D(TextBox t, double def)
        {
            double v;
            if (!double.TryParse(t.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return def;
            return Math.Max(0, v);
        }

        static List<string> Lines(TextBox t)
        {
            return t.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        }

        static List<FanPoint> Curve(TextBox t, List<FanPoint> fallback)
        {
            var list = new List<FanPoint>();
            foreach (var l in Lines(t))
            {
                var p = l.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                int a, b;
                if (p.Length == 2 && int.TryParse(p[0], out a) && int.TryParse(p[1], out b))
                    list.Add(new FanPoint { Temp = Math.Max(0, Math.Min(110, a)), Percent = Math.Max(0, Math.Min(100, b)) });
            }
            return list.Count >= 2 ? list.OrderBy(x => x.Temp).ToList() : fallback;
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

        void SaveKb(AppSettings s)
        {
            s.KeyboardLightingEnabled = chkKb.IsChecked == true;
            s.KeyboardApplyOnStart = chkKbStart.IsChecked == true;
            int r, g, b;
            if (TryHex(tbKbColor.Text, out r, out g, out b)) { s.KeyboardR = r; s.KeyboardG = g; s.KeyboardB = b; }
            s.KeyboardLightingMode = rbKbBreathing.IsChecked == true ? "breathing" : rbKbCycle.IsChecked == true ? "cycle" : rbKbRainbow.IsChecked == true ? "rainbow" : rbKbStrobe.IsChecked == true ? "strobe" : "static";
        }

        void BtnSave_Click(object sender, RoutedEventArgs ev)
        {
            var s = Engine.Settings;
            s.PowerManagerEnabled = chkPower.IsChecked == true; s.SaverOnBattery = chkSaverBatt.IsChecked == true;
            s.SaverOnLowCharger = chkLowCharger.IsChecked == true; s.LowChargerWatts = I(tbLowW, 120, 10, 400);
            s.EcoInSaver = chkEco.IsChecked == true;
            s.UseGpuThreshold = chkGpuThr.IsChecked == true; s.GameDetectionEnabled = chkGameDet.IsChecked == true;
            s.GpuThresholdPercent = I(tbThr, 38, 1, 100);
            s.EnterSaverAfterMinutes = D(tbSaverDelay, 2); s.EnterPerformanceAfterMinutes = D(tbPerfDelay, 0.2);
            s.SaverBoostMode = I(tbBoostSaver, 0, 0, 4); s.PerformanceBoostMode = I(tbBoostPerf, 2, 0, 4);
            s.UseOverlay = chkOverlay.IsChecked == true; s.UseEnergySaver = chkEnergy.IsChecked == true;
            s.SaverOverlay = tbOvSaver.Text.Trim(); s.PerformanceOverlay = tbOvPerf.Text.Trim();
            s.SteamPath = tbSteam.Text.Trim();
            s.ExtraGameFolders = Lines(tbFolders); s.ManualProcesses = Lines(tbManual); s.IgnoredProcesses = Lines(tbIgnore);
            s.ChargeLimitEnabled = chkLimit.IsChecked == true; s.ChargeLimitPercent = (int)slLimit.Value;
            s.PluggedMinutesBeforeLimit = I(tbPlug, 30, 0, 100000); s.AsusBatteryLimitDeviceId = tbDevId.Text.Trim();
            s.ChargeBypassTest = chkChargeBypass.IsChecked == true;
            s.CalibrationReminderDays = I(tbCalDays, 90, 1, 3650);
            s.FanLinkEnabled = chkFan.IsChecked == true; s.FanWritesEnabled = chkFanWrite.IsChecked == true;
            s.FanSafetyTemp = I(tbSafety, 88, 60, 105);
            s.CpuFanCurve = Curve(tbCpuCurve, s.CpuFanCurve); s.GpuFanCurve = Curve(tbGpuCurve, s.GpuFanCurve);
            SaveKb(s);
            bool oldStart = s.StartWithWindows;
            s.StartWithWindows = chkStartWin.IsChecked == true; s.StartMinimized = chkStartMin.IsChecked == true;
            s.PollSeconds = I(tbPoll, 3, 1, 60);
            s.EnforceMinutes = I(tbEnforce, 10, 0, 1440);
            _timer.Interval = TimeSpan.FromSeconds(s.PollSeconds);
            if (oldStart != s.StartWithWindows) StartupService.Set(s.StartWithWindows);
            Engine.SettingsChanged();
            LoadToUi();
            Log.Info("Settings saved");
            var _ = TickAsync();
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
            s.AsusBatteryLimitDeviceId = tbDevId.Text.Trim();
            ConfigService.Save(s);
            if (!s.ChargeBypassTest && !SelfTestGate.ChargeOk(s))
            {
                txApplyStatus.Text = "Locked: run the battery write test on the Self-test tab, or tick the bypass box above.";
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
            var answer = System.Windows.MessageBox.Show("Reset ALL settings to defaults?\n\nThis restores power, charge limit, fan curves, keyboard lighting and startup options. Self-test results are kept. Dry run is turned back on.", "Reset to defaults", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;
            var s = Engine.Settings;
            bool hadStart = s.StartWithWindows;
            var def = new AppSettings();
            foreach (var p in typeof(AppSettings).GetProperties())
                if (p.CanWrite) p.SetValue(s, p.GetValue(def));
            if (hadStart) StartupService.Set(false);
            _timer.Interval = TimeSpan.FromSeconds(Math.Max(1, s.PollSeconds));
            Engine.SettingsChanged();
            LoadToUi();
            Log.Info("All settings reset to defaults");
            var _ = TickAsync();
        }

        void ChkDry_Click(object sender, RoutedEventArgs e)
        {
            Engine.Settings.DryRun = chkDry.IsChecked == true;
            ConfigService.Save(Engine.Settings);
            Engine.Charge.Reset();
            Log.Info("Dry run " + (Engine.Settings.DryRun ? "ON" : "OFF"));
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
        void BtnRescan_Click(object sender, RoutedEventArgs e) { Engine.Games.Configure(Engine.Settings); ShowInstalled(); }

        void BtnKbTest_Click(object sender, RoutedEventArgs e)
        {
            SaveKb(Engine.Settings);
            txKbStatus.Text = _kb.Test(Engine.Settings);
            Log.Info("Keyboard lighting test: " + txKbStatus.Text);
        }

        void BtnKbApply_Click(object sender, RoutedEventArgs e)
        {
            SaveKb(Engine.Settings);
            if (!Engine.Settings.KeyboardLightingEnabled) { txKbStatus.Text = "Keyboard lighting controls are disabled."; return; }
            txKbStatus.Text = _kb.Apply(Engine.Settings);
            Log.Info("Keyboard lighting apply: " + txKbStatus.Text);
            ConfigService.Save(Engine.Settings);
        }

        void ShowInstalled()
        {
            tbInstalled.Text = Engine.Games.Installed.Count == 0
                ? "None found - check the Steam folder path"
                : string.Join(Environment.NewLine, Engine.Games.Installed);
        }
    }
}
