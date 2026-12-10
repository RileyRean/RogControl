using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace RogControl.Launcher
{
    // A prerequisite RogControl needs, installed and kept up to date with winget.
    class Prereq
    {
        public string WingetId;
        public string Name;
        public Func<string> Installed; // installed version text, or null when missing
    }

    static class Program
    {
        const string AppExe = "RogControl.App.exe";
        const string SingleInstance = "RogControl_SingleInstance";
        const string StarterInstance = "RogControl_Starter";
        // The .NET major version RogControl.App is built for. Change it together with the TargetFramework in RogControl.csproj.
        const int DotnetMajor = 10;
        const string DotnetDownload = "https://dotnet.microsoft.com/download/dotnet/10.0";

        static string DataDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RogControl"); } }
        static string StatePath { get { return Path.Combine(DataDir, "prerequisites.txt"); } }

        static Prereq[] List()
        {
            return new[]
            {
                new Prereq { WingetId = "Microsoft.DotNet.DesktopRuntime." + DotnetMajor, Name = ".NET " + DotnetMajor + " Desktop Runtime", Installed = DesktopRuntime },
                new Prereq { WingetId = "namazso.PawnIO", Name = "PawnIO driver (CPU sensors, undervolt)", Installed = PawnIo }
            };
        }

        [STAThread]
        static int Main(string[] args)
        {
            // One starter at a time: a second one (autostart and a click, or two clicks) ends at once, so winget never runs
            // twice and the app is started once.
            bool first;
            using (var m = new Mutex(true, StarterInstance, out first))
            {
                if (!first) { Log("INFO", "Another starter is already running; this one ends"); return 0; }
                try { return Run(args); }
                finally { m.ReleaseMutex(); }
            }
        }

        static int Run(string[] args)
        {
            // A Task Scheduler task without a priority runs at below normal, and winget and the app would inherit it.
            try
            {
                using (var me = Process.GetCurrentProcess())
                    if (me.PriorityClass == ProcessPriorityClass.BelowNormal || me.PriorityClass == ProcessPriorityClass.Idle) me.PriorityClass = ProcessPriorityClass.Normal;
            }
            catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            string app = Path.Combine(dir, AppExe);
            bool force = args.Contains("--prereqs-now");
            var pass = args.Where(a => a != "--prereqs-now" && !a.StartsWith("--wait-pid=")).ToArray();

            // 'Check now' from the app: wait until the app has closed, so no file or driver of a prerequisite is in use.
            string waitArg = args.FirstOrDefault(a => a.StartsWith("--wait-pid="));
            int waitPid;
            if (waitArg != null && int.TryParse(waitArg.Substring(11), out waitPid)) WaitForExit(waitPid);

            // RogControl already runs: hand over to it (it ends itself as a second instance). Nothing is installed while it runs.
            if (AppRunning()) return Start(app, pass);

            try { EnsurePrerequisites(force); }
            catch (Exception ex) { Log("ERROR", "Prerequisite check failed: " + ex.Message); }

            if (DesktopRuntime() == null)
            {
                Log("ERROR", ".NET " + DotnetMajor + " Desktop Runtime is missing; RogControl cannot start");
                string prev = dir.TrimEnd('\\') + ".previous";
                var r = MessageBox.Show(
                    "RogControl needs the .NET " + DotnetMajor + " Desktop Runtime (x64), and it could not be installed automatically." + Environment.NewLine + Environment.NewLine
                    + "Install it with this command in a terminal:" + Environment.NewLine
                    + "winget install Microsoft.DotNet.DesktopRuntime." + DotnetMajor + Environment.NewLine + Environment.NewLine
                    + "or download it from " + DotnetDownload + ", then start RogControl again."
                    + (Directory.Exists(prev) ? Environment.NewLine + Environment.NewLine + "The previous RogControl version is kept in " + prev + "." : "")
                    + Environment.NewLine + Environment.NewLine + "Open the download page now?",
                    "RogControl", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (r == DialogResult.Yes) { try { Process.Start(DotnetDownload); } catch { } }
                return 1;
            }
            return Start(app, pass);
        }

        static int Start(string app, string[] args)
        {
            if (!File.Exists(app))
            {
                MessageBox.Show(AppExe + " was not found next to RogControl.exe. Download RogControl again from the release page.", "RogControl", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 2;
            }
            try
            {
                var psi = new ProcessStartInfo(app, string.Join(" ", args.Select(Quote))) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(app) };
                Process.Start(psi);
                return 0;
            }
            catch (Exception ex)
            {
                Log("ERROR", "Could not start " + AppExe + ": " + ex.Message);
                MessageBox.Show("RogControl could not be started: " + ex.Message, "RogControl", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 3;
            }
        }

        static string Quote(string a) { return a.IndexOf(' ') >= 0 ? "\"" + a + "\"" : a; }

        static bool AppRunning()
        {
            Mutex m;
            if (!Mutex.TryOpenExisting(SingleInstance, out m)) return false;
            m.Dispose();
            return true;
        }

        static void WaitForExit(int pid)
        {
            try
            {
                using (var p = Process.GetProcessById(pid)) p.WaitForExit(30000);
            }
            catch { }
            for (int i = 0; i < 30 && AppRunning(); i++) Thread.Sleep(500);
        }

        // ---------- what is installed ----------

        static string DesktopRuntime()
        {
            string pf = Environment.GetEnvironmentVariable("ProgramW6432");
            if (string.IsNullOrEmpty(pf)) pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string desk = Path.Combine(pf, "dotnet", "shared", "Microsoft.WindowsDesktop.App");
            string core = Path.Combine(pf, "dotnet", "shared", "Microsoft.NETCore.App");
            string d = Highest(desk), c = Highest(core);
            return d != null && c != null ? d : null;
        }

        static string Highest(string folder)
        {
            if (!Directory.Exists(folder)) return null;
            Version best = null;
            string text = null;
            foreach (var sub in Directory.GetDirectories(folder))
            {
                string n = Path.GetFileName(sub);
                if (!n.StartsWith(DotnetMajor + ".")) continue;
                Version v;
                if (!Version.TryParse(n.Split('-')[0], out v)) continue;
                if (best == null || v > best) { best = v; text = n; }
            }
            return text;
        }

        static string PawnIo()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO"))
                    if (k != null) return "installed";
            }
            catch { }
            return null;
        }

        // ---------- winget ----------

        static int Winget(string args, int timeoutMs, out string output)
        {
            output = "";
            foreach (var exe in new[] { "winget", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe") })
            {
                try
                {
                    var psi = new ProcessStartInfo(exe, args)
                    {
                        UseShellExecute = false, CreateNoWindow = true,
                        RedirectStandardOutput = true, RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8
                    };
                    using (var p = Process.Start(psi))
                    {
                        var so = p.StandardOutput.ReadToEndAsync();
                        var se = p.StandardError.ReadToEndAsync();
                        if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } output = "timeout"; return -1; }
                        p.WaitForExit();
                        output = Clean(so.Result + " " + se.Result);
                        return p.ExitCode;
                    }
                }
                catch (System.ComponentModel.Win32Exception) { continue; }
            }
            output = "winget was not found (install 'App Installer' from the Microsoft Store)";
            return -2;
        }

        // winget draws progress bars with carriage returns and block characters; keep the readable words for the log.
        static string Clean(string s)
        {
            s = Regex.Replace(s ?? "", @"[▀-▟\-\\/|]{3,}|\r", " ");
            s = Regex.Replace(s, @"\s+", " ").Trim();
            return s.Length > 400 ? s.Substring(s.Length - 400) : s;
        }

        const string Common = " --exact --source winget --accept-source-agreements --disable-interactivity";

        static bool UpdateAvailable(Prereq p)
        {
            string o;
            int c = Winget("list --id " + p.WingetId + Common + " --upgrade-available", 90000, out o);
            // winget answers 0 and lists the package only when a newer version is available.
            return c == 0 && o.IndexOf(p.WingetId, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // ---------- the check ----------

        static bool AutoUpdateOn()
        {
            try
            {
                string f = Path.Combine(DataDir, "settings.json");
                if (!File.Exists(f)) return true;
                var m = Regex.Match(File.ReadAllText(f), "\"PrereqAutoUpdate\"\\s*:\\s*(true|false)", RegexOptions.IgnoreCase);
                return !m.Success || m.Groups[1].Value.ToLowerInvariant() == "true";
            }
            catch { return true; }
        }

        // prerequisites.txt: checked=<time>, pending=<ids>, <id>=<version>. The app looks for updates once a day while it runs
        // and writes them as 'pending'; the starter installs them here, so a start is never held up by the daily check.
        static Dictionary<string, string> State()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(StatePath))
                    foreach (var line in File.ReadAllLines(StatePath))
                    {
                        int i = line.IndexOf('=');
                        if (i > 0) d[line.Substring(0, i)] = line.Substring(i + 1);
                    }
            }
            catch { }
            return d;
        }

        static DateTime LastCheck()
        {
            string v;
            DateTime t;
            return State().TryGetValue("checked", out v) && DateTime.TryParse(v, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out t) ? t : DateTime.MinValue;
        }

        static List<string> PendingIds()
        {
            string v;
            return State().TryGetValue("pending", out v) ? v.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToList() : new List<string>();
        }

        static void EnsurePrerequisites(bool force)
        {
            var list = List();
            var missing = list.Where(p => p.Installed() == null).ToList();
            bool auto = AutoUpdateOn();
            // Updates the app found (installed without asking winget again), or a full check when asked for or when the app
            // has not checked for two weeks (for example because it never ran long enough).
            var ids = PendingIds();
            var pending = auto ? list.Where(p => p.Installed() != null && ids.Contains(p.WingetId, StringComparer.OrdinalIgnoreCase)).ToList() : new List<Prereq>();
            bool fullCheck = force || (auto && (DateTime.Now - LastCheck()).TotalDays >= 14);
            if (missing.Count == 0 && pending.Count == 0 && !fullCheck) return;

            var ui = new Progress();
            var work = new Thread(() =>
            {
                try { Work(ui, list, missing, pending, fullCheck, force); }
                catch (Exception ex) { Log("ERROR", "Prerequisite check failed: " + ex.Message); }
                finally { ui.Done(); }
            }) { IsBackground = true };
            ui.Shown += (s, e) => work.Start();
            Application.Run(ui);
        }

        // Runs on a background thread; the window only becomes visible when something is installed.
        static void Work(Progress ui, Prereq[] list, List<Prereq> missing, List<Prereq> pending, bool fullCheck, bool force)
        {
            foreach (var p in missing)
            {
                ui.Say("Installing " + p.Name + " with winget...", true);
                string o;
                int c = Winget("install --id " + p.WingetId + Common + " --silent --accept-package-agreements", 15 * 60000, out o);
                string now = p.Installed();
                Log(now != null ? "INFO" : "WARN", "Prerequisite " + p.Name + (now != null ? " installed (" + now + ")" : " NOT installed") + " - winget exit " + c + ": " + o);
            }
            if (pending.Count == 0 && !fullCheck) return;
            var updated = new List<string>();
            foreach (var p in list)
            {
                if (p.Installed() == null) continue;
                bool known = pending.Contains(p);
                if (!known && !fullCheck) continue;
                if (!known)
                {
                    ui.Say("Checking " + p.Name + " for updates...", force);
                    if (!UpdateAvailable(p)) continue;
                }
                ui.Say("Updating " + p.Name + " with winget...", true);
                string before = p.Installed(), o;
                int c = Winget("upgrade --id " + p.WingetId + Common + " --silent --accept-package-agreements", 15 * 60000, out o);
                Log(c == 0 ? "INFO" : "WARN", "Prerequisite " + p.Name + " update (was " + before + ", now " + (p.Installed() ?? "missing") + ") - winget exit " + c + ": " + o);
                if (c == 0) updated.Add(p.Name);
            }
            var sb = new StringBuilder();
            sb.AppendLine("checked=" + DateTime.Now.ToString("o"));
            sb.AppendLine("pending=");
            foreach (var p in list) sb.AppendLine(p.WingetId + "=" + (p.Installed() ?? "missing"));
            try { Directory.CreateDirectory(DataDir); File.WriteAllText(StatePath, sb.ToString()); } catch { }
            Log("INFO", "Prerequisites checked with winget: " + (updated.Count == 0 ? "all up to date" : "updated " + string.Join(", ", updated)));
        }

        // Writes into RogControl's own log, in the same format; the app is not running at this point.
        static void Log(string level, string m)
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                File.AppendAllText(Path.Combine(DataDir, "log.txt"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [" + level + "] Starter: " + m + Environment.NewLine);
            }
            catch { }
        }
    }

    // A small window that says what is being installed, so a first start or an update does not look frozen.
    // It stays invisible while winget only checks for updates.
    class Progress : Form
    {
        readonly Label _text = new Label { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(14, 0, 14, 0) };
        volatile bool _done;

        // Never takes the focus away from what the user is doing; it only becomes visible while something is installed.
        protected override bool ShowWithoutActivation { get { return true; } }

        public Progress()
        {
            Text = "RogControl";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(460, 90);
            BackColor = Color.FromArgb(36, 36, 36);
            ForeColor = Color.FromArgb(230, 230, 230);
            Font = new Font("Segoe UI", 10f);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            Opacity = 0;
            ShowInTaskbar = false;
            Controls.Add(_text);
            Controls.Add(new ProgressBar { Style = ProgressBarStyle.Marquee, Dock = DockStyle.Bottom, Height = 6 });
            FormClosing += (s, e) => { if (!_done) e.Cancel = true; };
        }

        public void Say(string t, bool show)
        {
            if (!IsHandleCreated) return;
            BeginInvoke(new Action(() =>
            {
                _text.Text = t + Environment.NewLine + "RogControl starts when this is done.";
                if (show && Opacity < 1) { Opacity = 1; ShowInTaskbar = true; }
            }));
        }

        public void Done()
        {
            _done = true;
            if (IsHandleCreated) BeginInvoke(new Action(Close));
        }
    }
}
