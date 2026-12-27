using System;
using System.Collections.Generic;

namespace RogControl.Services
{
    // The last check of a power or temperature limit for the ASUS firmware, right before the write (Views/LimitsExtras.cs).
    // The rows clamp what is typed or loaded; this refuses instead, so a mistake there never reaches the firmware.
    public static class AsusLimitRules
    {
        public readonly struct Range
        {
            public readonly int Min, Max, Step;
            public Range(int min, int max, int step = 1) { Min = min; Max = max; Step = step; }
        }

        // The highest power limit of an NVIDIA laptop GPU that is believed when the driver reports it.
        public const int HighestGpuW = 250;
        // The highest extra GPU power while the driver has not told its limit.
        public const int GpuExtraW = 75;

        // By firmware device, the same ranges as the rows (G-Helper AsusACPI.cs). A device that is not here is never written.
        static readonly Dictionary<uint, Range> Ranges = new Dictionary<uint, Range>
        {
            { 0x001200A3, new Range(5, 150) },     // CPU sustained power
            { 0x001200A0, new Range(5, 150) },     // CPU slow boost
            { 0x001200C1, new Range(5, 150) },     // CPU fast boost
            { 0x001200B0, new Range(5, 100) },     // CPU power, all-AMD models
            { 0x0012009E, new Range(75, 97) },     // CPU temperature
            { 0x00120098, new Range(0, GpuExtraW) }, // GPU extra power
            { 0x001200C0, new Range(5, 25) },      // GPU boost
            { 0x001200C2, new Range(75, 87) },     // GPU temperature
            { 0x0012009C, new Range(0, 10, 5) },   // GPU to CPU
            { 0x0012009F, new Range(0, 40) }       // cross loading
        };

        // The range on this model, or null for an unknown device. gpuExtra: GpuExtra() once the driver has told its limit.
        public static Range? For(uint id, AsusModelLimits.Limits model, int? gpuExtra = null)
        {
            Range r;
            if (model == null || !Ranges.TryGetValue(id, out r)) return null;
            int max = r.Max;
            switch (id)
            {
                case 0x001200A3: case 0x001200A0: case 0x001200C1: max = Math.Min(max, model.Total); break;
                case 0x0012009F: max = Math.Min(max, model.CrossLoad); break;
                case 0x001200C0: max = Math.Min(max, model.GpuBoost); break;
                case 0x00120098: if (gpuExtra.HasValue) max = Math.Min(HighestGpuW, gpuExtra.Value); break;
            }
            return new Range(r.Min, max, r.Step);
        }

        // G-Helper (Fans.cs InitGPUPower): the extra power is the NVIDIA maximum minus the base power and minus Dynamic Boost.
        public static int GpuExtra(int gpuMaxW, int baseW, int boostW) { return Math.Max(0, gpuMaxW - baseW - boostW); }

        public static bool Allowed(uint id, int value, AsusModelLimits.Limits model, int? gpuExtra = null)
        {
            var r = For(id, model, gpuExtra);
            return r.HasValue && value >= r.Value.Min && value <= r.Value.Max && (value - r.Value.Min) % r.Value.Step == 0;
        }
    }
}
