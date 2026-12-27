using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using RogControl.Models;

namespace RogControl.Services
{
    // Curve Optimizer undervolt, sent straight to the AMD SMU (see RyzenSmu). No external tool is needed.
    // On an Intel processor the same settings, start delay and crash guard send voltage offsets instead (IntelCpu).
    // Safety: only offsets of 0 or below are ever sent, never below UvMin and never below -50 (-100 with the extended range). The SMU forgets the values at a restart.
    public class UndervoltService
    {
        public const int MaxOffset = 0;
        // -50, or -100 with the extended range (AppSettings.UvFloor). Settings values below it are sent as the floor (Planned);
        // SendVector refuses them instead.
        public string Status = "not applied";
        // The values the user's own settings last put on the CPU in this session (null = none). The Curve Optimizer tester
        // puts these back when it ends, so a reset to 0 before the test stays 0 afterwards.
        public static List<int> UserVector;
        public DateTime AppliedAt = DateTime.MinValue;
        // Held while Curve Optimizer values are written (Send and SendVector), so a write from the settings that started before
        // the tester cannot land between the tester's steps: Send checks CoreTuner.Active again inside it.
        static readonly object WriteLock = new object();

        string Set(string m) { Status = m; return m; }

        static int Clamp(int v, AppSettings s) { return Math.Max(Math.Max(s.UvFloor, Math.Min(0, s.UvMin)), Math.Min(MaxOffset, v)); }

        // The offset per physical core that the current settings ask for.
        public static List<int> Planned(AppSettings s)
        {
            return Requested(s).Select(v => Clamp(v, s)).ToList();
        }

        // The settings' values per physical core before the limits are applied (Planned is what is sent).
        public static List<int> Requested(AppSettings s)
        {
            int n = CpuTopology.Cores.Count;
            var list = new List<int>();
            for (int i = 0; i < n; i++)
                list.Add(s.UvPerCore ? (i < s.UvCoreOffsets.Count ? s.UvCoreOffsets[i] : s.UvOffset) : s.UvOffset);
            return list;
        }

        public string Apply(AppSettings s, bool dry) { return Send(s, dry, false); }

        // Sets every core back to 0 (stock voltage curve).
        public string Reset(AppSettings s, bool dry) { return Send(s, dry, true); }

        string Send(AppSettings s, bool dry, bool zero)
        {
            lock (WriteLock) return SendLocked(s, dry, zero);
        }

        string SendLocked(AppSettings s, bool dry, bool zero)
        {
            // The Curve Optimizer tester owns the values while it runs; anything else would spoil its results.
            if (CoreTuner.TuneRunning) return Set("Not changed: the Curve Optimizer test is running (Tuning, Core tests). Stop it first.");
            // The other core tests only measure: going back to 0 is allowed, new values would spoil the result.
            if (CoreTuner.Active && !zero) return Set("Not changed: a core test is running (Tuning, Core tests). Stop it first.");
            if (!s.UvAck && !zero) return Set("Not applied: tick the risk box first.");
            if (IntelCpu.IsIntel()) return SendIntel(s, dry, zero);
            var cores = CpuTopology.Cores;
            var plan = zero ? cores.Select(c => 0).ToList() : Planned(s);
            bool perCore = s.UvPerCore && !zero;
            string what = zero ? "all cores 0" : perCore ? "per core " + string.Join(" ", plan) : "all cores " + plan.FirstOrDefault();
            if (plan.Any(v => v > MaxOffset)) return Set("Refused: positive offsets are never sent.");
            if (dry)
            {
                Log.Info("[DRYRUN] Would set Curve Optimizer: " + what);
                return Set("Dry run: would set " + what + ". Nothing was sent.");
            }
            var smu = RyzenSmu.Shared;
            if (!smu.CanCurve) return Set("Not applied: " + (smu.Error.Length > 0 ? smu.Error : "the SMU is not available."));
            // What was attempted, even if a core refused: the tester puts this back, never older values. RyzenSmu writes the crash
            // guard's marker before each value and refuses the value without it.
            var before = UserVector;
            UserVector = perCore || zero ? plan.ToList() : cores.Select(c => plan.FirstOrDefault()).ToList();

            var sb = new StringBuilder();
            bool ok = true;
            if (!perCore)
            {
                var r = smu.SetCurveAll(plan.FirstOrDefault());
                if (r == SmuResult.NoMarker) { UserVector = before; return NotNoted(); }
                ok = r == SmuResult.Ok;
                sb.Append("All cores " + plan.FirstOrDefault() + ": " + RyzenSmu.Text(r) + ".");
            }
            else
            {
                var bad = new List<string>();
                for (int i = 0; i < cores.Count; i++)
                {
                    var c = cores[i];
                    var r = smu.SetCurveCore(smu.ByCcd ? c.Ccd : 0, smu.ByCcd ? c.CoreInCcd : c.Index, plan[i]);
                    if (r == SmuResult.NoMarker)
                    {
                        // This core and the ones after it keep what they had.
                        if (i == 0) { UserVector = before; return NotNoted(); }
                        UserVector = plan.Select((v, n) => n < i ? v : before == null ? 0 : before.ElementAtOrDefault(n)).ToList();
                        ok = false;
                        bad.Add("core " + (i + 1) + " and the ones after it " + RyzenSmu.Text(r));
                        break;
                    }
                    if (r != SmuResult.Ok) { ok = false; bad.Add("core " + (i + 1) + " " + RyzenSmu.Text(r)); }
                }
                sb.Append("Per core " + string.Join(" ", plan) + ": " + (bad.Count == 0 ? "all accepted." : string.Join("; ", bad) + "."));
            }
            // These are the user's own values: a crash from now on is no longer one of the Curve Optimizer test.
            if (ok) TuningGuard.Testing("");
            AppliedAt = DateTime.Now;
            string msg = sb + " " + DateTime.Now.ToString("HH:mm:ss") + ". The SMU forgets the values at a restart.";
            if (ok) Log.Info("Curve Optimizer set: " + sb);
            else Log.Warn("Curve Optimizer not fully accepted: " + sb);
            return Set(msg);
        }

