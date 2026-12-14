using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace RogControl.Services
{
    // Safety for undervolt and power limits.
    // 1) Start delay: nothing is applied automatically until the configured minutes have passed since Windows started,
    //    or since RogControl started when that is later (with Windows Fast Startup the Windows uptime keeps counting
    //    across a normal shut down, so the app start is the safer clock).
    // 2) Crash guard: a marker file is written when values are sent to the CPU or firmware and removed when RogControl
    //    closes normally (also at Windows shut down). If the marker is still there after Windows has restarted, the PC
    //    went down while the values were active (crash, freeze, power button), so nothing is applied automatically
    //    until the user confirms in the CPU and undervolt section.
    public static class TuningGuard
    {
        static readonly DateTime AppStartUtc = Process.GetCurrentProcess().StartTime.ToUniversalTime();
        static readonly object Gate = new object();
        static bool _checked, _suspect;
        static DateTime _suspectAt;

        static string MarkerPath { get { return Path.Combine(Log.Dir, "tuning-active.txt"); } }
        // Kept until the user confirms, so a later normal shut down cannot clear the suspicion (that would allow
        // crash, safe boot, normal exit, crash again ... instead of stopping after the first crash).
        static string CrashPath { get { return Path.Combine(Log.Dir, "tuning-crash.txt"); } }

        public static DateTime BootUtc { get { return DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64); } }

        public static double MinutesSinceStart
        {
            get
            {
                double windows = Environment.TickCount64 / 60000.0;
                double app = (DateTime.UtcNow - AppStartUtc).TotalMinutes;
                return Math.Max(0, Math.Min(windows, app));
            }
        }

        public static bool DelayPassed(int minutes) { return MinutesSinceStart >= minutes; }

        // True when the last session with active undervolt or limits ended without RogControl closing normally.
        public static bool SuspectedCrash
        {
            get { Check(); lock (Gate) return _suspect; }
        }

        public static DateTime SuspectedAt { get { Check(); lock (Gate) return _suspectAt; } }

        static void Check()
        {
            lock (Gate)
            {
                if (_checked) return;
                _checked = true;
                try
                {
                    DateTime armed;
                    if (File.Exists(CrashPath))
                    {
                        // A crash found in an earlier session that the user has not confirmed yet.
                        _suspect = true;
                        _suspectAt = ReadTime(CrashPath).ToLocalTime();
                        Log.Warn("Crash guard: still waiting for your confirmation after the crash of " + _suspectAt.ToString("yyyy-MM-dd HH:mm") + ". Nothing is applied automatically until you confirm in the CPU and undervolt section.");
                        return;
                    }
                    if (!File.Exists(MarkerPath)) return;
                    DateTime? boot;
                    armed = ReadMarker(MarkerPath, out boot);
                    // Written during an earlier Windows start: the previous session did not end with a normal RogControl exit.
                    // The boot time tells it apart even when the PC restarted seconds after the write; markers of older
                    // versions have no boot time and are judged by the write time.
                    bool down = boot.HasValue ? OtherBoot(boot.Value) : armed < BootUtc.AddMinutes(-1);
                    if (down)
                    {
                        _suspect = true;
                        _suspectAt = armed.ToLocalTime();
                        File.WriteAllText(CrashPath, armed.ToString("o", CultureInfo.InvariantCulture));
                        Log.Warn("Crash guard: undervolt or power limits were active when Windows last stopped (" + _suspectAt.ToString("yyyy-MM-dd HH:mm") + ") and RogControl did not close normally. Nothing is applied automatically until you confirm in the CPU and undervolt section.");
                    }
                }
                catch (Exception ex) { Log.Warn("Crash guard check failed: " + ex.Message); }
            }
        }

        // True when bootUtc (a BootUtc saved earlier) belongs to another Windows start than this one. A few seconds are
        // allowed for clock corrections; a restart takes far longer than that.
        public static bool OtherBoot(DateTime bootUtc)
        {
            return Math.Abs((bootUtc.ToUniversalTime() - BootUtc).TotalSeconds) > 10;
        }

        // Marker format: the write time, then "boot <BootUtc>" on a second line (older versions wrote the time only).
        static DateTime ReadMarker(string path, out DateTime? boot)
        {
            boot = null;
            DateTime t;
            string[] lines = File.ReadAllLines(path);
            foreach (string l in lines)
            {
                string x = l.Trim();
                if (!x.StartsWith("boot ", StringComparison.Ordinal)) continue;
                if (DateTime.TryParse(x.Substring(5), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t)) boot = t;
            }
            if (lines.Length == 0 || !DateTime.TryParse(lines[0].Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t))
                t = File.GetLastWriteTimeUtc(path);
            return t;
        }

        static DateTime ReadTime(string path)
        {
            DateTime t;
            string text = File.ReadAllText(path).Trim();
            if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t))
                t = File.GetLastWriteTimeUtc(path);
            return t;
        }

        // Automatic apply (at start, after sleep, timers) is allowed when the delay has passed and no crash is suspected.
        public static bool AutoAllowed(bool crashGuardOn, int delayMinutes)
        {
            if (crashGuardOn && SuspectedCrash) return false;
            return DelayPassed(delayMinutes);
        }

        public static void Arm()
        {
            Check();
            lock (Gate)
            {
                try
                {
                    // Written through to the disk, so it is there even when the PC goes down right after the write.
                    ConfigService.WriteAtomic(MarkerPath, DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) + Environment.NewLine
                        + "boot " + BootUtc.ToString("o", CultureInfo.InvariantCulture));
                }
                catch (Exception ex) { Log.Debug("Crash guard marker not written: " + ex.Message); }
            }
        }

        // Called on a normal exit and at Windows shut down.
        public static void Disarm()
        {
            lock (Gate)
            {
                try { if (File.Exists(MarkerPath)) File.Delete(MarkerPath); }
                catch (Exception ex) { Log.Debug("Crash guard marker not removed: " + ex.Message); }
            }
        }

        // The user confirmed that the settings are fine: automatic apply resumes.
        public static void Clear()
        {
            lock (Gate)
            {
                _checked = true;
                _suspect = false;
            }
            Disarm();
            try { if (File.Exists(CrashPath)) File.Delete(CrashPath); } catch (Exception ex) { Log.Warn("Crash guard record not removed: " + ex.Message); }
            Log.Info("Crash guard cleared by the user: undervolt and power limits may be applied automatically again");
        }
    }
}
