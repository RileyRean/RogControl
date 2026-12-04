using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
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
    }

    // Checks the latest GitHub Release of the configured repository and can install it.
    // Install: download the RogControl .zip asset, verify the .sha256 asset when there is one, extract it, then a small
    // cmd script waits for this process to exit, backs the current folder up to <folder>.previous, mirrors the new files
    // into it and starts RogControl.exe (the starter) again, which installs missing prerequisites with winget first. Nothing is downloaded or installed while dry run is on.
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
            return s.UpdateMode == "timer" && DateTime.Now - s.UpdateLastCheck >= Interval(s);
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
                if (_busy || !Due()) return;
                var info = await CheckAsync(true);
                if (info.Newer)
                {
                    Log.Info("Update available: " + info.Tag);
                    if (_e.Settings.UpdateAutoInstall) await InstallAsync();
                }
            }
            catch (Exception ex) { Log.Warn("Update timer failed: " + ex.Message); }
        }

        static string Str(JsonElement e, string name)
        {
            JsonElement v;
            return e.TryGetProperty(name, out v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";
        }

        public async Task<UpdateInfo> CheckAsync(bool auto)
        {
            var info = new UpdateInfo();
            if (!TryBusy()) { Set("Another update step is running."); return Latest ?? info; }
            var s = _e.Settings;
            try
            {
                string repo = (s.UpdateRepo ?? "").Trim();
                if (repo.IndexOf('/') <= 0) { Set("Set the repository as owner/name first."); return info; }
                Set("Checking " + repo + " ...");
                var req = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/" + repo + "/releases/latest");
                req.Headers.Accept.ParseAdd("application/vnd.github+json");
                if (!string.IsNullOrWhiteSpace(s.UpdateToken)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", s.UpdateToken.Trim());
                using (var resp = await Api.SendAsync(req))
                {
                    string body = await resp.Content.ReadAsStringAsync();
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
                s.UpdateLastCheck = DateTime.Now;
                ConfigService.Save(s);
                Latest = info;
                Idle();
                Raise();
            }
            return info;
        }

        static void Parse(string body, UpdateInfo info)
        {
            using (var doc = JsonDocument.Parse(body))
            {
                var root = doc.RootElement;
                info.Tag = Str(root, "tag_name");
                info.Notes = Str(root, "body");
                info.PageUrl = Str(root, "html_url");
                Version v;
                string t = info.Tag.TrimStart('v', 'V');
                if (Version.TryParse(t, out v))
                {
                    info.Latest = Norm(v);
                    info.Found = true;
                    info.Newer = info.Latest > Current;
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
                            if (string.Equals(Str(a, "name"), info.AssetName + ".sha256", StringComparison.OrdinalIgnoreCase)) info.ShaUrl = Str(a, "url");
                    }
                }
            }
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
                if (auth && !string.IsNullOrWhiteSpace(token)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
                using (var resp = await Raw.SendAsync(req, HttpCompletionOption.ResponseHeadersRead))
                {
                    int code = (int)resp.StatusCode;
                    if (code >= 300 && code < 400 && resp.Headers.Location != null)
                    {
                        url = resp.Headers.Location.IsAbsoluteUri ? resp.Headers.Location.ToString() : new Uri(new Uri(url), resp.Headers.Location).ToString();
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

        // The script runs from the update folder, but RogControl is started from the program folder so that it never keeps the update folder open.
        static string[] Script(string src, string dst, string exe, int pid)
        {
            return new[]
            {
                "@echo off",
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
                "robocopy \"%DST%\" \"%DST%.previous\" /MIR /NFL /NDL /NJH /NJS /NP >nul",
                // Mirror, so files of an older version (for example of an older .NET) do not stay behind. The old folder is kept in .previous.
                "robocopy \"%SRC%\" \"%DST%\" /MIR /NFL /NDL /NJH /NJS /NP >nul",
                "if errorlevel 8 goto fail",
                "cd /d \"%DST%\"",
                "start \"\" \"%EXE%\"",
                "exit /b 0",
                ":fail",
                "echo Update copy failed. The previous version is in %DST%.previous > \"%DST%.update-failed.txt\"",
                "cd /d \"%DST%\"",
                "start \"\" \"%EXE%\"",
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

        public async Task<string> InstallAsync()
        {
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
                string baseDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "RogControlUpdate");
                CleanOld(baseDir);
                string work = System.IO.Path.Combine(baseDir, DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                Directory.CreateDirectory(work);
                string zip = System.IO.Path.Combine(work, "update.zip");
                Set("Downloading " + info.AssetName + " ...");
                if (!await Download(info.AssetUrl, s.UpdateToken, zip)) return Set("Download failed: " + _dlError);

                if (info.ShaUrl.Length > 0)
                {
                    string shaFile = System.IO.Path.Combine(work, "update.sha256");
                    if (!await Download(info.ShaUrl, s.UpdateToken, shaFile)) return Set("Checksum download failed: " + _dlError);
                    string text = File.ReadAllText(shaFile).Trim();
                    string want = text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0];
                    string got;
                    using (var sha = SHA256.Create())
                    using (var fs = File.OpenRead(zip)) got = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "");
                    if (!string.Equals(want, got, StringComparison.OrdinalIgnoreCase))
                    {
                        Log.Error("Update checksum mismatch: expected " + want + ", got " + got);
                        return Set("The download does not match its checksum. Update cancelled.");
                    }
                }
                else Log.Warn("The release has no .sha256 file, so the download could not be verified.");

                string files = System.IO.Path.Combine(work, "files");
                ZipFile.ExtractToDirectory(zip, files);
                string src = files;
                if (Directory.GetFiles(files).Length == 0 && Directory.GetDirectories(files).Length == 1) src = Directory.GetDirectories(files)[0];
                if (!File.Exists(System.IO.Path.Combine(src, "RogControl.exe"))) return Set("The zip does not contain RogControl.exe. Update cancelled.");
                if (!File.Exists(System.IO.Path.Combine(src, "RogControl.App.exe"))) return Set("The zip does not contain RogControl.App.exe. Update cancelled.");

                string dst = AppContext.BaseDirectory.TrimEnd(System.IO.Path.DirectorySeparatorChar);
                // Restart through the starter: it installs a newer .NET (or other prerequisite) the new version needs before it starts it.
                string exe = System.IO.Path.Combine(dst, "RogControl.exe");
                string cmd = System.IO.Path.Combine(work, "update.cmd");
                File.WriteAllLines(cmd, Script(src, dst, exe, Environment.ProcessId), new UTF8Encoding(false));
                Process.Start(new ProcessStartInfo("cmd.exe", "/c \"\"" + cmd + "\"\"") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = work });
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
