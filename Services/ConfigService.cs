using System;
using System.IO;
using System.Text.Json;
using RogControl.Models;

namespace RogControl.Services
{
    public static class ConfigService
    {
        static readonly object Gate = new object();
        static string FilePath { get { return System.IO.Path.Combine(Log.Dir, "settings.json"); } }

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath));
                    if (s != null) { s.Normalize(); return s; }
                }
            }
            catch (Exception ex)
            {
                // Keep the broken file for inspection instead of silently overwriting it with defaults.
                string bad = FilePath + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                try { File.Copy(FilePath, bad, true); } catch { }
                Log.Error("Settings load failed, using defaults (the old file was kept as " + System.IO.Path.GetFileName(bad) + "): " + ex.Message);
            }
            var d = new AppSettings();
            Save(d);
            return d;
        }

        public static void Save(AppSettings s)
        {
            try { WriteAtomic(FilePath, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true })); }
            catch (Exception ex) { Log.Error("Settings save failed: " + ex.Message); }
        }

        // Writes to a temporary file first and then swaps it in, so a crash or power loss during the write
        // (likely while testing an undervolt) cannot leave a half-written, unreadable file behind.
        public static void WriteAtomic(string path, string text)
        {
            lock (Gate)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
                string tmp = path + ".tmp";
                using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var w = new StreamWriter(f))
                {
                    w.Write(text);
                    w.Flush();
                    f.Flush(true);
                }
                if (File.Exists(path)) File.Replace(tmp, path, null, true);
                else File.Move(tmp, path);
            }
        }
    }
}
