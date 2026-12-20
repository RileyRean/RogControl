using System;

namespace RogControl.Services
{
    // Test stand-in for the allowlist part of Services/ChargeManager.cs, which AppSettings.Normalize calls. The real class
    // is not compiled here because it pulls in Windows-only services (registry, WMI battery, ConfigService, WinForms).
    // ProductSourceGuardTests checks that the product file still has the same device id and allowlist, so this copy cannot
    // drift unnoticed.
    public class ChargeManager
    {
        public const uint BatteryLimitDevice = 0x00120057;
        static readonly uint[] AllowedDevices = { BatteryLimitDevice };

        static uint? Parse(string id)
        {
            try { return Convert.ToUInt32((id ?? "").Trim(), 16); }
            catch { return null; }
        }

        public static bool IsAllowedDevice(string id)
        {
            var v = Parse(id);
            return v.HasValue && Array.IndexOf(AllowedDevices, v.Value) >= 0;
        }
    }
}
