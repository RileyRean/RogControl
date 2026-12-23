using System;
using System.Threading.Tasks;

namespace RogControl.Services
{
    // Looks every 10 minutes for processor hardware errors in the Windows log while an undervolt RogControl sent is active.
    // They often come before a crash. It only reads and warns; the values stay as they are. The Curve Optimizer test does its
    // own check of every step.
    public static class WheaWatch
    {
        static DateTime _next = DateTime.UtcNow.AddMinutes(2);
        static DateTime _since;
        static bool _busy, _found;

        // True when Windows logged a processor error since the present values were sent. Ends when the values change.
        public static bool Warning { get { return _found && TuningGuard.CurveActive && TuningGuard.CurveSinceUtc == _since; } }

        // Called on every engine tick (UI thread). Not awaited there: a slow log query must not hold up the fans.
        public static async void Tick()
        {
            if (_busy || DateTime.UtcNow < _next || CoreTuner.Active || !TuningGuard.CurveActive) return;
            _next = DateTime.UtcNow.AddMinutes(10);
            if (Warning) return;
            _busy = true;
            try
            {
                DateTime since = TuningGuard.CurveSinceUtc;
                bool? found = await Task.Run(() => TuningGuard.WheaBetween(since, DateTime.UtcNow));
                _since = since;
                _found = found == true;
                if (_found) Log.Warn("Windows logged a processor hardware error (WHEA 18 or 19) since the undervolt was sent. The undervolt is probably too low.");
            }
            catch (Exception ex) { Log.Warn("Hardware error check failed: " + ex.Message); }
            finally { _busy = false; }
        }
    }
}
