using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace RogControl.Services
{
    public static class Proc
    {
        // The elevated app never starts a program by bare name: Windows would look in the app's own folder (and the working
        // folder) first, where a planted powercfg.exe would run as administrator. Bare names resolve to System32, and
        // nvidia-smi also to the NVIDIA driver's folder under Program Files; anything else is refused.
        public static string SystemExe(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (name.IndexOf('\\') >= 0 || name.IndexOf('/') >= 0) return name;
            string file = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name : name + ".exe";
            string sys = System.IO.Path.Combine(Environment.SystemDirectory, file);
            if (System.IO.File.Exists(sys)) return sys;
            if (string.Equals(file, "explorer.exe", StringComparison.OrdinalIgnoreCase))
            {
                string win = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), file);
                if (System.IO.File.Exists(win)) return win;
            }
            if (string.Equals(file, "nvidia-smi.exe", StringComparison.OrdinalIgnoreCase))
            {
                string nv = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", file);
                if (System.IO.File.Exists(nv)) return nv;
            }
            return null;
        }

        public static int Run(string file, string args, out string output, int timeoutMs = 8000)
        {
            output = "";
            string resolved = SystemExe(file);
            if (resolved == null) { output = file + " not found in System32"; return -4; }
            file = resolved;
            try
            {
                var psi = new ProcessStartInfo(file, args)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                using (var p = Process.Start(psi))
                {
                    if (p == null) return -3;
                    Task<string> so = p.StandardOutput.ReadToEndAsync();
                    Task<string> se = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch { }
                        output = "timeout";
                        return -1;
                    }
                    Task.WaitAll(new Task[] { so, se }, 2000);
                    output = ((so.IsCompleted ? so.Result : "") + (se.IsCompleted ? se.Result : "")).Trim();
                    return p.ExitCode;
                }
            }
            catch (Exception ex) { output = ex.Message; return -2; }
        }
    }
}
