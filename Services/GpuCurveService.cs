using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using RogControl.Models;

namespace RogControl.Services
{
    // Keeps the undervolt curve of the NVIDIA GPU in the driver while it is switched on (Tuning, NVIDIA GPU).
    //
    //   Learn: while the GPU works (80 % load for 20 s) the stock clocks are read and the highest ones kept. At rest some GPUs
    //          report them some 200 MHz too low, and offsets worked out from that would run the GPU too fast. So nothing is sent
    //          before they were read once under load, and again after a driver update.
    //   Send:  follows dry run, the start delay and the crash guard, like the power limits. First the clock limit at the top of the
    //          curve, then the curve, then it is read back; anything unexpected puts the GPU back to stock.
    //   Watch: when the curve is gone although nobody took it back, the driver has restarted, most likely because of the curve. It is
    //          then switched off, and the card says why.
    //
    // Tick runs on the UI thread with every poll of the Engine; the driver calls run on a pool thread, one at a time.
    public sealed class GpuCurveService
    {
        const int CorrectFromMhz = 30;      // stock clocks read this much higher: the offsets are worked out again
        static readonly TimeSpan LoadedFor = TimeSpan.FromSeconds(20), LearnEvery = TimeSpan.FromMinutes(5), RetryAfter = TimeSpan.FromMinutes(5), LoadEvery = TimeSpan.FromSeconds(10);

        readonly Engine _e;
        readonly object _work = new object();
        volatile bool _busy, _again, _cleared, _lost;
        volatile StockCurve _stock;
        Dictionary<int, int> _sentOffsets;  // what is in the driver now, null = nothing
        string _sent = "", _failed = "";
        string _why = "";                   // why it was switched off, shown once the GPU is back to stock
        string _note = "";                  // stays in the status line while the curve is off
        int _revision;                      // goes up when the stock clocks were corrected
        DateTime _loadedSince = DateTime.MaxValue, _learnedAt = DateTime.MinValue, _loadAt = DateTime.MinValue, _failedAt = DateTime.MinValue, _backFailedAt = DateTime.MinValue;

        // One sentence about the curve, in the window's language.
        public string Status { get; private set; } = "";
        public bool Active { get { return _sentOffsets != null; } }
        public StockCurve Stock { get { return _stock; } }
        // The curve was taken out of the driver, so a core clock offset counts again.
        public event Action Released;

        static string StockPath { get { return Path.Combine(Log.Dir, "gpu-stock-curve.json"); } }

        public GpuCurveService(Engine e)
        {
            _e = e;
            try
            {
                var k = File.Exists(StockPath) ? JsonSerializer.Deserialize<StockCurve>(File.ReadAllText(StockPath)) : null;
                if (k != null && k.Points != null && !k.Points.Contains(null) && GpuCurveRules.Plausible(k.Points)) _stock = k;
            }
            catch (Exception ex) { Log.Warn("The GPU's stock clocks could not be read from the file: " + ex.Message); }
            NvidiaClocks.CurveCleared += Cleared;
            // Sleep can clear the curve too.
            e.Resumed += Cleared;
            GpuDriverWatch.Restarted += DriverRestarted;
        }

        static bool Wanted(AppSettings s) { return s.GpuCurveEnabled && s.GpuCurveAck && GpuCurveRules.Valid(s.GpuCurve); }
        string Key(IEnumerable<GpuCurvePoint> curve) { return string.Join(" ", curve.Select(p => p.Mv + "," + p.Mhz)) + " #" + _revision; }

        void Gone()
        {
            _sentOffsets = null;
            NvidiaClocks.CurveInUse = false;
        }

        // Lost for a known reason: sent again at the next tick, without waiting for a quiet GPU.
        void Cleared() { _cleared = true; Gone(); _again = true; }

        // UI thread. The next tick takes the curve back.
        void DriverRestarted()
        {
            var s = _e.Settings;
            if (!s.GpuCurveEnabled || !TuningGuard.GpuCurveActive) return;
            s.GpuCurveEnabled = false;
            ConfigService.Save(s);
            _note = Status = _why = Loc.T(GpuDriverWatch.ByTest ? "Switched off, because the GPU test found an error. Go one suggestion back or lower the clocks a little." : "Switched off, because Windows restarted the graphics driver while the curve was active. A too low voltage causes that. Lower the clocks a little before you switch it on again.");
        }

