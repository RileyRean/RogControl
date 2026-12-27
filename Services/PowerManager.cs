using System;
using System.Collections.Generic;
using System.Text;
using RogControl.Models;

namespace RogControl.Services
{
    public enum UserMode { Auto, ForcePerformance, ForceSaver, ForceBalanced }
    public enum PState { Unknown, Saver, Balanced, Performance }

    public class PowerManager
    {
        class Prof
        {
            public bool WriteBoost;
            // The boost comparison owns boost now: neither written nor put back.
            public bool KeepBoost;
            public int Boost;
            public string Overlay;
            public int Fw;
            public int Max;
            public int Epp;
            // Limits in the Windows power plan, 0 = leave alone (PlanLimitRules).
            public int Mhz, MinCores, MaxCores;
        }

        public PState Current = PState.Unknown;
        public DateTime AppliedAt = DateTime.MinValue;
        // The NVIDIA GPU is off (Eco) and RogControl switches it on again. MuxSwitch keeps the note about it on disk.
        public bool DgpuOff
        {
            get { return _dgpuOff; }
            set { _dgpuOff = value; if (!value) MuxSwitch.EcoOver(); }
        }
        volatile bool _dgpuOff;
        // A game or heavy work runs (set by the Engine). When it ends, Eco waits EcoHold before it switches the NVIDIA GPU
        // off, so a game that restarts, a launcher that starts the next exe or an installer that pauses does not switch the
        // NVIDIA GPU off and on (each switch removes and adds a graphics adapter while programs are starting).
        public bool GameRunning
        {
            get { return _gameRunning; }
            set { if (_gameRunning && !value) _busyEndedAt = DateTime.UtcNow; _gameRunning = value; }
        }
        bool _gameRunning;
        // An installation or update works (set by the Engine). Eco does not switch the NVIDIA GPU off meanwhile (it could be
        // the NVIDIA driver that is installed) and waits EcoHold after it; a GPU that is off already stays off.
        public bool Installing
        {
            get { return _installing; }
            set { if (_installing && !value) _busyEndedAt = DateTime.UtcNow; _installing = value; }
        }
        bool _installing;
        DateTime _busyEndedAt = DateTime.MinValue;
        static readonly TimeSpan EcoHold = TimeSpan.FromMinutes(3);
        // Eco was held back by EcoHold and is due once it has passed (Engine calls EcoAgain).
        bool _ecoWaiting;
        public bool EcoDue { get { return !_gameRunning && !_installing && (_ecoWaiting && DateTime.UtcNow - _busyEndedAt >= EcoHold || DateTime.UtcNow >= _ecoAgainAt); } }
        // Silent wants the NVIDIA GPU off and this is why it stays on (MuxSwitch.EcoRefused), or null. Shown in Automation.
        public string EcoBlocked { get { return _ecoBlocked; } }
        volatile string _ecoBlocked;
        // A monitor on the NVIDIA GPU is looked for again soon, so Eco comes on by itself once it is unplugged.
        readonly ScreenHold _screenHold = new ScreenHold();
        DateTime _ecoAgainAt = DateTime.MaxValue;
        // The mode from before could not be put back because energy saver was on (Engine tries again once it is off).
        public bool ModeLocked;
        // Uptime (ms) when RogControl switched energy saver off to end; Windows needs a moment for it.
        long _saverOffAt = long.MinValue / 2;
        // The power mode could not be set because energy saver was on; it is set again once energy saver is off.
        public bool OverlayPending;
        double _cpuAvg = double.NaN, _gpuAvg = double.NaN;
        bool _pending;
        PState _pendingState;
        DateTime _since;
        public string Reason = "";
        // The mode Auto is about to switch to and how many minutes are left, while a delay runs (shown on Home).
        public PState PendingState { get { return _pending ? _pendingState : PState.Unknown; } }
        public double PendingMinutes { get; private set; }
        // Apply wrote to Windows in this session and nothing was put back since (ReapplyPower does not reset it).
        public bool Applied;
        // Raised by Engine.ReapplyPower: an Apply already running when the count changed must not commit its state.
        int _reapplyRequests;
        string _overlayWritten;
        // Energy saver button: the state RogControl last asked for (null = not yet) and whether RogControl turned it on.
        bool? _esLast;
        bool _esByUs;
        // RogControl wrote the energy saver threshold (put back to Windows' 0/20 when it stops managing energy saver).
        bool _thByUs;
        // UseEnergySaver at the last tick.
        bool _esManaged;
        // Transparency and animations: the state RogControl last asked for (true = reduced), and when a failed restore is tried again.
        bool? _veLast;
        DateTime _veRetryAt = DateTime.MinValue;

        public double CpuAverage { get { return _cpuAvg; } }
        public double GpuAverage { get { return _gpuAvg; } }

