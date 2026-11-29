using System;
using System.IO;
using System.Text;

namespace RogControl.Services
{
    public static class Log
    {
        static readonly object Gate = new object();
        static readonly StringBuilder Buffer = new StringBuilder();
        public static event Action<string> Line;

        public static string Dir
        {
            get { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RogControl"); }
        }
        static string FilePath { get { return System.IO.Path.Combine(Dir, "log.txt"); } }

        public static void Info(string m) { Write("INFO", m); }
        public static void Warn(string m) { Write("WARN", m); }
        public static void Error(string m) { Write("ERROR", m); }

        public static string Dump() { lock (Gate) { return Buffer.ToString(); } }

        static void Write(string level, string m)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [" + level + "] " + m;
            lock (Gate)
            {
                Buffer.AppendLine(line);
                if (Buffer.Length > 40000) Buffer.Remove(0, 10000);
                try { Directory.CreateDirectory(Dir); File.AppendAllText(FilePath, line + Environment.NewLine); } catch { }
            }
            var h = Line;
            if (h != null) h(line);
        }
    }
}