        static string NeedsGuard { get { return Loc.T("Turn the crash guard on in Tuning, Safety first: without it a curve that crashes the PC would be sent again at the next start."); } }

        bool GpuOff() { return _e.Power.DgpuOff || (_e.Acpi.IsOpen && _e.Acpi.DeviceGet(AsusAcpi.DEV_GPU_ECO) == 1); }

        public void Tick()
        {
            if (_busy || GpuAdapters.Now.Nvidia != Support.Yes) return;
            var s = _e.Settings;
            if (_lost)
            {
                _lost = false;
                s.GpuCurveEnabled = false;
                ConfigService.Save(s);
            }
            bool want = Wanted(s);
            if (_e.Power.DgpuOff)
            {
                // Eco has switched the GPU off, and the curve with it.
                if (Active || TuningGuard.GpuCurveActive) { Gone(); TuningGuard.GpuCurve(""); }
                NvidiaClocks.ForgetCurveLimit();
                _loadedSince = DateTime.MaxValue;
                _again = true;
                Status = want ? Loc.T("The GPU is off (Eco). The curve is sent when it is on.") : "";
                return;
            }
            var now = DateTime.UtcNow;
            // Taking back RogControl's own values, so also in dry run.
            if (!want && TuningGuard.GpuCurveActive)
            {
                if (now - _backFailedAt >= RetryAfter) Run(TakeBack);
                return;
            }
            // The box about the risk also covers reading through the private calls.
            if (s.GpuCurveAck && _e.GpuOk && _e.GpuUtil >= GpuCurveRules.LoadedPercent)
            {
                if (_loadedSince == DateTime.MaxValue) _loadedSince = now;
                if (now - _loadedSince >= LoadedFor && now - _learnedAt >= LearnEvery) { _learnedAt = now; Run(Learn); return; }
                // The voltage of the untouched GPU, for the suggested curves. The GPU test draws more power than a game, so its
                // voltage is lower and would make the curves too slow.
                if (now - _loadedSince >= LoadedFor && _stock != null && !(GpuTest.Active && !GpuTest.Beside) && !TuningGuard.GpuCurveActive && now - _loadAt >= LoadEvery) { _loadAt = now; Run(SeeLoad); return; }
            }
            else _loadedSince = DateTime.MaxValue;

            if (!want) { _failed = ""; Status = _note; return; }
            _note = "";
            string key = Key(s.GpuCurve);
            if (Active && key == _sent) return;
            if (s.DryRun) { Status = Loc.T("Dry run is on, so the curve is not sent."); return; }
            if (_failed == key && now - _failedAt < RetryAfter) return;
            if (!s.UvCrashGuard) { Status = NeedsGuard; return; }
            if (_e.GpuPower.HoldsTuning != null) { Status = _e.GpuPower.HoldsTuning; return; }
            if (_stock == null) { Status = NeedsLoad; return; }
            // A crash now would count against the processor value under test.
            if (CoreTuner.Active) { Status = NeedsTestEnd; return; }
            if (!TuningGuard.LimitsAllowed(s.UvCrashGuard, s.UvStartDelayMinutes))
            {
                Status = Loc.T(TuningGuard.LimitsSuspected ? "Not sent: the PC went down while tuning values were active. Answer in Tuning, Safety." : "The curve waits for the start delay.");
                return;
            }
            // Changing the curve under full load can make the driver restart, so the first time waits for a quiet moment.
            if (!Active && !_again && _e.GpuUtil >= 50) { Status = Loc.T("The GPU is busy. The curve is sent when its load is below 50 %; 'Send now' does it at once."); return; }
            Run(Send);
        }

        static string NeedsLoad { get { return Loc.T("Waiting for the GPU's stock clocks: play a game or run something heavy on the NVIDIA GPU for about a minute. At rest the driver can report them too low."); } }

        static string NeedsTestEnd { get { return Loc.T("The curve is sent when the processor test is over."); } }

