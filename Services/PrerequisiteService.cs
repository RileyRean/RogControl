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
        // winget's APPINSTALLER_CLI_ERROR_NO_APPLICATIONS_FOUND: 'list --upgrade-available' found no update.
        const int NoneFound = unchecked((int)0x8A150014);
        static Timer _timer;
        static int _busy;
        static DateTime _lastTry = DateTime.MinValue;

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
            // First look a few minutes after start, then every hour whether a day has passed; after an incomplete check, again after 6 hours.
            _timer = new Timer(_ => { if (e.Settings.PrereqAutoUpdate && (DateTime.Now - LastCheck()).TotalHours >= 24 && (DateTime.Now - _lastTry).TotalHours >= 6) Check(); }, null, TimeSpan.FromMinutes(3), TimeSpan.FromHours(1));
        }

        public static void Stop() { if (_timer != null) _timer.Dispose(); _timer = null; }

        // Asks winget which prerequisites have an update. Returns a short text for the log and the Prerequisites card.
        public static string Check()
        {
            if (Interlocked.Exchange(ref _busy, 1) == 1) return "A check is already running.";
            try
            {
                _lastTry = DateTime.Now;
                var pending = new List<string>();
                var unsure = new List<string>();
                foreach (var id in Ids)
                {
                    string o;
                    int c = Proc.Run("winget", "list --id " + id + Common + " --upgrade-available", out o, 120000);
                    if (c == -2) return "winget was not found; prerequisites are not checked (install 'App Installer' from the Microsoft Store).";
                    // 0 lists the package when an update exists; NoneFound means no update. Anything else (timeout, source error) is no answer.
                    if (c == 0 && o.IndexOf(id, StringComparison.OrdinalIgnoreCase) >= 0) pending.Add(id);
                    else if (c != 0 && c != NoneFound) unsure.Add(id + " (exit " + c + ")");
                }
                var d = ReadState();
                if (unsure.Count > 0)
                {
                    // Keep the time of the last complete check and the updates found before; add the new ones.
                    string old;
                    if (d.TryGetValue("pending", out old)) pending = pending.Union(old.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()), StringComparer.OrdinalIgnoreCase).ToList();
                    d["pending"] = string.Join(",", pending);
                    WriteState(d);
                    string u = "Prerequisite check incomplete, winget gave no answer for " + string.Join(", ", unsure) + (pending.Count > 0 ? "; pending: " + string.Join(", ", pending) : "") + ".";
                    Log.Warn(u);
                    return u;
                }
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
