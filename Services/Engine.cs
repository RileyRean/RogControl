using System;
using System.Threading.Tasks;
using Microsoft.Win32;
using RogControl.Models;

namespace RogControl.Services
{
    public class Engine
    {
        public AppSettings Settings;
        public UserMode Mode = UserMode.Auto;
        public readonly SensorService Sensors = new SensorService();
        public readonly BatteryService Batt = new BatteryService();
        public readonly AsusAcpi Acpi = new AsusAcpi();
        public readonly GameDetector Games = new GameDetector();
        public readonly PowerManager Power = new PowerManager();
        public readonly ChargeManager Charge = new ChargeManager();
        public readonly FanLinkService Fans = new FanLinkService();
        public readonly ChargerService Charger = new ChargerService();
        public readonly DisplayService Display = new DisplayService();
        public readonly VrrService Vrr = new VrrService();
        public readonly UndervoltService Undervolt = new UndervoltService();
        // Laptops of other makers; empty on an ASUS one.
        public readonly MakerControl Maker = new MakerControl();

        public event Action Resumed;
        // The mode went back to Auto because the power manager was switched off (the views update their mode buttons).
        public event Action ModeReset;

        public readonly GpuCurveService GpuCurve;
        public readonly GpuPowerService GpuPower;
        public int GpuUtil;
        public bool GpuOk;
        // When the values above and below were read last, and since when the driver is asked (MinValue: not now). UI thread.
        public DateTime GpuReadUtc = DateTime.MinValue, GpuAskedUtc = DateTime.MinValue;
        public double GpuTemp = double.NaN, CpuTemp = double.NaN;
        // The graphics reported a temperature since the start; most built-in ones never do.
        public bool GpuTempSeen;
        // Drop impossible values and one-off spikes before anything (fans, Auto, statistics) uses them.
        readonly TempFilter _cpuFilter = new TempFilter("CPU"), _gpuFilter = new TempFilter("GPU");
        public double GpuPowerW = double.NaN, GpuLimitW = double.NaN;
        public CpuReading Cpu = new CpuReading();
        public bool? EnergySaverOn;
        public string Game;
        // Benchmark, rendering or encoding app running (Settings.HeavyProcesses), or null.
        public string Heavy;
        // Heavy is only a program noticed by its load. It means Turbo in Auto, but does not lift the limits of Silent, keep energy saver off there
        // or switch the NVIDIA GPU on there: on battery an unknown program must not cost more than before.
        public bool HeavyOnlyByLoad;
        // Installation or update that works right now, or null. Not heavy work: it does not switch to Turbo.
        public string Installing;
        // Why energy saver is held off right now (game, heavy work or load), or null.
        public string Busy;
        public BatteryInfo Battery = new BatteryInfo();
        public ChargerInfo ChargerNow = new ChargerInfo();
        public string ChargeStatus = "", FanStatus = "", PowerReason = "";
        // Says whether the undervolt at start is waiting for the start delay (shown in Tuning, Processor).
        public string UvStartStatus = "";
        public int CpuFanRpm = -1, GpuFanRpm = -1, MidFanRpm = -1;
        public bool MidSupported;
        bool _midChecked;
        bool _cpuWarned;
        bool _uvStartDone, _uvWaitLogged;
        bool _dryKnown, _lastDry;
        // PowerManagerEnabled at the last SettingsChanged, and whether the last tick managed power (manager on or a mode picked by hand).
        bool _pmLast, _manageLast, _testLast, _modesChecked;
        DateTime _gameAt = DateTime.MinValue, _gpuOnAgain = DateTime.MinValue;
        string _gameCached;
        static bool _hooked;

