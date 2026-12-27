using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace RogControl.Services
{
    public enum GpuPowerState { Unknown, Unsupported, Off, Staged, Trial, Kept }

    // What gpu-power-override.json holds. Written before every change in the registry, so a crash between the two always leaves a
    // note of what may be there. The records are stored byte for byte: only those bytes are ever deleted.
    public sealed class GpuPowerFile
    {
        public GpuPowerState State { get; set; } = GpuPowerState.Off;
        public GpuPowerTable Factory { get; set; }
        public uint Version { get; set; }
        public byte Oem { get; set; }
        public string Instance { get; set; } = "";
        public string Key { get; set; } = "";
        public int RaiseW { get; set; }         // waiting, on trial or kept; the last one while Off
        public int KeptW { get; set; }          // the last raise the user kept, 0 after one that went wrong
        public List<string> Records { get; set; } = new List<string>();
        public List<string> Old { get; set; } = new List<string>();     // of the kept raise a new one replaces
        public bool Deleting { get; set; }      // our records have to go (Off and Trial); stays until they are gone
        public DateTime BootUtc { get; set; }   // TuningGuard.BootUtc at NotedUtc
        public DateTime NotedUtc { get; set; }
        public DateTime SeenUtc { get; set; }   // a crash after this counts against the raise
        public double TrialSeconds { get; set; }
        public string Why { get; set; } = "";   // why it is off, an English text of this file
        public string Error { get; set; } = "";

        public GpuPowerFile Copy() { return JsonSerializer.Deserialize<GpuPowerFile>(JsonSerializer.Serialize(this)); }
        public List<byte[]> Bytes(bool old) { return (old ? Old : Records).Select(Convert.FromHexString).ToList(); }
        public bool Clean()
        {
            Records = Records ?? new List<string>(); Old = Old ?? new List<string>(); Why = Why ?? ""; Error = Error ?? ""; Instance = Instance ?? ""; Key = Key ?? "";
            Bytes(false); Bytes(true);
            bool on = State == GpuPowerState.Staged || State == GpuPowerState.Trial || State == GpuPowerState.Kept;
            if (!on && State != GpuPowerState.Off) return false;
            return !on || Factory != null && Records.Count > 0 && NvidiaBios.ValidKey(Key) && GpuPowerRules.Records(Factory, Version, Oem, RaiseW) != null;
        }
    }

    // Raises the power limit of an RTX 50 laptop GPU through override records the NVIDIA driver reads when it starts (Tuning,
    // NVIDIA GPU). Nothing is written to the BIOS chip, and nothing changes before Windows restarts.
    //
    //   Staged: the records are written and wait for a restart.
    //   Trial:  the driver started with them. They are deleted again at once: the driver has what it needs for this session, and a
    //           crash, a freeze or a restart without 'Keep' ends at the factory values by itself.
    //   Kept:   the user pressed 'Keep' after enough minutes under load; written again and checked at every start.
    //   Off:    everything unexpected leads here: records deleted, and the reason is shown. A raise the driver already has stays
    //           until Windows restarts; TuningGuard.GpuPowerActive says whether it is still there.
    //
    // The part that needs no driver (did Windows restart, did it crash, are the values still ours, take them back) starts before the
    // Engine is there, so a driver that hangs cannot keep a bad raise in the registry. Tick then runs on the UI thread with a timer
    // of its own: the Engine's poll waits for the driver. Registry and driver calls run on a pool thread, one at a time.
    public sealed class GpuPowerService
    {
        public const int TrialNeedsMinutes = 10;
        const int LoadPercent = 80, HotC = 90, HangsAfter = 180, TickSeconds = 5;
        static readonly TimeSpan HotFor = TimeSpan.FromSeconds(30), DrainFor = TimeSpan.FromSeconds(60), AnswerWithin = TimeSpan.FromMinutes(10),
            Every = TimeSpan.FromSeconds(60), Soon = TimeSpan.FromSeconds(15);

        const string BoxCleared = "Taken back, because the box about the risk was cleared.",
            Factory0 = "Taken back.",
            Crashed = "Taken back, because the PC went down while the raise was waiting or active.",
            LogUnread = "Taken back, because the Windows log could not be read, so a crash cannot be ruled out.",
            Changed = "Taken back, because the values in the registry are gone or were changed. A driver update or another program does that.",
            NoStart = "Taken back, because the NVIDIA driver could not start.",
            NoAnswer = "Taken back, because the NVIDIA driver did not answer for 10 minutes.",
            NoAnswerNow = "Taken back, because the NVIDIA driver hangs.",
            OtherBios = "Taken back, because the graphics BIOS or the GPU is not the same any more.",
            NotTaken = "Taken back, because the NVIDIA driver did not use the raise. This driver or laptop does not support it.",
            Differs = "Taken back, because the NVIDIA driver reports other limits than expected.",
            DriverStopped = "Taken back, because Windows restarted the graphics driver while the raise was active.",
            TestFailed = "Taken back, because the GPU test found an error while the raise was active.",
            TooHot = "Taken back, because the GPU was at 90 °C or more for 30 seconds.",
            Drains = "Taken back, because the battery was draining although the charger is plugged in: the charger cannot carry the raise.",
            Ultimate = "Taken back, because the laptop is set to Ultimate, where the NVIDIA GPU drives the screen.",
            TrialOver = "The trial ended with the restart of Windows, because the raise was not kept.",
            FellBack = "The trial ended, because the driver was loaded again and went back to the factory limit. Sleep, switching the GPU off or a driver update can do that.",
            NotSaved = "Taken back, because the state could not be saved.",
            NotWritten = "Taken back, because the values could not be written to the registry.",
            NoMarker = "Taken back, because the crash guard could not write its note to the disk, so a crash would not be noticed.";
        const string GuardOff = "Taken back, because the crash guard was switched off.",
            AutostartOff = "Taken back, because 'Start with Windows' was switched off: after a restart nobody would check the raise.",
            OnlyScreen = "Taken back, because the NVIDIA GPU drives the only screen: if its driver failed, the screen would stay black.";
        const string NoTask = "The start task of RogControl is missing in Windows. Switch 'Start with Windows' in Settings, App off and on again: after the restart RogControl has to check the raise. A raise that is already kept ends when you switch it off.",
            OtherNow = "The graphics BIOS or GPU has changed. Check the values again.",
            NotRead = "The state of the raised GPU power limit could not be read yet. RogControl tries again.",
            GpuIsOff = "Waiting until the NVIDIA GPU is on, to check the raise. Its values stay in the registry until then.",
            TwoGpus = "Waiting, because there is more than one NVIDIA GPU: the raise can be checked only when the other one is removed.";
        const string Lost = "The state file of the raised GPU power limit is damaged, so RogControl does not know its values any more. The values romOverride00 to romOverride02 in the NVIDIA driver's registry key may still raise the limit at every start. If you raised it with RogControl, delete these three by hand and restart Windows.";
        const string MarkerFails = "The crash guard cannot write its note to the disk, so nothing was changed.";

        static GpuPowerService _shared;
        // Created by the first use (UI thread); not in the uninstaller's run, which needs only RemoveForUninstall.
        public static GpuPowerService Shared { get { return _shared ?? (_shared = new GpuPowerService()); } }

        // Null until the Engine is there.
        volatile Engine _e;
        // _work: one job at a time, held also while the driver is asked. _out: the state together with the registry, never held
        // while the driver is asked, so taking back does not wait for a driver that hangs.
        readonly object _work = new object(), _out = new object();
        volatile GpuPowerFile _f = new GpuPowerFile();
        volatile bool _busy, _restarted, _byTest, _looked, _fellBack, _waiting, _eco, _shutDownOnly, _hung, _loaded, _lost;
        volatile string _unsupported, _problem = "", _waitsFor;
        // A notice for the tray, shown by the next Tick: the icon and the language come after the first check.
        volatile string _notice;
        volatile bool _noticeInfo;
        // How often 'back to factory' was asked for: what was being prepared before that is not finished.
        int _takenBack;
        // A raise taken back before its restart was seen; asked later whether the driver has it after all.
        volatile GpuPowerFile _left;
        // Checked once per Windows start or per wake.
        bool _crashAsked, _askPowered = true, _first = true;
        int _logTries, _failedTries;
        double _answerless, _load, _busyFor, _stuckFor;
        DateTime _next = DateTime.MinValue, _tickAt = DateTime.UtcNow, _checkedAt = DateTime.UtcNow, _readAt = DateTime.MinValue, _askedAt = DateTime.MinValue, _hotSince = DateTime.MaxValue, _drainSince = DateTime.MaxValue;
        DispatcherTimer _timer;

        static string FilePath { get { return Path.Combine(Log.Dir, "gpu-power-override.json"); } }
        static string BackupPath { get { return FilePath + ".bak"; } }

        GpuPowerService() { Run(() => Check(false, false)); }

        // Before anything that may wait for the user or the driver (App.xaml.cs).
        public static void StartEarly() { var _ = Shared; }

        // On the UI thread, once.
        public void Attach(Engine e)
        {
            _e = e;
            GpuDriverWatch.Restarted += () => { _byTest = GpuDriverWatch.ByTest; _restarted = true; SafeTick(); };
            e.Resumed += () => { _askPowered = true; _next = DateTime.MinValue; };
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(TickSeconds) };
            _timer.Tick += (s, a) => { GpuDriverWatch.Tick(); SafeTick(); };
            _timer.Start();
        }

        void SafeTick()
        {
            try { Tick(); }
            catch (Exception ex) { Log.Error("GPU power limit: " + ex); }
        }

        // The state file, or its copy when the file is missing or damaged. Null: one of them cannot be opened now, which is asked
        // again; the copy may be older, so it does not stand in for a file that is only locked. broken: the file makes no sense; when
        // the copy has no records either, nothing in the registry counts as ours.
        static GpuPowerFile Load(out bool broken)
        {
            broken = false;
            foreach (var path in new[] { FilePath, BackupPath })
            {
                string text;
                try
                {
                    // A sharing violation is usually gone after a moment (as in ConfigService.Load).
                    for (int i = 0; ; i++)
                    {
                        try { text = File.Exists(path) ? File.ReadAllText(path) : null; break; }
                        catch (IOException) when (i < 5) { Thread.Sleep(200 * (i + 1)); }
                    }
                }
                catch (Exception ex) { Log.Warn("GPU power limit: " + Path.GetFileName(path) + " could not be read: " + ex.Message); return null; }
                if (text == null) continue;
                try
                {
                    var f = JsonSerializer.Deserialize<GpuPowerFile>(text);
                    if (f != null && f.Clean())
                    {
                        if (path == BackupPath) Log.Warn("GPU power limit: the state comes from the copy " + Path.GetFileName(path));
                        return f;
                    }
                    Log.Warn("GPU power limit: " + Path.GetFileName(path) + " makes no sense");
                }
                catch (Exception ex) { Log.Warn("GPU power limit: " + Path.GetFileName(path) + " is broken: " + ex.Message); }
                broken = true;
                // One copy for each version of the file, not one for each start.
                try { File.Copy(path, path + ".broken-" + File.GetLastWriteTime(path).ToString("yyyyMMdd-HHmmss"), true); }
                catch (Exception ex) { Log.Warn("GPU power limit: the unreadable state file could not be kept: " + ex.Message); }
            }
            return new GpuPowerFile();
        }

        // Whether the driver's key may hold records nobody can recognise any more. No only when Windows names the key and it has none;
        // in Eco the GPU is not listed. Asks the registry alone, not the driver.
        static bool MayBeLeft()
        {
            try
            {
                var keys = NvidiaBios.Present().Select(NvidiaBios.KeyOf).ToList();
                return keys.Count == 0 || keys.Any(k => k == null || NvidiaBios.Overrides(k).Count > 0);
            }
            catch (Exception ex) { Log.Warn("GPU power limit: the driver's registry key could not be read: " + ex.Message); return true; }
        }

        // Before anything uses the state; false while a file is there that cannot be opened. It is then not written either.
        bool Loaded()
        {
            lock (_out)
            {
                if (_loaded) return true;
                bool broken;
                var f = Load(out broken);
                if (f == null) return false;
                _load = f.TrialSeconds;
                _f = f;
                if (broken && f.Records.Count == 0 && MayBeLeft()) { _lost = true; Log.Warn("GPU power limit: " + Lost); Say(Lost, false); }
                _loaded = true;
                return true;
            }
        }

        // ---------- what the card shows (UI thread, no driver calls) ----------

        static bool Laptop { get { return GpuAdapters.Now.Nvidia == Support.Yes && !PcInfo.Desktop; } }
        static bool On(GpuPowerFile f) { return f.State != GpuPowerState.Off; }

        public GpuPowerState State
        {
            get
            {
                var f = _f;
                return On(f) ? f.State : !_loaded && Laptop ? GpuPowerState.Unknown : !Laptop || _unsupported != null ? GpuPowerState.Unsupported : _looked || f.Factory != null ? GpuPowerState.Off : GpuPowerState.Unknown;
            }
        }

        // Why this laptop is not supported, or why the last look at the BIOS did not work. "" = no problem.
        public string Reason { get { return !Laptop ? Loc.T("only laptops with an NVIDIA GPU have this limit") : Loc.T(_unsupported ?? _problem); } }

        // The factory values; null before the first look.
        public GpuPowerTable Factory { get { return _f.Factory; } }
        // The raise that waits, is on trial or is kept, 0 when off.
        public int RaiseW { get { return On(_f) ? _f.RaiseW : 0; } }
        // The last raise the user kept, for GpuPowerRules.MostNow and RaiseAllowed.
        public int KeptW { get { return _f.KeptW; } }
        public double TrialMinutes { get { return _f.State == GpuPowerState.Trial ? _load / 60 : 0; } }
        // The factory maximum in watts while the driver may report a raised one, else 0. For the row 'GPU extra power'.
        public int FactoryMaxW { get { var f = _f; return f.Factory != null && (On(f) || TuningGuard.GpuPowerActive) ? (int)(f.Factory.MaxMw / 1000) : 0; } }
        // Whether FactoryMaxW says anything yet.
        public bool Known { get { return _loaded; } }
        public bool Busy { get { return _busy; } }
        // Something of ours is, or may be, in the registry.
        public bool Active { get { return On(_f) || _f.Deleting; } }
        public bool RestartNeeded { get { return _f.State == GpuPowerState.Staged && !_waiting || _f.State == GpuPowerState.Off && TuningGuard.GpuPowerActive; } }

        // Why the undervolt curve and raised clock offsets have to wait, or null.
        public string HoldsTuning { get { var s = _f.State; return !_loaded || s == GpuPowerState.Staged || s == GpuPowerState.Trial ? Loc.T("Not sent: the raised GPU power limit is still waiting or on trial. Test one thing at a time.") : null; } }

        public string Status
        {
            get
            {
                var f = _f;
                if (!_loaded) return _busy ? "" : Loc.T(NotRead);
                string t, waits = _eco ? Loc.T("The GPU is off (Eco). The raise is checked when it is on.") : !_waiting ? null : Loc.T(_waitsFor ?? "Waiting for the NVIDIA driver, to check the raise.");
                switch (f.State)
                {
                    case GpuPowerState.Staged:
                        t = _waiting ? waits
                            : _shutDownOnly ? Loc.T("Windows was shut down but not restarted, so the driver was not loaded again. Choose Restart, not Shut down.")
                            : Loc.F("Restart Windows to use the raise of {0} W. Choose Restart, not Shut down.", f.RaiseW);
                        break;
                    case GpuPowerState.Trial:
                        t = Loc.F("On trial: {0} W more, {1} of {2} minutes under load. A restart without 'Keep' ends it.", f.RaiseW, Math.Min(TrialNeedsMinutes, (int)(_load / 60)), TrialNeedsMinutes);
                        break;
                    case GpuPowerState.Kept:
                        t = waits != null ? waits
                            : _fellBack ? Loc.T("Kept, but the driver uses the factory limit now. Sleep, switching the GPU off or a driver update can do that; it is raised again after a restart of Windows.")
                            : Loc.F("Kept: {0} W more, at most {1} W.", f.RaiseW, f.Factory.MaxMw / 1000 + f.RaiseW);
                        break;
                    default:
                        t = _lost ? Loc.T(Lost) : f.Why.Length == 0 ? "" : Loc.T(f.Why) + (f.Error.Length > 0 ? " (" + Loc.T(f.Error) + ")" : "");
                        if (TuningGuard.GpuPowerActive) t = (t + " " + Loc.T("The driver keeps the raise until Windows restarts. Choose Restart, not Shut down.")).Trim();
                        break;
                }
                if (f.Deleting) t = (t + " " + Loc.T("The values in the registry could not be deleted yet; RogControl tries again every minute.")).Trim();
                return t;
            }
        }

        // Null = a raise may be chosen now (which one: GpuPowerRules.RaiseAllowed). Else the first reason why not. Dry run is not
        // a reason: Stage then says what it would do.
        public string BlockedBy()
        {
            var s = _e.Settings;
            var state = State;
            if (state == GpuPowerState.Unsupported) return Loc.T("Not supported:") + " " + Reason + ".";
            if (!s.GpuPowerAck) return Loc.T("Tick the box about the risk first.");
            if (!_loaded) return Loc.T(NotRead);
            if (_f.Deleting) return Loc.T("The values of the last raise are not deleted yet.");
            if (state == GpuPowerState.Staged) return Loc.T("A raise is already waiting for a restart of Windows.");
            if (state == GpuPowerState.Trial) return Loc.T("Keep the raise on trial first, or go back to factory.");
            if (state == GpuPowerState.Unknown) return _problem.Length > 0 ? Loc.T("The graphics BIOS could not be used:") + " " + Loc.T(_problem) + "." : Loc.T("The graphics BIOS has to be read first.");
            if (_busy) return Loc.T("Already working, try again in a moment.");
            if (state == GpuPowerState.Off && TuningGuard.GpuPowerActive) return Loc.T("Restart Windows first: the driver still has the last raise.");
            if (_waiting) return Loc.T(_waitsFor ?? "Waiting for the NVIDIA driver, to check the raise.");
            string guard = Guard();
            if (guard != null) return guard;
            if (!TuningGuard.DelayPassed(s.UvStartDelayMinutes)) return Loc.T("Wait for the start delay (Tuning, Safety).");
            if (_e.Battery.Present && !_e.Battery.OnAc) return Loc.T("Plug in the charger first.");
            if (_e.ChargerNow.IsLow) return Loc.T("The charger is too weak for a raised limit.");
            if (GpuOff()) return Loc.T("The GPU is off (Eco).");
            if (InUltimate()) return Loc.T("Switch from Ultimate to Standard first: the NVIDIA GPU must not drive the screen, or a failed start leaves it black.");
            bool nvidia, other;
            GpuAdapters.Screens(out nvidia, out other);
            if (nvidia || !other) return Loc.T("The screens must run on the other graphics processor. Unplug monitors that are connected to the NVIDIA GPU.");
            if (s.GpuCurveEnabled || TuningGuard.GpuCurveActive) return Loc.T("Switch the GPU undervolt curve off first: test one thing at a time.");
            if (PowerLimitStore.OffsetRaised || ExtraRules.GpuClockRaised(TuningGuard.LimitsText)) return Loc.T("Set the raised NVIDIA clock offsets back to 0 first: test one thing at a time.");
            if (CoreTuner.Active || GpuTest.Active) return Loc.T("A test is running. Stop it first.");
            return null;
        }

        // What a raise needs at every step, not only at the first one. Without the autostart nobody would delete the records after
        // the restart, and a raise that crashes the PC would be used again at every start.
        string Guard()
        {
            var s = _e.Settings;
            if (!s.UvCrashGuard) return Loc.T("Turn the crash guard on in Tuning, Safety first.");
            if (TuningGuard.SuspectedCrash) return Loc.T("The PC went down while tuning values were active. Answer in Tuning, Safety first.");
            if (!s.StartWithWindows) return Loc.T("Switch on 'Start with Windows' in Settings, App first: after the restart RogControl has to check the raise.");
            return null;
        }

        // Null = 'Keep' may be pressed.
        public string KeepBlockedBy()
        {
            if (_f.State != GpuPowerState.Trial) return Loc.T("No raise is on trial.");
            if (!_e.Settings.GpuPowerAck) return Loc.T("Tick the box about the risk first.");
            if (_load < TrialNeedsMinutes * 60) return Loc.F("Use the GPU for {0} minutes at 80 % load or more on the charger first.", TrialNeedsMinutes);
            string guard = Guard();
            if (guard != null) return guard;
            if (_e.Settings.DryRun) return Loc.T("Dry run is on, so the raise cannot be kept.");
            if (_f.Deleting) return Loc.T("The values of the last raise are not deleted yet.");
            if (_busy) return Loc.T("Already working, try again in a moment.");
            if (GpuOff()) return Loc.T("The GPU is off (Eco).");
            return null;
        }

        bool AsusFirmware { get { return _e.Acpi.IsOpen && !SystemCheck.NoAsus; } }
        // Without the Engine nothing is known yet; the first check with it asks again.
        bool GpuOff() { return _e != null && (_e.Power.DgpuOff || (AsusFirmware && _e.Acpi.DeviceGet(AsusAcpi.DEV_GPU_ECO) == 1)); }
        bool InUltimate() { return _e != null && AsusFirmware && _e.Acpi.DeviceGet(AsusAcpi.DEV_GPU_MUX) == 0; }

        // ---------- what the card asks for (UI thread) ----------

        // Reads the graphics BIOS; State, Reason and Factory then say what was found. Wakes the GPU. Changes nothing.
        public async Task Look()
        {
            if (_busy || !_loaded || On(_f) || !Laptop || !_e.Settings.GpuPowerAck) return;
            if (GpuOff()) { _problem = "the GPU is off (Eco)"; return; }
            await Start(LookNow);
        }

        // Null = staged (in dry run: a sentence with what would have been done). Else why not. The user has confirmed the watts.
        public async Task<string> Stage(int raiseW)
        {
            string no = BlockedBy();
            if (no != null) return no;
            if (raiseW == RaiseW || !GpuPowerRules.RaiseAllowed(raiseW, _f.KeptW)) return Loc.F("Choose at most {0} W for now, in steps of {1} W.", GpuPowerRules.MostNow(_f.KeptW), GpuPowerRules.Step);
            string answer = "?";
            bool dry = _e.Settings.DryRun;
            int asked = Volatile.Read(ref _takenBack);
            await Start(() => answer = StageNow(raiseW, dry, asked));
            if (answer != null) Log.Info("GPU power limit, raise of " + raiseW + " W: " + answer);
            return answer;
        }

        // Null = kept, else why not.
        public async Task<string> Keep()
        {
            string answer = KeepBlockedBy();
            if (answer != null) return answer;
            answer = "?";
            int asked = Volatile.Read(ref _takenBack);
            await Start(() => answer = KeepNow(asked));
            return answer;
        }

        // Back to factory, always allowed. Deletes the records and nothing else; a raise the driver has goes with the next restart.
        // why: an English text for the status line, null = the user asked. True when nothing of ours is left in the registry. May
        // wait a few seconds for a reading that is under way, so not on the UI thread. Called also when nothing seems to be there:
        // a raise that is just being prepared must not be written after this.
        public bool TakeBackNow(string why)
        {
            Interlocked.Increment(ref _takenBack);
            // A call into a driver that hangs may never come back. The registry does not need the driver, so it is not waited for.
            bool mine = Monitor.TryEnter(_work, 15000);
            try
            {
                if (!mine) _hung = true;
                if (!Loaded()) return false;
                lock (_out)
                {
                    if (Active) Remove(why ?? Factory0, false);
                    return !_f.Deleting;
                }
            }
            finally { if (mine) Monitor.Exit(_work); }
        }

        // The uninstaller (App.xaml.cs, UninstallArgument): without an Engine and a window. True when nothing of ours is left.
        public const string UninstallArgument = "--remove-gpu-power";
        public static bool RemoveForUninstall()
        {
            try
            {
                bool broken;
                var f = Load(out broken);
                // Records may be there that nobody can recognise any more.
                if (f == null || broken && f.Records.Count == 0 && MayBeLeft()) return false;
                if (f.Records.Count == 0) return true;
                bool found;
                string error = DeleteOurs(f, out found);
                Log.Info("GPU power limit, uninstall: " + (error ?? (found ? "records deleted" : "no records there")));
                f.State = GpuPowerState.Off;
                f.Deleting = error != null;
                f.Why = Factory0;
                Write(f);
                return error == null;
            }
            catch (Exception ex) { Log.Warn("GPU power limit, uninstall: " + ex.Message); return false; }
        }

        // ---------- every few seconds (UI thread) ----------

        void Tick()
        {
            Tell();
            var now = DateTime.UtcNow;
            // Sleep does not count.
            double passed = Math.Max(0, Math.Min((now - _tickAt).TotalSeconds, 3 * TickSeconds));
            _tickAt = now;
            var s = _e.Settings;
            var f = _f;
            // The Engine's values stand still while the driver does not answer it, so times are counted from reading to reading.
            var read = _e.GpuReadUtc;
            double newer = _readAt == DateTime.MinValue ? 0 : Math.Max(0, Math.Min((read - _readAt).TotalSeconds, Math.Max(15, 2 * s.PollSeconds)));
            _readAt = read;
            _stuckFor = _e.GpuAskedUtc != DateTime.MinValue && _e.GpuAskedUtc == _askedAt ? _stuckFor + passed : 0;
            _askedAt = _e.GpuAskedUtc;
            bool active = f.State == GpuPowerState.Trial || TuningGuard.GpuPowerActive;
            bool loaded = _e.GpuOk && _e.GpuUtil >= LoadPercent, onAc = !_e.Battery.Present || _e.Battery.OnAc;
            if (f.State == GpuPowerState.Trial && loaded && onAc && !_e.Power.DgpuOff) _load += newer;

            string stop = null;
            bool failed = true;
            if (On(f))
            {
                if (_restarted) stop = _byTest ? TestFailed : DriverStopped;
                else if (!s.GpuPowerAck) { stop = BoxCleared; failed = false; }
                else if (!s.UvCrashGuard) { stop = GuardOff; failed = false; }
                else if (!s.StartWithWindows && f.State != GpuPowerState.Trial) { stop = AutostartOff; failed = false; }
                else if (active)
                {
                    // A missing reading in between does not start the time again.
                    if (_e.GpuTemp >= HotC) { if (_hotSince == DateTime.MaxValue) _hotSince = read; }
                    else if (!double.IsNaN(_e.GpuTemp)) _hotSince = DateTime.MaxValue;
                    if (loaded && _e.Battery.OnAc && _e.ChargerNow.Discharging) { if (_drainSince == DateTime.MaxValue) _drainSince = read; }
                    else _drainSince = DateTime.MaxValue;
                    if (_e.GpuTemp >= HotC && read - _hotSince >= HotFor) stop = TooHot;
                    else if (_drainSince != DateTime.MaxValue && read - _drainSince >= DrainFor) stop = Drains;
                }
                // The Engine's own reading hangs, so nobody watches the temperature either.
                if (stop == null && (active || _waiting) && _stuckFor >= HangsAfter) stop = NoAnswerNow;
            }
            else { _restarted = false; _hotSince = _drainSince = DateTime.MaxValue; }
            if (_busy)
            {
                _busyFor += passed;
                if (!_hung && On(f) && _busyFor >= HangsAfter)
                {
                    // The driver hangs in a call: the records go without waiting for it. The late answer is not used (Stale).
                    _hung = true;
                    _next = now + Every;
                    Aside(() => Remove(NoAnswerNow, true));
                }
                else if (_hung && f.Deleting && now >= _next) { _next = now + Every; Aside(Delete); }
                return;
            }
            if (stop != null)
            {
                bool told = _restarted && TuningGuard.GpuPowerActive;
                _restarted = false;
                _hotSince = _drainSince = DateTime.MaxValue;
                Run(() => { if (On(_f)) Remove(stop, failed, "", told); });
                return;
            }
            if (now < _next || !On(f) && !f.Deleting && !TuningGuard.GpuPowerActive && !_first && _left == null && _loaded) return;
            _next = now + (_waiting || !_loaded ? Soon : Every);
            // A reading of long ago says nothing about the driver now.
            bool ack = s.GpuPowerAck, answers = _e.GpuOk && now - read < TimeSpan.FromSeconds(Math.Max(60, 3 * s.PollSeconds));
            Run(() => Check(ack, answers));
        }

        // Beside a call that hangs.
        static void Aside(Action work) { Task.Run(() => { try { work(); } catch (Exception ex) { Log.Error("GPU power limit: " + ex); } }); }

        void Tell()
        {
            string t = _notice;
            if (t == null) return;
            _notice = null;
            TrayService.Notify(Loc.T("GPU power limit"), _noticeInfo ? Loc.F(t, _f.RaiseW) : Loc.T(t) + (TuningGuard.GpuPowerActive ? " " + Loc.T("The driver keeps the raise until Windows restarts. Choose Restart, not Shut down.") : ""), _noticeInfo);
        }

        void Say(string text, bool info) { _noticeInfo = info; _notice = text; }

        void Run(Action work) { var _ = Start(work); }

        async Task Start(Action work)
        {
            _busyFor = 0;
            _hung = false;
            _busy = true;
            try { await Task.Run(() => { lock (_work) work(); }); }
            catch (Exception ex) { Log.Error("GPU power limit: " + ex); _problem = ex.Message; }
            finally { _busy = _hung = false; }
        }

        // ---------- on a pool thread, under _work ----------

        // Taken back meanwhile, while a call into the driver was hanging.
        bool Stale(GpuPowerFile f) { return !ReferenceEquals(f, _f); }

        static string Words(int watts) { return ExtraRules.GpuPowerName + " +" + watts + " W"; }

        static void Boot(GpuPowerFile f) { f.NotedUtc = DateTime.UtcNow; f.BootUtc = TuningGuard.BootUtc; }

        // The copy is for a file that is lost or damaged later; without it the values in the registry could not be recognised.
        static void Write(GpuPowerFile f)
        {
            string text = JsonSerializer.Serialize(f, new JsonSerializerOptions { WriteIndented = true });
            ConfigService.WriteAtomic(FilePath, text);
            try { ConfigService.WriteAtomic(BackupPath, text); }
            catch (Exception ex) { Log.Warn("GPU power limit: the copy of the state could not be saved: " + ex.Message); }
        }

        // Memory follows the file. When saving fails nothing is changed.
        bool Save(GpuPowerFile f)
        {
            try { Write(f); }
            catch (Exception ex) { Log.Error("GPU power limit: the state could not be saved: " + ex.Message); return false; }
            _lost = false;
            _f = f;
            return true;
        }

        static bool SameKey(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        static uint? MaxNow() { return NvidiaPower.MaxMw(); }

        static uint Raised(GpuPowerFile f) { return f.Factory.MaxMw + (uint)f.RaiseW * 1000; }

        void LookNow()
        {
            _problem = "";
            _unsupported = null;
            var r = NvidiaBios.Read();
            if (r.Error != null) { if (r.Never) _unsupported = r.Error; else _problem = r.Error; Log.Info("GPU power limit: " + r.Error); return; }
            string why;
            var t = GpuPowerRules.Find(r.Image, out why);
            // The raise of this session is still in the image; the factory values are known then.
            if (t == null && TuningGuard.GpuPowerActive && _f.Factory != null) { _looked = true; return; }
            if (t == null) { _unsupported = why; Log.Info("GPU power limit not supported: " + why); return; }
            if (Foreign(r.Key, _f)) { _problem = ForeignText; return; }
            var f = _f.Copy();
            if (f.Version != r.Version || f.Oem != r.Oem || f.Instance != r.Instance || f.Factory != null && !GpuPowerRules.Same(f.Factory, t)) f.KeptW = 0;
            f.Factory = t; f.Version = r.Version; f.Oem = r.Oem; f.Instance = r.Instance; f.Key = r.Key;
            lock (_out) if (!On(_f) && !_f.Deleting) _f = f;
            _looked = true;
            Log.Info("GPU power limit: BIOS " + r.Version.ToString("X8") + "." + r.Oem.ToString("X2") + ", default " + t.DefaultMw + ", base " + t.BaseMw + ", maximum " + t.MaxMw + " mW");
        }

        const string ForeignText = "the driver's registry key has BIOS overrides (vbios or romOverride values) that RogControl does not know. Another program put them there, then remove them with it; or they are RogControl's own from before (romOverride00 to romOverride02) and its state file was lost, then delete these three by hand";

        // Records that look like ours count as foreign too when the state file does not know them.
        static bool Foreign(string key, GpuPowerFile f)
        {
            var values = NvidiaBios.Overrides(key);
            if (!GpuPowerRules.AnyForeign(values, f.Bytes(false)) || f.Old.Count > 0 && !GpuPowerRules.AnyForeign(values, f.Bytes(true))) return false;
            Log.Warn("GPU power limit: BIOS overrides RogControl does not know (its own ones too, if gpu-power-override.json was lost) are in HKLM\\" + key + ": " + string.Join(", ", values.Select(v => v.Key)) + "; not touched");
            return true;
        }

        string StageNow(int raiseW, bool dry, int asked)
        {
            var old = _f;
            bool kept = old.State == GpuPowerState.Kept;
            if (old.State != GpuPowerState.Off && !kept || old.Deleting) return Loc.T("Already working, try again in a moment.");
            if (!StartupService.Exists()) return Loc.T(NoTask);
            var r = NvidiaBios.Read();
            if (Stale(old)) return Status;
            if (r.Error != null) return Loc.T("The graphics BIOS could not be read:") + " " + Loc.T(r.Error) + ".";
            string why;
            int runs = 0;
            var factory = GpuPowerRules.Find(r.Image, out why);
            if (factory == null && kept) { runs = old.RaiseW; factory = GpuPowerRules.FindRaised(r.Image, runs, out why); }
            if (factory == null) return Loc.T("Not supported:") + " " + Loc.T(why) + ".";
            if (kept && (r.Version != old.Version || r.Oem != old.Oem || r.Instance != old.Instance || !SameKey(r.Key, old.Key) || !GpuPowerRules.Carries(r.Image, old.Factory, runs))) { Remove(OtherBios, true); return Loc.T(OtherBios); }
            // Our own from an earlier raise, brought back by Windows' System Restore. Deleting them is allowed in dry run too.
            if (!kept && old.Records.Count > 0)
            {
                bool any;
                string left = DeleteOurs(old, out any);
                if (any) Log.Info("GPU power limit: records of an earlier raise were back in the registry: " + (left ?? "deleted"));
            }
            // What the user chose from was read from another BIOS, and what was kept there says nothing about this one.
            if (!kept && old.Factory != null && (r.Version != old.Version || r.Oem != old.Oem || r.Instance != old.Instance || !GpuPowerRules.Same(factory, old.Factory)))
            {
                var now = old.Copy();
                now.KeptW = 0;
                now.Factory = factory; now.Version = r.Version; now.Oem = r.Oem; now.Instance = r.Instance; now.Key = r.Key;
                lock (_out) if (!Stale(old)) _f = now;
                return Loc.T(OtherNow);
            }
            // Proves that these three values are the limits this driver works with.
            uint? max = MaxNow();
            if (Stale(old)) return Status;
            if (max != factory.MaxMw + (uint)runs * 1000) return Loc.T(max == null ? "The NVIDIA driver does not report its power limits." : "The NVIDIA driver reports another maximum than the graphics BIOS, so nothing was changed.");
            var records = GpuPowerRules.Records(factory, r.Version, r.Oem, raiseW);
            if (records == null) return Loc.T("Refused: the values are out of range.");
            var values = NvidiaBios.Overrides(r.Key);
            if (kept ? !GpuPowerRules.AllThere(values, old.Bytes(false)) : values.Count > 0)
            {
                if (kept) { Remove(Changed, false); return Loc.T(Changed); }
                return Foreign(r.Key, new GpuPowerFile()) ? Loc.T("Refused:") + " " + Loc.T(ForeignText) + "." : Loc.T("Already working, try again in a moment.");
            }
            string words = "raise of " + raiseW + " W in HKLM\\" + r.Key + ": " + string.Join(", ", records.Select((b, i) => GpuPowerRules.Name(i) + " = " + Convert.ToHexString(b)));
            string instead = Loc.F("Dry run: nothing was written. The maximum would be {0} W after a restart instead of {1} W.", factory.MaxMw / 1000 + raiseW, factory.MaxMw / 1000);
            if (dry) { Log.Info("[DRYRUN] Would write the GPU power limit " + words); return instead; }

            // Without the crash guard's marker a crash after the restart would not be noticed.
            if (!TuningGuard.MarkerWorks()) return Loc.T(MarkerFails);
            var f = new GpuPowerFile
            {
                State = GpuPowerState.Staged, Factory = factory, Version = r.Version, Oem = r.Oem, Instance = r.Instance, Key = r.Key, RaiseW = raiseW, KeptW = old.KeptW,
                Records = records.Select(Convert.ToHexString).ToList(), Old = kept ? old.Records : new List<string>(), SeenUtc = DateTime.UtcNow
            };
            Boot(f);
            lock (_out)
            {
                if (Stale(old) || asked != Volatile.Read(ref _takenBack)) return Loc.T(Factory0);
                // Switched on meanwhile.
                if (_e.Settings.DryRun) return instead;
                if (!Save(f)) return Loc.T("The state could not be saved, so nothing was changed.");
                bool found;
                string error = kept ? NvidiaBios.Delete(r.Key, f.Bytes(true), out found) : null;
                error = error ?? NvidiaBios.Write(r.Key, records);
                if (error != null) { Remove(NotWritten, false, error); return Status; }
                _left = null;
                NewRound();
            }
            Log.Info("GPU power limit staged, " + words);
            return null;
        }

        void NewRound()
        {
            _load = 0;
            _waiting = _fellBack = _eco = _shutDownOnly = _askPowered = _crashAsked = false;
            _answerless = _logTries = _failedTries = 0;
            _problem = "";
            _waitsFor = null;
        }

        string KeepNow(int asked)
        {
            var old = _f;
            if (old.State != GpuPowerState.Trial || old.Deleting) return Loc.T("No raise is on trial.");
            // The watch takes the raise back at the next tick.
            if (GpuDriverWatch.Found()) return Loc.T(DriverStopped);
            if (!StartupService.Exists()) return Loc.T(NoTask);
            string wrong = Verify(old);
            if (Stale(old)) return Status;
            if (wrong == Later) return Loc.T("The NVIDIA driver does not answer right now, try again in a moment.");
            if (wrong != null) { Remove(wrong == NotTaken ? FellBack : wrong, wrong != NotTaken); return Status; }
            var f = old.Copy();
            f.State = GpuPowerState.Kept;
            f.KeptW = f.RaiseW;
            f.TrialSeconds = 0;
            f.SeenUtc = DateTime.UtcNow;
            Boot(f);
            lock (_out)
            {
                if (Stale(old) || asked != Volatile.Read(ref _takenBack)) return Status;
                if (_e.Settings.DryRun) return Loc.T("Dry run is on, so the raise cannot be kept.");
                if (NvidiaBios.Overrides(old.Key).Count > 0) { Remove(Changed, false); return Status; }
                if (!TuningGuard.GpuPower(Words(old.RaiseW))) return Loc.T(MarkerFails);
                if (!Save(f)) return Loc.T("The state could not be saved, so nothing was changed.");
                string error = NvidiaBios.Write(f.Key, f.Bytes(false));
                if (error != null) { Remove(NotWritten, false, error); return Status; }
                NewRound();
            }
            Log.Info("GPU power limit: the raise of " + f.RaiseW + " W is kept");
            return null;
        }

        // The one way out. The note first, then the registry; when the note cannot be saved the records go anyway. The driver is not
        // asked for anything here: it may be what hangs.
        // failed: the raise itself may be to blame, so the next one starts at the first step again. told: GpuDriverWatch says it.
        void Remove(string why, bool failed, string error = "", bool told = false)
        {
            lock (_out)
            {
                var was = _f;
                var f = was.Copy();
                f.State = GpuPowerState.Off;
                f.Why = why;
                f.Error = error ?? "";
                f.Deleting = true;
                f.TrialSeconds = 0;
                if (failed) f.KeptW = 0;
                if (!Save(f)) _f = f;
                Delete();
                NewRound();
                // The driver may have been loaded again a moment ago, before Check saw it. The next Check asks.
                if (was.State == GpuPowerState.Staged && !TuningGuard.GpuPowerActive) { _left = was; _next = DateTime.MinValue; }
                Log.Warn("GPU power limit: " + why + (f.Error.Length > 0 ? " (" + f.Error + ")" : "") + (TuningGuard.GpuPowerActive ? " The driver keeps it until Windows restarts." : ""));
                if (!told && why != Factory0 && why != BoxCleared) Say(why, false);
            }
        }

        // Deletes our records and notes when that is done. Off and Trial.
        void Delete()
        {
            lock (_out)
            {
                var f = _f.Copy();
                bool found;
                string error = DeleteOurs(f, out found);
                // Left over from the last session: the driver has read them at this start.
                if (found && f.Factory != null && TuningGuard.OtherBoot(f.BootUtc, f.NotedUtc)) TuningGuard.GpuPower(Words(f.RaiseW));
                if (error != null) { Log.Warn("GPU power limit: the records could not be deleted: " + error); return; }
                f.Deleting = false;
                f.Old = new List<string>();
                if (!Save(f)) _f = f;
            }
        }

        // The key may have changed with the driver: both are looked at.
        static string DeleteOurs(GpuPowerFile f, out bool found)
        {
            found = false;
            string error = null, now = null;
            try { now = NvidiaBios.KeyOf(f.Instance); }
            catch (Exception ex) { Log.Debug("GPU power limit: " + ex.Message); }
            foreach (var key in new[] { f.Key, now }.Where(k => !string.IsNullOrEmpty(k)).Distinct(StringComparer.OrdinalIgnoreCase))
                foreach (bool old in new[] { false, true })
                {
                    bool any;
                    error = NvidiaBios.Delete(key, f.Bytes(old), out any) ?? error;
                    found |= any;
                }
            return error;
        }

        // The first one runs before the Engine is there, with both false: then nothing asks the driver.
        void Check(bool ack, bool answers)
        {
            if (!Loaded()) return;
            var now = DateTime.UtcNow;
            double passed = Math.Min(30, (now - _checkedAt).TotalSeconds);
            _checkedAt = now;
            bool other = On(_f) && TuningGuard.OtherBoot(_f.BootUtc, _f.NotedUtc);
            // The first look also finds records that Windows' System Restore brought back.
            if ((_f.Deleting || _first && !On(_f) && _f.Records.Count > 0) && (!other || _f.State == GpuPowerState.Trial)) Delete();
            _first = false;
            var f = _f;
            // Asked last, so a GPU that is off is not touched.
            _eco = GpuOff();
            answers &= !_eco;
            switch (f.State)
            {
                case GpuPowerState.Off: if (answers) AskAfterwards(); IsGone(f, ack && answers); break;
                case GpuPowerState.Trial:
                    if (other)
                    {
                        bool? crash = TuningGuard.CrashSince(f.SeenUtc);
                        if (crash == null && ++_logTries < 3) { _next = DateTime.UtcNow + Soon; return; }
                        Remove(crash == null ? LogUnread : crash == true ? Crashed : TrialOver, crash == true);
                    }
                    else Same(f, answers);
                    break;
                case GpuPowerState.Staged:
                    if (other) NewStart(f, answers, passed); else Waits(f, answers);
                    break;
                case GpuPowerState.Kept:
                    if (other) NewStart(f, answers, passed); else Same(f, answers);
                    break;
            }
        }

        void AskAfterwards()
        {
            var was = _left;
            _left = null;
            if (was != null && !TuningGuard.GpuPowerActive && MaxNow() == Raised(was)) TuningGuard.GpuPower(Words(was.RaiseW));
        }

        // Staged, and Windows has not restarted yet.
        void Waits(GpuPowerFile f, bool answers)
        {
            if (InUltimate()) { Remove(Ultimate, false); return; }
            if (!GpuPowerRules.AllThere(NvidiaBios.Overrides(f.Key), f.Bytes(false))) { Remove(Changed, false); return; }
            // A driver update or a restart of the device loads the driver again as well.
            uint? max = answers ? MaxNow() : null;
            if (Stale(f)) return;
            if (max == Raised(f)) { if (TuningGuard.GpuPower(Words(f.RaiseW))) Finish(f); else Remove(NoMarker, false); return; }
            if (_askPowered) { _askPowered = false; _shutDownOnly = TuningGuard.PoweredOffSince(f.NotedUtc); }
        }

        // Staged or kept, and the first look since Windows started: was the start fine, and did the driver take the raise?
        void NewStart(GpuPowerFile f, bool answers, double passed)
        {
            // Before anything else, so a crash from here on is put down to it.
            if (!TuningGuard.GpuPower(Words(f.RaiseW))) { Remove(NoMarker, false); return; }
            _waiting = true;
            _next = DateTime.UtcNow + Soon;
            if (!_crashAsked)
            {
                bool? crash = TuningGuard.CrashSince(f.SeenUtc);
                if (crash == null && ++_logTries < 3) return;
                if (crash != false) { Remove(crash == null ? LogUnread : Crashed, true); return; }
                _crashAsked = true;
            }
            if (!GpuPowerRules.AllThere(NvidiaBios.Overrides(f.Key), f.Bytes(false)) || !SameKey(NvidiaBios.KeyOf(f.Instance), f.Key)) { Remove(Changed, false); return; }
            if (f.State == GpuPowerState.Staged)
            {
                bool nvidia, others;
                GpuAdapters.Screens(out nvidia, out others);
                if (nvidia && !others) { Remove(OnlyScreen, false); return; }
            }
            if (_eco) return;
            int code = NvidiaBios.Problem(f.Instance);
            // Nothing is wrong with the raise then, however long it takes.
            _waitsFor = NvidiaBios.SwitchedOff(code) ? GpuIsOff : NvidiaBios.Present().Count > 1 ? TwoGpus : null;
            if (_waitsFor != null) { _failedTries = 0; return; }
            if (!NvidiaBios.DriverFailed(code)) _failedTries = 0;
            else if (++_failedTries >= 3) { Remove(NoStart, true, "Code " + code); return; }
            _answerless += passed;
            if (answers && code == 0) Finish(f);
            if (!Stale(f) && _waiting && _answerless >= AnswerWithin.TotalSeconds) Remove(NoAnswer, true);
        }

        void Finish(GpuPowerFile f)
        {
            string wrong = Verify(f);
            if (Stale(f)) return;
            if (wrong == Later) { _waiting = true; return; }
            if (wrong == null && TuningGuard.NvidiaRestartBetween(TuningGuard.OtherBoot(f.BootUtc, f.NotedUtc) ? TuningGuard.BootUtc : f.NotedUtc, DateTime.UtcNow) == true) wrong = DriverStopped;
            // The watch finds the same restart when it came after the marker, and tells the user then.
            if (wrong != null) { Remove(wrong, wrong != NotTaken, "", wrong == DriverStopped && GpuDriverWatch.Found()); return; }
            var n = f.Copy();
            n.SeenUtc = DateTime.UtcNow;
            Boot(n);
            lock (_out)
            {
                // Taken back while the log was read.
                if (Stale(f)) return;
                if (f.State == GpuPowerState.Kept)
                {
                    if (!Save(n)) { Remove(NotSaved, false); return; }
                    _waiting = false;
                    Log.Info("GPU power limit: the kept raise of " + f.RaiseW + " W is active");
                    return;
                }
                // The dead man: from here on every end of this Windows session is an end at the factory values.
                n.State = GpuPowerState.Trial;
                n.Deleting = true;
                n.TrialSeconds = 0;
                if (!Save(n)) { Remove(NotSaved, false); return; }
                Delete();
                NewRound();
            }
            Log.Info("GPU power limit: trial of " + f.RaiseW + " W started; records deleted from the registry: " + !_f.Deleting);
            Say("The raise of {0} W is active, on trial. Tuning, NVIDIA GPU says what comes next.", true);
        }

        // Not an answer about the raise: try again.
        const string Later = "later";

        // Null = the driver runs with exactly our raise, Later, or why it has to go.
        string Verify(GpuPowerFile f)
        {
            if (GpuOff()) return Later;
            var r = NvidiaBios.Read();
            if (r.Error != null) { _problem = r.Error; Log.Info("GPU power limit not checked yet: " + r.Error); return Later; }
            _problem = "";
            if (r.Version != f.Version || r.Oem != f.Oem || r.Instance != f.Instance || !SameKey(r.Key, f.Key)) return OtherBios;
            uint? max = MaxNow();
            if (max == null) return Later;
            if (max == Raised(f) && GpuPowerRules.Carries(r.Image, f.Factory, f.RaiseW)) return null;
            if (max == f.Factory.MaxMw && GpuPowerRules.Carries(r.Image, f.Factory, 0)) { TuningGuard.GpuPower(""); return NotTaken; }
            Log.Warn("GPU power limit: the driver reports a maximum of " + max + " mW, expected " + Raised(f) + " mW");
            return Differs;
        }

        // On trial or kept, checked before in this Windows start. The driver may load again after sleep, Eco or an update.
        void Same(GpuPowerFile f, bool answers)
        {
            var values = NvidiaBios.Overrides(f.Key);
            if (f.State == GpuPowerState.Kept ? !GpuPowerRules.AllThere(values, f.Bytes(false)) : GpuPowerRules.AnyForeign(values, f.Bytes(false))) { Remove(Changed, false); return; }
            if (f.State == GpuPowerState.Trial && values.Count > 0) { Delete(); f = _f; }
            if (f.State == GpuPowerState.Trial && _load - f.TrialSeconds >= 60)
            {
                var n = f.Copy();
                n.TrialSeconds = _load;
                lock (_out)
                {
                    if (Stale(f)) return;
                    if (Save(n)) f = n;
                }
            }
            uint? max = answers ? MaxNow() : null;
            if (max == null || Stale(f)) return;
            if (max == Raised(f))
            {
                _fellBack = false;
                if (!TuningGuard.GpuPower(Words(f.RaiseW))) Remove(NoMarker, false);
                return;
            }
            if (_fellBack && max == f.Factory.MaxMw) return;
            string wrong = Verify(f);
            if (Stale(f) || wrong == Later || wrong == null) return;
            if (wrong != NotTaken) { Remove(wrong, true); return; }
            if (f.State == GpuPowerState.Trial) { Remove(FellBack, false); return; }
            _fellBack = true;
            Log.Info("GPU power limit: the driver was loaded again with the factory limit; the kept raise comes back with a restart of Windows");
        }

        // Off, but the driver had the raise in this Windows start: has it been loaded again since?
        void IsGone(GpuPowerFile f, bool mayRead)
        {
            if (!mayRead || f.Factory == null || !TuningGuard.GpuPowerActive || MaxNow() != f.Factory.MaxMw) return;
            var r = NvidiaBios.Read();
            if (r.Error != null || !GpuPowerRules.Carries(r.Image, f.Factory, 0)) return;
            TuningGuard.GpuPower("");
            Log.Info("GPU power limit: the driver is back at the factory limit");
        }
    }
}
