using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RogControl.Models;

namespace RogControl.Services
{
    public class UpdateInfo
    {
        public bool Found;
        public bool Newer;
        public string Tag = "";
        public Version Latest;
        public string Notes = "";
        public string PageUrl = "";
        public string AssetName = "";
        public string AssetUrl = "";
        public string ShaUrl = "";
        // <zip>.sig: ECDSA P-256 signature (DER) of the zip, made by the release workflow; required when ReleaseKey.PublicKeyPem is set.
        public string SigUrl = "";
        // The tag has a pre-release label (v23.0.0-beta1) or GitHub marks the release as a pre-release: never offered.
        public bool PreRelease;
    }

    // Checks the latest GitHub Release of the configured repository and can install it.
    // Install: download the RogControl .zip asset and its .sha256 asset (required) into %ProgramData%\RogControl\update\<time>
    // (only Administrators and SYSTEM have access, because the script runs elevated), verify it (SHA-256, and when
    // ReleaseKey.PublicKeyPem is set also the required <zip>.sig ECDSA P-256 signature, before unpacking), extract it, check that the
    // program folder holds only RogControl files (InstallFolderProblem) and that no link is on its path or in <folder>.previous
    // (LinkProblem), then a small cmd script waits for this process to exit, backs the current folder up to a fresh admin-only
    // <folder>.previous, mirrors the new files into it (restoring .previous if that fails) and
    // starts RogControl.exe (the starter) again, which installs missing prerequisites with winget first. Nothing is downloaded or installed while dry run is on.
    public class UpdateService : IDisposable
    {
        static readonly HttpClient Api = Make(true);
        static readonly HttpClient Raw = Make(false);