        public Engine()
        {
            Settings = ConfigService.Load();
            Log.Verbose = Settings.VerboseLog;
            StandbyService.Init();
            HookUnhandled();
            if (Settings.SettingsVersion < 11)
            {
                if (Settings.SettingsVersion < 10) Settings.SaverCpuCap = false;
                if (string.Equals(Settings.PerformanceOverlay, "OVERLAY_SCHEME_HIGH", StringComparison.OrdinalIgnoreCase)) Settings.PerformanceOverlay = "OVERLAY_SCHEME_MAX";
                Settings.SaverBoostWrite = false;
                Settings.SettingsVersion = 11;
                ConfigService.Save(Settings);
                Log.Info("Settings upgraded to version 11: Silent no longer forces boost off, Turbo uses the Best performance power mode, boost is also written to the active power mode.");
            }
            if (Settings.SettingsVersion < 12)
            {
                Settings.InstallProcesses = InstallRules.Upgrade(Settings.InstallProcesses, AppSettings.DefaultInstall());
                Settings.SettingsVersion = 12;
                ConfigService.Save(Settings);
                Log.Info("Settings upgraded to version 12: installations and updates no longer switch to Turbo; an unedited installation list also has more installers and the game stores.");
            }
            if (Settings.SettingsVersion < 13)
            {
                // The old default of the lowest value to try; a value of your own stays.
                if (Settings.CpuTuneFloor == -30) Settings.CpuTuneFloor = -50;
                Settings.SettingsVersion = 13;
                ConfigService.Save(Settings);
                Log.Info("Settings upgraded to version 13: the Curve Optimizer test goes down to -50 instead of -30, unless you chose another lowest value.");
            }
            Games.Configure(Settings);
            // Transparency and animations left off by a crash or a killed process: put the user's values back.
            if (VisualEffects.ReducedByUs)
            {
                if (Settings.DryRun) Log.Info("[DRYRUN] Transparency and animations are still off from the last session; would put your own values back");
                else Log.Info("Transparency and animations were still off from the last session: " + VisualEffects.Restore());
            }
            // Read the crash-guard marker before anything can apply (and so overwrite) it.
            if (TuningGuard.SuspectedCrash) Log.Info("What was active at the crash stays off until the crash guard is answered in Tuning, Safety");
            // Processor limits and the CPU cap left in Windows by a session that did not end normally. The power mode sets its own again.
            // Undoing RogControl's own write, so also in dry run.
            if (WindowsPower.CpuChanged) WindowsPower.RestoreCpu();
            Acpi.TryOpen();
            FnKeyService.ApplyLater(Settings, Acpi, "at start");
            BoostGuard.RecoverTest();
            BoostGuard.SnapshotIfNeeded();
            int eco = Acpi.IsOpen ? Acpi.DeviceGet(AsusAcpi.DEV_GPU_ECO) : -1;
            // Stopped for Eco by a session that did not end normally, and the GPU is on.
            if (Acpi.IsOpen && eco != 1) NvidiaServices.StartAgainSoon();
            // On: a note about Eco from the last session is over.
            if (eco == 0) MuxSwitch.EcoOver();
            // Switched off by RogControl in a session that did not end normally (its note is still there), so it also has to
            // switch the GPU on again. Without the note somebody else switched it off and it is left alone.
            if (PowerRules.EcoIsOurs(MuxSwitch.EcoNoted, eco))
            {
                Power.DgpuOff = true;
                Log.Info("The NVIDIA GPU is still off from the last session (Eco); RogControl switches it on again when Silent ends");
            }
            SystemEvents.PowerModeChanged += OnPowerMode;
            _pmLast = Settings.PowerManagerEnabled;
            GpuPower = GpuPowerService.Shared;
            GpuPower.Attach(this);
            GpuCurve = new GpuCurveService(this);
            Log.Info("RogControl started. Dry run: " + Settings.DryRun);
        }

        static void HookUnhandled()
        {
            if (_hooked) return;
            _hooked = true;
            AppDomain.CurrentDomain.UnhandledException += (s, e) => { Log.Error("Unhandled exception: " + e.ExceptionObject); CrashReport.Save("Unhandled exception (RogControl ends)", e.ExceptionObject); };
            TaskScheduler.UnobservedTaskException += (s, e) => { Log.Warn("Unobserved task exception: " + e.Exception); e.SetObserved(); };
            var app = System.Windows.Application.Current;
            // A mistake in one card must not take the whole app (and its fan, charge and power control) down: log it, keep a
            // crash file and carry on. Only out-of-memory and similar fatal errors still end the app.
            if (app != null) app.DispatcherUnhandledException += (s, e) =>
            {
                Log.Error("UI exception: " + e.Exception);
                CrashReport.Save("UI exception (RogControl kept running)", e.Exception);
                if (!(e.Exception is OutOfMemoryException || e.Exception is StackOverflowException || e.Exception is AccessViolationException)) e.Handled = true;
            };
        }