        // The button: without the start delay and also after a crash. Returns what to show.
        public async Task SendNow()
        {
            if (_busy) { Status = Loc.T("Already working, try again in a moment."); return; }
            var s = _e.Settings;
            if (!Wanted(s)) { Status = Loc.T("Switch the curve on and press Apply at the bottom first."); return; }
            if (s.DryRun) { Log.Info("[DRYRUN] Would send the GPU undervolt curve " + Key(s.GpuCurve)); Status = Loc.T("Dry run is on, so the curve is not sent."); return; }
            if (!s.UvCrashGuard) { Status = NeedsGuard; return; }
            if (_e.GpuPower.HoldsTuning != null) { Status = _e.GpuPower.HoldsTuning; return; }
            if (CoreTuner.Active) { Status = NeedsTestEnd; return; }
            if (GpuOff()) { Status = Loc.T("The GPU is off (Eco). The curve is sent when it is on."); return; }
            if (_stock == null) { Status = NeedsLoad; return; }
            _failed = "";
            await Start(Send);
        }

        // Reads the stock clocks for the graph. Under load they are kept, at rest they are only shown.
        public async Task<List<VfPoint>> ReadNow()
        {
            if (_stock != null) return _stock.Points;
            if (_busy) { Status = Loc.T("Already working, try again in a moment."); return null; }
            if (GpuOff()) { Status = Loc.T("The GPU is off (Eco)."); return null; }
            CurveReading r = null;
            await Start(() => r = NvidiaCurve.Read());
            if (r == null || r.Error != null) { Status = Loc.T("The curve could not be read:") + " " + (r == null ? "?" : r.Error) + "."; return null; }
            Status = NeedsLoad;
            return r.Points;
        }

        void Run(Action work) { var _ = Start(work); }

        async Task Start(Action work)
        {
            _busy = true;
            try { await Task.Run(() => { lock (_work) work(); }); }
            catch (Exception ex) { Log.Error("GPU undervolt curve: " + ex); }
            finally { _busy = false; }
        }

        // ---------- on a pool thread, one at a time ----------

        void Learn()
        {
            var r = NvidiaCurve.Read();
            if (r.Error != null) { Log.Info("GPU stock clocks not read: " + r.Error); if (_stock == null) Status = Loc.T("The curve could not be read:") + " " + r.Error + "."; return; }
            var sent = _sentOffsets;
            if (sent != null && !GpuCurveRules.StillThere(sent, r.Points))
            {
                Gone();
                TuningGuard.GpuCurve("");
                _note = Status = Loc.T("Switched off, because the curve was no longer in the driver. Either the graphics driver restarted, which a too low voltage causes, or another program changed it. Lower the clocks a little before you switch it on again.");
                _lost = true;
                Log.Warn("The GPU undervolt curve is no longer in the driver (driver restart or another program); switched off");
                NvidiaClocks.SetCurveLimit(null);
                TrayService.Notify(Loc.T("GPU undervolt curve"), Loc.T("The curve was switched off. Tuning, NVIDIA GPU says why."));
                Raise();
                return;
            }
            Remember(r);
        }

        void Remember(CurveReading r)
        {
            int rise;
            bool first = !GpuCurveRules.SameGpu(_stock, r.Gpu, r.Driver, r.Points);
            var k = GpuCurveRules.Learn(_stock, r.Gpu, r.Driver, r.Points, out rise);
            if (!first && rise == 0) return;
            _stock = k;
            if (first || rise >= CorrectFromMhz) { _revision++; _again |= !first; Log.Info("GPU stock clocks read under load: " + r.Gpu + ", " + k.Points.Count + " steps, up to " + k.Points[k.Points.Count - 1].StockMhz + " MHz" + (first ? "" : ", " + rise + " MHz higher than before")); }
            Keep(k);
        }

        static void Keep(StockCurve k)
        {
            try { ConfigService.WriteAtomic(StockPath, JsonSerializer.Serialize(k)); }
            catch (Exception ex) { Log.Warn("The GPU's stock clocks could not be saved: " + ex.Message); }
        }

        void SeeLoad()
        {
            int mv, mhz;
            NvidiaCurve.Now(out mv, out mhz);
            var k = GpuCurveRules.SeenLoad(_stock, mv);
            if (k == _stock) return;
            _stock = k;
            Log.Info("GPU voltage under load: up to " + mv + " mV");
            Keep(k);
        }

        void Send()
        {
            var s = _e.Settings;
            var curve = s.GpuCurve.ToList();
            _again = false;
            if (GpuOff()) return;
            // The curve that is to be sent again has just made the driver restart: the watch switches it off at the next tick.
            if (GpuDriverWatch.Found()) return;
            string error = TrySend(curve);
            if (error == null) return;
            _failed = Key(curve);
            _failedAt = DateTime.UtcNow;
            Status = Loc.T("Not sent:") + " " + error + ".";
            Log.Warn("GPU undervolt curve not sent: " + error);
        }

