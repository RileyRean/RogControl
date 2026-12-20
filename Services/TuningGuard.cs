using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace RogControl.Services
{
    // Safety for undervolt and power limits.
    // 1) Start delay: nothing is applied automatically until the configured minutes have passed since Windows started,
    //    or since RogControl started when that is later (with Windows Fast Startup the Windows uptime keeps counting
    //    across a normal shut down, so the app start is the safer clock).
    // 2) Crash guard: a marker file is written when values are sent to the CPU or firmware. The SMU and the firmware keep
    //    negative Curve Optimizer values and power limits until Windows restarts, also after RogControl closed, so the
    //    marker stays while any of them is active: it is removed when nothing RogControl sent is active any more, or when
    //    Windows shuts down or restarts normally. A normal exit with values still active leaves it with an 'exited' line;
    //    at the next Windows start the System log then decides (Kernel-Power 41 or EventLog 6008 after that exit = crash).
    //    A marker from this Windows start (app restarted, for example by the updater) is never a crash: its 'active' line
    //    says what is still on the CPU. If the marker is still there after Windows has restarted without a normal shut
    //    down, the PC went down while the values were active (crash, freeze, power button), so nothing is applied
    //    automatically until the user confirms in the CPU and undervolt section.
    public static class TuningGuard
    {
        static readonly DateTime AppStartUtc = Process.GetCurrentProcess().StartTime.ToUniversalTime();
        static readonly object Gate = new object();
        static bool _checked, _suspect;
        static DateTime _suspectAt;

        // What RogControl sent in this Windows start and is still active. Curve Optimizer: _curveAll after a negative
        // all-core value (cleared by 0 on every core), CurveCores for negative per-core values (key: the SMU core mask).
        // Power limits (SMU or ASUS firmware) stay until the next restart, so _limits is never cleared while Windows runs.
        public const uint AllCores = 0xFFFFFFFF;
        static bool _curveAll, _limits, _windowsEnding;
        static readonly HashSet<uint> CurveCores = new HashSet<uint>();
        static readonly HashSet<uint> ZeroCores = new HashSet<uint>();
        // The 'active' line last written to the marker (null = no marker written by this process, or removed).
        static string _written;

        static bool ActiveLocked { get { return _curveAll || CurveCores.Count > 0 || _limits; } }
        public static bool CurveActive { get { Check(); lock (Gate) return _curveAll || CurveCores.Count > 0; } }
        public static bool LimitsActive { get { Check(); lock (Gate) return _limits; } }
        // True while negative Curve Optimizer values or power limits RogControl sent in this Windows start are still active.
        public static bool ValuesActive { get { Check(); lock (Gate) return ActiveLocked; } }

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
                    if (File.Exists(CrashPath))
                    {
                        // A crash found in an earlier session that the user has not confirmed yet.
                        _suspect = true;
                        _suspectAt = ReadTime(CrashPath).ToLocalTime();
                        Log.Warn("Crash guard: still waiting for your confirmation after the crash of " + _suspectAt.ToString("yyyy-MM-dd HH:mm") + ". Nothing is applied automatically until you confirm in the CPU and undervolt section.");
                    }
                    if (!File.Exists(MarkerPath)) return;
                    DateTime? boot, exited;
                    string active;
                    DateTime armed = ReadMarker(MarkerPath, out boot, out active, out exited);
                    // Written during an earlier Windows start: the previous session did not end with a normal Windows shut down.
                    // The boot time tells it apart even when the PC restarted seconds after the write; markers of older
                    // versions have no boot time and are judged by the write time.
                    bool down = boot.HasValue ? OtherBoot(boot.Value) : armed < BootUtc.AddMinutes(-1);
                    if (!down)
                    {
                        // Same Windows start (RogControl was closed or restarted, for example by the updater): not a crash.
                        // The values RogControl sent before are still on the CPU. A marker without an 'active' line comes
                        // from an older version, which removed it at every normal exit: assume both kinds are active.
                        if (active == null) { _curveAll = true; _limits = true; }
                        else
                        {
                            if (active.IndexOf("curve", StringComparison.Ordinal) >= 0) _curveAll = true;
                            if (active.IndexOf("limits", StringComparison.Ordinal) >= 0) _limits = true;
                        }
                        if (ActiveLocked)
                        {
                            Log.Info("Crash guard: still active from earlier in this Windows start: " + ActiveText() + "; the marker stays until Windows restarts or they are set back");
                            WriteMarker(null);
                        }
                        else DeleteMarker();
                        return;
                    }
                    if (_suspect) return;
                    if (exited.HasValue)
                    {
                        // RogControl closed normally with values active, and Windows went on without it. A normal shut down
                        // leaves no Kernel-Power 41 or EventLog 6008; when the log cannot be read, it counts as a crash.
                        string why;
                        if (!UnexpectedShutdownSince(exited.Value, out why))
                        {
                            Log.Info("Crash guard: RogControl closed normally at " + exited.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + " with undervolt or power limits active, and Windows shut down normally afterwards (" + why + "): no crash");
                            DeleteMarker();
                            return;
                        }
                        Log.Warn("Crash guard: RogControl had closed normally with undervolt or power limits active, but Windows did not shut down normally afterwards (" + why + ")");
                    }
                    _suspect = true;
                    _suspectAt = armed.ToLocalTime();
                    File.WriteAllText(CrashPath, armed.ToString("o", CultureInfo.InvariantCulture));
                    Log.Warn("Crash guard: undervolt or power limits were active when Windows last stopped (" + _suspectAt.ToString("yyyy-MM-dd HH:mm") + ") and Windows did not shut down normally. Nothing is applied automatically until you confirm in the CPU and undervolt section.");
                }
                catch (Exception ex) { Log.Warn("Crash guard check failed: " + ex.Message); }
            }
        }

        static string Wevtutil { get { return Path.Combine(Environment.SystemDirectory, "wevtutil.exe"); } }

        static string Iso(DateTime utc) { return utc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.000Z", CultureInfo.InvariantCulture); }

        // True when the System log has an unexpected shut down (Kernel-Power 41 or EventLog 6008, both written at the next
        // start) between the exit and a little after this start, or when the log cannot be read (fail closed).
        static bool UnexpectedShutdownSince(DateTime exitedUtc, out string why)
        {
            string span = " and TimeCreated[@SystemTime>='" + Iso(exitedUtc.AddMinutes(-1)) + "' and @SystemTime<='" + Iso(BootUtc.AddMinutes(15)) + "']";
            var checks = new[] { new[] { "Microsoft-Windows-Kernel-Power", "41" }, new[] { "EventLog", "6008" } };
            foreach (var c in checks)
            {
                string filter = "*[System[Provider[@Name='" + c[0] + "'] and (EventID=" + c[1] + ")" + span + "]]";
                string output;
                int code;
                try { code = Proc.Run(Wevtutil, "qe System /q:\"" + filter + "\" /c:1 /f:xml", out output, 10000); }
                catch (Exception ex) { why = "the Windows log could not be read: " + ex.Message; return true; }
                if (code != 0) { why = "the Windows log could not be read (wevtutil " + code + ")"; return true; }
                // The XML form is not translated, unlike the text form.
                if (output != null && output.IndexOf("<Event", StringComparison.Ordinal) >= 0) { why = c[0] + " event " + c[1] + " in the Windows log"; return true; }
            }
            why = "no unexpected shut down in the Windows log";
            return false;
        }

        // True when bootUtc (a BootUtc saved earlier) belongs to another Windows start than this one. A few seconds are
        // allowed for clock corrections; a restart takes far longer than that.
        public static bool OtherBoot(DateTime bootUtc)
        {
            return Math.Abs((bootUtc.ToUniversalTime() - BootUtc).TotalSeconds) > 10;
        }

        // Marker format: the write time, then "boot <BootUtc>" on a second line (older versions wrote the time only),
        // "active <curve> <limits>" (what is still on the CPU; missing in older versions) and, after a normal exit with values
        // still active, "exited <time>".
        static DateTime ReadMarker(string path, out DateTime? boot, out string active, out DateTime? exited)
        {
            boot = null;
            exited = null;
            active = null;
            DateTime t;
            string[] lines = File.ReadAllLines(path);
            foreach (string l in lines)
            {
                string x = l.Trim();
                if (x == "active" || x.StartsWith("active ", StringComparison.Ordinal)) { active = x.Substring(6); continue; }
                if (x.StartsWith("exited ", StringComparison.Ordinal))
                {
                    if (DateTime.TryParse(x.Substring(7), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t)) exited = t;
                    continue;
                }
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

        // Writes the marker before a write that may make values active. Callers that know what they send use CurveSending or
        // LimitsSending, which also record it.
        public static void Arm()
        {
            Check();
            lock (Gate) WriteMarker(null);
        }

        // Before a Curve Optimizer value goes to the SMU (RyzenSmu.SetCurveAll / SetCurveCore). key: AllCores or the core mask.
        public static void CurveSending(uint key, int counts)
        {
            if (counts >= 0) return;
            Check();
            lock (Gate)
            {
                if (key == AllCores) { _curveAll = true; CurveCores.Clear(); ZeroCores.Clear(); }
                else { CurveCores.Add(key); ZeroCores.Remove(key); }
                Update();
            }
        }

        // After a Curve Optimizer value was sent: a 0 the SMU accepted takes that core (or every core) off the active list.
        public static void CurveSent(uint key, int counts, bool accepted)
        {
            if (counts != 0 || !accepted) return;
            Check();
            lock (Gate)
            {
                if (key == AllCores) { _curveAll = false; CurveCores.Clear(); ZeroCores.Clear(); }
                else
                {
                    CurveCores.Remove(key);
                    if (_curveAll)
                    {
                        ZeroCores.Add(key);
                        if (ZeroCores.Count >= Math.Max(1, CpuTopology.Cores.Count)) { _curveAll = false; ZeroCores.Clear(); }
                    }
                }
                Update();
            }
        }

        // Before a power limit goes to the SMU or the ASUS firmware: active until Windows restarts.
        public static void LimitsSending()
        {
            Check();
            lock (Gate)
            {
                _limits = true;
                Update();
            }
        }

        static string ActiveText()
        {
            var l = new List<string>();
            if (_curveAll || CurveCores.Count > 0) l.Add("negative Curve Optimizer values");
            if (_limits) l.Add("power limits");
            return l.Count == 0 ? "nothing" : string.Join(" and ", l);
        }

        static string ActiveLine()
        {
            return "active" + (_curveAll || CurveCores.Count > 0 ? " curve" : "") + (_limits ? " limits" : "");
        }

        // Under Gate: the marker follows the active values (written when they change, removed when nothing is active).
        static void Update()
        {
            if (!ActiveLocked) { if (_written != null) { DeleteMarker(); Log.Info("Crash guard: nothing RogControl sent is active any more; marker removed"); } return; }
            if (_written != ActiveLine()) WriteMarker(null);
        }

        // Under Gate.
        static void WriteMarker(DateTime? exitedUtc)
        {
            // Windows is shutting down: values end with it, so a write now (a test putting values back, a timer re-apply)
            // must not leave a marker that the next start would read as a crash.
            if (_windowsEnding) return;
            try
            {
                // Written through to the disk, so it is there even when the PC goes down right after the write.
                string line = ActiveLine();
                ConfigService.WriteAtomic(MarkerPath, DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) + Environment.NewLine
                    + "boot " + BootUtc.ToString("o", CultureInfo.InvariantCulture) + Environment.NewLine
                    + line
                    + (exitedUtc.HasValue ? Environment.NewLine + "exited " + exitedUtc.Value.ToString("o", CultureInfo.InvariantCulture) : ""));
                _written = line;
            }
            catch (Exception ex) { Log.Debug("Crash guard marker not written: " + ex.Message); }
        }

        // Under Gate.
        static void DeleteMarker()
        {
            try { if (File.Exists(MarkerPath)) File.Delete(MarkerPath); }
            catch (Exception ex) { Log.Debug("Crash guard marker not removed: " + ex.Message); }
            _written = null;
        }

        // RogControl closes normally (also at a Windows log off, which keeps Windows and the values running). The marker
        // stays while values are active, because the SMU and the firmware keep them until Windows restarts.
        public static void AppExit()
        {
            Check();
            lock (Gate)
            {
                if (_windowsEnding) return;
                if (!ActiveLocked) { DeleteMarker(); return; }
                WriteMarker(DateTime.UtcNow);
                Log.Info("Crash guard: " + ActiveText() + " stay active until Windows restarts; the marker is kept");
            }
        }

        // Windows shuts down or restarts (SessionEnding with reason Shutdown): the values end with it, so this is no crash.
        // Removed at once, because Windows may end the process before OnExit has finished.
        public static void WindowsShutdown()
        {
            lock (Gate)
            {
                _windowsEnding = true;
                DeleteMarker();
            }
        }

        // After 'Hand control back to Windows': removes the marker when nothing RogControl sent is active any more.
        // Returns true when it was removed (or there was nothing to remove).
        public static bool DisarmIfIdle()
        {
            Check();
            lock (Gate)
            {
                if (ActiveLocked) return false;
                DeleteMarker();
                return true;
            }
        }

        // The user confirmed that the settings are fine: automatic apply resumes. Only the crash record is cleared; the live
        // marker stays (written again for this Windows start) while values RogControl sent are active.
        public static void Clear()
        {
            Check();
            lock (Gate)
            {
                _suspect = false;
                if (ActiveLocked) WriteMarker(null);
                else DeleteMarker();
            }
            try { if (File.Exists(CrashPath)) File.Delete(CrashPath); } catch (Exception ex) { Log.Warn("Crash guard record not removed: " + ex.Message); }
            Log.Info("Crash guard cleared by the user: undervolt and power limits may be applied automatically again");
        }
    }
}
