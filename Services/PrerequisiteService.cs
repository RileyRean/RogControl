using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace RogControl.Services
{
    // Looks for updates of the prerequisites with winget once a day while RogControl runs, without installing anything.
    // Updates it finds are written to prerequisites.txt as 'pending=...'; the starter (RogControl.exe) installs them at the
    // next start, before the app runs, so no file or driver is in use and the daily check never delays a start.
    public static class PrerequisiteService
    {
        public static readonly string[] Ids = { "Microsoft.DotNet.DesktopRuntime.10", "namazso.PawnIO" };
        const string Common = " --exact --source winget --accept-source-agreements --disable-interactivity";
        static Timer _timer;
        static int _busy;

        static string StatePath { get { return Path.Combine(Log.Dir, "prerequisites.txt"); } }

        public static Dictionary<string, string> ReadState()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(StatePath)) return d;
                foreach (var line in File.ReadAllLines(StatePath))
                {
                    int i = line.IndexOf('=');
                    if (i > 0) d[line.Substring(0, i)] = line.Substring(i + 1);
                }
            }
            catch { }
            return d;
        }

        static void WriteState(Dictionary<string, string> d)
        {
            try { ConfigService.WriteAtomic(StatePath, string.Join(Environment.NewLine, d.Select(kv => kv.Key + "=" + kv.Value)) + Environment.NewLine); }
            catch (Exception ex) { Log.Debug("Prerequisite state not written: " + ex.Message); }
        }

        public static DateTime LastCheck()
        {
            string v;
            DateTime t;
            return ReadState().TryGetValue("checked", out v) && DateTime.TryParse(v, null, System.Globalization.DateTimeStyles.RoundtripKind, out t) ? t : DateTime.MinValue;
        }

        public static List<string> Pending()
        {
            string v;
            return ReadState().TryGetValue("pending", out v) ? v.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToList() : new List<string>();
        }

        public static void Start(Engine e)
        {
            // First look a few minutes after start, then every hour whether a day has passed.
            _timer = new Timer(_ => { if (e.Settings.PrereqAutoUpdate && (DateTime.Now - LastCheck()).TotalHours >= 24) Check(); }, null, TimeSpan.FromMinutes(3), TimeSpan.FromHours(1));
        }

        public static void Stop() { if (_timer != null) _timer.Dispose(); _timer = null; }

        // Asks winget which prerequisites have an update. Returns a short text for the log and the Prerequisites card.
        public static string Check()
        {
            if (Interlocked.Exchange(ref _busy, 1) == 1) return "A check is already running.";
            try
            {
                var pending = new List<string>();
                foreach (var id in Ids)
                {
                    string o;
                    int c = Proc.Run("winget", "list --id " + id + Common + " --upgrade-available", out o, 120000);
                    if (c == -2) return "winget was not found; prerequisites are not checked (install 'App Installer' from the Microsoft Store).";
                    if (c == 0 && o.IndexOf(id, StringComparison.OrdinalIgnoreCase) >= 0) pending.Add(id);
                }
                var d = ReadState();
                d["checked"] = DateTime.Now.ToString("o");
                d["pending"] = string.Join(",", pending);
                WriteState(d);
                string r = pending.Count == 0 ? "Prerequisites are up to date." : "Updates found for " + string.Join(", ", pending) + "; they are installed at the next start of RogControl.";
                Log.Info("Prerequisite check with winget: " + r);
                return r;
            }
            catch (Exception ex) { return "Prerequisite check failed: " + ex.Message; }
            finally { Interlocked.Exchange(ref _busy, 0); }
        }
    }
}
