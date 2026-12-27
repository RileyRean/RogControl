using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.Intrinsics.X86;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace RogControl.Services
{
    // Downloads y-cruncher (Alexander J. Yee, freeware) from the author's GitHub releases when the user asks for it, checks the
    // zip's SHA-256 against the digest GitHub publishes for the asset (or the pinned value of a known release), unpacks it to
    // %ProgramData%\RogControl\y-cruncher\<version> (admin-only, because the elevated app runs it for the core tests) and picks the binary built for this processor. Nothing is ever run here.
    public static class YCruncherDownload
    {
        const string LatestApi = "https://api.github.com/repos/Mysticial/y-cruncher/releases/latest";
        // Used when GitHub's API cannot be reached or does not give a digest. Digest as shown for the asset on GitHub.
        const string KnownTag = "v0.8.7.9547b";
        const string KnownUrl = "https://github.com/Mysticial/y-cruncher/releases/download/v0.8.7.9547b/y-cruncher.v0.8.7.9547b.zip";
        const string KnownSha256 = "3be696c1cc44907f2ea73aac35de4a5d45048255308f34ed4410a743163a4f87";

        static readonly HttpClient Http = Make();

        static HttpClient Make()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("RogControl");
            return c;
        }

        public static string Dir
        {
            get { return Path.Combine(Log.Dir, "y-cruncher"); }
        }

        // Versions before 22 unpacked y-cruncher to %LOCALAPPDATA%\RogControl\y-cruncher, which RogControl no longer starts
        // programs from. Returns the same file in the data folder when it is there, "" when it has to be downloaded again,
        // or the path unchanged when it is not from that old folder.
        public static string Repoint(string exe)
        {
            if (string.IsNullOrEmpty(exe)) return exe ?? "";
            string old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RogControl", "y-cruncher") + Path.DirectorySeparatorChar;
            if (!exe.StartsWith(old, StringComparison.OrdinalIgnoreCase)) return exe;
            string moved = Path.Combine(Dir, exe.Substring(old.Length));
            if (File.Exists(moved)) return moved;
            Log.Info("y-cruncher from an older RogControl (" + exe + ") is no longer started from that folder: press 'Download y-cruncher' once (Tuning, Core tests, Curve Optimizer test, Test load).");
            return "";
        }

        sealed class Release
        {
            public string Tag, Url, Sha256;
            public long Size;
        }

        // Set by MainWindow. Asked again after each download: the user can switch dry run on while one runs.
        public static Func<bool> DryRunOn;

        static void StopInDryRun()
        {
            if (DryRunOn != null && DryRunOn()) throw new InvalidOperationException("Dry run was switched on, so y-cruncher was not installed.");
        }

        // Returns the path of the binary chosen for this CPU. Throws with a readable message when something fails.
        public static async Task<string> Run(Action<string> progress, CancellationToken token)
        {
            progress("Looking for the latest y-cruncher release...");
            var rel = await Latest(token);
            string name = Safe(rel.Tag);
            string root = InDir(name);
            string existing = Pick(root);
            if (existing != null)
            {
                progress("y-cruncher " + rel.Tag + " is already downloaded.");
                return existing;
            }

            StopInDryRun();
            SecureFolder.Secure(Dir);
            string zip = InDir(name + ".zip.part");
            try
            {
                using (var resp = await Http.GetAsync(rel.Url, HttpCompletionOption.ResponseHeadersRead, token))
                {
                    resp.EnsureSuccessStatusCode();
                    long total = resp.Content.Headers.ContentLength ?? rel.Size;
                    using (var src = await resp.Content.ReadAsStreamAsync(token))
                    using (var dst = new FileStream(zip, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        var buf = new byte[81920];
                        long done = 0;
                        int n, lastPct = -1;
                        while ((n = await src.ReadAsync(buf, 0, buf.Length, token)) > 0)
                        {
                            await dst.WriteAsync(buf, 0, n, token);
                            done += n;
                            int pct = total > 0 ? (int)(done * 100 / total) : -1;
                            if (pct != lastPct && (pct % 5 == 0 || pct < 0)) { lastPct = pct; progress("Downloading y-cruncher " + rel.Tag + ": " + (pct >= 0 ? pct + "%" : done / 1048576 + " MB")); }
                        }
                    }
                }

                progress("Checking the download...");
                string sha;
                using (var f = File.OpenRead(zip)) sha = Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
                if (!string.Equals(sha, rel.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The download does not match the checksum GitHub publishes for it (SHA-256 " + sha + "), so it was deleted.");

                StopInDryRun();
                progress("Unpacking...");
                string tmp = InDir(name + ".tmp");
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                ZipFile.ExtractToDirectory(zip, tmp);
                try { StopInDryRun(); }
                catch { Directory.Delete(tmp, true); throw; }
                if (Directory.Exists(root)) Directory.Delete(root, true);
                Directory.Move(tmp, root);
            }
            finally
            {
                try { if (File.Exists(zip)) File.Delete(zip); } catch { }
            }

            string exe = Pick(root);
            if (exe == null) throw new InvalidOperationException("y-cruncher was unpacked to " + root + ", but no binary for this processor was found. Choose one from its Binaries folder.");
            Log.Info("y-cruncher " + rel.Tag + " downloaded to " + root + "; chosen binary " + Path.GetFileName(exe));
            return exe;
        }

        static async Task<Release> Latest(CancellationToken token)
        {
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, LatestApi))
                {
                    req.Headers.Add("Accept", "application/vnd.github+json");
                    req.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
                    using (var resp = await Http.SendAsync(req, token))
                    {
                        resp.EnsureSuccessStatusCode();
                        using (var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(token)))
                        {
                            string tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
                            // The tag names a folder that is deleted and replaced: only a plain name is accepted.
                            if (Safe(tag) == null) { Log.Warn("y-cruncher release tag '" + tag + "' is not a usable folder name; using " + KnownTag + "."); return new Release { Tag = KnownTag, Url = KnownUrl, Sha256 = KnownSha256 }; }
                            foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
                            {
                                string name = a.GetProperty("name").GetString() ?? "";
                                if (!name.StartsWith("y-cruncher", StringComparison.OrdinalIgnoreCase) || !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                                string url = a.GetProperty("browser_download_url").GetString() ?? "";
                                JsonElement d;
                                string digest = a.TryGetProperty("digest", out d) && d.ValueKind == JsonValueKind.String ? d.GetString() ?? "" : "";
                                if (digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                                    return new Release { Tag = tag, Url = url, Sha256 = digest.Substring(7), Size = a.GetProperty("size").GetInt64() };
                                if (tag == KnownTag) break;
                                Log.Warn("y-cruncher " + tag + " has no published checksum; using the known release " + KnownTag + " instead.");
                                break;
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) { Log.Warn("y-cruncher release list not read (" + ex.Message + "); using " + KnownTag + "."); }
            return new Release { Tag = KnownTag, Url = KnownUrl, Sha256 = KnownSha256 };
        }

        // The tag as a folder name: only letters, digits, '.', '_' and '-' (up to 64), and not made of dots only ('.', '..').
        // Null when it cannot be used; Run then throws.
        static string Safe(string tag)
        {
            if (string.IsNullOrEmpty(tag) || tag.Length > 64) return null;
            foreach (char c in tag)
                if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-')) return null;
            if (tag.All(c => c == '.')) return null;
            return tag;
        }

        // A path directly inside the y-cruncher folder (Dir); throws for anything else, before anything there is deleted or replaced.
        static string InDir(string name)
        {
            if (name == null) throw new InvalidOperationException("The y-cruncher release has no usable version name, so nothing was downloaded.");
            string dir = Path.GetFullPath(Dir).TrimEnd(Path.DirectorySeparatorChar);
            string full = Path.GetFullPath(Path.Combine(dir, name));
            if (!string.Equals(Path.GetDirectoryName(full), dir, StringComparison.OrdinalIgnoreCase) || full.Length <= dir.Length + 1)
                throw new InvalidOperationException("The y-cruncher folder name '" + name + "' is not inside " + dir + ", so nothing was downloaded or deleted.");
            return full;
        }

        // The binary of the Binaries folder built for this processor (y-cruncher's own names: '24-ZN5 ~ Komari.exe' for
        // Zen 5, '22-ZN4 ~ ...' for Zen 4 and so on). Null when the folder or a matching binary is missing.
        public static string Pick(string root)
        {
            try
            {
                if (!Directory.Exists(root)) return null;
                var bin = Directory.GetDirectories(root, "Binaries", SearchOption.AllDirectories).FirstOrDefault();
                if (bin == null) return null;
                var files = Directory.GetFiles(bin, "*.exe");
                foreach (var prefix in Preferred())
                {
                    var hit = files.Where(f => Path.GetFileName(f).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).OrderBy(f => f).FirstOrDefault();
                    if (hit != null) return hit;
                }
            }
            catch (Exception ex) { Log.Debug("y-cruncher binary not picked: " + ex.Message); }
            return null;
        }

        static string[] Preferred()
        {
            // RogControl is AMD-only.
            if (!X86Base.IsSupported || !RyzenSmu.IsAmd()) return new string[0];
            int eax = X86Base.CpuId(1, 0).Eax;
            int fam = (eax >> 8) & 0xF;
            if (fam == 0xF) fam += (eax >> 20) & 0xFF;
            int model = ((eax >> 4) & 0xF) | (((eax >> 16) & 0xF) << 4);
            if (fam >= 0x1A) return new[] { "24-ZN5", "22-ZN4", "20-ZN3", "19-ZN2" };
            if (fam == 0x19) return Avx512F.IsSupported ? new[] { "22-ZN4", "20-ZN3", "19-ZN2" } : new[] { "20-ZN3", "19-ZN2" };
            if (fam == 0x17) return model >= 0x30 ? new[] { "19-ZN2", "17-ZN1" } : new[] { "17-ZN1" };
            return new string[0];
        }
    }
}