        // Smoothed loads, once per tick (about half a minute to settle at the default poll of 3 s).
        public void UpdateLoad(double cpu, double gpu, bool gpuOff)
        {
            if (!double.IsNaN(cpu)) _cpuAvg = double.IsNaN(_cpuAvg) ? cpu : _cpuAvg * 0.7 + cpu * 0.3;
            if (gpuOff) _gpuAvg = 0;
            else if (!double.IsNaN(gpu)) _gpuAvg = double.IsNaN(_gpuAvg) ? gpu : _gpuAvg * 0.7 + gpu * 0.3;
        }

        // Sustained CPU or GPU load that should keep energy saver off (benchmarks, rendering, encoding nobody listed), or null.
        public string LoadBusy(AppSettings s)
        {
            if (!s.EnergySaverOffOnLoad) return null;
            int c = Math.Max(5, Math.Min(100, s.EnergySaverCpuLoad)), g = Math.Max(5, Math.Min(100, s.EnergySaverGpuLoad));
            // Once energy saver is off for load, the load has to drop 10 points below the threshold before the delay starts (no flapping).
            if (_esLast == false) { c = Math.Max(5, c - 10); g = Math.Max(5, g - 10); }
            if (!double.IsNaN(_cpuAvg) && _cpuAvg >= c) return "CPU load " + _cpuAvg.ToString("0") + "%";
            if (!double.IsNaN(_gpuAvg) && _gpuAvg >= g) return "GPU load " + _gpuAvg.ToString("0") + "%";
            return null;
        }

        public static string Label(PState st)
        {
            return st == PState.Saver ? "Silent (saver)" : st == PState.Balanced ? "Balanced" : st == PState.Performance ? "Turbo (performance)" : "starting...";
        }

        static string FwName(int fw) { return fw == 2 ? "Silent" : fw == 1 ? "Turbo" : "Balanced"; }

        static Prof Get(PState st, AppSettings s)
        {
            var p = new Prof();
            if (st == PState.Saver)
            {
                p.WriteBoost = s.SaverBoostWrite; p.Boost = s.SaverBoostMode; p.Overlay = s.SaverOverlay; p.Fw = 2;
                p.Max = s.SaverMaxCpuPercent; p.Epp = s.SaverEpp;
                p.Mhz = s.SaverMaxMhz; p.MinCores = s.SaverMinCores; p.MaxCores = s.SaverMaxCores;
            }
            else if (st == PState.Balanced)
            {
                p.WriteBoost = s.BalancedBoostWrite; p.Boost = s.BalancedBoostMode; p.Overlay = s.BalancedOverlay; p.Fw = 0;
                p.Max = s.PerformanceMaxCpuPercent; p.Epp = s.PerformanceEpp;
                p.Mhz = s.BalancedMaxMhz; p.MinCores = s.BalancedMinCores; p.MaxCores = s.BalancedMaxCores;
            }
            else
            {
                p.WriteBoost = s.PerformanceBoostWrite; p.Boost = s.PerformanceBoostMode; p.Overlay = s.PerformanceOverlay; p.Fw = 1;
                p.Max = s.PerformanceMaxCpuPercent; p.Epp = s.PerformanceEpp;
                p.Mhz = s.PerformanceMaxMhz; p.MinCores = s.PerformanceMinCores; p.MaxCores = s.PerformanceMaxCores;
            }
            // The boost comparison writes boost itself (Services/BoostTest.cs). A write from here that starts during it and ends
            // after it would leave the last mode it measured in Windows.
            if (CoreTuner.BoostUnderTest >= 0) { p.WriteBoost = false; p.KeepBoost = true; }
            p.Boost = Math.Max(0, Math.Min(6, p.Boost));
            p.Max = Math.Max(5, Math.Min(100, p.Max));
            p.Epp = Math.Max(0, Math.Min(100, p.Epp));
            // The Curve Optimizer tests need the full clock: a value that passed below a limit could crash without it.
            if (CoreTuner.Active) p.Mhz = p.MinCores = p.MaxCores = 0;
            p.Mhz = PlanLimitRules.Mhz(p.Mhz);
            p.MaxCores = PlanLimitRules.Cores(p.MaxCores);
            p.MinCores = PlanLimitRules.AtLeast(PlanLimitRules.Cores(p.MinCores), p.MaxCores);
            return p;
        }