        void OnPowerMode(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode != PowerModes.Resume) return;
            // SystemEvents call this on their own thread; the tick runs on the UI thread, so the state is changed there.
            var app = System.Windows.Application.Current;
            if (app != null && !app.Dispatcher.CheckAccess()) { app.Dispatcher.BeginInvoke(new Action(() => OnResume())); return; }
            OnResume();
        }

        void OnResume()
        {
            Log.Info("Resumed from sleep - re-applying settings");
            _uvStartDone = false;
            ReapplyAll("a wake from sleep");
            var h = Resumed;
            if (h != null) h();
        }

        // because: for the log of the refresh rate.
        public void ReapplyAll(string because = "the settings were applied again")
        {
            Power.EnergySaverAgain();
            Charge.Reset();
            Display.Reset(because);
            OptimalBrightness.Again();
            KeyboardAuto.Again();
            Clamshell.Again();
            Maker.Again();
            Power.RequestReapply();
            // Fn+Esc or sleep may have switched the F keys back; does nothing while the choice is "unchanged".
            FnKeyService.ApplyLater(Settings, Acpi, "re-applied");
        }

        // Every tick and when the choice changes (SpecialKeys.cs); does nothing while all is as chosen.
        public void SpecialKeysNow()
        {
            var s = Settings;
            WinKeyLock.Tick(s.WinKeyLock, Game != null, s.DryRun);
            RogKey.Tick(SystemCheck.Now.RogKey == Support.No ? RogKey.Leave : s.RogKeyAction, s.DryRun);
        }

        public void ReapplyPower()
        {
            Power.RequestReapply();
        }

        // After a profile load: the undervolt follows the new settings. Apply-at-start values are sent again (after the
        // start delay and the crash guard), and values sent earlier in this session are set back to 0 when the profile has none.
        public void ProfileUndervoltChanged()
        {
            var s = Settings;
            if (s.UvApplyOnStart && s.UvAck) { _uvStartDone = false; return; }
            // CurveActive: also values sent before RogControl was restarted in this Windows start.
            if (TuningGuard.CurveActive || (s.UvAck && Undervolt.AppliedAt != DateTime.MinValue))
            {
                bool dry = s.DryRun;
                Task.Run(() => Log.Info("Profile without undervolt: " + Undervolt.Reset(s, dry)));
            }
        }

        public void SettingsChanged()
        {
            Log.Verbose = Settings.VerboseLog;
            ConfigService.Save(Settings);
            Games.Configure(Settings);
            _gameAt = DateTime.MinValue;
            Charge.Reset();
            Display.Reset("settings were applied");
            Power.AppliedAt = DateTime.MinValue;
            // Switching the manager off ends a mode picked by hand too (also for 'Hand control back to Windows'); the next
            // tick puts back what the profiles changed. Silent, Balanced or Turbo picked afterwards apply again.
            bool pm = Settings.PowerManagerEnabled;
            if (_pmLast && !pm && Mode != UserMode.Auto)
            {
                Mode = UserMode.Auto;
                Log.Info("Power manager switched off: mode back to Auto");
                var h = ModeReset;
                if (h != null) h();
            }
            _pmLast = pm;
        }

        void ReadFans()
        {
            if (Maker.Laptop != null)
            {
                Maker.Read();
                CpuFanRpm = Maker.Fans.Cpu;
                GpuFanRpm = Maker.Fans.Gpu;
                MidFanRpm = Maker.Fans.Mid;
                return;
            }
            if (!Acpi.IsOpen) return;
            if (!_midChecked)
            {
                MidSupported = Acpi.IsSupported(AsusAcpi.DEV_MID_FAN_SPEED);
                _midChecked = true;
                Log.Info("Third (mid) fan " + (MidSupported ? "found" : "not found on this laptop"));
            }
            Fans.MidSupported = MidSupported;
            CpuFanRpm = Acpi.GetFanRpm(AsusAcpi.DEV_CPU_FAN_SPEED);
            GpuFanRpm = Acpi.GetFanRpm(AsusAcpi.DEV_GPU_FAN_SPEED);
            MidFanRpm = MidSupported ? Acpi.GetFanRpm(AsusAcpi.DEV_MID_FAN_SPEED) : -1;
        }

