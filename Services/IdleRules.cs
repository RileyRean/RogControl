using System;
using System.Collections.Generic;
using System.Linq;

namespace RogControl.Services
{
    // One poll while the PC has little to do. NaN = not known.
    public sealed class IdleReading
    {
        public double CpuW = double.NaN, GpuW = double.NaN, WholeW = double.NaN, CpuTemp = double.NaN, CpuFan = double.NaN;
        public double CpuLoad = double.NaN, GpuLoad = double.NaN;
        // The NVIDIA GPU is switched off (Eco) and needs nothing.
        public bool GpuOff;
        public bool EnergySaver;
        public bool OnBattery;
    }

    // What one power mode needs in light use.
    public sealed class IdleModeResult
    {
        public string Mode { get; set; } = "";
        public double CpuW { get; set; } = double.NaN;
        // Only an NVIDIA GPU; graphics inside the processor are part of its own power already.
        public double GpuW { get; set; } = double.NaN;
        // The whole laptop, from the battery; only measured on battery.
        public double WholeW { get; set; } = double.NaN;
        public double CpuTemp { get; set; } = double.NaN;
        public double CpuFan { get; set; } = double.NaN;
        public bool GpuOff { get; set; }
        public bool EnergySaver { get; set; }
    }

    public sealed class IdleComparison
    {
        public DateTime At { get; set; }
        public bool OnBattery { get; set; }
        public List<IdleModeResult> Modes { get; set; } = new List<IdleModeResult>();
        public IdleModeResult Of(string mode) { return Modes.FirstOrDefault(m => m.Mode == mode); }
    }

    // What Silent has saved since the first comparison, in light use only.
    public sealed class IdleTotal
    {
        public DateTime Since { get; set; }
        public double Hours { get; set; }
        public double WhAgainstTurbo { get; set; }
        public double WhAgainstBalanced { get; set; }
    }

    // History, Power saved: what the power modes need while the PC has little to do. No Windows and no hardware here
    // (Tests/IdleRulesTests.cs); Services/IdleSaving.cs switches the modes and reads the sensors.
    public static class IdleRules
    {
        public const string Turbo = "Turbo", Balanced = "Balanced", Silent = "Silent";
        // Silent last, so the NVIDIA GPU is switched on and off (Eco) at most once.
        public static readonly string[] Order = { Turbo, Balanced, Silent };
        // Above this load, in percent, the PC is not in light use.
        public const double LightLoad = 10;

        public static bool Light(IdleReading r)
        {
            return r.CpuLoad <= LightLoad && (r.GpuOff || double.IsNaN(r.GpuLoad) || r.GpuLoad <= LightLoad);
        }

        // The middle value: a program that wakes up for a moment does not count. NaN with fewer than three readings.
        public static double Middle(IEnumerable<double> values)
        {
            var v = values.Where(x => !double.IsNaN(x)).OrderBy(x => x).ToList();
            return v.Count < 3 ? double.NaN : v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
        }

        public static IdleModeResult Result(string mode, IList<IdleReading> r)
        {
            bool off = r.Count(x => x.GpuOff) * 2 > r.Count;
            return new IdleModeResult
            {
                Mode = mode, GpuOff = off,
                CpuW = Middle(r.Select(x => x.CpuW)), GpuW = off ? 0 : Middle(r.Where(x => !x.GpuOff).Select(x => x.GpuW)), WholeW = Middle(r.Select(x => x.WholeW)),
                CpuTemp = Middle(r.Select(x => x.CpuTemp)), CpuFan = Middle(r.Select(x => x.CpuFan)),
                EnergySaver = r.Count(x => x.EnergySaver) * 2 > r.Count
            };
        }

        static bool All(IdleComparison c, Func<IdleModeResult, double> value) { return c != null && Order.All(m => c.Of(m) != null && !double.IsNaN(value(c.Of(m)))); }

        public static bool Complete(IdleComparison c) { return All(c, m => m.CpuW); }
        public static bool WholeKnown(IdleComparison c) { return All(c, m => m.WholeW); }
        // A GPU that did not answer in one mode is left out of all, or that mode would look better than it is.
        public static bool GpuKnown(IdleComparison c) { return All(c, m => m.GpuW); }