        public bool Decide(AppSettings s, UserMode mode, bool onAc, bool battPresent, int gpuUtil, string game, string installing, string lowCharger, out PState target)
        {
            PState want;
            string why;
            double delayMin = 0;
            if (mode == UserMode.ForcePerformance) { want = PState.Performance; why = "manual: Turbo"; }
            else if (mode == UserMode.ForceBalanced) { want = PState.Balanced; why = "manual: Balanced"; }
            else if (mode == UserMode.ForceSaver) { want = PState.Saver; why = "manual: Silent"; }
            else if (s.SaverOnBattery && battPresent && !onAc) { want = PState.Saver; why = "running on battery"; }
            else if (lowCharger != null) { want = PState.Saver; why = "low-wattage charger: " + lowCharger; }
            else
            {
                int thr = s.GpuThresholdPercent;
                double cthr = s.CpuThresholdPercent;
                if (Current == PState.Performance) { thr = Math.Max(1, thr - 10); cthr = Math.Max(1, cthr - 10); }
                bool gpuBusy = s.UseGpuThreshold && gpuUtil > thr;
                bool cpuBusy = s.UseCpuThreshold && !double.IsNaN(_cpuAvg) && _cpuAvg > cthr;
                bool busy = InstallRules.Turbo(game != null, gpuBusy, cpuBusy, installing != null);
                PState idle = string.Equals(s.AutoIdleProfile, "balanced", StringComparison.OrdinalIgnoreCase) ? PState.Balanced : PState.Saver;
                want = busy ? PState.Performance : idle;
                if (game != null) why = game;
                else if (gpuBusy) why = "GPU " + gpuUtil + "% > " + thr + "%";
                else if (installing != null) why = "installation or update running, no Turbo for it: " + installing;
                else if (cpuBusy) why = "CPU " + _cpuAvg.ToString("0") + "% > " + cthr.ToString("0") + "%";
                else why = "GPU " + gpuUtil + "% and CPU " + (double.IsNaN(_cpuAvg) ? "n/a" : _cpuAvg.ToString("0") + "%") + " below the thresholds, no game";
                delayMin = want == PState.Performance ? s.EnterPerformanceAfterMinutes : s.EnterSaverAfterMinutes;
            }
            target = want;
            Reason = why;
            if (Current == PState.Unknown) return true;
            if (want == Current) { _pending = false; return false; }
            if (!_pending || _pendingState != want) { _pending = true; _pendingState = want; _since = DateTime.UtcNow; }
            double elapsed = (DateTime.UtcNow - _since).TotalMinutes;
            PendingMinutes = Math.Max(0, delayMin - elapsed);
            if (elapsed >= delayMin) return true;
            Reason = why + " - switching to " + Label(want) + " in " + (delayMin - elapsed).ToString("0.0") + " min";
            return false;
        }

        public void Commit(PState st) { Current = st; _pending = false; }

        public int ReapplyRequests { get { return System.Threading.Volatile.Read(ref _reapplyRequests); } }

        // Re-apply at the next tick; also stops an Apply that is running now from committing its state.
        public void RequestReapply()
        {
            System.Threading.Interlocked.Increment(ref _reapplyRequests);
            Current = PState.Unknown;
        }

        public bool RecheckDue(AppSettings s)
        {
            return s.EnforceMinutes > 0 && Current != PState.Unknown && (DateTime.Now - AppliedAt).TotalMinutes >= s.EnforceMinutes;
        }

        // The graphics that work while the NVIDIA GPU is off.
        static string BuiltIn { get { return RyzenSmu.IsAmd() ? "AMD graphics" : "built-in graphics"; } }

