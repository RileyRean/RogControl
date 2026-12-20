using System;

namespace RogControl.Services
{
    // Temperatures a sensor can really report. Anything outside (NVML or nvidia-smi have reported values like 500000 °C
    // right after a wake or while the driver resets) is treated as "no reading", never as heat.
    public static class TempSanity
    {
        public const double Min = 1, Max = 125;
        public static bool Plausible(double t) { return !double.IsNaN(t) && !double.IsInfinity(t) && t >= Min && t <= Max; }

        static readonly System.Collections.Generic.Dictionary<string, RejectLog> Logs = new System.Collections.Generic.Dictionary<string, RejectLog>();

        // The reading if it is possible, otherwise NaN; a rejected reading is written to the log (see RejectLog).
        public static double Check(string source, double raw)
        {
            if (Plausible(raw) || double.IsNaN(raw)) return raw;
            For(source).Write("rejected " + source + " reading " + raw.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)
                + " °C (outside " + Min + "-" + Max + " °C); used as no reading");
            return double.NaN;
        }

        internal static RejectLog For(string source)
        {
            lock (Logs)
            {
                RejectLog l;
                if (!Logs.TryGetValue(source, out l)) Logs[source] = l = new RejectLog(source);
                return l;
            }
        }
    }

    // Writes rejected sensor readings to the log one by one. After 20 in 10 minutes from one source, further ones are only
    // counted and summed up in one line when the 10 minutes are over, so a sensor stuck on nonsense cannot flood the log.
    public sealed class RejectLog
    {
        const int Limit = 20;
        readonly string _source;
        readonly object _gate = new object();
        DateTime _windowStart = DateTime.MinValue;
        int _logged, _suppressed;
        string _last = "";

        public RejectLog(string source) { _source = source; }

        public void Write(string text)
        {
            lock (_gate)
            {
                var now = DateTime.UtcNow;
                if (now - _windowStart >= TimeSpan.FromMinutes(10))
                {
                    if (_suppressed > 0) Log.Warn("Sensors: " + _suppressed + " more " + _source + " readings were rejected in 10 minutes; the last: " + _last);
                    _suppressed = 0;
                    _windowStart = now;
                    _logged = 0;
                }
                if (_logged < Limit)
                {
                    _logged++;
                    Log.Warn("Sensors: " + text + (_logged == Limit ? " (" + Limit + " in 10 minutes: further " + _source + " rejections are counted and summed up)" : ""));
                    return;
                }
                _suppressed++;
                _last = text;
            }
        }
    }

    // Removes single glitches from a temperature series: a value outside TempSanity is dropped (NaN), and a jump of more
    // than MaxJump degrees from the last accepted value is held back for up to two polls. If the new level stays, it is
    // taken (a real fast rise is only delayed by two polls; the fan failsafe in the firmware covers that time).
    public sealed class TempFilter
    {
        const double MaxJump = 25;
        readonly string _name;
        double _last = double.NaN;
        int _held;
        readonly RejectLog _log;

        readonly Func<DateTime> _clock;

        public TempFilter(string name) : this(name, null) { }

        // clock: the time source (UTC); null = DateTime.UtcNow. The automated tests pass their own to check the gap rule.
        public TempFilter(string name, Func<DateTime> clock) { _name = name; _clock = clock ?? (() => DateTime.UtcNow); _log = TempSanity.For(name + " (filter)"); }

        DateTime _lastAt = DateTime.MinValue, _callAt = DateTime.MinValue;
        // Seconds between the last two calls (about the poll interval), 0 before the second call.
        double _pollSeconds;

        public double Accept(double raw)
        {
            var now = _clock();
            // After a gap (sleep, the NVIDIA GPU off in Eco, a missing reading) the old value says nothing about now. A gap is
            // over 15 s or over three polls, so a long polling interval (up to 60 s) does not count every poll as a gap.
            double gap = Math.Max(15, 3 * _pollSeconds);
            if (_callAt != DateTime.MinValue)
            {
                double d = (now - _callAt).TotalSeconds;
                if (d > 0 && d <= 180) _pollSeconds = d;
            }
            _callAt = now;
            if ((now - _lastAt).TotalSeconds > gap) { _last = double.NaN; _held = 0; }
            if (!TempSanity.Plausible(raw))
            {
                if (!double.IsNaN(raw)) Warn("rejected " + _name + " reading " + raw.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " °C (outside " + TempSanity.Min + "-" + TempSanity.Max + " °C); used as no reading");
                _last = double.NaN;
                _held = 0;
                return double.NaN;
            }
            if (!double.IsNaN(_last) && Math.Abs(raw - _last) > MaxJump && _held < 2)
            {
                _held++;
                // A held reading is still a reading: the series has no gap.
                _lastAt = now;
                Warn("rejected " + _name + " reading " + raw.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " °C (jump from " + _last.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " °C, held back " + _held + " of 2); kept " + _last.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " °C");
                return _last;
            }
            _held = 0;
            _last = raw;
            _lastAt = now;
            return raw;
        }

        void Warn(string text) { _log.Write(text); }
    }
}
