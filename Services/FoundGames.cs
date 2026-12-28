using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace RogControl.Services
{
    public sealed class FoundGame
    {
        // Without .exe.
        public string Name { get; set; } = "";
        public string Path { get; set; } = "";
        public DateTime Found { get; set; }
    }

    // The games noticed by their load (found-games.json in the data folder), so that they count from their next start on, however
    // light they are. 'Not a game' in Automation puts one on the ignored programs, which always win over this list.
    public static class FoundGames
    {
        public const int Most = 100;
        static readonly object Gate = new object();
        static List<FoundGame> _games;
        static string FilePath { get { return System.IO.Path.Combine(Log.Dir, "found-games.json"); } }

        // Inside Gate.
        static List<FoundGame> Games()
        {
            if (_games != null) return _games;
            try { _games = File.Exists(FilePath) ? Read(File.ReadAllText(FilePath)) : new List<FoundGame>(); }
            catch (Exception ex) { _games = new List<FoundGame>(); Log.Warn("The games noticed by their load could not be read: " + ex.Message); }
            return _games;
        }

        public static List<FoundGame> Read(string json)
        {
            return (JsonSerializer.Deserialize<List<FoundGame>>(json) ?? new List<FoundGame>())
                .Where(g => g != null && !string.IsNullOrWhiteSpace(g.Name) && !string.IsNullOrWhiteSpace(g.Path)).Take(Most).ToList();
        }

        public static List<FoundGame> All() { lock (Gate) return Games().ToList(); }
        public static bool Has(string path) { lock (Gate) return Games().Any(g => Same(g.Path, path)); }

        // The oldest goes when the list is full.
        public static void Add(string name, string path)
        {
            lock (Gate)
            {
                if (Has(path)) return;
                var games = Games();
                if (games.Count >= Most) games.RemoveAt(0);
                games.Add(new FoundGame { Name = name, Path = path, Found = DateTime.Now });
                Save();
            }
        }

        public static void Clear() { lock (Gate) { if (Games().Count == 0) return; Games().Clear(); Save(); } }

        static void Save()
        {
            try { ConfigService.WriteAtomic(FilePath, JsonSerializer.Serialize(_games)); }
            catch (Exception ex) { Log.Warn("The games noticed by their load could not be saved: " + ex.Message); }
        }

        public static bool Same(string a, string b) { return string.Equals(Unversioned(a), Unversioned(b), StringComparison.OrdinalIgnoreCase); }

        // The folder of a Store app has its version in its name, which changes with every update: only the part before it counts.
        static string Unversioned(string path)
        {
            const string apps = @"\WindowsApps\";
            int at = path.IndexOf(apps, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return path;
            int cut = path.IndexOf('_', at + apps.Length), end = path.IndexOf('\\', at + apps.Length);
            return cut > 0 && end > cut ? path.Substring(0, cut) + path.Substring(end) : path;
        }
    }
}