        void ApplyGpu(PState st, AppSettings s, bool dry, AsusAcpi acpi, bool recheck)
        {
            // The NVIDIA GPU stays on while a game runs, also when Silent is forced by hand.
            bool want = s.EcoInSaver && st == PState.Saver && !GameRunning;
            if (!want) { _ecoWaiting = false; EcoFree(); }
            if (!s.EcoInSaver && !DgpuOff) return;
            if (want == DgpuOff && !recheck) return;
            if (want && !DgpuOff && (Installing || DateTime.UtcNow - _busyEndedAt < EcoHold))
            {
                if (!_ecoWaiting) Log.Info("Eco mode waits " + EcoHold.TotalMinutes.ToString("0") + " min after a game, heavy work or an installation ended before the NVIDIA GPU is switched off");
                _ecoWaiting = true;
                EcoFree();
                return;
            }
            _ecoWaiting = false;
            if (dry)
            {
                EcoFree();
                if (!recheck) Log.Info("[DRYRUN] Would switch the NVIDIA GPU " + (want ? "OFF (Eco mode, " + BuiltIn + " only)" : "ON (Standard mode)"));
                return;
            }
            if (acpi == null || !acpi.TryOpen()) return;
            bool curOn = acpi.DeviceGet(AsusAcpi.DEV_GPU_ECO) == 1;
            if (curOn == want) { DgpuOff = want; EcoFree(); if (!want) NvidiaServices.StartAgainSoon(); return; }
            string refused = want ? MuxSwitch.EcoRefused(acpi) : null;
            if (want && _screenHold.Waits(MuxSwitch.IsScreen(refused), DateTime.UtcNow) && refused == null) refused = _ecoBlocked ?? MuxSwitch.ScreenByFirmware;
            if (refused != null) { EcoHeld(refused); return; }
            // No monitor any more. If the firmware refuses below, the next try is the normal re-check, not every tick.
            EcoFree();
            // Both make it easier for the firmware to switch the GPU off (settings of the card 'When Eco switches the NVIDIA GPU off').
            if (want && s.EcoCloseGpuApps) NvidiaClocks.CloseApps();
            if (want && s.EcoStopNvServices) NvidiaServices.Stop();
            int r;
            if (want)
            {
                // The steps above take seconds: dry run and the GPU mode are read again right before the write.
                if (s.DryRun) refused = "dry run was switched on";
                r = refused != null ? 0 : MuxSwitch.EcoOn(acpi, out refused);
                if (refused != null)
                {
                    if (MuxSwitch.IsScreen(refused)) _screenHold.Waits(true, DateTime.UtcNow);
                    EcoHeld(refused);
                    NvidiaServices.StartAgainSoon();
                    return;
                }
            }
            else r = acpi.DeviceSet(AsusAcpi.DEV_GPU_ECO, 0);
            if (r == 1)
            {
                DgpuOff = want;
                EcoFree();
                Log.Info("NVIDIA GPU " + (want ? "switched OFF (Eco mode, " + BuiltIn + " only)" : "switched ON (Standard mode)"));
                // A game that started while the NVIDIA GPU was off chose the AMD graphics when it started and keeps them.
                if (!want && GameRunning)
                {
                    Log.Warn("A game or heavy work started while the NVIDIA GPU was off (Eco): it runs on the " + BuiltIn + " until it is restarted");
                    TrayService.Notify("NVIDIA GPU switched on", "The game started while the NVIDIA GPU was off (Eco), so it uses the " + BuiltIn + ". Restart the game to use the NVIDIA GPU.", true);
                }
            }
            // On again, or Eco was refused: the NVIDIA services are needed.
            if (r != 1 || !want) NvidiaServices.StartAgainSoon();
            if (r != 1) Log.Warn("BIOS did not accept GPU " + (want ? "Eco" : "Standard") + " mode (result " + r + "). Close apps that use the NVIDIA GPU; will retry at the next re-check.");
        }

        void EcoFree() { _ecoBlocked = null; _ecoAgainAt = DateTime.MaxValue; }

        // Logged once for each reason, because this is asked again and again.
        void EcoHeld(string refused)
        {
            if (refused != _ecoBlocked) Log.Info("Eco mode waits, the NVIDIA GPU stays on: " + refused);
            _ecoBlocked = refused;
            _ecoAgainAt = MuxSwitch.IsScreen(refused) ? DateTime.UtcNow + ScreenHold.Again : DateTime.MaxValue;
        }

        // Eco held back by EcoHold or a monitor: switch the NVIDIA GPU off now, if Silent still wants it.
        public void EcoAgain(AppSettings s, bool dry, AsusAcpi acpi)
        {
            _ecoWaiting = false;
            if (Current == PState.Saver) ApplyGpu(Current, s, dry, acpi, false);
        }

        // ASUS firmware performance mode, same endpoint G-Helper uses (0 Balanced, 1 Turbo, 2 Silent). Off by default.
        void ApplyFirmware(int fw, AppSettings s, AsusAcpi acpi)
        {
            if (!s.FirmwareModeEnabled) return;
            if (acpi == null || !acpi.TryOpen()) { Log.Warn("Firmware performance mode not set: ATKACPI is not available"); return; }
            int cur, now, r = AsusMode.Set(acpi, fw, out cur, out now);
            if (cur == fw) { Log.Debug("Firmware performance mode already " + FwName(fw)); return; }
            Log.Info("ASUS firmware performance mode set to " + FwName(fw) + " (was " + cur + ", write result " + r + ", readback " + now + ")");
            if (now != fw) Log.Warn("Firmware performance mode readback " + now + " differs from the requested " + fw + ".");
        }

