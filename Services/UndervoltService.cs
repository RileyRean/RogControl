using System;
using System.Globalization;
using System.IO;
using RogControl.Models;

namespace RogControl.Services
{
    // Runs a Curve Optimizer / undervolt tool that YOU choose (for example ryzenadj.exe).
    // RogControl has no built-in SMU writer and cannot confirm which flag or value format your tool version expects.
    public class UndervoltService
    {
        public string Status = "not applied";
        public DateTime AppliedAt = DateTime.MinValue;

        // Some tools expect negative offsets as 0x100000 minus the amount. Treat this as unverified for your tool.
        public static string Hex(int offset)
        {
            long v = offset >= 0 ? offset : 0x100000L + offset;
            return "0x" + v.ToString("X");
        }

        string Set(string m) { Status = m; return m; }

        public string Apply(AppSettings s, bool dry, int offset)
        {
            if (!s.UvAck) return Set("Not applied: tick the risk box first.");
            string exe = (s.UvExePath ?? "").Trim().Trim('"');
            if (exe.Length == 0 || !File.Exists(exe)) return Set("Not applied: the tool path is empty or the file does not exist.");
            string template = (s.UvArgs ?? "").Trim();
            if (template.Length == 0) return Set("Not applied: enter the arguments for your tool.");
            int lo = Math.Min(s.UvMin, 0);
            int hi = Math.Max(s.UvMax, 0);
            int v = Math.Max(lo, Math.Min(hi, offset));
            string note = v != offset ? " (clamped from " + offset + " to the limits " + lo + ".." + hi + ")" : "";
            string args = template.Replace("{offset}", v.ToString(CultureInfo.InvariantCulture)).Replace("{hex}", Hex(v));
            if (dry)
            {
                Log.Info("[DRYRUN] Would run: " + exe + " " + args + note);
                return Set("Dry run: would run " + exe + " " + args + note);
            }
            string o;
            int c = Proc.Run(exe, args, out o, 20000);
            AppliedAt = DateTime.Now;
            if (c == 0)
            {
                Log.Info("Undervolt tool finished (exit 0): " + exe + " " + args + note + (string.IsNullOrEmpty(o) ? "" : " - " + o));
                return Set("Tool finished with exit code 0 at " + DateTime.Now.ToString("HH:mm:ss") + " for offset " + v + note + ". Exit code 0 does not prove the CPU accepted the value.");
            }
            Log.Warn("Undervolt tool failed (exit " + c + "): " + exe + " " + args + " - " + o);
            return Set("Failed (exit code " + c + "): " + o);
        }
    }
}
