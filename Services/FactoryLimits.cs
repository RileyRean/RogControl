using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace RogControl.Services
{
    // The highest power limits the maker's firmware was seen with, in watts. The processor keeps RogControl's own limits when RogControl
    // restarts, so a reading at start alone could take a lower limit of its own for the maker's and close the range above it.
    // Kept per processor name and BIOS version in factory-limits.json in the admin-only data folder. The file only ever takes
    // part as if it had just been read from the processor: SmuCeilings.WithFactory and IntelRules.Highest still cap it at twice
    // the preset of the processor that is in the PC now, so a broken file cannot open the range further. Not used on the G614PW,
    // whose ceilings are fixed.
    public static class FactoryLimits
    {
        // More is a board without limits (4095 W) or a misread table.
        const int MostW = 500, MostEntries = 20;

        static readonly object Gate = new object();
        static string FilePath { get { return Path.Combine(Log.Dir, "factory-limits.json"); } }

        // count: how many limits this processor has. now: the limits the processor works with (null: not read). ours: RogControl's own limits may be among them, so they are
        // not recorded. Returns the recorded values with the new ones, null when there are none.
        public static int[] Keep(string cpu, int count, double[] now, bool ours)
        {
            lock (Gate)
            {
                try
                {
                    string old = File.Exists(FilePath) ? File.ReadAllText(FilePath) : null, text;
                    var r = Merge(old, cpu + " | " + PcInfo.BiosVersion, count, now, ours, out text);
                    if (text != null) ConfigService.WriteAtomic(FilePath, text);
                    return r;
                }
                catch (Exception ex) { Log.Warn("Factory power limits: " + ex.Message); return null; }
            }
        }

        // The same without the file. newText: what has to be written, null when nothing changed.
        public static int[] Merge(string text, string key, int count, double[] now, bool ours, out string newText)
        {
            newText = null;
            Dictionary<string, int[]> all = null;
            try { if (!string.IsNullOrWhiteSpace(text)) all = JsonSerializer.Deserialize<Dictionary<string, int[]>>(text); }
            catch (JsonException) { }
            if (all == null) all = new Dictionary<string, int[]>();
            int[] had;
            all.TryGetValue(key, out had);
            if (had != null && (had.Any(v => v < 0 || v > MostW) || had.Length != count)) had = null;
            if (ours || now == null) return had;
            // 0 stands for a value that made no sense.
            var best = now.Select((v, i) => Math.Max(had == null ? 0 : had[i], v >= 1 && v <= MostW ? (int)Math.Round(v) : 0)).ToArray();
            if (best.All(v => v == 0)) return null;
            if (had != null && best.SequenceEqual(had)) return had;
            if (all.Count >= MostEntries) all.Clear();
            all[key] = best;
            newText = JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true });
            return best;
        }
    }
}