        public void Apply(PState st, AppSettings s, bool dry, AsusAcpi acpi, bool recheck = false)
        {
            bool guard = st == PState.Saver && s.NoCapInGame && GameRunning;
            var p = Get(guard ? PState.Performance : st, s);
            int fw = guard ? 0 : p.Fw;
            AppliedAt = DateTime.Now;
            string overlay = (p.Overlay ?? "").Trim();
            bool useOverlay = s.UseOverlay && overlay.Length > 0;
            string text = "boost " + (p.WriteBoost ? p.Boost.ToString() : "unchanged")
                + (s.SaverCpuCap ? ", max CPU " + p.Max + "%, energy preference " + p.Epp : "")
                + (p.Mhz > 0 ? ", at most " + p.Mhz + " MHz" : "")
                + (p.MinCores > 0 ? ", at least " + p.MinCores + "% of the cores awake" : "")
                + (p.MaxCores > 0 ? ", at most " + p.MaxCores + "% of the cores used" : "")
                + (useOverlay ? ", power mode " + overlay : "")
                + (s.FirmwareModeEnabled ? ", firmware " + FwName(fw) : "")
                + (guard ? " [game guard: performance settings used]" : "");
            // Energy saver is not part of the profile: EnergySaverTick switches it by game state (Engine calls it first in every tick).
            if (dry)
            {
                if (!recheck) Log.Info("[DRYRUN] Would switch to " + Label(st) + " (" + text + ") - " + Reason);
                // Dry run was switched on after a real write: only undoing it (AI_README rule 3).
                WindowsPower.RestoreCpu();
                if (!p.KeepBoost) BoostGuard.Undo();
                ModesBack(acpi);
                OverlayPending = ModeLocked;
                ApplyGpu(st, s, dry, acpi, recheck);
                return;
            }

            Applied = true;
            ApplyFirmware(fw, s, acpi);
            // What an earlier mode or setting wrote and this one leaves alone gets the user's own values back first.
            if (!s.SaverCpuCap) WindowsPower.RestoreCap();
            if (!p.WriteBoost && !p.KeepBoost) BoostGuard.Undo();
            var schemes = new List<string> { "SCHEME_CURRENT" };
            string ovScheme = null;
            if (useOverlay && s.WriteBoostToOverlay && overlay.StartsWith("OVERLAY_SCHEME_", StringComparison.OrdinalIgnoreCase))
            {
                ovScheme = overlay;
                schemes.Add(overlay);
            }
            if (p.WriteBoost) BoostGuard.BeforeWrite();
            if (p.WriteBoost)
                foreach (var sch in schemes)
                {
                    Run("powercfg", "/setacvalueindex " + sch + " SUB_PROCESSOR PERFBOOSTMODE " + p.Boost);
                    Run("powercfg", "/setdcvalueindex " + sch + " SUB_PROCESSOR PERFBOOSTMODE " + p.Boost);
                }
            if (s.SaverCpuCap) WindowsPower.KeepCap(ovScheme, p.Max, p.Epp);
            WindowsPower.Keep(WindowsPower.MaxClock, p.Mhz);
            WindowsPower.Keep(WindowsPower.MinCores, p.MinCores);
            WindowsPower.Keep(WindowsPower.MaxCores, p.MaxCores);
            Run("powercfg", "/setactive SCHEME_CURRENT");
            OverlayPending = false;
            if (useOverlay && PowerNative.EnergySaverOn() == true)
            {
                OverlayPending = true;
                Log.Debug("Power mode not set: Windows locks it while energy saver is on (as G-Helper does, it is skipped and set again once energy saver is off)");
            }
            else if (useOverlay)
            {
                string o;
                int c = WindowsMode.Set(overlay, out o);
                if (c != 0) Log.Warn("powercfg /overlaysetactive " + overlay + " failed (" + c + "): " + o);
                else _overlayWritten = overlay;
            }
            Log.Info((recheck ? "Re-checked and re-applied " : "Switched to ") + Label(st) + " (" + text + ") - " + Reason);
            Verify(s, p, ovScheme, recheck);
            ApplyGpu(st, s, dry, acpi, recheck);
        }

        static string Fmt(int[] v) { return DiagnosticsService.Fmt(v); }

        static int[] ReadIdx(string scheme, string sub, string setting) { return PowerNative.Read(scheme, sub, setting); }

        // ---------- Windows energy saver ----------
        // Energy saver comes on when nothing busy (game, heavy work from the list, sustained CPU or GPU load) has run for
        // EnergySaverDelayMinutes and goes off as soon as something busy starts.
        // Two things are set, so it stays on by itself: the energy saver threshold of the power plan (100% = Windows keeps
        // energy saver on all the time, the 'always use energy saver' behaviour; 0% while a game runs) and the Energy saver
        // switch in Quick Settings (pressed the way G-Helper does it), which takes effect at once, also while plugged in.
        // Transparency and animations follow it (SaverVisualEffects). It only acts when the wanted state changes, so switching
        // energy saver by hand is respected until the next game starts or ends.
        DateTime _noGameSince = DateTime.UtcNow;
        public string EnergySaverStatus = "";