        // The process scan is the most expensive part of a tick, so it runs at most every 6 seconds.
        string ScanGames()
        {
            if (_gameAt != DateTime.MinValue && (DateTime.UtcNow - _gameAt).TotalSeconds < 6) return _gameCached;
            _gameCached = Games.FindRunning();
            _heavyCached = Games.HeavyRunning;
            _gameAt = DateTime.UtcNow;
            return _gameCached;
        }
        string _heavyCached;

        public async Task TickAsync()
        {
            try { await TickCore(); }
            catch (Exception ex) { Log.Error("Tick failed: " + ex); throw; }
        }

        // Each stage of the tick has its own try/catch: a fault in one (a sensor, the game scan, the power manager) must not
        // skip fan control and the charge limit, which always run. Repeated faults are logged once per 10 minutes per stage.
        readonly System.Collections.Generic.Dictionary<string, DateTime> _stageLogged = new System.Collections.Generic.Dictionary<string, DateTime>();

        void StageFailed(string stage, Exception ex)
        {
            DateTime last;
            if (_stageLogged.TryGetValue(stage, out last) && (DateTime.UtcNow - last).TotalMinutes < 10) { Log.Debug("Tick: " + stage + " failed again: " + ex.Message); return; }
            _stageLogged[stage] = DateTime.UtcNow;
            Log.Error("Tick: " + stage + " failed (the other stages still run): " + ex);
        }

