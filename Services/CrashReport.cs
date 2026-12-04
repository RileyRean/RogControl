using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace RogControl.Services
{
    // Finds out what crashed: RogControl itself (crash files and the Windows Application log) or the whole PC
    // (unexpected shut downs and blue screens in the Windows System log), and keeps RogControl's own crashes in files.
    public static class CrashReport
    {
        // Writes the full exception to crash-<time>.txt next to the settings, so it survives when the log is long.
        public static void Save(string where, object ex)
        {
            try
            {
                Directory.CreateDirectory(Log.Dir);
                string f = Path.Combine(Log.Dir, "crash-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt");
                File.WriteAllText(f, "RogControl " + UpdateService.Current + " on .NET " + Environment.Version + Environment.NewLine + where + Environment.NewLine + ex);
                foreach (var old in Directory.GetFiles(Log.Dir, "crash-*.txt").OrderByDescending(x => x).Skip(10)) File.Delete(old);
            }
            catch { }
        }

        public static List<string> OwnCrashFiles(int days)
        {
            try
            {
                return Directory.GetFiles(Log.Dir, "crash-*.txt").Where(f => (DateTime.Now - File.GetLastWriteTime(f)).TotalDays <= days)
                    .OrderByDescending(f => f).Select(f => Path.GetFileName(f)).ToList();
            }
            catch { return new List<string>(); }
        }

        static List<string> Query(string log, string filter, int count)
        {
            string o;
            int c = Proc.Run("wevtutil", "qe " + log + " /q:\"" + filter + "\" /c:" + count + " /rd:true /f:text", out o, 15000);
            var list = new List<string>();
            if (c != 0 || string.IsNullOrWhiteSpace(o)) return list;
            foreach (var block in Regex.Split(o, @"Event\[\d+\]:").Where(b => b.Trim().Length > 0))
            {
                string date = Field(block, "Date"), id = Field(block, "Event ID"), src = Field(block, "Source");
                string desc = "";
                int d = block.IndexOf("Description:", StringComparison.OrdinalIgnoreCase);
                if (d >= 0) desc = Regex.Replace(block.Substring(d + 12), @"\s+", " ").Trim();
                if (desc.Length > 220) desc = desc.Substring(0, 220) + "...";
                DateTime t;
                string when = DateTime.TryParse(date, out t) ? t.ToString("yyyy-MM-dd HH:mm") : date;
                list.Add(when + "  " + src + " " + id + ": " + desc);
            }
            return list;
        }

        static string Field(string block, string name)
        {
            var m = Regex.Match(block, @"^\s*" + Regex.Escape(name) + @":\s*(.*)$", RegexOptions.Multiline);
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }

        // Unexpected shut downs (Kernel-Power 41, EventLog 6008) and blue screens (BugCheck 1001) of the last 'days' days.
        public static List<string> PcCrashes(int days)
        {
            long ms = (long)days * 86400000L;
            return Query("System", "*[System[(EventID=41 or EventID=6008 or EventID=1001) and TimeCreated[timediff(@SystemTime) <= " + ms + "]]]", 10);
        }

        // RogControl crashes Windows recorded (Application Error 1000, .NET Runtime 1026).
        public static List<string> AppCrashes(int days)
        {
            long ms = (long)days * 86400000L;
            return Query("Application", "*[System[(EventID=1000 or EventID=1026) and TimeCreated[timediff(@SystemTime) <= " + ms + "]]]", 40)
                .Where(l => l.IndexOf("RogControl", StringComparison.OrdinalIgnoreCase) >= 0).Take(10).ToList();
        }

        public static string Summary(int days)
        {
            var pc = PcCrashes(days);
            var app = AppCrashes(days);
            var own = OwnCrashFiles(days);
            var lines = new List<string>();
            lines.Add("PC crashes, freezes or power-button shut downs in the last " + days + " days: " + (pc.Count == 0 ? "none" : pc.Count.ToString()));
            lines.AddRange(pc.Select(x => "  " + x));
            lines.Add("RogControl crashes recorded by Windows: " + (app.Count == 0 ? "none" : app.Count.ToString()));
            lines.AddRange(app.Select(x => "  " + x));
            lines.Add("RogControl crash files (" + Log.Dir + "): " + (own.Count == 0 ? "none" : string.Join(", ", own)));
            return string.Join(Environment.NewLine, lines);
        }
    }
}
