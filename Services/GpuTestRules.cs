using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace RogControl.Services
{
    // One GPU test, kept in gpu-tests.json. Outcome is one of the constants of GpuTestRules.
    public sealed class GpuTestResult
    {
        public DateTime AtUtc { get; set; }
        public string Outcome { get; set; } = "";
        // What was active, in words ("" = stock).
        public string Tuning { get; set; } = "";
        // Beside a game or benchmark instead of on its own.
        public bool Beside { get; set; }
        public int Seconds { get; set; }
        public long Checks { get; set; }
        // Seen while the GPU was busy, 0 = never read.
        public int MinMv { get; set; }
        public int MaxMv { get; set; }
        public int MaxMhz { get; set; }
        // Averages while the test ran flat out, 0 = never read.
        public int FullMhz { get; set; }
        public int FullMv { get; set; }
        public int FullWatts { get; set; }
        public int FullTemp { get; set; }
    }

    // The GPU test without driver calls, so the tests can run it (Services/GpuTest.cs runs it, Services/GpuLoad.cs is the load).
    //
    // Every block of threads gets the same task, so all blocks must return the same numbers. A voltage that is too low for the clock
    // shows up as a wrong number, often before anything crashes. The right answer is what more than half of the blocks say, so no
    // run at stock is needed first.
    public static class GpuTestRules
    {
        public const string Running = "running", Passed = "passed", Wrong = "wrong", DriverStopped = "driver", Stopped = "stopped", Hot = "hot", Changed = "changed", Battery = "battery", Failed = "failed";
        public const int Threads = 256, Blocks = 2048;
        // The driver slows the GPU down before this; a test that gets here is not cooled well enough to go on.
        public const int MaxTemp = 92;
        // Beside a game the check only takes a small share, so the game sets the load.
        public const double BesideShare = 0.15;
        public const int BesideMinutes = 180;

        // The share of the time the GPU works, by second. Flat out the power limit holds the clock down, so the upper steps of a
        // curve are only reached with less load; the quick changes at the end are what a game does between scenes.
        public static double Share(int second)
        {
            int s = second % 80;
            return s < 40 ? 1 : s < 50 ? 0.6 : s < 60 ? 0.35 : s < 70 ? 0.15 : s % 2 == 0 ? 1 : 0.05;
        }

        // How long the GPU rests after working for 'worked' ms, so that it works 'share' of the time. Worked out from the time a
        // piece really took: one piece is already longer than a small share of a short window.
        public static double Rest(double worked, double share) { return share >= 1 ? 0 : worked / Math.Max(0.01, share) - worked; }

        // Readings for the averages: flat out, once clock and power have settled.
        public static bool Settled(int second) { int s = second % 80; return s >= 6 && s < 40; }

        // The answer of each thread that more than half of the blocks agree on; null when there is none.
        public static uint[] Agreed(uint[] got)
        {
            var r = new uint[Threads];
            int blocks = got.Length / Threads;
            for (int t = 0; t < Threads; t++)
            {
                uint value = 0;
                int lead = 0, count = 0;
                for (int b = 0; b < blocks; b++)
                {
                    uint v = got[b * Threads + t];
                    if (lead == 0) value = v;
                    lead += v == value ? 1 : -1;
                }
                for (int b = 0; b < blocks; b++) if (got[b * Threads + t] == value) count++;
                if (count * 2 <= blocks) return null;
                r[t] = value;
            }
            return r;
        }

        public static bool Right(uint[] got, uint[] agreed)
        {
            for (int at = 0; at < got.Length; at += Threads)
                if (!got.AsSpan(at, Threads).SequenceEqual(agreed)) return false;
            return true;
        }

        // The program for the GPU in PTX, which the NVIDIA driver compiles itself. Each thread keeps eight numbers. A round turns them
        // into fractions between 1 and 2, runs them through multiply-adds and mixes the bits back in, so one wrong bit changes
        // everything after it. '.rn' everywhere: without it the compiler may round differently.
        public static string Program()
        {
            const int n = 8, chain = 6;
            var b = new StringBuilder();
            Action<string> l = x => b.Append(x).Append('\n');
            l(".version 7.0"); l(".target sm_52"); l(".address_size 64");
            l(".visible .entry check(.param .u64 result, .param .u32 rounds)"); l("{");
            l(".reg .pred %p;"); l(".reg .b32 %s<" + n + ">;"); l(".reg .b32 %r<8>;"); l(".reg .f32 %f<" + n + ">;"); l(".reg .f32 %g<" + n + ">;"); l(".reg .b64 %d<4>;");
            l("ld.param.u64 %d0, [result];"); l("cvta.to.global.u64 %d0, %d0;"); l("ld.param.u32 %r0, [rounds];");
            // The task depends on the place in the block only, the address on the block too.
            l("mov.u32 %r1, %tid.x;"); l("mov.u32 %r2, %ctaid.x;"); l("mov.u32 %r3, %ntid.x;"); l("mad.lo.u32 %r2, %r2, %r3, %r1;");
            for (int i = 0; i < n; i++) l("mad.lo.u32 %s" + i + ", %r1, " + (2654435 + 2 * i) + ", " + (1013904223 + 7919 * i) + ";");
            l("mov.u32 %r4, 0;"); l("AGAIN:");
            for (int i = 0; i < n; i++)
            {
                l("and.b32 %r5, %s" + i + ", 8388607;"); l("or.b32 %r5, %r5, 1065353216;"); l("mov.b32 %f" + i + ", %r5;");
                l("mov.f32 %g" + i + ", %f" + i + ";");
            }
            // Times 0.5 plus a fraction: stays between 1.5 and 4 and never ends in a fixed number.
            for (int k = 1; k <= chain; k++)
                for (int i = 0; i < n; i++)
                    l("fma.rn.f32 %g" + i + ", %g" + i + ", 0f3F000000, %f" + (i + k) % n + ";");
            for (int i = 0; i < n; i++) { l("mov.b32 %r5, %g" + i + ";"); l("mad.lo.u32 %s" + i + ", %s" + i + ", 1664525, %r5;"); }
            l("add.u32 %r4, %r4, 1;"); l("setp.lt.u32 %p, %r4, %r0;"); l("@%p bra AGAIN;");
            l("mov.b32 %r6, %s0;");
            for (int i = 1; i < n; i++) { l("mul.lo.u32 %r6, %r6, 1664525;"); l("xor.b32 %r6, %r6, %s" + i + ";"); }
            l("mul.wide.u32 %d1, %r2, 4;"); l("add.u64 %d2, %d0, %d1;"); l("st.global.u32 [%d2], %r6;"); l("ret;"); l("}");
            return b.ToString();
        }

        // A result read from the file still says 'running': RogControl never came to its end.
        public static List<GpuTestResult> Clean(IEnumerable<GpuTestResult> read)
        {
            var l = (read ?? new List<GpuTestResult>()).Where(x => x != null).Take(Keep).ToList();
            foreach (var x in l) { x.Outcome = x.Outcome ?? ""; x.Tuning = x.Tuning ?? ""; }
            return l;
        }
        public const int Keep = 8;

        // Only an error says something against the values that were active.
        public static bool Unstable(string outcome) { return outcome == Wrong || outcome == DriverStopped; }

        // The latest full result at stock, to compare a curve with.
        public static GpuTestResult Stock(IEnumerable<GpuTestResult> results) { return results.FirstOrDefault(x => x.Tuning.Length == 0 && !x.Beside && x.FullMhz > 0 && !Unstable(x.Outcome)); }

        // How the clock flat out compares with stock, in percent.
        public static int? Faster(GpuTestResult r, GpuTestResult stock)
        {
            if (r == null || stock == null || r == stock || r.FullMhz <= 0 || stock.FullMhz <= 0) return null;
            return (int)Math.Round(100.0 * r.FullMhz / stock.FullMhz - 100);
        }

        // One line of the helper process: 'ok', 'at <checks>', 'wrong <checks>' or 'error <why>'.
        public static bool Checks(string line, string word, out long checks)
        {
            checks = 0;
            return line != null && line.StartsWith(word + " ", StringComparison.Ordinal) && long.TryParse(line.Substring(word.Length + 1), NumberStyles.None, CultureInfo.InvariantCulture, out checks);
        }
    }
}