        async Task TickCore()
        {
            var s = Settings;
            // Read again before every stage: dry run switched on meanwhile stops the writes that would follow in this tick.
            // Switched off, it counts from the next tick, which applies everything again.
            bool dry = s.DryRun;
            try
            {
                if (!_dryKnown) { _dryKnown = true; _lastDry = dry; }
                else if (dry != _lastDry)
                {
                    _lastDry = dry;
                    Log.Info("Dry run turned " + (dry ? "ON" : "OFF") + ": power, display and VRR are re-applied now");
                    ReapplyAll("dry run was switched " + (dry ? "on" : "off"));
                    await Task.Run(() => Vrr.CheckNow(s, dry));
                }
            }
            catch (Exception ex) { StageFailed("dry run change", ex); }

            var gpu = new GpuReading();
            try
            {
                int gpuPoll = s.GpuPollSeconds;
                GpuAskedUtc = DateTime.UtcNow;
                try { gpu = Power.DgpuOff ? new GpuReading() : await Task.Run(() => Sensors.ReadGpuCached(gpuPoll)); }
                finally { GpuAskedUtc = DateTime.MinValue; }
                Cpu = await Task.Run(() => Sensors.ReadCpu());
                CpuTemp = _cpuFilter.Accept(Cpu.MaxTemp);
                if (double.IsNaN(CpuTemp) && !_cpuWarned)
                {
                    _cpuWarned = true;
                    Log.Warn("No CPU temperature reported - PawnIO driver missing or not running as administrator? Linked fans stay off.");
                }
            }
            catch (Exception ex)
            {
                // No trusted temperature: NaN hands the fans to the firmware (FanLinkService).
                CpuTemp = double.NaN;
                gpu = new GpuReading();
                StageFailed("sensor read", ex);
            }
            dry |= Settings.DryRun;
            GpuOk = gpu.Ok; GpuUtil = gpu.Ok ? gpu.Util : 0; GpuTemp = _gpuFilter.Accept(gpu.Ok ? gpu.Temp : double.NaN);
            if (!double.IsNaN(GpuTemp)) GpuTempSeen = true;
            GpuPowerW = gpu.Ok ? gpu.PowerW : double.NaN; GpuLimitW = gpu.Ok ? gpu.LimitW : double.NaN;
            GpuReadUtc = DateTime.UtcNow;

            try { Battery = await Task.Run(() => Batt.Read()); }
            catch (Exception ex) { StageFailed("battery read", ex); }
            try
            {
                if (s.GameDetectionEnabled || s.HeavyAppDetection || s.InstallDetection)
                {
                    Game = await Task.Run(() => ScanGames());
                    HeavyOnlyByLoad = _heavyCached == null && Games.HeavyByLoad != null;
                    Heavy = _heavyCached ?? Games.HeavyByLoad;
                    Installing = Games.InstallRunning;
                }
                else { Game = null; Heavy = null; HeavyOnlyByLoad = false; Installing = null; }
            }
            catch (Exception ex) { StageFailed("game scan", ex); }
            try { SpecialKeysNow(); }
            catch (Exception ex) { StageFailed("Win key lock and ROG key", ex); }
            dry |= Settings.DryRun;
            // Windows graphics preference 'High performance' for detected games (or put back when the setting is off).
            try
            {
                // Nothing is written on a PC where the setting is hidden, because it has only one GPU.
                var ad = GpuAdapters.Now;
                var paths = s.GameDetectionEnabled && Game != null && GpuRules.CanChoose(PcInfo.Desktop, ad.Nvidia, ad.Others) ? Games.GamePaths : null;
                await Task.Run(() => GpuPreference.Tick(s, paths, dry));
            }
            catch (Exception ex) { StageFailed("GPU preference", ex); }
            dry |= Settings.DryRun;
            try
            {
                var pids = s.GameDetectionEnabled && Game != null ? Games.GamePids : null;
                await Task.Run(() => { GameCcd.Tick(s.GameCcd, pids, dry); FpsMonitor.Tick(s.FpsCounter, pids); });
            }
            catch (Exception ex) { StageFailed("games on one CCD and FPS counter", ex); }
            GpuDriverWatch.Tick();
            try { GpuCurve.Tick(); }
            catch (Exception ex) { StageFailed("GPU undervolt curve", ex); }
            // RogControl's own CPU tests count as heavy work: Turbo, no energy saver, no CPU cap.
            if (CoreTuner.Active && (Heavy == null || !Heavy.StartsWith("RogControl ", StringComparison.Ordinal))) Heavy = "RogControl " + CoreTuner.JobName + (Heavy != null ? ", " + Heavy : "");
            else if (GpuTest.Active && Heavy == null) Heavy = "RogControl GPU test";
            if (CoreTuner.Active || GpuTest.Active) HeavyOnlyByLoad = false;
            bool gaming = Game != null;
            // Games and heavy work (benchmarks, rendering) both get the performance profile and keep energy saver off.
            bool busyApp = gaming || (Heavy != null && !HeavyOnlyByLoad);
            try { ChargerNow = await Task.Run(() => Charger.Read(s, busyApp, Installing != null, Battery.Percent, Acpi, Maker)); }
            catch (Exception ex) { StageFailed("charger read", ex); }
            try { await Task.Run(() => ReadFans()); }
            catch (Exception ex) { StageFailed("fan speed read", ex); }
            try
            {
                EnergySaverOn = DiagnosticsService.EnergySaverOn();
                CpuStats.Add(Cpu);
            }
            catch (Exception ex) { StageFailed("energy saver read and CPU statistics", ex); }

            WheaWatch.Tick();

            dry |= Settings.DryRun;
            try { await UndervoltAtStart(s, dry); }
            catch (Exception ex) { StageFailed("undervolt at start", ex); }

            // Decide, EnergySaverTick and Apply stay in one stage and in this order: energy saver must be off before a switch
            // to Turbo, because Windows locks the power mode while it is on.
            dry |= Settings.DryRun;
            try { await PowerStage(s, dry, gpu, gaming, busyApp); }
            catch (Exception ex) { StageFailed("power management", ex); }
            dry |= Settings.DryRun;

            try { bool working = busyApp || (GpuOk && GpuUtil >= 50); await Task.Run(() => SlowClock.Tick(this, working)); }
            catch (Exception ex) { StageFailed("processor clock watch", ex); }

            try
            {
                if (Maker.Laptop != null)
                {
                    var p = Power.Current;
                    MakerMode? want = p == PState.Saver ? MakerMode.Quiet : p == PState.Balanced ? MakerMode.Balanced : p == PState.Performance ? MakerMode.Turbo : (MakerMode?)null;
                    // A game or heavy work in Silent uses Turbo's settings (PowerManager.Apply), so it gets Balanced here.
                    if (p == PState.Saver && s.NoCapInGame && Power.GameRunning) want = MakerMode.Balanced;
                    bool managed = _manageLast, onAc = Battery.OnAc || !Battery.Present;
                    await Task.Run(() => Maker.Tick(want, managed, onAc, s, dry));
                }
            }
            catch (Exception ex) { StageFailed("laptop of another maker", ex); }
            dry |= Settings.DryRun;

            try
            {
                bool lowChg = s.SaverOnLowCharger && ChargerNow.IsLow;
                bool onBat = Battery.Present && !Battery.OnAc;
                await Task.Run(() =>
                {
                    // First: what somebody else changed since the last tick, whatever RogControl does itself.
                    Display.Watch(false, (Game != null ? "game: " + Game : Heavy != null ? "heavy work: " + Heavy : "no game") + ", " + (onBat ? "on battery" : lowChg ? "weak charger" : "plugged in"));
                    // Switched off, or dry run on: the rate from before RogControl's first change comes back once.
                    if (dry || !s.DisplayEnabled) Display.PutBack(false, dry ? "dry run is on" : "the refresh rate row in Automation is off");
                    if (s.DisplayEnabled)
                    {
                        // The GPU mode is only asked for when it matters.
                        bool lowRate = lowChg && PowerRules.WeakChargerRate(true, Acpi != null && Acpi.IsOpen ? Acpi.DeviceGet(AsusAcpi.DEV_GPU_MUX) : int.MinValue);
                        // A game noticed in the middle of playing keeps its rate; from its next start on it gets the one for games.
                        Display.Tick(s, onBat, lowRate, ChargerNow.LowReason, gaming && !Games.OnlyNewGames, Game, dry);
                    }
                });
            }
            catch (Exception ex) { StageFailed("display", ex); }
            dry |= Settings.DryRun;

            try { await Task.Run(() => Vrr.Tick(s, dry)); }
            catch (Exception ex) { StageFailed("VRR", ex); }
            dry |= Settings.DryRun;

            try
            {
                bool onBattery = Battery.Present && !Battery.OnAc;
                await Task.Run(() => { OptimalBrightness.Tick(s.OptimalBrightness, onBattery, Acpi, dry); Clamshell.Tick(s.ClamshellMode && PcInfo.Lid && !PcInfo.Desktop, !onBattery, dry); });
            }
            catch (Exception ex) { StageFailed("optimal brightness and lid", ex); }
            dry |= Settings.DryRun;

            try
            {
                var now = NowText.Now(this);
                await Task.Run(() => KeyboardAuto.Tick(s, now, dry));
            }
            catch (Exception ex) { StageFailed("keyboard light", ex); }
            dry |= Settings.DryRun;

            try { await Task.Run(() => StandbyService.Tick(this, dry)); }
            catch (Exception ex) { StageFailed("standby memory", ex); }
            dry |= Settings.DryRun;

            try { ChargeStatus = SystemCheck.Now.Asus == Support.No ? "The charge limit needs an ASUS laptop" : Charge.Tick(Battery, s, Acpi, dry); }
            catch (Exception ex) { StageFailed("charge limit", ex); }

            try
            {
                if (SelfTestGate.FanTestRunning) FanStatus = "Fan self-test running - linked fans paused";
                else
                {
                    bool fanLocked = !SelfTestGate.FanOk();
                    var ad = GpuAdapters.Now;
                    double gpuForFans = FanGpu.Temp(ad.Nvidia, Power.DgpuOff, GpuTemp, CpuTemp, ad.Others);
                    FanStatus = Fans.Tick(CpuTemp, gpuForFans, s, Acpi, dry || fanLocked);
                    if (fanLocked && s.FanWritesEnabled && !dry) FanStatus += " [LOCKED: pass the fan self-test (Settings, When something is wrong) to enable writes]";
                }
            }
            catch (Exception ex) { StageFailed("fan control", ex); }

            // Statistics: one sample per poll, kept for an hour and written to a file while recording.
            try { Recorder.Add(this); }
            catch (Exception ex) { StageFailed("statistics", ex); }
            try { await IdleSaving.Tick(this); }
            catch (Exception ex) { StageFailed("power saved", ex); }
        }