        // null = no change wanted yet (still within the delay after a game, or after start).
        bool? EnergySaverWanted(AppSettings s, string busy, PState next)
        {
            if (busy != null) { _noGameSince = DateTime.MinValue; return false; }
            if (_noGameSince == DateTime.MinValue) _noGameSince = DateTime.UtcNow;
            // Off already when Silent is about to end, on only once Silent is applied (Windows locks the power mode while energy
            // saver is on). While everything is applied again (Current unknown) the coming mode counts, so it does not flicker.
            if (s.EnergySaverOnlyInSilent && (next != PState.Saver || (Current != PState.Saver && Current != PState.Unknown))) return false;
            double left = Math.Max(0, s.EnergySaverDelayMinutes) - (DateTime.UtcNow - _noGameSince).TotalMinutes;
            if (left > 0)
            {
                EnergySaverStatus = "comes on in " + left.ToString("0.0") + " min (no game, heavy work or load)";
                return null;
            }
            return true;
        }

        // next: the mode this tick ends in (Engine.PowerStage).
        public void EnergySaverTick(AppSettings s, string busy, PState next, bool dry)
        {
            // Where energy saver cannot work (a desktop before Windows 11 24H2) nothing is written, transparency and animations included.
            bool cannot = EnergySaverRules.CannotWork(PowerNative.EnergySaverWorksOnAc, SystemCheck.Now.Battery, PcInfo.Desktop);
            if (!s.UseEnergySaver || cannot)
            {
                EnergySaverStatus = cannot ? "not available on this PC" : "not managed by RogControl";
                // Just unticked: put back what RogControl changed, once.
                if (_esManaged) { _esManaged = false; RestoreEnergySaver(cannot ? "it cannot work on this PC" : "no longer managed by RogControl"); }
                if (_veLast == true || (VisualEffects.ReducedByUs && !dry)) VisualStep(s, false, dry);
                _esLast = null;
                return;
            }
            _esManaged = true;
            bool? want = EnergySaverWanted(s, busy, next);
            if (want == null) return;
            string why = want.Value ? "no game, heavy work or load" : busy ?? "not in Silent";
            EnergySaverStatus = (want.Value ? "on" : "off") + " (" + why + ")";
            if (_esLast == want.Value)
            {
                // Energy saver itself is left alone (a manual switch is kept); a changed visual-effects option applies now.
                VisualStep(s, want.Value, dry);
                return;
            }
            _esLast = want.Value;
            if (dry)
            {
                Log.Info("[DRYRUN] Would turn Windows energy saver " + (want.Value ? "on" : "off") + " (" + why + ")" + (s.SaverVisualEffects ? " with transparency and animations " + (want.Value ? "off" : "back") : ""));
                _veLast = want.Value && s.SaverVisualEffects;
                return;
            }
            // Threshold first: 100 keeps energy saver on all the time (plugged in and on battery), 0 keeps it off.
            int th = want.Value ? 100 : 0;
            bool? before = PowerNative.EnergySaverOn();
            Run("powercfg", "/setacvalueindex SCHEME_CURRENT SUB_ENERGYSAVER ESBATTTHRESHOLD " + th);
            Run("powercfg", "/setdcvalueindex SCHEME_CURRENT SUB_ENERGYSAVER ESBATTTHRESHOLD " + th);
            Run("powercfg", "/setactive SCHEME_CURRENT");
            _thByUs = true;
            bool? now = PowerNative.EnergySaverOn();
            if (now != want.Value)
            {
                int r;
                try { r = PowerNative.SetEnergySaver(want.Value); }
                catch (Exception ex) { Log.Warn("Energy saver could not be switched: " + ex.Message); r = -1; }
                System.Threading.Thread.Sleep(400);
                now = PowerNative.EnergySaverOn();
                if (r != 0) Log.Warn("Windows did not accept the energy saver switch (status 0x" + r.ToString("X8") + ")");
            }
            // Ours when it was off and is on now, whether the threshold or the switch turned it on.
            if (!want.Value) _esByUs = false;
            else if (now == true && before != true) _esByUs = true;
            if (now.HasValue && now.Value != want.Value)
                Log.Warn("Energy saver should be " + (want.Value ? "on" : "off") + " but Windows reports it " + (now.Value ? "on" : "off")
                    + (want.Value && !PowerNative.EnergySaverWorksOnAc ? ". Before Windows 11 24H2 energy saver only works on battery." : "."));
            else Log.Info("Windows energy saver " + (want.Value ? "on" : "off") + " (" + why + "; threshold " + th + "%)");
            VisualStep(s, want.Value, false);
        }

        // After a resume, a dry-run change or a profile load: set energy saver again at the next tick.
        public void EnergySaverAgain() { _esLast = null; }

