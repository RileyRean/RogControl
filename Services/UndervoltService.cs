using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using RogControl.Models;

namespace RogControl.Services
{
    // Curve Optimizer undervolt, sent straight to the AMD SMU (see RyzenSmu). No external tool is needed.
    // Safety: only offsets of 0 or below are ever sent, never below UvMin and never below -50 (-100 with the extended range). The SMU forgets the values at a restart.
    public class UndervoltService
    {
        public const int MaxOffset = 0;
        // -50, or -100 with the extended range (AppSettings.UvFloor). Values below it are sent as the floor.
        public string Status = "not applied";
        // The values the user's own settings last put on the CPU in this session (null = none). The Curve Optimizer tester
        // puts these back when it ends, so a reset to 0 before the test stays 0 afterwards.
        public static List<int> UserVector;
        public DateTime AppliedAt = DateTime.MinValue;

        string Set(string m) { Status = m; return m; }

        static int Clamp(int v, AppSettings s) { return Math.Max(Math.Max(s.UvFloor, Math.Min(0, s.UvMin)), Math.Min(MaxOffset, v)); }

        // The offset per physical core that the current settings ask for.
        public static List<int> Planned(AppSettings s)
        {
            int n = CpuTopology.Cores.Count;
            var list = new List<int>();
            for (int i = 0; i < n; i++)
            {
                int v = s.UvPerCore ? (i < s.UvCoreOffsets.Count ? s.UvCoreOffsets[i] : s.UvOffset) : s.UvOffset;
                list.Add(Clamp(v, s));
            }
            return list;
        }

        public string Apply(AppSettings s, bool dry) { return Send(s, dry, false); }

        // Sets every core back to 0 (stock voltage curve).
        public string Reset(AppSettings s, bool dry) { return Send(s, dry, true); }

        string Send(AppSettings s, bool dry, bool zero)
        {
            // The Curve Optimizer tester owns the values while it runs; anything else would spoil its results.
            if (CoreTuner.Active) return Set("Not changed: the Curve Optimizer test is running (CPU tab). Stop it first.");
            if (!s.UvAck && !zero) return Set("Not applied: tick the risk box first.");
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

            var sb = new StringBuilder();
            bool ok = true;
            if (!perCore)
            {
                var r = smu.SetCurveAll(plan.FirstOrDefault());
                ok = r == SmuResult.Ok;
                sb.Append("All cores " + plan.FirstOrDefault() + ": " + RyzenSmu.Text(r) + ".");
            }
            else
            {
                var bad = new List<string>();
                for (int i = 0; i < cores.Count; i++)
                {
                    var c = cores[i];
                    var r = smu.SetCurveCore(smu.Family == SmuFamily.Raphael ? c.Ccd : 0, smu.Family == SmuFamily.Raphael ? c.CoreInCcd : c.Index, plan[i]);
                    if (r != SmuResult.Ok) { ok = false; bad.Add("core " + (i + 1) + " " + RyzenSmu.Text(r)); }
                }
                sb.Append("Per core " + string.Join(" ", plan) + ": " + (bad.Count == 0 ? "all accepted." : string.Join("; ", bad) + "."));
            }
            AppliedAt = DateTime.Now;
            if (ok) UserVector = perCore || zero ? plan.ToList() : cores.Select(c => plan.FirstOrDefault()).ToList();
            if (ok && !zero && plan.Any(v => v != 0)) TuningGuard.Arm();
            string msg = sb + " " + DateTime.Now.ToString("HH:mm:ss") + ". The SMU forgets the values at a restart.";
            if (ok) Log.Info("Curve Optimizer set: " + sb);
            else Log.Warn("Curve Optimizer not fully accepted: " + sb);
            return Set(msg);
        }

        // Sends one value per physical core as given (the Curve Optimizer tester). Same limits as the settings: never positive,
        // never below the floor. Returns null when every core accepted it, otherwise the problem.
        public static string SendVector(IList<int> values, AppSettings s)
        {
            var cores = CpuTopology.Cores;
            var smu = RyzenSmu.Shared;
            if (!smu.CanCurve) return smu.Error.Length > 0 ? smu.Error : "the SMU is not available";
            var bad = new List<string>();
            for (int i = 0; i < cores.Count && i < values.Count; i++)
            {
                int v = Math.Max(s.UvFloor, Math.Min(0, values[i]));
                var c = cores[i];
                var r = smu.SetCurveCore(smu.Family == SmuFamily.Raphael ? c.Ccd : 0, smu.Family == SmuFamily.Raphael ? c.CoreInCcd : c.Index, v);
                if (r != SmuResult.Ok) bad.Add("core " + (i + 1) + " " + RyzenSmu.Text(r));
            }
            if (values.Any(v => v < 0)) TuningGuard.Arm();
            return bad.Count == 0 ? null : string.Join("; ", bad);
        }

        // Reads back the value of every core (only where the SMU offers it).
        public string ReadBack()
        {
            var smu = RyzenSmu.Shared;
            if (!smu.CanReadCurve) return smu.Ready ? "Reading back is only possible on Ryzen 7000/9000 desktop and HX processors." : smu.Error;
            var parts = new List<string>();
            foreach (var c in CpuTopology.Cores)
            {
                int v;
                var r = smu.GetCurveCore(c.Ccd, c.CoreInCcd, out v);
                parts.Add("core " + (c.Index + 1) + " " + (r == SmuResult.Ok ? v.ToString() : RyzenSmu.Text(r)));
            }
            string text = "SMU reports: " + string.Join(", ", parts) + " (format not verified on this laptop).";
            Log.Info(text);
            return text;
        }
    }
}