        async Task UndervoltAtStart(AppSettings s, bool dry)
        {
            // The Curve Optimizer tester owns the values while it runs.
            if (_uvStartDone || CoreTuner.Active) return;
            if (!(s.UvApplyOnStart && s.UvAck))
            {
                _uvStartDone = true;
                UvStartStatus = "";
            }
            else if (s.UvCrashGuard && TuningGuard.CurveSuspected)
            {
                UvStartStatus = "Undervolt NOT applied: the PC went down while it was active (" + TuningGuard.SuspectedAt.ToString("dd.MM. HH:mm") + "). Answer in Tuning, Safety to resume.";
            }
            else if (TuningGuard.DelayPassed(s.UvStartDelayMinutes))
            {
                _uvStartDone = true;
                _uvWaitLogged = false;
                string r = await Task.Run(() => Undervolt.Apply(s, dry));
                UvStartStatus = "Undervolt applied " + DateTime.Now.ToString("HH:mm") + " (start delay " + s.UvStartDelayMinutes + " min): " + r;
            }
            else
            {
                UvStartStatus = "Undervolt waits " + (s.UvStartDelayMinutes - TuningGuard.MinutesSinceStart).ToString("0.0") + " more minutes (start delay " + s.UvStartDelayMinutes + " min).";
                if (!_uvWaitLogged)
                {
                    _uvWaitLogged = true;
                    Log.Info("Undervolt on start is waiting for the start delay of " + s.UvStartDelayMinutes + " minutes");
                }
            }
        }

