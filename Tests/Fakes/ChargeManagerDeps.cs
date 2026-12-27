using System;
using System.Collections.Generic;
using RogControl.Models;

namespace RogControl.Services
{
    // Test stand-ins for what Services/ChargeManager.cs and Services/FanLinkService.cs call. The real classes need Windows (ATKACPI driver, WMI).
    // Both services are the product files; ChargeManager's registry write is replaced through RateWriter.

    // Records every write instead of sending it to the firmware.
    public class AsusAcpi
    {
        public readonly List<int> Writes = new List<int>();
        public int Answer = 1;

        // As in Services/AsusAcpi.cs (FanLinkServiceTests compares them).
        public const uint DEV_CPU_FAN_CURVE = 0x00110024, DEV_GPU_FAN_CURVE = 0x00110025, DEV_MID_FAN_CURVE = 0x00110032;

        public bool Present = true;
        public readonly List<KeyValuePair<uint, byte[]>> Curves = new List<KeyValuePair<uint, byte[]>>();
        public Func<uint, int> CurveAnswer = id => 1;
        // The performance mode: writing it again hands the fans back to the firmware.
        public int Mode;
        public readonly List<int> ModeWrites = new List<int>();
        public int ModeAnswer = 1;

        public bool TryOpen() { return Present; }
        public int DeviceSet(uint id, byte[] data) { Curves.Add(new KeyValuePair<uint, byte[]>(id, (byte[])data.Clone())); return CurveAnswer(id); }
        public int GetMode() { return Mode; }
        public int SetMode(int mode) { ModeWrites.Add(mode); return ModeAnswer; }
        // As in Services/AsusAcpi.cs; Mode is what the firmware reports, whatever was written.
        public int ModeToKeep(int read) { return ReadbackRules.ModeToKeep(read, ModeWrites.Count > 0 && ModeAnswer == 1 ? ModeWrites[ModeWrites.Count - 1] : -1, Mode); }
        public int DeviceGet(uint id) { return Writes.Count > 0 ? Writes[Writes.Count - 1] : -1; }
        public int DeviceSet(uint id, int value) { Writes.Add(value); return Answer; }
    }

    public class BatteryInfo
    {
        public bool Present;
        public bool OnAc;
        public int Percent;
    }

    // For FactoryLimits, whose tests use only the part without the file.
    public static class PcInfo { public const string BiosVersion = "1"; }

    public static class SelfTestGate
    {
        public static bool ChargeOk(AppSettings s) { return true; }
    }
}
