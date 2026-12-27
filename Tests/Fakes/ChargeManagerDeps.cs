using System.Collections.Generic;
using RogControl.Models;

namespace RogControl.Services
{
    // Test stand-ins for what Services/ChargeManager.cs calls. The real classes need Windows (ATKACPI driver, WMI, files in
    // %ProgramData%). ChargeManager itself is the product file; its registry write is replaced through RateWriter.

    // Records every write instead of sending it to the firmware.
    public class AsusAcpi
    {
        public readonly List<int> Writes = new List<int>();
        public int Answer = 1;

        public bool TryOpen() { return true; }
        public int DeviceGet(uint id) { return Writes.Count > 0 ? Writes[Writes.Count - 1] : -1; }
        public int DeviceSet(uint id, int value) { Writes.Add(value); return Answer; }
    }

    public class BatteryInfo
    {
        public bool Present;
        public bool OnAc;
        public int Percent;
    }

    public static class ConfigService
    {
        public static void Save(AppSettings s) { }
        public static void WriteAtomic(string path, string text) { }
    }

    // For FactoryLimits, whose tests use only the part without the file.
    public static class PcInfo { public const string BiosVersion = "1"; }

    public static class SelfTestGate
    {
        public static bool ChargeOk(AppSettings s) { return true; }
    }
}