        // Processor and NVIDIA GPU together.
        public static double Parts(IdleComparison c, string mode) { var m = c.Of(mode); return m.CpuW + (GpuKnown(c) ? m.GpuW : 0); }
        // The figure to compare: the whole laptop where it was measured.
        public static double Watts(IdleComparison c, string mode) { return WholeKnown(c) ? c.Of(mode).WholeW : Parts(c, mode); }

        // Hours a full battery lasts at this power, NaN when unknown.
        public static double BatteryHours(double fullMwh, double watts) { return fullMwh > 0 && watts > 0 ? fullMwh / 1000 / watts : double.NaN; }

        // Adds the time since the last poll to the total. Only light use in Silent, from the same kind of power supply as the
        // comparison, and with every reading it is made of. False: not counted.
        public static bool Add(IdleTotal t, IdleComparison c, IdleReading r, double seconds, double longest)
        {
            if (!Complete(c) || !(seconds > 0) || seconds > longest || !Light(r) || r.OnBattery != c.OnBattery || double.IsNaN(r.CpuW)) return false;
            double now = r.CpuW;
            if (GpuKnown(c))
            {
                if (!r.GpuOff && double.IsNaN(r.GpuW)) return false;
                now += r.GpuOff ? 0 : r.GpuW;
            }
            double hours = seconds / 3600;
            t.Hours += hours;
            t.WhAgainstTurbo += (Parts(c, Turbo) - now) * hours;
            t.WhAgainstBalanced += (Parts(c, Balanced) - now) * hours;
            return true;
        }
    }

    // The course of one comparison: every mode in turn, first left to settle, then measured. Knows no hardware: the caller
    // switches to Mode and reports each poll.
    public sealed class IdleRun
    {
        public const int SettleSeconds = 60, MeasureSeconds = 60, MinReadings = 5, SwitchSeconds = 60;
        readonly double _poll, _extra;
        readonly List<IdleReading> _seen = new List<IdleReading>();
        DateTime _asked, _in, _from, _last;
        int _step;

        public readonly List<IdleModeResult> Results = new List<IdleModeResult>();
        public bool Done { get { return _step >= IdleRules.Order.Length; } }
        public int Step { get { return _step; } }
        public string Mode { get { return Done ? null : IdleRules.Order[_step]; } }
        public bool Measuring { get { return _from != DateTime.MinValue; } }

        // extraSeconds: how long energy saver may take to come on after the normal time to settle.
        public IdleRun(DateTime now, double pollSeconds, double extraSeconds)
        {
            _poll = Math.Max(1, pollSeconds);
            _extra = Math.Max(0, extraSeconds);
            _asked = _last = now;
        }

        // inMode: the power mode asked for is applied. settled: what follows it (energy saver, Eco) has happened too.
        // Returns why the comparison has to stop, or null.
        public string Next(IdleReading r, bool inMode, bool settled, DateTime now)
        {
            if (Done) return null;
            double gap = (now - _last).TotalSeconds;
            _last = now;
            if (gap < 0 || gap > 3 * _poll + 30) return "The PC was asleep or stood still.";
            if (!inMode)
            {
                if (_in != DateTime.MinValue) return "The power mode changed.";
                return (now - _asked).TotalSeconds > SwitchSeconds + 3 * _poll ? "The power mode did not change." : null;
            }
            if (_in == DateTime.MinValue) _in = now;
            if (!Measuring)
            {
                double waited = (now - _in).TotalSeconds;
                if (waited < SettleSeconds || !settled && waited < SettleSeconds + _extra) return null;
                _from = now;
                return null;
            }
            if (IdleRules.Light(r)) _seen.Add(r);
            double measured = (now - _from).TotalSeconds;
            if (measured < MeasureSeconds) return null;
            if (_seen.Count < MinReadings || _seen.Count * _poll < MeasureSeconds / 2)
                return measured > 4 * MeasureSeconds + 8 * _poll ? "The PC was too busy. Close other programs and try again." : null;
            var res = IdleRules.Result(Mode, _seen);
            if (double.IsNaN(res.CpuW)) return "The processor did not report its power.";
            Results.Add(res);
            _seen.Clear();
            _step++;
            _asked = now;
            _in = _from = DateTime.MinValue;
            return null;
        }
    }
}
