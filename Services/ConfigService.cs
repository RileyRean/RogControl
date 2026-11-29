using System;
using System.IO;
using System.Text.Json;
using RogControl.Models;

namespace RogControl.Services
{
    public static class ConfigService
    {
        static string FilePath { get { return System.IO.Path.Combine(Log.Dir, "settings.json"); } }

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath));
                    if (s != null) return s;
                }
            }
            catch (Exception ex) { Log.Error("Settings load failed, using defaults: " + ex.Message); }
            var d = new AppSettings();
            Save(d);
            return d;
        }

        public static void Save(AppSettings s)
        {
            try
            {
                Directory.CreateDirectory(Log.Dir);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) { Log.Error("Settings save failed: " + ex.Message); }
        }
    }
}