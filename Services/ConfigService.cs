using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using RogControl.Models;

namespace RogControl.Services
{
    public static class ConfigService
    {
        static readonly object Gate = new object();
        static string FilePath { get { return System.IO.Path.Combine(Log.Dir, "settings.json"); } }

        static readonly JsonSerializerOptions Indented = new JsonSerializerOptions { WriteIndented = true };
        // Set when settings.json exists but could not be read, or a broken file could not be backed up: Save then writes
        // nothing in this session, so the defaults never replace the user's file.
        static volatile bool _keepFile;

        public static AppSettings Load()
        {
            string text = null;
            try
            {
                // A sharing violation (antivirus, backup, sync tool) is usually gone after a moment: retry before giving up.
                for (int i = 0; ; i++)
                {
                    try
                    {
                        if (File.Exists(FilePath)) text = File.ReadAllText(FilePath);
                        break;
                    }
                    catch (IOException) when (i < 5) { Thread.Sleep(200 * (i + 1)); }
                }
            }
            catch (Exception ex)
            {
                _keepFile = true;
                Log.Error("Settings could not be read, using defaults; settings.json is left unchanged and nothing is saved until the next start: " + ex.Message);
                return new AppSettings();
            }
            if (text != null)
            {
                string error;
                try
                {
                    var s = JsonSerializer.Deserialize<AppSettings>(text);
                    if (s != null) { s.Normalize(); return s; }
                    error = "the file is empty (null)";
                }
                catch (JsonException ex) { error = ex.Message; }
                // Only unreadable JSON counts as a broken file. Keep it for inspection before the defaults replace it.
                string bad = FilePath + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                try { File.Copy(FilePath, bad, true); }
                catch (Exception ex)
                {
                    _keepFile = true;
                    Log.Error("Settings file is broken (" + error + ") and could not be backed up (" + ex.Message + "); using defaults without overwriting it.");
                    return new AppSettings();
                }
                Log.Error("Settings load failed, using defaults (the old file was kept as " + System.IO.Path.GetFileName(bad) + "): " + error);
            }
            var d = new AppSettings();
            Save(d);
            return d;
        }

        public static void Save(AppSettings s)
        {
            if (_keepFile) { Log.Debug("Settings not saved: settings.json could not be read at start."); return; }
            // Serialized inside the lock, so a save that started earlier can never write an older snapshot after a newer one.
            try { lock (Gate) WriteAtomic(FilePath, JsonSerializer.Serialize(s, Indented)); }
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