        string NotNoted()
        {
            Log.Warn("Curve Optimizer not sent: " + TuningGuard.NoMarker);
            return Set("Not applied: " + TuningGuard.NoMarker + ".");
        }

        string SendIntel(AppSettings s, bool dry, bool zero)
        {
            string what = zero ? "back to the values before RogControl" : "cores " + s.UvIntelCoreMv + " mV, cache " + s.UvIntelCacheMv + " mV";
            if (dry)
            {
                Log.Info("[DRYRUN] Would set the voltage offsets: " + what);
                return Set("Dry run: would set " + what + ". Nothing was sent.");
            }
            var cpu = IntelCpu.Shared;
            string problem = zero ? cpu.ResetVoltage() : cpu.SetVoltage(s.UvIntelCoreMv, s.UvIntelCacheMv);
            AppliedAt = DateTime.Now;
            string msg = "Voltage offsets, " + what + ": " + (problem ?? "accepted");
            if (problem == null) Log.Info(msg); else Log.Warn(msg);
            return Set(msg + ". " + DateTime.Now.ToString("HH:mm:ss") + ". The processor forgets them at a restart.");
        }

        // Sends one value per physical core as given (the Curve Optimizer tester). Same limits as the settings: never positive,
        // never below the floor. A value outside them is refused, not clamped (the tester must not record a value it did not
        // send), and then nothing is sent. Returns null when every core accepted it, otherwise the problem.
        public static string SendVector(IList<int> values, AppSettings s)
        {
            var cores = CpuTopology.Cores;
            if (values == null || values.Count < cores.Count) return "refused: a value is needed for each of the " + cores.Count + " cores";
            for (int i = 0; i < cores.Count; i++)
                if (values[i] > MaxOffset || values[i] < s.UvFloor) return "refused: core " + (i + 1) + " value " + values[i] + " is outside " + s.UvFloor + " to 0";
            var smu = RyzenSmu.Shared;
            if (!smu.CanCurve) return smu.Error.Length > 0 ? smu.Error : "the SMU is not available";
            lock (WriteLock)
            {
                var bad = new List<string>();
                for (int i = 0; i < cores.Count; i++)
                {
                    var c = cores[i];
                    var r = smu.SetCurveCore(smu.ByCcd ? c.Ccd : 0, smu.ByCcd ? c.CoreInCcd : c.Index, values[i]);
                    if (r != SmuResult.Ok) bad.Add("core " + (i + 1) + " " + RyzenSmu.Text(r));
                    if (r == SmuResult.NoMarker) break;
                }
                return bad.Count == 0 ? null : string.Join("; ", bad);
            }
        }

        // The offset each core has now, null for one that did not answer or answered with something that is no offset. Null altogether where the SMU cannot be asked, and during
        // the core tests, which own the SMU. Only reads.
        public static int?[] CoresNow()
        {
            var smu = RyzenSmu.Shared;
            if (!smu.CanReadCurve || CoreTuner.Active) return null;
            return CpuTopology.Cores.Select(c =>
            {
                int v;
                return smu.GetCurveCore(c.Ccd, c.CoreInCcd, out v) == SmuResult.Ok && v >= -100 && v <= 50 ? v : (int?)null;
            }).ToArray();
        }

        // Reads back the value of every core (only where the SMU offers it).
        public string ReadBack()
        {
            var smu = RyzenSmu.Shared;
            if (!smu.CanReadCurve) return smu.Ready ? "Reading back is only possible on Ryzen 5000, 7000 and 9000 desktop and HX processors." : smu.Error;
            var parts = new List<string>();
            foreach (var c in CpuTopology.Cores)
            {
                int v;
                var r = smu.GetCurveCore(c.Ccd, c.CoreInCcd, out v);
                parts.Add("core " + (c.Index + 1) + " " + (r == SmuResult.Ok ? v.ToString() : RyzenSmu.Text(r)));
            }
            string text = "SMU reports: " + string.Join(", ", parts) + " (format not verified on this " + PcInfo.Words("laptop", "PC") + ").";
            Log.Info(text);
            return text;
        }
    }
}
