using System;

namespace RogControl.Services
{
    // What limits the clock, as far as Windows and the sensors tell. Values that are not known: null or NaN.
    public sealed class SlowClockFacts
    {
        public bool? EnergySaver;
        public int MaxMhz;                  // limit in the power plan, 0 = none
        public int MaxPercent = 100;        // maximum processor state in the power plan
        public bool OnBattery;
        public double Temp = double.NaN;
    }

    // Notices that every core stays slow while a game or other work needs them.
    public sealed class SlowClockRules
    {
        public const double SlowMhz = 2000, HotC = 95;
        const int LowPercent = 65;
        const int Polls = 2;                // one reading can fall into a loading screen
        static readonly TimeSpan Quiet = TimeSpan.FromMinutes(1);

        public enum Change { None, Started, Ended }

        int _slow;
        bool _on;
        DateTime _last = DateTime.MinValue;
        public DateTime Since { get; private set; }

        // fastest: clock of the fastest core in MHz.
        public Change Next(double fastest, bool working, DateTime now)
        {
            if (double.IsNaN(fastest) || fastest <= 0) return Change.None;
            if (fastest >= SlowMhz || !working)
            {
                _slow = 0;
                if (!_on) return Change.None;
                _on = false;
                _last = now;
                return Change.Ended;
            }
            if (_on || ++_slow < Polls || (_last != DateTime.MinValue && now - _last < Quiet)) return Change.None;
            _on = true;
            Since = now;
            return Change.Started;
        }

        public static string Cause(SlowClockFacts f)
        {
            if (f.EnergySaver == true) return "Windows energy saver is on, which can limit the clock";
            if (f.MaxMhz > 0 && f.MaxMhz <= SlowMhz) return "the power plan limits the clock to " + f.MaxMhz + " MHz";
            // Silent's 60% without boost is about 1.4 GHz on a processor with a 2.4 GHz base clock.
            if (f.MaxPercent <= LowPercent) return "the power plan limits the processor to " + f.MaxPercent + "%";
            if (!double.IsNaN(f.Temp) && f.Temp >= HotC) return "the processor is at its temperature limit";
            if (f.OnBattery) return "the laptop runs on battery";
            return "no limit found in Windows, so it probably comes from the laptop's firmware or the processor itself";
        }
    }
}