        async Task PowerStage(AppSettings s, bool dry, GpuReading gpu, bool gaming, bool busyApp)
        {
            Power.UpdateLoad(Cpu.TotalLoad, gpu.Ok ? gpu.Util : double.NaN, Power.DgpuOff);

            // Decide the power profile first (nothing is written yet), so energy saver can be switched off before a switch to
            // Turbo: Windows locks the power mode while energy saver is on.
            // Auto needs the power manager; Silent, Balanced and Turbo picked by hand are applied either way.
            bool manage = s.PowerManagerEnabled || Mode != UserMode.Auto;
            PState target = Power.Current;
            bool switchNow = false;
            if (manage)
            {
                string lowCharger = s.SaverOnLowCharger && ChargerNow.IsLow ? ChargerNow.LowReason : null;
                string app = gaming ? "game running: " + Game : Heavy != null ? "heavy work running: " + Heavy : null;
                switchNow = Power.Decide(s, Mode, Battery.OnAc, Battery.Present, (int)Math.Round(double.IsNaN(Power.GpuAverage) ? GpuUtil : Power.GpuAverage), app, Installing, lowCharger, out target);
            }
            PState next = switchNow ? target : Power.Current;
            Busy = gaming ? "game running: " + Game
                // One noticed only by its load keeps energy saver off through Turbo, so not on battery or in Silent.
                : Heavy != null && !HeavyOnlyByLoad ? "heavy work: " + Heavy
                : manage && next == PState.Performance ? "Turbo (" + Power.Reason + ")"
                : Installing != null ? "installation or update: " + Installing
                : Power.LoadBusy(s);
            await Task.Run(() => Power.EnergySaverTick(s, Busy, next, dry));
            dry |= Settings.DryRun;

            Power.Installing = Installing != null;
            if (busyApp != Power.GameRunning)
            {
                bool started = busyApp;
                Power.GameRunning = busyApp;
                if (manage && (s.NoCapInGame || s.EcoInSaver) && Power.Current == PState.Saver)
                {
                    Log.Info(started ? (gaming ? "Game" : "Heavy work") + " started while in Silent: " + (s.NoCapInGame ? "performance settings used" : "NVIDIA GPU on") : "Game or heavy work ended while in Silent: Silent settings restored");
                    await Task.Run(() => Power.Apply(Power.Current, s, dry, Acpi, true));
                    dry |= Settings.DryRun;
                }
            }

            // The CPU tests run without the clock and core limits (PowerManager.Get).
            bool test = CoreTuner.Active;
            bool testChanged = test != _testLast;
            _testLast = test;

            if (manage)
            {
                if (switchNow)
                {
                    int req = Power.ReapplyRequests;
                    await Task.Run(() => Power.Apply(target, s, dry, Acpi));
                    // A re-apply asked for while Apply ran keeps the state Unknown, so the next tick applies again.
                    if (Power.ReapplyRequests == req) Power.Commit(target);
                }
                else if (testChanged || Power.RecheckDue(s) || Power.OverlayPending && PowerNative.EnergySaverOn() != true)
                    await Task.Run(() => Power.Apply(Power.Current, s, dry, Acpi, true));
                // Eco waits a few minutes after a game or heavy work ended (PowerManager.EcoHold), or for a monitor on the NVIDIA
                // GPU to be unplugged, then comes on here.
                else if (Power.EcoDue)
                    await Task.Run(() => Power.EcoAgain(s, dry, Acpi));
                PowerReason = Power.Reason;
            }
            else
            {
                // Just switched off: put back once what the profiles changed (CPU cap, boost, power mode, Eco).
                if (_manageLast) await Task.Run(() => Power.RestoreNeutral(dry, Acpi));
                // First tick with the manager off: modes that a crash left behind. Nothing to do without a note on disk.
                else if (!_modesChecked) await Task.Run(() => Power.ModesBack(Acpi));
                // Still off: refused before, or left off by a crash.
                else if (Power.DgpuOff && !dry && DateTime.UtcNow >= _gpuOnAgain)
                {
                    _gpuOnAgain = DateTime.UtcNow.AddMinutes(5);
                    await Task.Run(() => Power.RestoreGpu(dry, Acpi));
                }
                // The power mode from before had to wait for energy saver to go off.
                else if (Power.ModeLocked && PowerNative.EnergySaverOn() != true) await Task.Run(() => Power.WindowsModeBack(false));
                PowerReason = "Power manager disabled (Auto changes nothing; Silent, Balanced and Turbo still apply when picked)";
            }
            _manageLast = manage;
            _modesChecked = true;
        }

