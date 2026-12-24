using System;
using System.IO;

namespace RogControl.Services
{
    // Programs of other makers that the user chose and the elevated app starts (y-cruncher, NvpwrControl).
    public static class ToolPath
    {
        // Why this path is not started (null = fine). It comes from settings.json or cpu-tests.json and is started by the
        // elevated app, so only an existing .exe on a local drive: no network share (\\server\, \\?\UNC\), device path or link.
        // dataFolder = RogControl's own data folder is accepted too, for programs RogControl downloads itself.
        public static string Problem(string exe, string what, string onlyFrom, bool dataFolder)
        {
            exe = (exe ?? "").Trim().Trim('"');
            if (exe.Length == 0) return "no " + what + " chosen";
            try
            {
                if (exe.StartsWith(@"\\", StringComparison.Ordinal) || exe.StartsWith("//", StringComparison.Ordinal) || !Path.IsPathFullyQualified(exe))
                    return "only a full path on a local drive is accepted (" + exe + ")";
                string full = Path.GetFullPath(exe);
                if (full.StartsWith(@"\\", StringComparison.Ordinal)) return "only a full path on a local drive is accepted (" + exe + ")";
                if (!string.Equals(Path.GetExtension(full), ".exe", StringComparison.OrdinalIgnoreCase)) return "not an .exe file (" + exe + ")";
                var drive = new DriveInfo(Path.GetPathRoot(full));
                if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable) return "not on a local drive (" + exe + ")";
                var fi = new FileInfo(full);
                if (!fi.Exists) return "file not found (" + exe + ")";
                if (fi.LinkTarget != null) return "a link, not the program itself (" + exe + ")";
                // Only from a folder ordinary programs cannot change. A copy in Downloads or %LOCALAPPDATA% could be swapped and
                // would then run as administrator.
                if (!(dataFolder && Inside(full, Log.Dir)) && !Inside(full, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles))
                    && !Inside(full, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)))
                    return onlyFrom + " (" + exe + ")";
                return null;
            }
            catch (Exception ex) { return "path not usable (" + exe + "): " + ex.Message; }
        }

        static bool Inside(string path, string folder)
        {
            if (string.IsNullOrEmpty(folder)) return false;
            string f = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
            return path.StartsWith(f, StringComparison.OrdinalIgnoreCase);
        }
    }
}