        // Text for the 'Check boost in Windows' button: boost values (plugged in/battery) in the plan and in every power-mode overlay.
        public string BoostReadback()
        {
            var sb = new StringBuilder();
            sb.Append("Boost mode (plugged in/battery) - active plan: " + Fmt(ReadIdx("SCHEME_CURRENT", "SUB_PROCESSOR", "PERFBOOSTMODE")));
            foreach (var ov in new[] { "OVERLAY_SCHEME_MIN", "OVERLAY_SCHEME_NONE", "OVERLAY_SCHEME_HIGH", "OVERLAY_SCHEME_MAX" })
                sb.Append(";  " + ov.Substring(15) + ": " + Fmt(ReadIdx(ov, "SUB_PROCESSOR", "PERFBOOSTMODE")));
            sb.Append(".  0 disabled, 1 enabled, 2 aggressive, 3 efficient enabled, 4 efficient aggressive. n/a = Windows would not answer.");
            return sb.ToString();
        }

        // Reads the values back from Windows so a setting that did not stick (or was changed by another program) shows up in the log.
        void Verify(AppSettings s, Prof p, string overlayScheme, bool recheck)
        {
            try
            {
                var schemes = new List<string> { "SCHEME_CURRENT" };
                if (overlayScheme != null) schemes.Add(overlayScheme);
                var parts = new List<string>();
                foreach (var sch in schemes)
                {
                    string name = sch == "SCHEME_CURRENT" ? "plan" : sch;
                    var b = ReadIdx(sch, "SUB_PROCESSOR", "PERFBOOSTMODE");
                    var m = ReadIdx(sch, "SUB_PROCESSOR", "PROCTHROTTLEMAX");
                    parts.Add(name + ": boost " + Fmt(b) + ", max CPU " + Fmt(m));
                    if (p.WriteBoost && b != null && (b[0] != p.Boost || b[1] != p.Boost))
                        Log.Warn("Boost mode readback in " + name + " is " + Fmt(b) + " but " + p.Boost + " was requested - another program or a power-mode overlay may be changing it.");
                    if (s.SaverCpuCap && m != null && (m[0] != p.Max || m[1] != p.Max))
                        Log.Warn("Max CPU state readback in " + name + " is " + Fmt(m) + " but " + p.Max + " was requested.");
                }
                if (s.SaverCpuCap && WindowsPower.TwoKinds)
                {
                    var m1 = WindowsPower.Read(WindowsPower.MaxState1);
                    var e1 = WindowsPower.Read(WindowsPower.Epp1);
                    parts.Add("faster cores: max CPU " + Fmt(m1) + ", energy preference " + Fmt(e1));
                    if (m1 != null && (m1[0] != p.Max || m1[1] != p.Max) || e1 != null && (e1[0] != p.Epp || e1[1] != p.Epp))
                        Log.Warn("CPU limit of the faster cores reads back as " + Fmt(m1) + ", energy preference " + Fmt(e1) + ", but " + p.Max + " and " + p.Epp + " were requested.");
                }
                var e = ReadIdx("SCHEME_CURRENT", "SUB_ENERGYSAVER", "ESBATTTHRESHOLD");
                parts.Add("energy saver threshold " + Fmt(e));
                string text = "Readback (plugged in/battery) - " + string.Join("; ", parts);
                if (recheck) Log.Debug(text); else Log.Info(text);
            }
            catch (Exception ex) { Log.Warn("Readback failed: " + ex.Message); }
        }

        // True when the NVIDIA GPU is not off because of RogControl (any more).
        public bool RestoreGpu(bool dry, AsusAcpi acpi)
        {
            if (!DgpuOff) return true;
            if (dry || acpi == null || !acpi.TryOpen()) return false;
            int r = acpi.DeviceSet(AsusAcpi.DEV_GPU_ECO, 0);
            bool on = r == 1 || acpi.DeviceGet(AsusAcpi.DEV_GPU_ECO) == 0;
            if (on) Log.Info("NVIDIA GPU switched back on (result " + r + ")");
            else Log.Warn("The firmware did not switch the NVIDIA GPU back on (result " + r + ")");
            NvidiaServices.StartAgain();
            if (on) DgpuOff = false;
            return on;
        }

        // The power manager stopped (Auto with the manager off): put back once what Apply changed. Boost goes back to the
        // saved Windows values, the CPU cap to the user's values, the Windows power mode and the ASUS firmware mode to the ones
        // from before, the NVIDIA GPU on.
        public void RestoreNeutral(bool dry, AsusAcpi acpi)
        {
            Current = PState.Unknown;
            _pending = false;
            OverlayPending = false;
            _ecoWaiting = false;
            EcoFree();
            if (!Applied && !DgpuOff) return;
            if (dry)
            {
                // The processor's own values are put back in dry run too (AI_README rule 3).
                WindowsPower.RestoreCpu();
                BoostGuard.Undo();
                ModesBack(acpi);
                Log.Info("[DRYRUN] Power manager off: boost, CPU limits and modes are your own again" + (DgpuOff ? "; would switch the NVIDIA GPU on" : ""));
                return;
            }
            WindowsPower.RestoreCpu();
            RestoreGpu(false, acpi);
            Log.Info("Power manager off: " + BoostGuard.RestoreKeep());
            ModesBack(acpi);
            Applied = false;
        }

