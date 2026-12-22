using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace RogControl.Services
{
    public static class Log
    {
        static readonly object Gate = new object();
        static readonly StringBuilder Buffer = new StringBuilder();
        static string _lastKey = "";
        static DateTime _lastAt = DateTime.MinValue;
        static int _repeat;
        public static bool Verbose;
        static bool _shared;
        public static event Action<string> Line;

        // %ProgramData%\RogControl, admin-only (SecureFolder): settings, profiles, recordings, test state and logs.
        public static string Dir { get { return SecureFolder.Data; } }
        static string FilePath { get { return System.IO.Path.Combine(Dir, "log.txt"); } }

        public static void Debug(string m) { if (Verbose) Write("DEBUG", m); }
        public static void Info(string m) { Write("INFO", m); }
        public static void Warn(string m) { Write("WARN", m); }
        public static void Error(string m) { Write("ERROR", m); }

        public static string Dump() { lock (Gate) { return Buffer.ToString(); } }

        static string Format(string level, string m)
        {
            return DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [" + level + "] " + m;
        }

        static void Rotate()
        {
            var fi = new FileInfo(FilePath);
            if (!fi.Exists || fi.Length < 5000000) return;
            string old = System.IO.Path.Combine(Dir, "log.old.txt");
            if (File.Exists(old)) File.Delete(old);
            File.Move(FilePath, old);
            _shared = false;
        }

        static void Write(string level, string m)
        {
            // Resolved before the lock: the first use of the folder may write log lines itself. Logging never throws: if the
            // data folder cannot be prepared, lines stay in memory (Settings, When something is wrong) only.
            string dir = null;
            try { dir = Dir; } catch { }
            string key = level + "|" + m;
            var lines = new List<string>();
            lock (Gate)
            {
                if (key == _lastKey && (DateTime.Now - _lastAt).TotalSeconds < 30) { _repeat++; return; }
                if (_repeat > 0) lines.Add(Format("INFO", "(previous message repeated " + _repeat + " more times)"));
                _repeat = 0;
                _lastKey = key;
                _lastAt = DateTime.Now;
                lines.Add(Format(level, m));
                foreach (var l in lines) Buffer.AppendLine(l);
                if (Buffer.Length > 60000) Buffer.Remove(0, 15000);
                if (dir != null) try
                {
                    Directory.CreateDirectory(dir);
                    Rotate();
                    File.AppendAllText(FilePath, string.Join(Environment.NewLine, lines) + Environment.NewLine);
                    // The log can be opened without elevation (read only); a new file after rotation gets it again.
                    if (!_shared) { SecureFolder.ReadableFile(FilePath); _shared = true; }
                }
                catch { }
            }
            var h = Line;
            if (h != null) foreach (var l in lines) h(l);
        }
    }
}
