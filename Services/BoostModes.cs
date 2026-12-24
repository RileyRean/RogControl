using System;
using System.Collections.Generic;
using System.Linq;

namespace RogControl.Services
{
    // One value of the Windows setting 'Processor performance boost mode' (PERFBOOSTMODE), explained.
    public sealed class BoostMode
    {
        public int Value;
        public string Name;
        // What Windows asks the processor for. Documented by Microsoft.
        public string Does;
        // What follows from that in use. An expectation, not a measurement.
        public string Notice;
        public string Good;
    }

    // A published measurement of one mode on another laptop.
    public sealed class BoostSample
    {
        public int Mode;
        public string Clock, Fan;
        public double Watts, Temp;
        public int Score;
    }

    // What CoreTuner.StartBoostTest measured for one mode on this PC. NaN or -1 = no reading.
    public class BoostResult
    {
        public int Mode { get; set; }
        // Average time of a short task that starts from idle.
        public double TaskMs { get; set; } = double.NaN;
        public double TaskWatts { get; set; } = double.NaN;
        public double OneCoreMhz { get; set; } = double.NaN;
        public double AllMhz { get; set; } = double.NaN;
        public double AllWatts { get; set; } = double.NaN;
        public double AllTemp { get; set; } = double.NaN;
        public int FanRpm { get; set; } = -1;
        // Finished work per second with every core busy.
        public double Speed { get; set; } = double.NaN;
    }

    // The texts and numbers of the CPU boost card (Views/BoostCard.cs). No WPF and no Windows calls here (Tests/BoostModesTests.cs).
    // Sources:
    //  - Microsoft, 'Processor performance boost mode' (Windows Server performance tuning, table 5) and the PERFBOOSTMODE page of the
    //    Windows power settings: with CPPC (current Ryzen and Intel processors), 1 and 3 are the same (Windows asks for the exact amount of boost) and
    //    2 and 4 are the same (Windows asks for the maximum). They differ only without CPPC. A processor that picks its clocks
    //    by itself (autonomous CPPC) treats 2 like 1.
    //  - Measured: techonramen.com/g-helper-cpu-boost, ROG Zephyrus G16 GA605WI, Cinebench 2024 with all cores.
    public static class BoostModes
    {
        public const int Disabled = 0, Enabled = 1, Aggressive = 2, EfficientEnabled = 3, EfficientAggressive = 4;

        public static readonly BoostMode[] All =
        {
            new BoostMode { Value = Disabled, Name = "Disabled", Does = "No boost. The processor never goes above its base clock.",
                Notice = "Coolest and quietest. Heavy work takes clearly longer, and games that need the processor lose FPS.", Good = "Silence, battery" },
            new BoostMode { Value = Enabled, Name = "Enabled", Does = "Windows works out how much boost the work needs and asks for that much.",
                Notice = "Full speed under load, calmer in light use.", Good = "Everyday use" },
            new BoostMode { Value = Aggressive, Name = "Aggressive", Does = "Windows asks for the highest boost there is, also when the work needs less.",
                Notice = "Short tasks can finish a little sooner; more heat and fan noise in light use. Under full load about the same as Enabled.", Good = "Games, heavy work" },
            new BoostMode { Value = EfficientEnabled, Name = "Efficient enabled", Does = "The same as Enabled on current processors (those with CPPC).",
                Notice = "No difference from Enabled.", Good = "Same as Enabled" },
            new BoostMode { Value = EfficientAggressive, Name = "Efficient aggressive", Does = "The same as Aggressive on current processors (those with CPPC).",
                Notice = "No difference from Aggressive. It does not save power, despite its name.", Good = "Same as Aggressive" }
        };

        public static readonly BoostSample[] Published =
        {
            new BoostSample { Mode = Disabled, Clock = "2.0", Watts = 26.4, Temp = 64.0, Fan = "3800", Score = 646 },
            new BoostSample { Mode = Enabled, Clock = "3.3-3.4", Watts = 51.4, Temp = 95.8, Fan = "5900-6000", Score = 1035 },
            new BoostSample { Mode = Aggressive, Clock = "3.3-3.4", Watts = 51.0, Temp = 95.8, Fan = "5900-6000", Score = 1017 },
            new BoostSample { Mode = EfficientEnabled, Clock = "3.3-3.4", Watts = 50.3, Temp = 95.6, Fan = "5900-6000", Score = 1011 },
            new BoostSample { Mode = EfficientAggressive, Clock = "3.3-3.4", Watts = 49.8, Temp = 95.9, Fan = "5900-6000", Score = 1072 }
        };

        public static string Name(int mode)
        {
            var m = All.FirstOrDefault(x => x.Value == mode);
            return m == null ? mode.ToString() : m.Name;
        }

        static BoostResult Of(IEnumerable<BoostResult> list, int mode) { return list == null ? null : list.FirstOrDefault(x => x != null && x.Mode == mode); }

        // Speed with all cores in percent of Enabled; NaN when either is missing.
        public static double SpeedPercent(IEnumerable<BoostResult> list, BoostResult r)
        {
            var e = Of(list, Enabled);
            return e == null || r == null || !(e.Speed > 0) ? double.NaN : r.Speed / e.Speed * 100;
        }

        // How far the modes with boost are apart in speed, in percent of the fastest; NaN with fewer than two readings.
        public static double SpreadPercent(IEnumerable<BoostResult> list)
        {
            var v = (list ?? new BoostResult[0]).Where(x => x != null && x.Mode != Disabled && x.Speed > 0).Select(x => x.Speed).ToList();
            return v.Count < 2 ? double.NaN : (v.Max() - v.Min()) / v.Max() * 100;
        }

        // What Disabled costs and saves against Enabled with all cores busy: percent slower, watts less, degrees less.
        public static bool WithoutBoost(IEnumerable<BoostResult> list, out double slower, out double watts, out double degrees)
        {
            slower = watts = degrees = double.NaN;
            BoostResult d = Of(list, Disabled), e = Of(list, Enabled);
            if (d == null || e == null) return false;
            slower = 100 - SpeedPercent(list, d);
            watts = e.AllWatts - d.AllWatts;
            degrees = e.AllTemp - d.AllTemp;
            return !double.IsNaN(slower) && !double.IsNaN(watts) && !double.IsNaN(degrees);
        }
    }
}