        // The ASUS firmware mode and the Windows power mode from before RogControl's first change. Only undoes RogControl's own
        // writes, so also in dry run.
        public void ModesBack(AsusAcpi acpi)
        {
            string text;
            bool ok = AsusMode.PutBack(acpi, false, out text);
            if (text != null) { if (ok) Log.Info(text); else Log.Warn(text); }
            WindowsModeBack(false);
        }

        // text (may be null) is logged too. ending, unknownBalanced: see WindowsMode.PutBack.
        public void WindowsModeBack(bool ending) { string text; WindowsModeBack(_overlayWritten != null, ending, out text); }
        public bool WindowsModeBack(bool unknownBalanced, bool ending, out string text)
        {
            // Energy saver that RogControl switched off a moment ago still locks the mode for some tenths of a second.
            while (Environment.TickCount64 - _saverOffAt < 1000 && PowerNative.EnergySaverOn() == true) System.Threading.Thread.Sleep(50);
            bool ok = WindowsMode.PutBack(unknownBalanced, ending, out text, out ModeLocked);
            if (ok) _overlayWritten = null;
            if (text != null) { if (ok) Log.Info(text); else Log.Warn(text); }
            return ok;
        }

        // Transparency and animation effects follow energy saver. Switching them back on by hand in Windows Settings is
        // respected until the next change.
        void VisualStep(AppSettings s, bool reduce, bool dry)
        {
            if (!s.SaverVisualEffects || !s.UseEnergySaver) reduce = false;
            if (_veLast == reduce)
            {
                // Still off after a failed restore (or a crash): try again, not in dry run and at most every 10 minutes.
                if (reduce || dry || !VisualEffects.ReducedByUs || DateTime.UtcNow < _veRetryAt) return;
            }
            _veLast = reduce;
            if (dry) { Log.Info("[DRYRUN] Would turn transparency and animation effects " + (reduce ? "off (energy saver)" : "back to your own values")); return; }
            string r = reduce ? VisualEffects.Reduce() : VisualEffects.Restore();
            if (r.StartsWith("FAILED")) _veRetryAt = DateTime.UtcNow.AddMinutes(10);
            if (reduce || !r.StartsWith("not changed")) Log.Info("Transparency and animations " + r);
        }

        // Used by 'Hand control back to Windows' and at exit.
        public string VisualEffectsRestore()
        {
            _veLast = null;
            return "Transparency and animations: " + VisualEffects.Restore();
        }

        // Used by 'Hand control back to Windows': energy saver off if RogControl switched it on (it also locks the power mode).
        public string EnergySaverOffIfOurs()
        {
            if (!_esByUs || PowerNative.EnergySaverOn() != true) return "Energy saver: left as it is";
            try { PowerNative.SetEnergySaver(false); } catch (Exception ex) { return "Energy saver: FAILED (" + ex.Message + ")"; }
            _saverOffAt = Environment.TickCount64;
            _esByUs = false;
            _esLast = null;
            return "Energy saver turned off (RogControl had turned it on): done";
        }

        // At exit and when 'Keep Windows energy saver on' is unticked: energy saver off if RogControl turned it on, and the
        // threshold back to Windows' defaults if RogControl wrote it. Both are only set by a real write, so also in dry run.
        public void RestoreEnergySaver(string when)
        {
            if (!_esByUs && !_thByUs) return;
            if (_esByUs && PowerNative.EnergySaverOn() == true)
            {
                try { PowerNative.SetEnergySaver(false); _saverOffAt = Environment.TickCount64; Log.Info("Energy saver turned off (" + when + "; RogControl had turned it on)"); }
                catch (Exception ex) { Log.Warn("Energy saver could not be switched off: " + ex.Message); }
            }
            _esByUs = false;
            if (!_thByUs) return;
            Run("powercfg", "/setacvalueindex SCHEME_CURRENT SUB_ENERGYSAVER ESBATTTHRESHOLD 0");
            Run("powercfg", "/setdcvalueindex SCHEME_CURRENT SUB_ENERGYSAVER ESBATTTHRESHOLD 20");
            Run("powercfg", "/setactive SCHEME_CURRENT");
            _thByUs = false;
            Log.Info("Energy saver restored to Windows defaults (battery 20%, plugged in never; " + when + ")");
        }

        static void Run(string exe, string args)
        {
            string o;
            int c = Proc.Run(exe, args, out o);
            if (c != 0) Log.Warn(exe + " " + args + " failed (" + c + "): " + o);
        }
    }
}
