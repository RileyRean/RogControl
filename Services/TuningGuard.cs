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
    //    until the user confirms in the General tab.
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
                        Log.Warn("Crash guard: still waiting for your confirmation after the crash of " + _suspectAt.ToString("yyyy-MM-dd HH:mm") + ". Nothing is applied automatically until you confirm in the General tab.");
                        return;
                    }
                    if (!File.Exists(MarkerPath)) return;
                    armed = ReadTime(MarkerPath);
                    // Written before this Windows start: the previous session did not end with a normal RogControl exit.
                    if (armed < BootUtc.AddMinutes(-1))
                    {
                        _suspect = true;
                        _suspectAt = armed.ToLocalTime();
                        File.WriteAllText(CrashPath, armed.ToString("o", CultureInfo.InvariantCulture));
                        Log.Warn("Crash guard: undervolt or power limits were active when Windows last stopped (" + _suspectAt.ToString("yyyy-MM-dd HH:mm") + ") and RogControl did not close normally. Nothing is applied automatically until you confirm in the General tab.");
                    }
                }
                catch (Exception ex) { Log.Warn("Crash guard check failed: " + ex.Message); }
            }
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
                    Directory.CreateDirectory(Log.Dir);
                    File.WriteAllText(MarkerPath, DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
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
