using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Win32;
using RogControl.Models;

namespace RogControl.Services
{
    // Manages the Windows "Variable refresh rate" toggle (Settings > System > Display > Graphics).
    // It only touches the Windows flag. The panel, the GPU driver (G-Sync / FreeSync) and the game still decide whether VRR really runs.
    public class VrrService
    {
        const string KeyPath = @"Software\Microsoft\DirectX\UserGpuPreferences";
        const string ValueName = "DirectXUserGlobalSettings";
        const string Flag = "VRROptimizeEnable";
        DateTime _at = DateTime.MinValue;
        public string Status = "not checked";

        static List<string> Parts(string raw)
        {
            return (raw ?? "").Split(';').Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        }

        static string Describe(bool? v) { return v == true ? "on" : v == false ? "off" : "not set"; }

        public bool? Read()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(KeyPath))
                {
                    if (k == null) return null;
                    string raw = k.GetValue(ValueName) as string;
                    if (raw == null) return null;
                    foreach (var p in Parts(raw))
                        if (p.StartsWith(Flag + "=", StringComparison.OrdinalIgnoreCase)) return p.EndsWith("=1");
                    return null;
                }
            }
            catch (Exception ex) { Log.Warn("Could not read the Windows VRR setting: " + ex.Message); return null; }
        }

        void Ensure(bool dry)
        {
            bool? cur = Read();
            if (cur == true) { Status = "on"; return; }
            if (dry)
            {
                Log.Info("[DRYRUN] Would turn on the Windows variable refresh rate setting (currently " + Describe(cur) + ")");
                Status = Describe(cur) + " (dry run: not changed)";
                return;
            }
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(KeyPath))
                {
                    string raw = k.GetValue(ValueName) as string ?? "";
                    var parts = Parts(raw).Where(p => !p.StartsWith(Flag + "=", StringComparison.OrdinalIgnoreCase)).ToList();
                    parts.Add(Flag + "=1");
                    k.SetValue(ValueName, string.Join(";", parts) + ";", RegistryValueKind.String);
                }
                Status = Describe(Read());
                Log.Info("Windows variable refresh rate setting turned on (was " + Describe(cur) + ", now " + Status + "). Running games may need a restart.");
            }
            catch (Exception ex)
            {
                Status = "failed";
                Log.Warn("Could not turn on the Windows VRR setting: " + ex.Message);
            }
        }

        public string CheckNow(AppSettings s, bool dry)
        {
            _at = DateTime.Now;
            if (s.VrrEnsure) Ensure(dry); else Status = Describe(Read()) + " (not managed)";
            return Status;
        }

        public void Tick(AppSettings s, bool dry)
        {
            double waitSec = s.VrrEnsure ? Math.Max(60, s.EnforceMinutes * 60) : 60;
            if (_at != DateTime.MinValue && (DateTime.Now - _at).TotalSeconds < waitSec) return;
            CheckNow(s, dry);
        }
    }
}
