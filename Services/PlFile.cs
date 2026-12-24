using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace RogControl
{
    public class PlEntry
    {
        public bool Use { get; set; }
        public int Value { get; set; }
    }

    // The limits of Tuning, Processor and Tuning, NVIDIA GPU (power-limits.json, and a part of every profile). Each side has its
    // own switch. Pure, so the automated tests cover it.
    public class PlFile
    {
        // The processor limits. In files of versions before the two switches it stands for both sides.
        public bool Enabled { get; set; }
        // The limits and clocks of the NVIDIA GPU; null in those older files.
        public bool? GpuEnabled { get; set; }
        // Show (and send) the SMU limits even though the firmware has its own CPU limits (A0). Off by default, as in G-Helper.
        public bool ShowSmu { get; set; }
        public Dictionary<string, PlEntry> Entries { get; set; } = new Dictionary<string, PlEntry>();

        [JsonIgnore]
        public bool AnyOn { get { return On(false) || On(true); } }

        public bool On(bool gpu) { return gpu ? GpuEnabled ?? Enabled : Enabled; }

        // Switching one side never changes the other, also in an older file.
        public void Switch(bool gpu, bool on)
        {
            GpuEnabled = gpu ? on : On(true);
            if (!gpu) Enabled = on;
        }

        public void SwitchOff() { Enabled = false; GpuEnabled = false; }

        // GPU power above the base, Dynamic Boost, temperature target and the clocks. The two rows about power shared between
        // processor and GPU (9C, 9F) belong to the processor.
        public static bool IsGpu(string key) { return key == "98" || key == "C0" || key == "C2" || key.StartsWith("NV_", StringComparison.Ordinal); }

        // Copies the limits into another file; entries only that one has are switched off. The entries themselves stay the same
        // objects, because the rows in the window hold on to them.
        public void CopyTo(PlFile to)
        {
            bool gpu = On(true);
            to.Enabled = Enabled;
            to.GpuEnabled = gpu;
            to.ShowSmu = ShowSmu;
            var from = Entries ?? new Dictionary<string, PlEntry>();
            foreach (var kv in to.Entries) if (kv.Value != null && !from.ContainsKey(kv.Key)) kv.Value.Use = false;
            foreach (var kv in from)
            {
                if (kv.Value == null) continue;
                PlEntry e;
                if (!to.Entries.TryGetValue(kv.Key, out e) || e == null) to.Entries[kv.Key] = e = new PlEntry();
                e.Use = kv.Value.Use;
                e.Value = kv.Value.Value;
            }
        }

        // The active limits in words (Services/TuningGuard.cs) after only one side was sent again: the other side's stay active.
        // The names of the GPU's rows all start with "NVIDIA".
        public static string Merge(string active, string sent, bool cpu, bool gpu)
        {
            var kept = (active ?? "").Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries).Where(v => v.StartsWith("NVIDIA", StringComparison.Ordinal) ? !gpu : !cpu);
            return string.Join(", ", kept.Concat(new[] { sent ?? "" }).Where(v => v.Length > 0));
        }
    }
}
