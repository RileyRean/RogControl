using System;
using System.Threading.Tasks;

namespace RogControl.Services
{
    // Looks every minute in the Windows log whether the NVIDIA driver was restarted while RogControl's undervolt curve, a raised
    // clock offset or a raised power limit was active. That is what a bit too much of either does, long before the PC goes down: Windows resets the driver
    // and the game closes. The crash guard does not see it, because Windows keeps running. The curve and the raised offsets are then
    // switched off, so they are not sent again after the next sleep or start.
    public static class GpuDriverWatch
    {
        static readonly object Gate = new object();
        static DateTime _next = DateTime.UtcNow.AddSeconds(30), _checkedTo = DateTime.MinValue;
        static bool _busy;
        static volatile bool _found, _byTest;

        // While Restarted runs: the GPU test found it, not the Windows log.
        public static bool ByTest { get { return _byTest; } }

        // The GPU test got a wrong result or lost the driver: the same answer as a restart, at the next tick.
        public static void TestFailed() { _byTest = true; _found = true; }

        // On the UI thread: the curve and the raised offsets have to go.
        public static event Action Restarted;

        // Off the UI thread. True when the driver was restarted since the values that are active now were sent. Both senders ask
        // before they send again, so a restart just before sleep or a restart of RogControl is not missed.
        public static bool Found()
        {
            lock (Gate)
            {
                if (_found) return true;
                if (!TuningGuard.GpuTuned) return false;
                DateTime since = TuningGuard.GpuSinceUtc, now = DateTime.UtcNow;
                // Windows may write an event a moment late, so the last minute is read twice.
                if (_checkedTo - since > TimeSpan.FromMinutes(1)) since = _checkedTo.AddMinutes(-1);
                bool? restarted = TuningGuard.NvidiaRestartBetween(since, now);
                // The log cannot be read: not every minute again.
                if (!restarted.HasValue) { _next = now.AddMinutes(30); return false; }
                _checkedTo = now;
                if (restarted.Value) { _found = true; Log.Warn("Windows restarted the NVIDIA graphics driver while " + TuningGuard.GpuTuning + " was active; it is switched off"); }
                return _found;
            }
        }

        // Called on every engine tick (UI thread), before the curve's own tick. Not awaited there, like WheaWatch.
        public static async void Tick()
        {
            if (_found)
            {
                bool power = TuningGuard.GpuPowerActive;
                try { var h = Restarted; if (h != null) h(); }
                catch (Exception ex) { Log.Error("Switching the GPU tuning off failed: " + ex); }
                // The same event does not count against the next values.
                TuningGuard.GpuTuningAnswered();
                bool test = _byTest;
                _found = _byTest = false;
                TrayService.Notify(Loc.T("NVIDIA GPU tuning switched off"), Loc.T(power ? (test ? "The GPU test found an error while the raised power limit was active. The raise is taken back; restart Windows to finish, because the driver keeps it until then." : "Windows restarted the NVIDIA graphics driver while the raised power limit was active. The raise is taken back; restart Windows to finish, because the driver keeps it until then.")
                    : test ? "The GPU test found an error while the undervolt curve or a raised clock offset was active. Lower the values a little before you switch them on again." : "Windows restarted the NVIDIA graphics driver while the undervolt curve or a raised clock offset was active. Lower the values a little before you switch them on again."));
                return;
            }
            if (_busy || DateTime.UtcNow < _next || !TuningGuard.GpuTuned) return;
            _next = DateTime.UtcNow.AddMinutes(1);
            _busy = true;
            try { await Task.Run(() => Found()); }
            catch (Exception ex) { Log.Warn("Graphics driver check failed: " + ex.Message); }
            finally { _busy = false; }
        }
    }
}