        static HttpClient Make(bool follow)
        {
            var c = new HttpClient(new HttpClientHandler { AllowAutoRedirect = follow }) { Timeout = TimeSpan.FromMinutes(5) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("RogControl-Updater");
            if (follow) c.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
            return c;
        }

        readonly Engine _e;
        readonly Action _exit;
        Timer _timer;
        int _busyFlag;
        bool _busy { get { return Volatile.Read(ref _busyFlag) != 0; } }
        bool TryBusy() { return Interlocked.CompareExchange(ref _busyFlag, 1, 0) == 0; }
        void Idle() { Volatile.Write(ref _busyFlag, 0); }
        string _dlError = "";
        // After a check GitHub did not answer (offline, server error): the timer tries again after this time.
        DateTime _retryAt = DateTime.MinValue;
        // The release whose automatic install waits until the PC is free ("" = none), and the last check before it was found.
        string _waitTag = "";
        DateTime _waitLast;
        const string DryStopped = "Dry run was switched on: the update was not installed.";

        public string Status = "not checked";
        public UpdateInfo Latest;
        public event Action Changed;

        public UpdateService(Engine e, Action requestExit)
        {
            _e = e;
            _exit = requestExit;
        }

        public static Version Current
        {
            get
            {
                var asm = Assembly.GetEntryAssembly();
                return Norm(asm != null ? asm.GetName().Version : new Version(0, 0, 0, 0));
            }
        }

        public string CurrentText { get { return Current.ToString(); } }

        static Version Norm(Version v)
        {
            if (v == null) return new Version(0, 0, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
        }

        // Null when the staged RogControl.App.exe is the release the tag names and newer than the running version, else the reason.
        internal static string StagedVersionProblem(string appExe, Version tag, Version running)
        {
            if (tag == null) return "the release tag has no version number";
            Version got;
            try
            {
                var fv = FileVersionInfo.GetVersionInfo(appExe);
                got = Norm(new Version(fv.FileMajorPart, fv.FileMinorPart, fv.FileBuildPart, fv.FilePrivatePart));
            }
            catch (Exception ex) { return "the version of RogControl.App.exe in the zip could not be read (" + ex.Message + ")"; }
            if (got == new Version(0, 0, 0, 0)) return "RogControl.App.exe in the zip has no version number";
            if (got != Norm(tag)) return "the zip contains version " + got + ", but the release tag says " + Norm(tag);
            if (got <= Norm(running)) return "the zip contains version " + got + ", which is not newer than the running version " + Norm(running);
            return null;
        }

        public static TimeSpan Interval(AppSettings s)
        {
            int n = Math.Max(1, s.UpdateEvery);
            switch ((s.UpdateUnit ?? "days").ToLowerInvariant())
            {
                case "hours": return TimeSpan.FromHours(n);
                case "weeks": return TimeSpan.FromDays(7.0 * n);
                case "months": return TimeSpan.FromDays(30.0 * n);
                default: return TimeSpan.FromDays(n);
            }
        }

        bool Due()
        {
            var s = _e.Settings;
            return s.UpdateMode == "timer" && DateTime.UtcNow >= _retryAt && DateTime.Now - s.UpdateLastCheck >= Interval(s);
        }

        string Set(string m)
        {
            Status = m;
            Raise();
            return m;
        }

        void Raise()
        {
            var h = Changed;
            if (h != null) h();
        }

        public void Start()
        {
            _timer = new Timer(_ => { var t = TickAsync(); }, null, TimeSpan.FromSeconds(45), TimeSpan.FromMinutes(15));
        }

        public void Dispose()
        {
            if (_timer != null) _timer.Dispose();
            _timer = null;
        }

        async Task TickAsync()
        {
            try
            {
                bool waited = _waitTag.Length > 0 && _e.Settings.UpdateMode == "timer" && DateTime.UtcNow >= _retryAt;
                if (_busy || (!waited && !Due())) return;
                if (_waitTag.Length == 0) _waitLast = _e.Settings.UpdateLastCheck;
                var info = await CheckAsync();
                // No answer: a waiting install keeps waiting.
                if (!info.Found) return;
                bool known = _waitTag == info.Tag;
                _waitTag = "";
                if (!info.Newer) return;
                if (!known) Log.Info("Update available: " + info.Tag);
                if (!_e.Settings.UpdateAutoInstall) return;
                string why = Occupied();
                if (why == null)
                {
                    await InstallAsync(true);
                    why = _autoWaits;
                    if (why == null) return;
                }
                _waitTag = info.Tag;
                Set("Update " + info.Tag + " is installed later: " + why + ".");
                if (!known) Log.Info(Status);
                // This check does not count, so the timer comes back in 15 minutes, also after a restart of RogControl or the PC.
                _e.Settings.UpdateLastCheck = _waitLast;
                ConfigService.Save(_e.Settings);
            }
            catch (Exception ex) { Log.Warn("Update timer failed: " + ex.Message); }
        }

        // Why InstallAsync(true) stopped before it changed anything because the PC became busy, or null.
        string _autoWaits;

        // What an automatic install must not interrupt by restarting RogControl, or null.
        string Occupied()
        {
            if (_e.Game != null) return "a game is running";
            if (CoreTuner.Active) return "a processor test is running"; // the boost comparison too
            if (GpuTest.Active) return "a GPU test is running";
            if (IdleSaving.Active) return "the power comparison is running";
            if (SelfTestGate.FanTestRunning) return "the fan test is running";
            if (_e.Heavy != null) return "heavy work is running";
            if (_e.Installing != null) return "an installation is running";
            return DisplayService.FullScreenBusy();
        }

        // Asked again after every download: the user can switch dry run on while one runs.
        bool DryRunNow()
        {
            if (!_e.Settings.DryRun) return false;
            Log.Info("[DRYRUN] Update stopped: dry run was switched on meanwhile");
            return true;
        }

        static string Str(JsonElement e, string name)
        {
            JsonElement v;
            return e.TryGetProperty(name, out v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";
        }

        public async Task<UpdateInfo> CheckAsync()
        {
            var info = new UpdateInfo();
            if (!TryBusy()) { Set("Another update step is running."); return Latest ?? info; }
            var s = _e.Settings;
            // Only a real answer counts as checked, otherwise being offline once would skip a whole interval (up to months).
            bool answered = true;
            try
            {
                string repo = (s.UpdateRepo ?? "").Trim();
                if (!ValidRepo(repo)) { Set("Set the repository as owner/name first (letters, digits, '.', '_' and '-' only)."); return info; }
                Set("Checking " + repo + " ...");
                var req = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/" + repo + "/releases/latest");
                req.Headers.Accept.ParseAdd("application/vnd.github+json");
                if (!string.IsNullOrWhiteSpace(s.UpdateToken)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", s.UpdateToken.Trim());
                answered = false;
                using (var resp = await Api.SendAsync(req))
                {
                    string body = await resp.Content.ReadAsStringAsync();
                    answered = (int)resp.StatusCode < 500;
                    if (resp.StatusCode == HttpStatusCode.NotFound)
                    {
                        Set("No release found (404): the repository has no published release yet, or it is private and the access token is missing or has no access.");
                        return info;
                    }
                    if (!resp.IsSuccessStatusCode)
                    {
                        Set("GitHub answered " + (int)resp.StatusCode + " " + resp.ReasonPhrase);
                        return info;
                    }
                    Parse(body, info);
                }
                if (!info.Found) Set("The latest release has no usable version tag (use tags like v10.0.1).");
                else if (info.PreRelease) Set("The latest release " + info.Tag + " is a pre-release; only final releases are installed (installed " + CurrentText + ").");
                else if (info.Newer) Set("Update available: " + info.Tag + (info.AssetUrl.Length == 0 ? " (no RogControl .zip file attached yet)" : ""));
                else Set("Up to date (installed " + CurrentText + ", latest release " + info.Tag + ").");
            }
            catch (Exception ex)
            {
                Log.Warn("Update check failed: " + ex.Message);
                Set("Update check failed: " + ex.Message);
            }
            finally
            {
                if (answered) { s.UpdateLastCheck = DateTime.Now; _retryAt = DateTime.MinValue; ConfigService.Save(s); }
                else _retryAt = DateTime.UtcNow.AddHours(1);
                Latest = info;
                Idle();
                Raise();
            }
            return info;
        }

        // owner/name as GitHub allows them; anything else could point the request at another API path.
        static bool ValidRepo(string repo)
        {
            var parts = repo.Split('/');
            return parts.Length == 2 && parts.All(p => p.Length > 0 && p != "." && p != ".." && p.All(c => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-'));
        }

        static void Parse(string body, UpdateInfo info)
        {
            using (var doc = JsonDocument.Parse(body))
            {
                var root = doc.RootElement;
                info.Tag = Str(root, "tag_name");
                info.Notes = Str(root, "body");
                info.PageUrl = Str(root, "html_url");
                // v1.2, v1.2.3 or v1.2.3.4, optionally followed by +build metadata (ignored) or a -pre-release label. A pre-release
                // is skipped on purpose rather than read as its numeric prefix: Version has no pre-release ordering, so 23.0.0-beta1
                // would count as 23.0.0, install as the final version and then hide the real 23.0.0 (not newer than itself).
                // /releases/latest never returns releases GitHub marks as pre-releases; this also covers a beta tag on a normal release.
                var m = System.Text.RegularExpressions.Regex.Match(info.Tag.Trim(), @"^[vV]?(\d{1,9}(?:\.\d{1,9}){1,3})(?:\+[0-9A-Za-z.-]*)?(-.*)?$");
                Version v;
                if (m.Success && Version.TryParse(m.Groups[1].Value, out v))
                {
                    JsonElement pre;
                    info.PreRelease = m.Groups[2].Success || (root.TryGetProperty("prerelease", out pre) && pre.ValueKind == JsonValueKind.True);
                    info.Latest = Norm(v);
                    info.Found = true;
                    info.Newer = !info.PreRelease && info.Latest > Current;
                }
                JsonElement assets;
                if (root.TryGetProperty("assets", out assets) && assets.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in assets.EnumerateArray())
                    {
                        string name = Str(a, "name");
                        if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && name.IndexOf("RogControl", StringComparison.OrdinalIgnoreCase) >= 0 && info.AssetUrl.Length == 0)
                        {
                            info.AssetName = name;
                            info.AssetUrl = Str(a, "url");
                        }
                    }
                    if (info.AssetName.Length > 0)
                    {
                        foreach (var a in assets.EnumerateArray())
                        {
                            string n = Str(a, "name");
                            if (string.Equals(n, info.AssetName + ".sha256", StringComparison.OrdinalIgnoreCase)) info.ShaUrl = Str(a, "url");
                            else if (string.Equals(n, info.AssetName + ".sig", StringComparison.OrdinalIgnoreCase)) info.SigUrl = Str(a, "url");
                        }
                    }
                }
            }
        }

        static int _unsignedWarned;

        // Checks the release signature against ReleaseKey.PublicKeyPem before anything from the zip is unpacked.
        // Returns null when it is valid, else why not. The signature file must be small: a DER P-256 signature is at most 72 bytes.
        static string SignatureProblem(string zip, string sigFile)
        {
            var len = new FileInfo(sigFile).Length;
            if (len == 0 || len > 1024) return "the signature file has an unexpected size (" + len + " bytes)";
            byte[] sig = File.ReadAllBytes(sigFile);
            using (var key = ECDsa.Create())
            {
                try { key.ImportFromPem(ReleaseKey.PublicKeyPem); }
                catch (Exception ex) { return "the release key built into this version cannot be read (" + ex.Message + ")"; }
                if (key.KeySize != 256) return "the release key built into this version is not a P-256 key";
                using (var fs = File.OpenRead(zip))
                {
                    try
                    {
                        if (key.VerifyData(fs, sig, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)) return null;
                    }
                    catch (CryptographicException) { }
                }
            }
            return "the signature does not match the release key";
        }

        // Downloads a release asset. Private repositories answer with a redirect to a signed address; the token must not be sent there.
        async Task<bool> Download(string apiUrl, string token, string path)
        {
            string url = apiUrl;
            bool auth = true;
            for (int hop = 0; hop < 5; hop++)
            {
                var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Accept.ParseAdd("application/octet-stream");
                if (auth && TokenHost(url) && !string.IsNullOrWhiteSpace(token)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
                using (var resp = await Raw.SendAsync(req, HttpCompletionOption.ResponseHeadersRead))
                {
                    int code = (int)resp.StatusCode;
                    if (code >= 300 && code < 400 && resp.Headers.Location != null)
                    {
                        var next = resp.Headers.Location.IsAbsoluteUri ? resp.Headers.Location : new Uri(new Uri(url), resp.Headers.Location);
                        if (next.Scheme != Uri.UriSchemeHttps) { _dlError = "redirect to a non-https address refused"; return false; }
                        url = next.ToString();
                        auth = false;
                        continue;
                    }
                    if (!resp.IsSuccessStatusCode) { _dlError = "HTTP " + code + " " + resp.ReasonPhrase; return false; }
                    using (var fs = File.Create(path)) await resp.Content.CopyToAsync(fs);
                    return true;
                }
            }
            _dlError = "too many redirects";
            return false;
        }

        // The token goes only to GitHub itself over https, whatever address a release (or a changed repository) names.
        static bool TokenHost(string url)
        {
            Uri u;
            return Uri.TryCreate(url, UriKind.Absolute, out u) && u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort && string.IsNullOrEmpty(u.UserInfo)
                && (string.Equals(u.Host, "api.github.com", StringComparison.OrdinalIgnoreCase) || string.Equals(u.Host, "github.com", StringComparison.OrdinalIgnoreCase));
        }

        // The script runs from the update folder, but RogControl is started from the program folder so that it never keeps the update folder open.
        // robocopy retries a locked file 3 times, 2 s apart (its default is a million retries, 30 s apart). Without a backup nothing is
        // changed; when the mirror fails, the backup is mirrored back before RogControl starts.
        static string[] Script(string src, string dst, string exe, int pid)
        {
            const string Opt = " /MIR /R:3 /W:2 /NFL /NDL /NJH /NJS /NP >nul";
            string sys = Environment.SystemDirectory;
            return new[]
            {
                "@echo off",
                // Windows tools only from System32, whatever PATH the user set.
                "set \"PATH=" + sys + ";" + sys + "\\Wbem\"",
                "chcp 65001 >nul",
                "set \"SRC=" + src + "\"",
                "set \"DST=" + dst + "\"",
                "set \"EXE=" + exe + "\"",
                "set /a N=0",
                ":wait",
                "tasklist /FI \"PID eq " + pid + "\" /NH 2>nul | findstr /C:\" " + pid + " \" >nul",
                "if errorlevel 1 goto copy",
                "set /a N+=1",
                "if %N% GEQ 40 goto copy",
                "timeout /t 1 /nobreak >nul",
                "goto wait",
                ":copy",
                // Checked again right before the backup: .previous must not have become a link while the script waited, and
                // neither may the program folder itself (robocopy would read from and write to wherever it points).
                "fsutil reparsepoint query \"%DST%\" >nul 2>&1",
                "if not errorlevel 1 goto linked",
                "fsutil reparsepoint query \"%DST%.previous\" >nul 2>&1",
                "if not errorlevel 1 goto nobackup",
                "robocopy \"%DST%\" \"%DST%.previous\"" + Opt,
                "if errorlevel 8 goto nobackup",
                "fsutil reparsepoint query \"%DST%\" >nul 2>&1",
                "if not errorlevel 1 goto linked",
                // Mirror, so files of an older version (for example of an older .NET) do not stay behind. The old folder is kept in .previous.
                "robocopy \"%SRC%\" \"%DST%\"" + Opt,
                "if errorlevel 8 goto fail",
                "fsutil reparsepoint query \"%DST%\" >nul 2>&1",
                "if not errorlevel 1 goto linked",
                "cd /d \"%DST%\"",
                // --unattended: nobody started it by hand, so the starter never runs a winget found only on the user's PATH.
                "start \"\" \"%EXE%\" --unattended",
                "exit /b 0",
                ":nobackup",
                "echo Update not installed: the backup to %DST%.previous failed. Nothing was changed. > \"%DST%.update-failed.txt\"",
                "cd /d \"%DST%\"",
                "start \"\" \"%EXE%\" --unattended",
                "exit /b 1",
                ":fail",
                "fsutil reparsepoint query \"%DST%\" >nul 2>&1",
                "if not errorlevel 1 goto linked",
                "fsutil reparsepoint query \"%DST%.previous\" >nul 2>&1",
                "if not errorlevel 1 goto norestore",
                "robocopy \"%DST%.previous\" \"%DST%\"" + Opt,
                "if errorlevel 8 goto norestore",
                "echo Update copy failed. The previous version was restored from %DST%.previous > \"%DST%.update-failed.txt\"",
                "cd /d \"%DST%\"",
                "start \"\" \"%EXE%\" --unattended",
                "exit /b 1",
                // No parenthesised blocks: a ')' in the folder name would end them.
                ":norestore",
                "echo Update copy failed and the previous version could not be restored. It is in %DST%.previous > \"%DST%.update-failed.txt\"",
                "cd /d \"%DST%\"",
                "start \"\" \"%EXE%\" --unattended",
                "exit /b 1",
                // The program folder became a link while the script ran: nothing more is copied and nothing is started from it.
                ":linked",
                "echo Update stopped: %DST% became a link while the update ran. Nothing more was copied and RogControl was not started. > \"%DST%.update-failed.txt\"",
                "exit /b 1"
            };
        }

        // Removes old update folders; anything still locked is left alone.
        static void CleanOld(string baseDir)
        {
            try
            {
                if (!Directory.Exists(baseDir)) return;
                foreach (var d in Directory.GetDirectories(baseDir))
                {
                    try { Directory.Delete(d, true); } catch { }
                }
            }
            catch { }
        }

        static readonly string[] ExeTypes = { ".exe", ".msi", ".com", ".bat", ".cmd", ".ps1", ".vbs", ".lnk" };
        static readonly string[] LeftoverTypes = { ".dll", ".pdb", ".json", ".config" };
        const int MaxForeign = 3;

        // The install mirrors the new files into the program folder, which deletes everything else in it. So the update is refused
        // unless the folder looks like RogControl's own: not a drive root or a known Windows or user folder, no folder and no
        // program file (.exe, .msi, .bat, .cmd, .ps1, ...) that the new release does not have, and at most 3 other files that are
        // neither in the release nor older RogControl build files (.dll, .pdb, .json, .config). Returns why, or null when it is safe.
        static string InstallFolderProblem(string dst, string src)
        {
            string full = Path.GetFullPath(dst).TrimEnd(Path.DirectorySeparatorChar);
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
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Path.GetTempPath()
            };
            if (known.Any(k => k.Length > 0 && string.Equals(k.TrimEnd(Path.DirectorySeparatorChar), full, StringComparison.OrdinalIgnoreCase)))
                return "it is a Windows or user folder";

            var release = new HashSet<string>(Directory.EnumerateFileSystemEntries(src).Select(Path.GetFileName), StringComparer.OrdinalIgnoreCase);
            var foreign = new List<string>();
            foreach (var d in Directory.EnumerateDirectories(full))
            {
                string n = Path.GetFileName(d);
                // Older builds may have left runtimes\ or satellite-language folders (de, zh-Hans, ...).
                if (release.Contains(n) || n.Equals("runtimes", StringComparison.OrdinalIgnoreCase) || IsCulture(n)) continue;
                return "it contains the folder '" + n + "', which is not part of RogControl";
            }
            foreach (var f in Directory.EnumerateFiles(full))
            {
                string n = Path.GetFileName(f), ext = Path.GetExtension(n);
                // RogControl.Autostart.exe: the native autostart stub (Autostart/autostart.c), also allowed when an older release lacks it.
                if (release.Contains(n) || n.Equals("RogControl.exe", StringComparison.OrdinalIgnoreCase) || n.Equals("RogControl.App.exe", StringComparison.OrdinalIgnoreCase)
                    || n.Equals("RogControl.Autostart.exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (ExeTypes.Contains(ext, StringComparer.OrdinalIgnoreCase)) return "it contains the program file '" + n + "', which is not part of RogControl";
                if (!LeftoverTypes.Contains(ext, StringComparer.OrdinalIgnoreCase)) foreign.Add(n);
            }
            if (foreign.Count > MaxForeign) return "it contains " + foreign.Count + " files that are not part of RogControl (" + string.Join(", ", foreign.Take(5)) + (foreign.Count > 5 ? ", ..." : "") + ")";
            return null;
        }

        // The script backs the folder up with robocopy /MIR into <folder>.previous, as administrator. A link there (or anywhere on
        // the program folder's path) would send that copy, and the delete of extra files, somewhere else. Null when there is none.
        static string LinkProblem(string dst)
        {
            for (var di = new DirectoryInfo(dst); di != null; di = di.Parent)
                if (di.Exists && (di.Attributes & FileAttributes.ReparsePoint) != 0) return "the folder " + di.FullName + " on the program folder's path is a link";
            string prev = dst + ".previous";
            if (File.Exists(prev)) return prev + " is a file, not a folder";
            var p = new DirectoryInfo(prev);
            if (!p.Exists) return null;
            if ((p.Attributes & FileAttributes.ReparsePoint) != 0) return prev + " is a link, not a folder";
            foreach (var e in p.EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false }))
                if ((e.Attributes & FileAttributes.ReparsePoint) != 0) return prev + " contains the link " + e.FullName;
            return null;
        }

        // ---------- program folder path (a copy of PathProblem and Writer in Launcher/Program.cs; separate projects) ----------

        static readonly SecurityIdentifier PpAdmins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        static readonly SecurityIdentifier PpSystem = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        static readonly SecurityIdentifier PpCreatorOwner = new SecurityIdentifier(WellKnownSidType.CreatorOwnerSid, null);
        static readonly SecurityIdentifier PpTrustedInstaller = new SecurityIdentifier("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");
        const int GenericAll = 0x10000000, GenericWrite = 0x40000000;
        const FileSystemRights WriteRights = FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteExtendedAttributes
            | FileSystemRights.WriteAttributes | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles
            | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;

        static bool Trusted(IdentityReference id)
        {
            var sid = id as SecurityIdentifier;
            return sid != null && (sid.Equals(PpAdmins) || sid.Equals(PpSystem) || sid.Equals(PpTrustedInstaller));
        }

        static string AccountName(IdentityReference id)
        {
            if (id == null) return "nobody";
            try { return id.Translate(typeof(NTAccount)).Value; } catch { return id.Value; }
        }

        // Who other than Administrators, SYSTEM, TrustedInstaller and CREATOR OWNER holds one of the rights (or owns it, which
        // allows changing its access); null when nobody. self: only entries that apply to this object, not only to its children.
        static string Writer(FileSystemSecurity sec, int rights, bool self, bool owner)
        {
            var o = sec.GetOwner(typeof(SecurityIdentifier));
            if (owner && !Trusted(o)) return AccountName(o) + " (owner)";
            foreach (FileSystemAccessRule r in sec.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (r.AccessControlType != AccessControlType.Allow || ((int)r.FileSystemRights & rights) == 0) continue;
                if (self && (r.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
                if (Trusted(r.IdentityReference) || r.IdentityReference.Equals(PpCreatorOwner)) continue;
                return AccountName(r.IdentityReference);
            }
            return null;
        }

        // The elevated script writes into the program folder and starts RogControl.exe from it. Refused when the folder or a
        // folder above it is a link, when someone other than Administrators, SYSTEM or TrustedInstaller can change the program
        // folder itself, or can rename (or replace) it or a folder above it. Null when none of that applies.
        static string PathProblem(string dst)
        {
            string full = Path.GetFullPath(dst).TrimEnd(Path.DirectorySeparatorChar);
            for (var d = new DirectoryInfo(full); d != null; d = d.Parent)
            {
                if ((d.Attributes & FileAttributes.ReparsePoint) != 0) return d.FullName + " is a link";
                if (d.FullName.TrimEnd(Path.DirectorySeparatorChar).Equals(full, StringComparison.OrdinalIgnoreCase))
                {
                    string self = Writer(d.GetAccessControl(), (int)WriteRights | GenericAll | GenericWrite, false, true);
                    if (self != null) return self + " can change the program folder " + full;
                    continue;
                }
                bool root = d.Parent == null;
                // On a parent: deleting children (renames the folder below); on a folder below the root: delete, access or owner changes.
                int rights = (int)FileSystemRights.DeleteSubdirectoriesAndFiles | GenericAll
                    | (root ? 0 : (int)(FileSystemRights.Delete | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership));
                string w = Writer(d.GetAccessControl(), rights, true, !root);
                if (w != null) return w + " can rename or replace " + d.FullName + " or the folders in it";
            }
            return null;
        }

        // Characters cmd would expand ('%', and '!' with delayed expansion) or that end a quoted value ('"') inside the script.
        static string ScriptCharProblem(params string[] paths)
        {
            foreach (var p in paths)
                if (p.IndexOfAny(new[] { '%', '"', '!' }) >= 0) return "the path " + p + " contains '%', '\"' or '!', which the update script cannot use safely";
            return null;
        }

        static bool IsCulture(string n)
        {
            try { return n.Length >= 2 && n.Length <= 10 && System.Globalization.CultureInfo.GetCultureInfo(n, true) != null; }
            catch (System.Globalization.CultureNotFoundException) { return false; }
        }

        // auto: started by the timer; gives way to a game, heavy work or a test that started during the download.
        public async Task<string> InstallAsync(bool auto = false)
        {
            _autoWaits = null;
            var info = Latest;
            if (_busy) return Set("Another update step is running.");
            if (info == null || !info.Found || !info.Newer) return Set("There is no newer version to install.");
            if (info.AssetUrl.Length == 0) return Set("The release has no RogControl .zip file attached.");
            var s = _e.Settings;
            if (s.DryRun)
            {
                Log.Info("[DRYRUN] Would download " + info.AssetName + " and restart into " + info.Tag);
                return Set("Dry run is ON: nothing was downloaded or installed.");
            }
            if (!TryBusy()) return Set("Another update step is running.");
            try
            {
                // A version started by the old script has the update folder as its working directory, which blocks deleting it.
                try { Directory.SetCurrentDirectory(AppContext.BaseDirectory); } catch { }
                if (info.ShaUrl.Length == 0) return Set("The release has no " + info.AssetName + ".sha256 file, so the download cannot be verified. Update cancelled.");
                bool signed = !string.IsNullOrWhiteSpace(ReleaseKey.PublicKeyPem);
                if (signed && info.SigUrl.Length == 0)
                {
                    Log.Error("Update " + info.Tag + " refused: the release has no " + info.AssetName + ".sig signature file");
                    return Set("The release has no " + info.AssetName + ".sig signature file, so it cannot be verified as the owner's build. Update cancelled.");
                }
                if (!signed && Interlocked.Exchange(ref _unsignedWarned, 1) == 0)
                    Log.Warn("Release signatures are not checked: this version has no release key (ReleaseKey.PublicKeyPem is empty); updates are verified with SHA-256 only.");
                // The script runs elevated, so its files must not be writable by a normal user (%TEMP% is): stage them in an admin-only folder.
                string baseDir = System.IO.Path.Combine(Log.Dir, "update");
                SecureFolder.Secure(baseDir);
                CleanOld(baseDir);
                string work = System.IO.Path.Combine(baseDir, DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                if (Directory.Exists(work)) return Set("An update folder of this second already exists. Try again.");
                new DirectoryInfo(work).Create(SecureFolder.AdminOnly(true));
                string zip = System.IO.Path.Combine(work, "update.zip");
                Set("Downloading " + info.AssetName + " ...");
                if (!await Download(info.AssetUrl, s.UpdateToken, zip)) return Set("Download failed: " + _dlError);
                if (DryRunNow()) return Set(DryStopped);

                string shaFile = System.IO.Path.Combine(work, "update.sha256");
                if (!await Download(info.ShaUrl, s.UpdateToken, shaFile)) return Set("Checksum download failed: " + _dlError);
                if (DryRunNow()) return Set(DryStopped);
                string want = File.ReadAllText(shaFile).Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                string got;
                using (var sha = SHA256.Create())
                using (var fs = File.OpenRead(zip)) got = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "");
                if (want.Length != 64 || !string.Equals(want, got, StringComparison.OrdinalIgnoreCase))
                {
                    Log.Error("Update checksum mismatch: expected " + want + ", got " + got);
                    return Set("The download does not match its checksum. Update cancelled.");
                }
                if (signed)
                {
                    // Verified before unpacking: nothing from an unverified zip touches the disk outside the update folder.
                    string sigFile = System.IO.Path.Combine(work, "update.sig");
                    if (!await Download(info.SigUrl, s.UpdateToken, sigFile)) return Set("Signature download failed: " + _dlError + ". Update cancelled.");
                    if (DryRunNow()) return Set(DryStopped);
                    string bad = SignatureProblem(zip, sigFile);
                    if (bad != null)
                    {
                        Log.Error("Update " + info.Tag + " refused: " + bad);
                        return Set("The download's signature is not valid (" + bad + "). It was not installed. Update cancelled.");
                    }
                    Log.Info("Update " + info.Tag + ": signature verified");
                }

                string files = System.IO.Path.Combine(work, "files");
                ZipFile.ExtractToDirectory(zip, files);
                string src = files;
                if (Directory.GetFiles(files).Length == 0 && Directory.GetDirectories(files).Length == 1) src = Directory.GetDirectories(files)[0];
                if (!File.Exists(System.IO.Path.Combine(src, "RogControl.exe"))) return Set("The zip does not contain RogControl.exe. Update cancelled.");
                if (!File.Exists(System.IO.Path.Combine(src, "RogControl.App.exe"))) return Set("The zip does not contain RogControl.App.exe. Update cancelled.");
                // The signature covers the zip, not the tag it is attached to: an older, validly signed zip on a new tag would
                // otherwise install a downgrade. The staged program must carry exactly the tag's version and be newer than this one.
                string ver = StagedVersionProblem(System.IO.Path.Combine(src, "RogControl.App.exe"), info.Latest, Current);
                if (ver != null)
                {
                    Log.Error("Update " + info.Tag + " refused: " + ver);
                    return Set("Update not installed: " + ver + ". Update cancelled.");
                }

                string dst = AppContext.BaseDirectory.TrimEnd(System.IO.Path.DirectorySeparatorChar);
                string problem = InstallFolderProblem(dst, src);
                if (problem != null)
                {
                    Log.Warn("Update not installed into " + dst + ": " + problem);
                    return Set("Update not installed: the program folder " + dst + " is not a folder of its own (" + problem + "). The update replaces everything in that folder, so move RogControl into a folder that holds only RogControl and try again.");
                }
                string link = LinkProblem(dst);
                if (link != null)
                {
                    Log.Warn("Update not installed into " + dst + ": " + link);
                    return Set("Update not installed: " + link + ". The elevated update would follow it, so nothing was changed. Remove it (or move RogControl into a folder of its own, for example C:\\Program Files\\RogControl) and try again.");
                }
                string path = PathProblem(dst);
                if (path != null)
                {
                    Log.Warn("Update not installed into " + dst + ": " + path);
                    return Set("Update not installed: " + path + ". The update runs as administrator and starts RogControl from that folder, so nothing was changed. Close RogControl and install it with RogControl-Setup.exe from the release page (settings are kept), or move it into a folder of its own that only administrators can change, for example C:\\Program Files\\RogControl, and try again.");
                }
                string exe = System.IO.Path.Combine(dst, "RogControl.exe");
                string chars = ScriptCharProblem(src, dst, exe, work);
                if (chars != null)
                {
                    Log.Warn("Update not installed into " + dst + ": " + chars);
                    return Set("Update not installed: " + chars + ". Move RogControl into a folder without these characters and try again.");
                }
                string cmdExe = Proc.SystemExe("cmd");
                if (cmdExe == null) return Set("cmd.exe was not found in System32. Update cancelled.");
                // Up to here only the update folder was written. The last look before the program folder's backup is replaced.
                if (DryRunNow()) return Set(DryStopped);
                if (auto && (_autoWaits = Occupied()) != null) return Status;
                // A fresh admin-only backup folder: an old one may have been changed by a user, and it is restored if the copy fails.
                string prev = dst + ".previous";
                if (Directory.Exists(prev)) Directory.Delete(prev, true);
                new DirectoryInfo(prev).Create(SecureFolder.ProgramAcl());
                // Restart through the starter: it installs a newer .NET (or other prerequisite) the new version needs before it starts it.
                string cmd = System.IO.Path.Combine(work, "update.cmd");
                File.WriteAllLines(cmd, Script(src, dst, exe, Environment.ProcessId), new UTF8Encoding(false));
                // /d: no AutoRun commands from the (user-writable) HKCU Command Processor key; /v:off: no delayed expansion, whatever the registry says.
                using (Process.Start(new ProcessStartInfo(cmdExe, "/d /v:off /c \"\"" + cmd + "\"\"") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = work })) { }
                Log.Info("Installing " + info.Tag + ": RogControl exits now; the old version is kept in " + dst + ".previous");
                Set("Installing " + info.Tag + " - RogControl restarts now.");
                var _ = System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(_exit));
                return Status;
            }
            catch (Exception ex)
            {
                Log.Error("Update failed: " + ex);
                return Set("Update failed: " + ex.Message);
            }
            finally { Idle(); }
        }
    }
}
