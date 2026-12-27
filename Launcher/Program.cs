using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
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
        const string StarterInstance = "RogControl_Starter";
        // The .NET major version RogControl.App is built for. Change it together with the TargetFramework in RogControl.csproj.
        const int DotnetMajor = 10;
        const string DotnetDownload = "https://dotnet.microsoft.com/download/dotnet/10.0";

        static readonly SecurityIdentifier Admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        static readonly SecurityIdentifier SystemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        static readonly SecurityIdentifier UsersSid = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        static readonly SecurityIdentifier CreatorOwner = new SecurityIdentifier(WellKnownSidType.CreatorOwnerSid, null);
        static readonly SecurityIdentifier TrustedInstaller = new SecurityIdentifier("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");

        // Set by the autostart task and the updater: nobody started this by hand, so no winget from the user's PATH.
        static bool _unattended;

        static readonly object DataGate = new object();
        static bool _dataChecked;
        static string _data;

        // %ProgramData%\RogControl, the app's data folder (Services/SecureFolder.cs): only Administrators and SYSTEM have access.
        // Created admin-only when missing; used only while it is a real folder (no link) owned by Administrators or SYSTEM.
        // Otherwise null and the starter reads and writes nothing there (the app renames such a folder and makes a new one).
        // The app copies the data of older versions from %APPDATA%\RogControl.
        static string DataDir
        {
            get
            {
                lock (DataGate)
                {
                    if (!_dataChecked) { _dataChecked = true; _data = SecureData(); }
                    return _data;
                }
            }
        }

        static string StatePath { get { return DataDir == null ? null : Path.Combine(DataDir, "prerequisites.txt"); } }

        static DirectorySecurity AdminOnly()
        {
            var ds = new DirectorySecurity();
            ds.SetAccessRuleProtection(true, false);
            foreach (var sid in new[] { Admins, SystemSid })
                ds.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            ds.SetOwner(Admins);
            return ds;
        }

        static string SecureData()
        {
            try
            {
                string root = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                if (IsLink(root)) return null;
                string dir = Path.Combine(root, "RogControl");
                var di = new DirectoryInfo(dir);
                if (!di.Exists)
                {
                    if (File.Exists(dir)) return null;
                    di.Create(AdminOnly());
                    di.Refresh();
                }
                if ((di.Attributes & FileAttributes.ReparsePoint) != 0) return null;
                var o = di.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier));
                if (o == null || (!o.Equals(Admins) && !o.Equals(SystemSid))) return null;
                di.SetAccessControl(AdminOnly());
                return dir;
            }
            catch { return null; }
        }

        static bool IsLink(string path) { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }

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
            // twice and the app is started once. Any program of the user can create or lock this name, so a taken name only
            // ends this start when another starter really runs.
            Mutex m = null;
            bool first = false;
            string why = "already exists";
            try { m = new Mutex(true, StarterInstance, out first); }
            // No access, or the name belongs to something that is not a mutex.
            catch (Exception ex) { why = "cannot be opened (" + ex.GetType().Name + ": " + ex.Message + ")"; }
            try
            {
                if (!first)
                {
                    if (OtherStarterRuns()) { Log("INFO", "Another starter is already running; this one ends"); return 0; }
                    Log("WARN", "Mutex " + StarterInstance + " " + why + ", but no other starter runs: another program holds it. Starting anyway");
                }
                return Run(args);
            }
            finally
            {
                if (first) m.ReleaseMutex();
                if (m != null) m.Dispose();
            }
        }

        // Another process of this very program file in this session (the mutex is per session). One that cannot be read is not
        // counted: it is ending, or it is not this starter.
        static bool OtherStarterRuns()
        {
            using (var me = Process.GetCurrentProcess())
            {
                string self = Path.GetFullPath(me.MainModule.FileName);
                foreach (var p in Process.GetProcessesByName(me.ProcessName))
                    using (p)
                    {
                        try { if (p.Id != me.Id && p.SessionId == me.SessionId && string.Equals(Path.GetFullPath(p.MainModule.FileName), self, StringComparison.OrdinalIgnoreCase)) return true; }
                        catch (Exception ex) { Log("INFO", "Process " + p.Id + " with the starter's name could not be read: " + ex.Message); }
                    }
            }
            return false;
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
            _unattended = args.Contains("--unattended");
            var pass = args.Where(a => a != "--prereqs-now" && a != "--unattended" && !a.StartsWith("--wait-pid=")).ToArray();

            // 'Check now' from the app: wait until the app has closed, so no file or driver of a prerequisite is in use.
            string waitArg = args.FirstOrDefault(a => a.StartsWith("--wait-pid="));
            int waitPid;
            if (waitArg != null && int.TryParse(waitArg.Substring(11), out waitPid)) WaitForExit(waitPid, app);

            CheckProgramFolder(dir);
            UpdateInstalledVersion(dir, app);

            // RogControl already runs: hand over to it (it ends itself as a second instance). Nothing is installed while it runs.
            if (AppRunning(app)) return Start(app, pass);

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
                // Through Explorer, so the browser does not run as administrator.
                if (r == DialogResult.Yes) { try { Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "\"" + DotnetDownload + "\""); } catch { } }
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
                CleanEnvironment(psi);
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

        // One argument as CommandLineToArgvW (and the .NET runtime) splits it again: quoted when it is empty or holds a space,
        // tab, newline or quote; backslashes before a quote and at the end are doubled, quotes are escaped with a backslash.
        static string Quote(string a)
        {
            if (a == null) a = "";
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0) return a;
            var sb = new StringBuilder("\"");
            for (int i = 0; i < a.Length; i++)
            {
                int slashes = 0;
                while (i < a.Length && a[i] == '\\') { slashes++; i++; }
                if (i == a.Length) { sb.Append('\\', slashes * 2); break; }
                if (a[i] == '"') sb.Append('\\', slashes * 2 + 1).Append('"');
                else sb.Append('\\', slashes).Append(a[i]);
            }
            return sb.Append('"').ToString();
        }

        // Variables from the user's environment that make .NET load code into a process (startup hooks, profilers) or change
        // how its runtime works. The app and winget run as administrator, so they start without them.
        static void CleanEnvironment(ProcessStartInfo psi)
        {
            var drop = psi.EnvironmentVariables.Keys.Cast<string>().Where(k => new[] { "DOTNET_", "CORECLR_", "COR_", "COMPlus_" }.Any(x => k.StartsWith(x, StringComparison.OrdinalIgnoreCase))).ToList();
            foreach (var k in drop) psi.EnvironmentVariables.Remove(k);
            if (drop.Count > 0) Log("INFO", "Not passed on to " + Path.GetFileName(psi.FileName) + ": " + string.Join(", ", drop));
        }

        // The app's single-instance mutex (App.SingleInstanceName): per session and user.
        static string SingleInstanceName()
        {
            using (var id = WindowsIdentity.GetCurrent()) return @"Local\RogControl_SingleInstance_" + id.User.Value;
        }

        static bool AppRunning(string app)
        {
            Mutex m;
            try
            {
                if (!Mutex.TryOpenExisting(SingleInstanceName(), out m)) return false;
                m.Dispose();
            }
            catch (UnauthorizedAccessException) { }
            // Any program of the same user can take that name: it counts only while RogControl.App really runs from this folder.
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(AppExe)))
                using (p)
                {
                    try { if (string.Equals(Path.GetFullPath(p.MainModule.FileName), Path.GetFullPath(app), StringComparison.OrdinalIgnoreCase)) return true; }
                    catch { return true; }
                }
            return false;
        }

        static void WaitForExit(int pid, string app)
        {
            try
            {
                using (var p = Process.GetProcessById(pid)) p.WaitForExit(30000);
            }
            catch { }
            for (int i = 0; i < 30 && AppRunning(app); i++) Thread.Sleep(500);
        }

        // ---------- program folder ----------

        // The autostart task runs RogControl.exe as administrator without asking, so nobody but administrators may change the
        // program folder. A folder made under C:\ (or another drive) lets every user change it. Such a folder is locked down
        // when it holds only RogControl (the updater's rule); otherwise, and when a folder above it can be renamed by a user,
        // a message asks to move RogControl into a folder of its own.
        static void CheckProgramFolder(string dir)
        {
            try
            {
                string full = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar);
                string above = PathProblem(full);
                string writer = TreeWriter(full, 0);
                string why = above;
                if (writer != null)
                {
                    string notOwn = NotOwnFolder(full);
                    if (notOwn != null) why = writer + " can change it, and it is not a folder of RogControl's own (" + notOwn + "), so its access rights were left as they are";
                    else
                    {
                        int n = LockDown(full);
                        string still = TreeWriter(full, 0);
                        Log(still == null ? "INFO" : "WARN", "Program folder " + full + " could be changed by " + writer + "; access set to Administrators and SYSTEM full control, Users read and execute, owner Administrators (" + n + " entries)" + (still == null ? "" : ", but " + still + " can still change it"));
                        if (still != null && why == null) why = still + " can change it, also after its access rights were reset";
                    }
                }
                if (why == null) return;
                Log("WARN", "Program folder " + full + " is not safe: " + why);
                MessageBox.Show("RogControl runs as administrator, also when Windows starts, but other programs can change its program folder" + Environment.NewLine + full + Environment.NewLine + Environment.NewLine
                    + "Reason: " + why + "." + Environment.NewLine + Environment.NewLine
                    + "Install RogControl with RogControl-Setup.exe from the release page, or move it into a folder of its own that only administrators can change, for example C:\\Program Files\\RogControl, and start it from there (Start with Windows follows it)." + Environment.NewLine + Environment.NewLine
                    + "RogControl starts now anyway.", "RogControl", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (Exception ex) { Log("WARN", "Program folder check failed: " + ex.Message); }
        }

        const int GenericAll = 0x10000000, GenericWrite = 0x40000000;
        const FileSystemRights WriteRights = FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteExtendedAttributes
            | FileSystemRights.WriteAttributes | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles
            | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;

        static bool Trusted(IdentityReference id)
        {
            var sid = id as SecurityIdentifier;
            return sid != null && (sid.Equals(Admins) || sid.Equals(SystemSid) || sid.Equals(TrustedInstaller));
        }

        static string Name(IdentityReference id)
        {
            if (id == null) return "nobody";
            try { return id.Translate(typeof(NTAccount)).Value; } catch { return id.Value; }
        }

        // Who other than Administrators, SYSTEM, TrustedInstaller and CREATOR OWNER holds one of the rights (or owns it, which
        // allows changing its access); null when nobody. self: only entries that apply to this object, not only to its children.
        static string Writer(FileSystemSecurity sec, int rights, bool self, bool owner)
        {
            var o = sec.GetOwner(typeof(SecurityIdentifier));
            if (owner && !Trusted(o)) return Name(o) + " (owner)";
            foreach (FileSystemAccessRule r in sec.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (r.AccessControlType != AccessControlType.Allow || ((int)r.FileSystemRights & rights) == 0) continue;
                if (self && (r.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
                if (Trusted(r.IdentityReference) || r.IdentityReference.Equals(CreatorOwner)) continue;
                return Name(r.IdentityReference);
            }
            return null;
        }

        // The folder (including what its entries pass on to new files), then every file and folder in it; links are not followed.
        static string TreeWriter(string dir, int depth)
        {
            string w = Writer(Directory.GetAccessControl(dir), (int)WriteRights | GenericAll | GenericWrite, false, true);
            if (w != null) return w + (depth == 0 ? "" : " (" + dir + ")");
            if (depth > 8) return null;
            foreach (var f in Directory.GetFiles(dir))
            {
                if (IsLink(f)) continue;
                w = Writer(File.GetAccessControl(f), (int)WriteRights | GenericAll | GenericWrite, true, true);
                if (w != null) return w + " (" + Path.GetFileName(f) + ")";
            }
            foreach (var d in Directory.GetDirectories(dir))
            {
                if (IsLink(d)) continue;
                w = TreeWriter(d, depth + 1);
                if (w != null) return w;
            }
            return null;
        }

        // A link on the path, or a user who can rename the program folder or a folder above it (and put another one in its place).
        static string PathProblem(string full)
        {
            for (var d = new DirectoryInfo(full); d != null; d = d.Parent)
            {
                if ((d.Attributes & FileAttributes.ReparsePoint) != 0) return d.FullName + " is a link";
                if (d.FullName.TrimEnd(Path.DirectorySeparatorChar).Equals(full, StringComparison.OrdinalIgnoreCase)) continue;
                bool root = d.Parent == null;
                // On a parent: deleting children (renames the folder below); on a folder below the root: delete, access or owner changes.
                int rights = (int)FileSystemRights.DeleteSubdirectoriesAndFiles | GenericAll
                    | (root ? 0 : (int)(FileSystemRights.Delete | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership));
                string w = Writer(d.GetAccessControl(), rights, true, !root);
                if (w != null) return w + " can rename or replace " + d.FullName + " or the folders in it";
            }
            return null;
        }

        static readonly string[] ExeTypes = { ".exe", ".msi", ".com", ".bat", ".cmd", ".ps1", ".vbs", ".lnk" };
        static readonly string[] BuildTypes = { ".dll", ".pdb", ".json", ".config" };

        // The updater's InstallFolderProblem (Services/UpdateService.cs) without a release to compare with: not a drive root or a
        // Windows or user folder, no link, no program file but RogControl's, no folder but runtimes and language folders, at
        // most 3 other files (RogControl's own are .dll, .pdb, .json and .config). Null when it looks like RogControl's own folder.
        static string NotOwnFolder(string full)
        {
            string root = (Path.GetPathRoot(full) ?? "").TrimEnd(Path.DirectorySeparatorChar);
            if (full.Length <= root.Length) return "it is the root of a drive";
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var known = new[]
            {
                home, Path.Combine(home, "Downloads"),
                Environment.GetFolderPath(Environment.SpecialFolder.Desktop), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.System), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetEnvironmentVariable("ProgramW6432") ?? "", Path.GetTempPath()
            };
            if (known.Any(k => k.Length > 0 && string.Equals(k.TrimEnd(Path.DirectorySeparatorChar), full, StringComparison.OrdinalIgnoreCase)))
                return "it is a Windows or user folder";
            var cultures = new HashSet<string>(System.Globalization.CultureInfo.GetCultures(System.Globalization.CultureTypes.AllCultures).Select(c => c.Name).Where(n => n.Length > 0), StringComparer.OrdinalIgnoreCase);
            foreach (var d in Directory.GetDirectories(full))
            {
                string n = Path.GetFileName(d);
                if (IsLink(d)) return "it contains the link '" + n + "'";
                if (n.Equals("runtimes", StringComparison.OrdinalIgnoreCase) || cultures.Contains(n)) continue;
                return "it contains the folder '" + n + "', which is not part of RogControl";
            }
            var foreign = new List<string>();
            foreach (var f in Directory.GetFiles(full))
            {
                string n = Path.GetFileName(f), ext = Path.GetExtension(n);
                if (IsLink(f)) return "it contains the link '" + n + "'";
                if (n.Equals("RogControl.exe", StringComparison.OrdinalIgnoreCase) || n.Equals(AppExe, StringComparison.OrdinalIgnoreCase)
                    || n.Equals("RogControl.Autostart.exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (ExeTypes.Contains(ext, StringComparer.OrdinalIgnoreCase)) return "it contains the program file '" + n + "', which is not part of RogControl";
                if (!BuildTypes.Contains(ext, StringComparer.OrdinalIgnoreCase)) foreign.Add(n);
            }
            if (foreign.Count > 3) return "it contains " + foreign.Count + " files that are not part of RogControl (" + string.Join(", ", foreign.Take(5)) + (foreign.Count > 5 ? ", ..." : "") + ")";
            return null;
        }

        // Owner Administrators; Administrators and SYSTEM full control, Users read and execute; nothing inherited from above.
        // Everything inside gets owner Administrators and only what it inherits from the folder. Returns the number of entries.
        static int LockDown(string full)
        {
            var ds = new DirectorySecurity();
            ds.SetOwner(Admins);
            ds.SetAccessRuleProtection(true, false);
            const InheritanceFlags All = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            ds.AddAccessRule(new FileSystemAccessRule(Admins, FileSystemRights.FullControl, All, PropagationFlags.None, AccessControlType.Allow));
            ds.AddAccessRule(new FileSystemAccessRule(SystemSid, FileSystemRights.FullControl, All, PropagationFlags.None, AccessControlType.Allow));
            ds.AddAccessRule(new FileSystemAccessRule(UsersSid, FileSystemRights.ReadAndExecute, All, PropagationFlags.None, AccessControlType.Allow));
            Directory.SetAccessControl(full, ds);
            return 1 + ResetInside(full, 0);
        }

        static int ResetInside(string dir, int depth)
        {
            int n = 0;
            foreach (var f in Directory.GetFiles(dir))
            {
                if (IsLink(f)) continue;
                var fs = new FileSecurity();
                fs.SetOwner(Admins);
                fs.SetAccessRuleProtection(false, false);
                File.SetAccessControl(f, fs);
                n++;
            }
            if (depth > 8) return n;
            foreach (var d in Directory.GetDirectories(dir))
            {
                if (IsLink(d)) continue;
                var ds = new DirectorySecurity();
                ds.SetOwner(Admins);
                ds.SetAccessRuleProtection(false, false);
                Directory.SetAccessControl(d, ds);
                n += 1 + ResetInside(d, depth + 1);
            }
            return n;
        }

        // After an in-app update of a copy that RogControl-Setup.exe installed, 'Installed apps' in Windows would keep showing the
        // installer's version. The key is AppId in Installer/RogControl.iss plus Inno Setup's '_is1'.
        static void UpdateInstalledVersion(string dir, string app)
        {
            try
            {
                using (var hk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var k = hk.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\RogControl_is1", true))
                {
                    if (k == null || !File.Exists(app)) return;
                    string at = k.GetValue("InstallLocation") as string;
                    if (string.IsNullOrEmpty(at) || !string.Equals(Path.GetFullPath(at).TrimEnd('\\'), Path.GetFullPath(dir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;
                    var fv = FileVersionInfo.GetVersionInfo(app);
                    string v = fv.FileMajorPart + "." + fv.FileMinorPart + "." + fv.FileBuildPart + "." + fv.FilePrivatePart;
                    if (v == "0.0.0.0" || v == k.GetValue("DisplayVersion") as string) return;
                    k.SetValue("DisplayVersion", v);
                    k.SetValue("MajorVersion", fv.FileMajorPart, RegistryValueKind.DWord);
                    k.SetValue("MinorVersion", fv.FileMinorPart, RegistryValueKind.DWord);
                    k.SetValue("VersionMajor", fv.FileMajorPart, RegistryValueKind.DWord);
                    k.SetValue("VersionMinor", fv.FileMinorPart, RegistryValueKind.DWord);
                    Log("INFO", "Version in Installed apps set to " + v);
                }
            }
            catch (Exception ex) { Log("WARN", "Version in Installed apps not updated: " + ex.Message); }
        }

        // ---------- what is installed ----------

        // The 64-bit Program Files folder. Not from %ProgramW6432% or %ProgramFiles%: the user who starts the program can set
        // those. The starter is AnyCPU without Prefer32Bit, so it runs 64-bit on 64-bit Windows and the shell folder is the
        // right one; a 32-bit process reads ProgramFilesDir from the 64-bit registry view of HKLM.
        static string ProgramFiles64()
        {
            if (Environment.Is64BitProcess || !Environment.Is64BitOperatingSystem) return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            try
            {
                using (var hk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var k = hk.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion"))
                {
                    string v = k == null ? null : k.GetValue("ProgramFilesDir", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                    if (!string.IsNullOrEmpty(v) && v.IndexOf('%') < 0 && Path.IsPathRooted(v)) return v;
                }
            }
            catch { }
            return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        }

        static string DesktopRuntime()
        {
            string pf = ProgramFiles64();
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

        // winget.exe from the App Installer package folder under %ProgramFiles%\WindowsApps (owned by TrustedInstaller), found
        // through the machine-wide package list in HKLM; the highest version wins. Same code as PrerequisiteService.WingetPath.
        static string PackageWinget()
        {
            const string Key = @"SOFTWARE\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\PackageRepository\Packages";
            string pf = ProgramFiles64();
            string apps = Path.Combine(pf, "WindowsApps") + Path.DirectorySeparatorChar;
            Version best = null;
            string found = null;
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(Key))
                {
                    if (k == null) return null;
                    foreach (var name in k.GetSubKeyNames())
                    {
                        // Microsoft.DesktopAppInstaller_<version>_x64__8wekyb3d8bbwe
                        var p = name.Split('_');
                        Version v;
                        if (p.Length != 5 || p[0] != "Microsoft.DesktopAppInstaller" || p[2] != "x64" || p[3].Length != 0 || p[4] != "8wekyb3d8bbwe" || !Version.TryParse(p[1], out v)) continue;
                        string dir;
                        using (var sub = k.OpenSubKey(name)) dir = sub == null ? null : sub.GetValue("Path") as string;
                        if (string.IsNullOrEmpty(dir)) continue;
                        dir = Path.GetFullPath(dir);
                        if (!dir.StartsWith(apps, StringComparison.OrdinalIgnoreCase)) continue;
                        string exe = Path.Combine(dir, "winget.exe");
                        if (File.Exists(exe) && (best == null || v > best)) { best = v; found = exe; }
                    }
                }
            }
            catch { }
            return found;
        }

        static string[] _winget;

        // The package's winget. Only when that is not found, the user started RogControl by hand and the starter does not run
        // elevated, also the winget on the user's PATH, which any program of the user could replace. The starter's manifest asks
        // for administrator rights, so in practice that fallback is never used: an elevated process never runs a program
        // that a user without administrator rights can replace.
        static string[] WingetCandidates()
        {
            if (_winget != null) return _winget;
            string pkg = PackageWinget();
            if (pkg != null) _winget = new[] { pkg };
            else if (_unattended || Elevated()) { _winget = new string[0]; Log("WARN", "winget of the App Installer package not found; the winget on the user's PATH is never used by the starter running as administrator or unattended"); }
            else { _winget = new[] { "winget", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe") }; Log("WARN", "winget of the App Installer package not found; using the winget on the user's PATH (started by hand)"); }
            return _winget;
        }

        static bool Elevated()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent()) return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return true; }
        }

        static int Winget(string args, int timeoutMs, out string output)
        {
            output = "";
            foreach (var exe in WingetCandidates())
            {
                try
                {
                    var psi = new ProcessStartInfo(exe, args)
                    {
                        UseShellExecute = false, CreateNoWindow = true,
                        RedirectStandardOutput = true, RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8
                    };
                    CleanEnvironment(psi);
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
            output = "winget was not found (install or update 'App Installer' from the Microsoft Store)";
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
                if (DataDir == null) return true;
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
                if (StatePath != null && File.Exists(StatePath))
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
            // The first start after the move to %ProgramData% has no settings there yet (the app copies them over when it starts):
            // then the user's choice is unknown, so only what is missing is installed.
            // Without a trusted data folder (DataDir null) the choice is unknown too; missing prerequisites are still installed.
            string data = DataDir;
            bool settingsKnown = data != null && File.Exists(Path.Combine(data, "settings.json"));
            bool fullCheck = force || (settingsKnown && auto && (DateTime.Now - LastCheck()).TotalDays >= 14);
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
            try { if (StatePath != null) File.WriteAllText(StatePath, sb.ToString()); } catch { }
            Log("INFO", "Prerequisites checked with winget: " + (updated.Count == 0 ? "all up to date" : "updated " + string.Join(", ", updated)));
        }

        // Writes into RogControl's own log, in the same format; the app is not running at this point.
        static void Log(string level, string m)
        {
            try
            {
                string d = DataDir;
                if (d == null) return;
                File.AppendAllText(Path.Combine(d, "log.txt"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [" + level + "] Starter: " + m + Environment.NewLine);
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
