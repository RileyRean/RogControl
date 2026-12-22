using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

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

        // Events as "time  source id: message". Read as XML, because the text form of wevtutil is translated into the
        // Windows display language (field names included), which would break parsing on a non-English Windows.
        static List<string> Query(string log, string filter, int count)
        {
            string o;
            int c = Proc.Run("wevtutil", "qe " + log + " /q:\"" + filter + "\" /c:" + count + " /rd:true /f:RenderedXml", out o, 15000);
            var list = new List<string>();
            if (c != 0 || string.IsNullOrWhiteSpace(o)) return list;
            try
            {
                var doc = XDocument.Parse("<Events>" + o + "</Events>");
                foreach (var ev in doc.Root.Elements().Where(x => x.Name.LocalName == "Event"))
                {
                    var sys = ev.Elements().FirstOrDefault(x => x.Name.LocalName == "System");
                    var info = ev.Elements().FirstOrDefault(x => x.Name.LocalName == "RenderingInfo");
                    if (sys == null) continue;
                    string src = Attr(sys, "Provider", "Name");
                    string id = Child(sys, "EventID");
                    string when = Attr(sys, "TimeCreated", "SystemTime");
                    DateTime t;
                    if (DateTime.TryParse(when, null, System.Globalization.DateTimeStyles.RoundtripKind, out t)) when = t.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                    string msg = info != null ? Child(info, "Message") : "";
                    msg = Regex.Replace(msg ?? "", @"\s+", " ").Trim();
                    if (msg.Length > 220) msg = msg.Substring(0, 220) + "...";
                    list.Add(when + "  " + src + " " + id + (msg.Length > 0 ? ": " + msg : ""));
                }
            }
            catch (Exception ex) { Log.Debug("Event log query could not be read: " + ex.Message); }
            return list;
        }

        static string Child(XElement e, string name)
        {
            var c = e.Elements().FirstOrDefault(x => x.Name.LocalName == name);
            return c != null ? c.Value : "";
        }

        static string Attr(XElement e, string child, string attr)
        {
            var c = e.Elements().FirstOrDefault(x => x.Name.LocalName == child);
            var a = c != null ? c.Attribute(attr) : null;
            return a != null ? a.Value : "";
        }

        // Event ids are only unique per provider (others also use 1001, for example), so each id is tied to its own.
        const string PcCrashEvents = "((Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41) or (Provider[@Name='EventLog'] and EventID=6008)"
            + " or (Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001))";

        // Unexpected shut downs (Kernel-Power 41, EventLog 6008) and blue screens (BugCheck 1001) of the last 'days' days.
        public static List<string> PcCrashes(int days)
        {
            long ms = (long)days * 86400000L;
            return Query("System", "*[System[" + PcCrashEvents + " and TimeCreated[timediff(@SystemTime) <= " + ms + "]]]", 10);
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
