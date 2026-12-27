using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace RogControl.Services
{
    // Safety for undervolt and power limits.
    // 1) Start delay: nothing is applied automatically until the configured minutes have passed since Windows started,
    //    or since RogControl started when that is later (with Windows Fast Startup the Windows uptime keeps counting
    //    across a normal shut down, so the app start is the safer clock).
    // 2) Crash guard: a marker file is written when values are sent to the CPU or firmware. The SMU and the firmware keep
    //    negative Curve Optimizer values and power limits until Windows restarts, also after RogControl closed, so the
    //    marker stays while any of them is active and is removed when nothing RogControl sent is active any more. A normal exit
    //    adds an 'exited' line and a Windows shut down an 'ending' line (another program may still cancel that shut down).
    //    A marker from this Windows start (app restarted, for example by the updater) is never a crash: its 'active' line
    //    says what is still on the CPU. A marker of an earlier start is judged from the Windows System log (CrashRules): what
    //    Windows wrote at the start that followed says whether that session ended normally, and if not, what points to the
    //    tuning, to the graphics driver or to nothing in particular.
    // 3) After a crash the values that were active are not applied automatically until the user answers in Tuning, Safety.
    //    One exception: a graphics driver blue screen lets them apply again once, unless there was another crash in the last
    //    7 days or a Curve Optimizer test was running. Every crash is kept in tuning-history.json.
    public static class TuningGuard
    {
        static readonly DateTime AppStartUtc = Process.GetCurrentProcess().StartTime.ToUniversalTime();
        static readonly object Gate = new object();
        static bool _checked;
        // What was active at the crash the user has not answered yet: only that is held back.
        static bool _suspectCurve, _suspectLimits;
        static CrashRecord _suspect;
        static CrashCause? _lastStop;

        // What RogControl sent in this Windows start and is still active. Curve Optimizer: _curveAll after a negative
        // all-core value (cleared by 0 on every core), CurveCores for negative per-core values (key: the SMU core mask).
        // Power limits (SMU or ASUS firmware) stay until the next restart, so _limits is never cleared while Windows runs.
        public const uint AllCores = 0xFFFFFFFF;
        static bool _curveAll, _limits, _windowsEnding;
        // The NVIDIA GPU curve in words ("" = none). It counts as a limit for the crash guard, but it can be taken back.
        static string _gpuCurve = "";
        // The raised GPU power limit in words ("" = none). Like a power limit it stays until Windows restarts, unless the driver was
        // seen to work with the factory limit again (Services/GpuPowerService.cs).
        static string _gpuPower = "";
        static readonly Dictionary<uint, int> CurveCores = new Dictionary<uint, int>();
        static readonly HashSet<uint> ZeroCores = new HashSet<uint>();
        // The curve and the raised clock offsets in words, and since when they are as they are (Services/GpuDriverWatch.cs).
        static string _gpuTuning = "";
        static DateTime _gpuSince = DateTime.UtcNow;
        public static string GpuTuning { get { Check(); lock (Gate) return _gpuTuning; } }
        public static bool GpuTuned { get { return GpuTuning.Length > 0; } }
        public static DateTime GpuSinceUtc { get { Check(); lock (Gate) return _gpuSince; } }
        public static bool GpuCurveActive { get { Check(); lock (Gate) return _gpuCurve.Length > 0; } }
        // The driver works with a raised power limit, or may do so.
        public static bool GpuPowerActive { get { Check(); lock (Gate) return _gpuPower.Length > 0; } }
        // For the crash history: the values in words, since when the curve is as it is, and the Curve Optimizer test step.
        static string _allText = "", _limitsText = "", _test = "";
        static DateTime _curveSince = DateTime.UtcNow;
        // The marker text last written, without its times (null = no marker written by this process, or removed).
        static string _written;
        // The marker of an earlier start is still there but could not be read or judged: evidence, not to be overwritten.
        static bool _unread;
        // Whether the crash guard is on (set by CoreTuner.Init). While it is, nothing is sent without a marker on the disk.
        public static Func<bool> GuardOn = () => true;
        public const string NoMarker = "the crash guard could not write its marker file (Tuning, Safety)";

        static bool ActiveLocked { get { return _curveAll || CurveCores.Count > 0 || _limits || _gpuCurve.Length > 0 || _gpuPower.Length > 0; } }
        public static bool CurveActive { get { Check(); lock (Gate) return _curveAll || CurveCores.Count > 0; } }
        public static string LimitsText { get { Check(); lock (Gate) return _limitsText; } }
        public static bool LimitsActive { get { Check(); lock (Gate) return _limits; } }
        // True while negative Curve Optimizer values or power limits RogControl sent in this Windows start are still active.
        public static bool ValuesActive { get { Check(); lock (Gate) return ActiveLocked; } }

        static string MarkerPath { get { return Path.Combine(Log.Dir, "tuning-active.txt"); } }
        // Kept until the user confirms, so a later normal shut down cannot clear the suspicion (that would allow
        // crash, safe boot, normal exit, crash again ... instead of stopping after the first crash).
        static string CrashPath { get { return Path.Combine(Log.Dir, "tuning-crash.txt"); } }

        static string HistoryPath { get { return Path.Combine(Log.Dir, "tuning-history.json"); } }
        static readonly JsonSerializerOptions Json = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };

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

        // True while a crash with active undervolt or limits waits for the user's answer.
        public static bool SuspectedCrash { get { Check(); lock (Gate) return _suspect != null; } }
        public static bool CurveSuspected { get { Check(); lock (Gate) return _suspectCurve; } }
        public static bool LimitsSuspected { get { Check(); lock (Gate) return _suspectLimits; } }
        // The crash that waits for an answer, or null.
        public static CrashRecord Suspect { get { Check(); lock (Gate) return _suspect; } }
        public static DateTime SuspectedAt { get { var c = Suspect; return c == null ? DateTime.MinValue : c.AtUtc.ToLocalTime(); } }

        // How the last Windows session with values active ended, or null when no values were active then.
        public static CrashCause? LastStop { get { Check(); lock (Gate) return _lastStop; } }

        // Since when the Curve Optimizer values on the CPU are what they are now.
        public static DateTime CurveSinceUtc { get { Check(); lock (Gate) return _curveSince; } }

        static void Check()
        {
            lock (Gate)
            {
                if (_checked) return;
                _checked = true;
                // A crash found in an earlier session that the user has not answered yet.
                try { if (File.Exists(CrashPath)) ReadSuspect(); }
                catch (Exception ex) { SuspectUnread(CrashPath, ex); }
                try
                {
                    if (!File.Exists(MarkerPath)) return;
                    var m = ReadMarker(MarkerPath);
                    // Written during an earlier Windows start? Markers of very old versions have no boot time and are judged by
                    // the write time.
                    bool down = m.Boot.HasValue ? CrashRules.OtherBoot(m.Boot.Value, m.Armed, BootUtc, Uptime) : m.Armed < BootUtc.AddMinutes(-1);
                    // A marker without an 'active' line comes from an older version: assume both kinds are active.
                    bool curve = m.Active == null || m.Active.Contains("curve"), limits = m.Active == null || m.Active.Contains("limits");
                    if (down) Judge(m, curve, limits);
                    else Resume(m, curve, limits);
                }
                catch (Exception ex) { _unread = true; SuspectUnread(MarkerPath, ex); }
            }
        }

        // What was active or what happened cannot be told: taken for a crash, so the user is asked. The file stays as it is.
        static void SuspectUnread(string path, Exception ex)
        {
            _suspectCurve = _suspectLimits = true;
            if (_suspect == null) _suspect = new CrashRecord { AtUtc = WrittenAt(path), Cause = CrashCause.Unclear };
            Log.Warn("Crash guard check failed (" + Path.GetFileName(path) + "): " + ex.Message + ". Taken for a crash: undervolt and power limits are not applied automatically until you answer in Tuning, Safety.");
        }

        static DateTime WrittenAt(string path) { try { return File.GetLastWriteTimeUtc(path); } catch { return DateTime.UtcNow; } }

        // An antivirus or backup program may hold the file for a moment.
        static string[] ReadLines(string path)
        {
            for (int i = 1; ; i++)
            {
                try { return File.ReadAllLines(path); }
                catch (Exception ex) when (i < 5 && (ex is IOException || ex is UnauthorizedAccessException)) { Thread.Sleep(100 * i); }
            }
        }

        // Same Windows start (RogControl was closed or restarted, for example by the updater): not a crash. The values
        // RogControl sent before are still on the CPU, unless the PC was off in between (Fast Startup, hibernation).
        static void Resume(Marker m, bool curve, bool limits)
        {
            if (m.Closed.HasValue && PoweredOffSince(m.Closed.Value))
            {
                Log.Info("Crash guard: the PC was off since RogControl closed, so the CPU has forgotten the values" + (m.GpuPower.Length > 0 ? "" : "; marker removed"));
                // Fast Startup brings the graphics driver back as it was, so a raised GPU power limit is still there.
                if (m.GpuPower.Length == 0) { DeleteMarker(); return; }
                curve = limits = false;
                m.CurveText = m.LimitsText = m.GpuCurve = "";
            }
            _curveAll = curve;
            _limits = limits;
            _allText = m.CurveText;
            _limitsText = m.LimitsText;
            _gpuCurve = m.GpuCurve;
            _gpuPower = m.GpuPower;
            // The marker's 'limits' may stand for the GPU's values alone.
            if ((_gpuCurve.Length > 0 || _gpuPower.Length > 0) && _limitsText.Length == 0) _limits = false;
            _curveSince = m.Since ?? m.Armed;
            _gpuTuning = GpuTuningNow();
            _gpuSince = m.GpuSince ?? m.Armed;
            if (ActiveLocked)
            {
                Log.Info("Crash guard: still active from earlier in this Windows start: " + ActiveText() + "; the marker stays until Windows restarts or they are set back");
                WriteMarker(null);
            }
            else DeleteMarker();
        }

        // Windows started again since the marker was written: how did that session end?
        static void Judge(Marker m, bool curve, bool limits)
        {
            DateTime last = m.Closed.HasValue && m.Closed.Value > m.Armed ? m.Closed.Value : m.Armed;
            var events = ReadEvents(last);
            var start = events == null ? null : CrashRules.NextStart(events, last);
            var v = CrashRules.Judge(events, last, m.Ending, false);
            // A fatal processor error is written at the start after the crash.
            if (v.Cause != CrashCause.None && WheaBetween(m.Since ?? m.Armed, start.HasValue ? start.Value.AddMinutes(15) : DateTime.UtcNow) == true)
                v = CrashRules.Judge(events, last, m.Ending, true);
            _lastStop = v.Cause;
            if (v.Cause == CrashCause.None)
            {
                Log.Info("Crash guard: undervolt or power limits were active, and Windows shut down normally: no crash");
                DeleteMarker();
                return;
            }
            var c = new CrashRecord
            {
                AtUtc = v.AtUtc, Cause = v.Cause, Bugcheck = v.Bugcheck, ProcessorError = v.ProcessorError, Test = m.Test.Length > 0,
                Values = string.Join("; ", new[] { curve ? (m.CurveText.StartsWith("voltage", StringComparison.Ordinal) ? "" : "Curve Optimizer ") + m.CurveText : "", limits && (m.LimitsText.Length > 0 || m.GpuCurve.Length + m.GpuPower.Length == 0) ? "power limits " + m.LimitsText : "", m.GpuCurve, m.GpuPower, m.Test.Length > 0 ? "test of " + m.Test : "" }.Select(x => x.Trim()).Where(x => x.Length > 0))
            };
            string what = "Crash guard: the PC went down around " + c.AtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + " with " + c.Values + " active. Cause: " + c.Cause
                + (c.Bugcheck != 0 ? ", blue screen 0x" + c.Bugcheck.ToString("X") : "") + (c.ProcessorError ? ", processor hardware error in the Windows log" : "") + (v.LogRead ? "" : ", the Windows log did not help") + ". ";
            var history = ReadHistory();
            c.Passed = CrashRules.FreePass(v, c.Test, history, m.GpuPower.Length > 0 || limits && (m.GpuCurve.Length > 0 || ExtraRules.GpuClockRaised(m.LimitsText)));
            bool saved = AddHistory(history ?? new List<CrashRecord>(), c); // an unreadable file starts again, without a free pass
            // Without a record the next crash would get a free pass too.
            if (c.Passed && saved)
            {
                Log.Warn(what + "The values may be applied again this once; another crash within " + CrashRules.PassDays + " days holds them back.");
                DeleteMarker();
                return;
            }
            c.Passed = false;
            _suspectCurve |= curve;
            _suspectLimits |= limits;
            _suspect = c;
            Log.Warn(what + "They are not applied automatically until you answer in Tuning, Safety.");
            WriteSuspect();
            // Only after the record is on the disk; otherwise the next start judges the marker again.
            DeleteMarker();
        }

        static void WriteSuspect()
        {
            ConfigService.WriteAtomic(CrashPath, _suspect.AtUtc.ToString("o", CultureInfo.InvariantCulture) + Environment.NewLine
                + ActiveLine(_suspectCurve, _suspectLimits) + Environment.NewLine + "record " + JsonSerializer.Serialize(_suspect, Json));
        }

        // Older versions wrote the time only: then everything is held back.
        static void ReadSuspect()
        {
            _suspectCurve = _suspectLimits = true;
            string[] lines = ReadLines(CrashPath);
            _suspect = new CrashRecord { AtUtc = lines.Length > 0 ? Time(lines[0]) ?? File.GetLastWriteTimeUtc(CrashPath) : File.GetLastWriteTimeUtc(CrashPath) };
            string active = lines.FirstOrDefault(l => l.StartsWith("active", StringComparison.Ordinal)), record = lines.FirstOrDefault(l => l.StartsWith("record ", StringComparison.Ordinal));
            if (active != null && (active.Contains("curve") || active.Contains("limits"))) { _suspectCurve = active.Contains("curve"); _suspectLimits = active.Contains("limits"); }
            try { if (record != null) _suspect = JsonSerializer.Deserialize<CrashRecord>(record.Substring(7), Json) ?? _suspect; }
            catch (JsonException ex) { Log.Debug("Crash guard record: " + ex.Message); }
            Log.Warn("Crash guard: still waiting for your answer after the crash of " + _suspect.AtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + ". The values active then are not applied automatically until you answer in Tuning, Safety.");
        }

        // ---------- crash history ----------

        // Oldest first; null when the file is there but cannot be read.
        static List<CrashRecord> ReadHistory()
        {
            try
            {
                if (!File.Exists(HistoryPath)) return new List<CrashRecord>();
                var l = JsonSerializer.Deserialize<List<CrashRecord>>(File.ReadAllText(HistoryPath), Json);
                return l == null || l.Contains(null) ? null : l;
            }
            catch (Exception ex) { Log.Warn("Crash history could not be read: " + ex.Message); return null; }
        }

        static bool AddHistory(List<CrashRecord> history, CrashRecord c)
        {
            history.Add(c);
            while (history.Count > 20) history.RemoveAt(0);
            return SaveHistory(history);
        }

        static bool SaveHistory(List<CrashRecord> history)
        {
            try { ConfigService.WriteAtomic(HistoryPath, JsonSerializer.Serialize(history, Json)); _history = history; return true; }
            catch (Exception ex) { Log.Warn("Crash history not saved: " + ex.Message); return false; }
        }

        static List<CrashRecord> _history;

        // The PC crashes with values active, newest first.
        public static List<CrashRecord> History
        {
            get
            {
                Check();
                lock (Gate)
                {
                    if (_history == null) _history = ReadHistory() ?? new List<CrashRecord>();
                    return _history.AsEnumerable().Reverse().ToList();
                }
            }
        }

        // The last crash after which the values were allowed to apply again, until the user closes that notice.
        public static CrashRecord PassNotice
        {
            get { var c = History.FirstOrDefault(); return c != null && c.Passed && !c.Seen ? c : null; }
        }

        public static void ClosePassNotice()
        {
            Check();
            lock (Gate)
            {
                var h = ReadHistory();
                if (h == null) return;
                foreach (var c in h.Where(x => x.Passed)) c.Seen = true;
                SaveHistory(h);
            }
        }

        // ---------- Windows log ----------

        static TimeSpan Uptime { get { return TimeSpan.FromMilliseconds(Environment.TickCount64); } }

        static string Wevtutil { get { return Path.Combine(Environment.SystemDirectory, "wevtutil.exe"); } }

        static string Iso(DateTime utc) { return utc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture); }

        // The XML form is not translated, unlike the text form. Null when the log could not be read.
        static List<SystemEvent> Query(string which, DateTime fromUtc, DateTime? toUtc, int count)
        {
            string filter = "*[System[(" + which + ") and TimeCreated[@SystemTime>='" + Iso(fromUtc) + "'" + (toUtc.HasValue ? " and @SystemTime<='" + Iso(toUtc.Value) + "'" : "") + "]]]";
            try
            {
                string output;
                int code = Proc.Run(Wevtutil, "qe System /q:\"" + filter + "\" /c:" + count + " /f:xml", out output, 10000);
                if (code == 0) return CrashRules.Parse(output);
                Log.Warn("Crash guard: the Windows log could not be read (wevtutil " + code + ")");
            }
            catch (Exception ex) { Log.Warn("Crash guard: the Windows log could not be read: " + ex.Message); }
            return null;
        }

        // Windows starts, unexpected shut downs and blue screens, oldest first.
        static List<SystemEvent> ReadEvents(DateTime sinceUtc)
        {
            return Query("(Provider[@Name='" + CrashRules.KernelPower + "'] and EventID=41) or (Provider[@Name='" + CrashRules.EventLogSource + "'] and (EventID=6005 or EventID=6008))"
                + " or (Provider[@Name='" + CrashRules.BlueScreen + "'] and EventID=1001)", sinceUtc, null, 200);
        }

        // Processor errors only (18 fatal, 19 corrected), as in the Curve Optimizer test. Null when the log could not be read.
        public static bool? WheaBetween(DateTime fromUtc, DateTime toUtc)
        {
            var l = Query("Provider[@Name='Microsoft-Windows-WHEA-Logger'] and (EventID=18 or EventID=19)", fromUtc, toUtc, 1);
            return l == null ? (bool?)null : l.Count > 0;
        }

        // Whether Windows restarted the NVIDIA driver. Null when the log could not be read.
        public static bool? NvidiaRestartBetween(DateTime fromUtc, DateTime toUtc)
        {
            var l = Query("(Provider[@Name='" + CrashRules.Display + "'] and EventID=4101) or (Provider[@Name='" + CrashRules.NvidiaDriver + "'] and EventID=153)", fromUtc, toUtc, 200);
            return l == null ? (bool?)null : l.Any(CrashRules.IsNvidiaRestart);
        }

        // Kernel-Boot 27 is written at every start, also after Fast Startup and hibernation, where the uptime keeps counting.
        public static bool PoweredOffSince(DateTime utc)
        {
            var l = Query("Provider[@Name='Microsoft-Windows-Kernel-Boot'] and EventID=27", utc, null, 1);
            return l != null && l.Count > 0;
        }

        // Whether Windows recorded that the PC went down (blue screen, freeze, lost power) after utc. Null when the log could not be read.
        public static bool? CrashSince(DateTime utc)
        {
            var l = ReadEvents(utc);
            return l == null ? (bool?)null : l.Any(CrashRules.IsCrash);
        }

        // True when a note written at writtenUtc, with the BootUtc of that moment, belongs to an earlier Windows start.
        public static bool OtherBoot(DateTime bootUtc, DateTime writtenUtc)
        {
            return CrashRules.OtherBoot(bootUtc.ToUniversalTime(), writtenUtc.ToUniversalTime(), BootUtc, Uptime);
        }

        // ---------- marker ----------

        // Marker format: the write time, then one line each: "boot <BootUtc>", "active [curve] [limits]" (what is still on the
        // CPU), "since <time>", "curve <text>", "limits <text>", "gpucurve <text>", "gpupower <text>", "gpusince <time>", "test <text>" and "exited <time>" or "ending <time>".
        sealed class Marker
        {
            public DateTime Armed;
            public DateTime? Boot, Since, GpuSince, Closed;
            public bool Ending;
            public string Active, CurveText = "", LimitsText = "", GpuCurve = "", GpuPower = "", Test = "";
        }

        static DateTime? Time(string s)
        {
            DateTime t;
            return DateTime.TryParse(s.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t) ? t : (DateTime?)null;
        }

        static Marker ReadMarker(string path)
        {
            var m = new Marker();
            string[] lines = ReadLines(path);
            foreach (string l in lines)
            {
                string x = l.Trim();
                int space = x.IndexOf(' ');
                string rest = space < 0 ? "" : x.Substring(space + 1);
                switch (space < 0 ? x : x.Substring(0, space))
                {
                    case "boot": m.Boot = Time(rest); break;
                    case "active": m.Active = rest; break;
                    case "since": m.Since = Time(rest); break;
                    case "curve": m.CurveText = rest; break;
                    case "limits": m.LimitsText = rest; break;
                    case "gpucurve": m.GpuCurve = rest; break;
                    case "gpupower": m.GpuPower = rest; break;
                    case "gpusince": m.GpuSince = Time(rest); break;
                    case "test": m.Test = rest; break;
                    case "exited":
                    case "ending": m.Closed = Time(rest); m.Ending = rest.Length > 0 && x.StartsWith("ending", StringComparison.Ordinal); break;
                }
            }
            m.Armed = (lines.Length == 0 ? null : Time(lines[0])) ?? File.GetLastWriteTimeUtc(path);
            return m;
        }

        // Automatic power limits are allowed when the delay has passed and no crash with power limits waits for an answer.
        public static bool LimitsAllowed(bool crashGuardOn, int delayMinutes)
        {
            if (crashGuardOn && LimitsSuspected) return false;
            return DelayPassed(delayMinutes);
        }

        // Notes what is about to be sent. False when the marker could not be written while the crash guard is on: then nothing
        // may be sent, and the notes are as before. Every ...Sending method returns this.
        static bool Note(Action change)
        {
            Check();
            lock (Gate)
            {
                var old = (_curveAll, _limits, _allText, _limitsText, _gpuCurve, _gpuPower, _curveSince, _gpuTuning, _gpuSince);
                var cores = CurveCores.ToList();
                var zeros = ZeroCores.ToList();
                change();
                if (Update() || !GuardOn()) return true;
                (_curveAll, _limits, _allText, _limitsText, _gpuCurve, _gpuPower, _curveSince, _gpuTuning, _gpuSince) = old;
                CurveCores.Clear();
                foreach (var c in cores) CurveCores[c.Key] = c.Value;
                ZeroCores.Clear();
                ZeroCores.UnionWith(zeros);
                return false;
            }
        }

        // Before a Curve Optimizer value goes to the SMU (RyzenSmu.SetCurveAll / SetCurveCore). key: AllCores or the core mask.
        public static bool CurveSending(uint key, int counts)
        {
            if (counts >= 0) return true;
            return Note(() =>
            {
                string before = CurveText();
                int old;
                bool same = CurveCores.TryGetValue(key, out old) && old == counts;
                if (key == AllCores) { _curveAll = true; _allText = "all cores " + counts.ToString(CultureInfo.InvariantCulture); CurveCores.Clear(); ZeroCores.Clear(); }
                else { CurveCores[key] = counts; ZeroCores.Remove(key); AllReplaced(); }
                if (key == AllCores ? before != CurveText() : !same) _curveSince = DateTime.UtcNow;
            });
        }

        // Before a voltage offset goes to an Intel processor (Services/IntelCpu.cs), in words. It is taken back with
        // CurveSent(AllCores, 0, true).
        public static bool VoltageSending(string text)
        {
            return Note(() =>
            {
                if (!_curveAll || _allText != text) _curveSince = DateTime.UtcNow;
                _curveAll = true;
                _allText = text;
                CurveCores.Clear();
                ZeroCores.Clear();
            });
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
                    if (_curveAll) { ZeroCores.Add(key); AllReplaced(); }
                }
                Update();
            }
        }

        // Under Gate: every core has got its own value since the all-core one, so that one is gone.
        static void AllReplaced()
        {
            if (_curveAll && ZeroCores.Count + CurveCores.Count >= Math.Max(1, CpuTopology.Cores.Count)) { _curveAll = false; ZeroCores.Clear(); }
        }

        // Before a power limit goes to the SMU or the ASUS firmware: active until Windows restarts.
        // values: the limits in words, for the crash history (null = keep the last text).
        public static bool LimitsSending(string values = null)
        {
            return Note(() =>
            {
                _limits = true;
                if (values != null) _limitsText = values;
            });
        }

        // No limit of the first send in this Windows start arrived: there is nothing to watch.
        public static void LimitsNotSent()
        {
            Check();
            lock (Gate)
            {
                _limits = false;
                _limitsText = "";
                Update();
            }
        }

        // Before the NVIDIA GPU curve is written (in words), or "" once it is back to stock or the GPU has lost it.
        public static bool GpuCurve(string values)
        {
            if (values.Length > 0) return Note(() => _gpuCurve = values);
            Check();
            lock (Gate) { _gpuCurve = ""; Update(); }
            return true;
        }

        // The driver has, or may have, a raised GPU power limit (in words). "" only when it was seen to be gone: taking the records
        // out of the registry does not take it back before Windows restarts. False when the marker did not reach the disk: a crash
        // would then not be noticed, so the raise has to go. Not through Note: that would forget the raise when it returns false, but
        // the driver has it already, and it would let it stay without a marker while the crash guard is off.
        public static bool GpuPower(string values)
        {
            Check();
            lock (Gate) { _gpuPower = values; return Update(); }
        }

        // Whether the marker can be written now, asked before anything is prepared for the next Windows start.
        public static bool MarkerWorks()
        {
            Check();
            lock (Gate)
            {
                bool ok = WriteMarker(null);
                if (!ActiveLocked) DeleteMarker();
                return ok;
            }
        }

        // The NVIDIA clock offsets are back at 0.
        public static void ClocksReset()
        {
            Check();
            lock (Gate) { _limitsText = ExtraRules.WithoutClocks(_limitsText); Update(); }
        }

        // A driver restart was found and acted on: from now on only a new one counts.
        public static void GpuTuningAnswered()
        {
            Check();
            lock (Gate) { _gpuSince = DateTime.UtcNow; Update(); }
        }

        static string GpuTuningNow() { return string.Join(", ", new[] { _gpuCurve, _limits ? ExtraRules.RaisedClocks(_limitsText) : "", _gpuPower }.Where(x => x.Length > 0)); }

        // A Curve Optimizer test step begins (what it tests) or the test ended (""): a crash meanwhile never gets a free pass.
        public static void Testing(string what)
        {
            Check();
            lock (Gate)
            {
                _test = what ?? "";
                if (ActiveLocked) Update();
            }
        }

        static string ActiveText()
        {
            var l = new List<string>();
            if (_curveAll || CurveCores.Count > 0) l.Add("an undervolt");
            if (_limits) l.Add("power limits");
            if (_gpuCurve.Length > 0) l.Add("a GPU undervolt curve");
            if (_gpuPower.Length > 0) l.Add("a raised GPU power limit");
            return l.Count == 0 ? "nothing" : string.Join(" and ", l);
        }

        static string ActiveLine(bool curve, bool limits) { return "active" + (curve ? " curve" : "") + (limits ? " limits" : ""); }

        static string CurveText()
        {
            if (CurveCores.Count == 0) return _curveAll ? _allText : "";
            int lo = CurveCores.Values.Min(), hi = CurveCores.Values.Max();
            return "per core " + lo.ToString(CultureInfo.InvariantCulture) + (lo == hi ? "" : " to " + hi.ToString(CultureInfo.InvariantCulture));
        }

        // The marker without its first two lines and the closing one.
        static string Body()
        {
            bool curve = _curveAll || CurveCores.Count > 0;
            var l = new List<string> { ActiveLine(curve, _limits || _gpuCurve.Length > 0 || _gpuPower.Length > 0), "since " + _curveSince.ToString("o", CultureInfo.InvariantCulture) };
            if (curve) l.Add("curve " + CurveText());
            if (_limits) l.Add("limits " + _limitsText);
            if (_gpuCurve.Length > 0) l.Add("gpucurve " + _gpuCurve);
            if (_gpuPower.Length > 0) l.Add("gpupower " + _gpuPower);
            if (_gpuTuning.Length > 0) l.Add("gpusince " + _gpuSince.ToString("o", CultureInfo.InvariantCulture));
            if (_test.Length > 0) l.Add("test " + _test);
            return string.Join(Environment.NewLine, l);
        }

        // Under Gate: the marker follows the active values (written when they change, removed when nothing is active).
        // False when it could not be written.
        static bool Update()
        {
            string gpu = GpuTuningNow();
            if (gpu != _gpuTuning) { _gpuTuning = gpu; _gpuSince = DateTime.UtcNow; }
            if (!ActiveLocked) { if (_written != null) { DeleteMarker(); Log.Info("Crash guard: nothing RogControl sent is active any more; marker removed"); } return true; }
            return _written == Body() || WriteMarker(null);
        }

        // Under Gate. False when it could not be written.
        static bool WriteMarker(string closing)
        {
            // Also for a write while Windows shuts down (a test putting values back, a timer re-apply).
            if (_windowsEnding) closing = "ending";
            for (int i = 1; ; i++)
            {
                try
                {
                    KeepUnread();
                    // Written through to the disk, so it is there even when the PC goes down right after the write.
                    string line = Body();
                    ConfigService.WriteAtomic(MarkerPath, DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) + Environment.NewLine
                        + "boot " + BootUtc.ToString("o", CultureInfo.InvariantCulture) + Environment.NewLine
                        + line
                        + (closing != null ? Environment.NewLine + closing + " " + DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) : ""));
                    _written = line;
                    return true;
                }
                catch (Exception ex)
                {
                    if (i == 4) { Log.Warn("Crash guard marker not written: " + ex.Message); return false; }
                    // Often only locked for a moment.
                    Thread.Sleep(50 * i);
                }
            }
        }

        // A marker nobody could read makes way for a new one only once the suspicion itself is on the disk.
        static void KeepUnread()
        {
            if (!_unread) return;
            if (!File.Exists(CrashPath)) WriteSuspect();
            if (File.Exists(MarkerPath)) File.Move(MarkerPath, MarkerPath + ".unread", true);
            _unread = false;
        }

        // Under Gate.
        static void DeleteMarker()
        {
            if (_unread) return;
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
                WriteMarker("exited");
                Log.Info("Crash guard: " + ActiveText() + " stay active until Windows restarts; the marker is kept");
            }
        }

        // Windows wants to shut down or restart (SessionEnding with reason Shutdown). Another program may still stop that, and
        // the values stay on the CPU then, while RogControl has closed. So the marker stays, and the next start looks in the
        // Windows log. Written at once, because Windows may end the process before OnExit has finished.
        public static void WindowsShutdown()
        {
            Check();
            lock (Gate)
            {
                _windowsEnding = true;
                if (ActiveLocked) WriteMarker("ending");
                else DeleteMarker();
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

        // The user answered: automatic apply resumes. answer: "other" (something else caused it), "changed" (the values were
        // changed) or "test" (the Curve Optimizer test goes on). Only the crash record is cleared; the live marker stays while
        // values RogControl sent are active.
        public static void Clear(string answer)
        {
            Check();
            lock (Gate)
            {
                var h = ReadHistory();
                var c = _suspect == null || h == null ? null : h.LastOrDefault(x => x.AtUtc == _suspect.AtUtc);
                if (c != null) { c.Answer = answer; SaveHistory(h); }
                _suspect = null;
                _suspectCurve = _suspectLimits = false;
                _unread = false;
                if (!ActiveLocked) DeleteMarker();
                try { if (File.Exists(CrashPath)) File.Delete(CrashPath); } catch (Exception ex) { Log.Warn("Crash guard record not removed: " + ex.Message); }
            }
            Log.Info("Crash guard cleared (" + answer + "): undervolt and power limits may be applied automatically again");
        }
    }
}
