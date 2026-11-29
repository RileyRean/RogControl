using System;
using System.Diagnostics;

namespace RogControl.Services
{
    public static class Proc
    {
        public static int Run(string file, string args, out string output, int timeoutMs = 8000)
        {
            output = "";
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
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch { }
                        output = "timeout";
                        return -1;
                    }
                    output = (p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd()).Trim();
                    return p.ExitCode;
                }
            }
            catch (Exception ex) { output = ex.Message; return -2; }
        }
    }
}