        public void FullChargeNow()
        {
            Charge.FullOverride = true;
            Charge.ForceLimit(100, Settings, Acpi, Settings.DryRun);
            Log.Info("Full charge override ON (ends when unplugged)");
        }

        public void Shutdown()
        {
            // First, so a slow restore below cannot delay it. The marker stays while Curve Optimizer values or power limits
            // RogControl sent are still active (the SMU keeps them until Windows restarts); at a Windows shut down
            // SessionEnding has removed it already.
            try { TuningGuard.AppExit(); } catch (Exception ex) { Log.Warn("Crash guard at exit: " + ex.Message); }
            try { SystemEvents.PowerModeChanged -= OnPowerMode; } catch { }
            try { SelfTest.EndFanTest(); } catch (Exception ex) { Log.Warn("Fan test at exit: " + ex.Message); }
            try { Fans.Restore(Acpi, Settings.DryRun); } catch { }
            // After the fans, whose way back writes the last mode RogControl set: the mode from before RogControl has to be the last one.
            try { string mode; bool ok = AsusMode.PutBack(Acpi, true, out mode); if (mode != null) { if (ok) Log.Info(mode); else Log.Warn(mode); } }
            catch (Exception ex) { Log.Warn("ASUS firmware mode at exit: " + ex.Message); }
            try { Maker.Undo(); } catch (Exception ex) { Log.Warn("Laptop's own control at exit: " + ex.Message); }
            try { WinKeyLock.Stop(); RogKey.Stop(); } catch { }
            try { KeyboardTimeout.Stop(); KeyboardAuto.Stop(Settings); } catch { }
            try { FpsMonitor.Stop(); GameCcd.Release(); } catch { }
            try { Clamshell.Restore(); } catch { }
            try { Power.RestoreEnergySaver("at exit"); } catch { }
            try
            {
                if (VisualEffects.ReducedByUs)
                {
                    if (Settings.DryRun) Log.Info("[DRYRUN] Would put transparency and animations back at exit");
                    else Log.Info(Power.VisualEffectsRestore());
                }
            }
            catch { }
            try { WindowsPower.RestoreCpu(); } catch { }
            try { Power.RestoreGpu(Settings.DryRun, Acpi); } catch { }
            try { Display.PutBack(true, "RogControl closes"); } catch { }
            try { BoostGuard.RestoreOnExit(Power.Applied); } catch { }
            // Last of the Windows values: energy saver has to be off (above), and it needs a moment.
            try { Power.WindowsModeBack(true); } catch (Exception ex) { Log.Warn("Windows power mode at exit: " + ex.Message); }
            Sensors.Dispose();
            RyzenSmu.Close();
            IntelCpu.Close();
            Acpi.Dispose();
        }
    }
}
