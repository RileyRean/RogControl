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
        // Heavy work (a render, a compiler), not a game.
        public bool Work { get; set; }
    }

    // The games noticed by their load (found-games.json in the data folder), so that they count from their next start on, however
    // light they are, and the heavy work noticed the same way, which then counts sooner, but still only while it works. The
    // buttons in Automation put one on the ignored programs, which always win over this list.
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
                .Where(g => g != null && !string.IsNullOrWhiteSpace(g.Name) && !string.IsNullOrWhiteSpace(g.Path)).GroupBy(g => g.Work).SelectMany(g => g.Take(Most)).ToList();
        }

        public static List<FoundGame> All() { lock (Gate) return Games().ToList(); }
        // work: as heavy work, else as a game.
        public static bool Has(string path, bool work = false) { lock (Gate) return Games().Any(g => g.Work == work && Same(g.Path, path)); }

        public static void Add(string name, string path, bool work = false)
        {
            lock (Gate)
            {
                if (Has(path, work)) return;
                Put(Games(), new FoundGame { Name = name, Path = path, Found = DateTime.Now, Work = work });
                Save();
            }
        }

        // A program is one or the other, as it was noticed last. The oldest of its kind goes when there are too many.
        public static void Put(List<FoundGame> games, FoundGame g)
        {
            games.RemoveAll(x => Same(x.Path, g.Path));
            if (games.Count(x => x.Work == g.Work) >= Most) games.Remove(games.First(x => x.Work == g.Work));
            games.Add(g);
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