        string TrySend(List<GpuCurvePoint> curve)
        {
            var r = NvidiaCurve.Read();
            if (r.Error != null) return r.Error;
            if (!GpuCurveRules.SameGpu(_stock, r.Gpu, r.Driver, r.Points))
            {
                _stock = null;
                return Loc.T("the GPU or its driver has changed, so the stock clocks have to be read again under load");
            }
            // A clock read higher than ever before counts at once.
            Remember(r);
            var stock = _stock.Points;
            int top = GpuCurveRules.Top(curve);
            var most = GpuCurveRules.Highest(curve, stock);
            if (most != null && most.OffsetMhz > GpuCurveRules.MaxAboveStock) return TooHigh(most);
            var offsets = GpuCurveRules.Offsets(curve, stock);
            string words = ExtraRules.GpuCurveName + " up to " + top + " MHz at " + curve[curve.Count - 1].Mv + " mV" + (most == null ? "" : ", at most " + most.OffsetMhz + " MHz above stock");

            // Armed before the first write: a crash during or right after it is put down to the curve.
            if (!TuningGuard.GpuCurve(words)) return Loc.T(TuningGuard.NoMarker);
            // The steps drift apart a little with the temperature; without the limit the GPU would use the highest voltage for the
            // few MHz more there (GpuCurveLab).
            string limit;
            if (NvClockRules.LimitAllowed(top)) limit = NvidiaClocks.SetCurveLimit(top);
            else
            {
                // The limit of the curve before this one must not stay.
                limit = NvidiaClocks.SetCurveLimit(null);
                if (limit == "accepted") limit = "clocks above " + NvClockRules.LimitMax + " MHz cannot be limited";
            }
            // Before the write, so a clock change on another thread leaves the core offset out and reports that it cleared the curve.
            _cleared = false;
            NvidiaClocks.CurveInUse = true;
            string error = limit != "accepted" && GpuCurveRules.NeedsLimit(offsets, stock, top) ? "the clock limit at the top of the curve did not work: " + limit : NvidiaCurve.Send(offsets, stock, top);
            if (error != null)
            {
                Gone();
                string back = NvidiaCurve.Reset();
                NvidiaClocks.SetCurveLimit(null);
                if (back == null) TuningGuard.GpuCurve("");
                else Log.Warn("GPU undervolt curve: back to stock failed: " + back);
                Raise();
                return error;
            }
            _sentOffsets = offsets;
            _sent = Key(curve);
            if (_cleared) { Gone(); return null; }
            Status = Loc.F("Active since {0}.", DateTime.Now.ToString("HH:mm:ss"));
            Log.Info(words + ": accepted" + (limit == "accepted" ? "" : "; clock limit: " + limit));
            return null;
        }

        public static string TooHigh(VfPoint p)
        {
            return Loc.F("{0} MHz at {1} mV is {2} MHz above the stock clock; at most {3} MHz is allowed", p.StockMhz + p.OffsetMhz, p.Mv, p.OffsetMhz, GpuCurveRules.MaxAboveStock);
        }

        // For 'Hand control back to Windows', which waits for it. True when the GPU has its stock curve.
        public bool TakeBackNow()
        {
            lock (_work) { if (TuningGuard.GpuCurveActive) TakeBack(); }
            return !TuningGuard.GpuCurveActive;
        }

        void TakeBack()
        {
            if (GpuOff()) return;
            Gone();
            string error = NvidiaCurve.Reset();
            string limit = NvidiaClocks.SetCurveLimit(null);
            Log.Info("GPU undervolt curve back to stock: " + (error ?? "accepted") + "; clock limit: " + limit);
            if (error != null) { _backFailedAt = DateTime.UtcNow; _note = Status = Loc.T("The GPU could not be set back to stock:") + " " + error + ". " + Loc.T("A restart of Windows does it too."); return; }
            _backFailedAt = DateTime.MinValue;
            TuningGuard.GpuCurve("");
            _note = Status = _why.Length > 0 ? _why : Loc.T("The GPU is back to its stock curve.");
            _why = "";
            Raise();
        }

        void Raise() { var h = Released; if (h != null) h(); }
    }
}
