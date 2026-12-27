using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace RogControl.Services
{
    // What ended the Windows session in which RogControl's values were active.
    public enum CrashCause
    {
        None,       // Windows shut down or restarted normally
        Tuning,     // the processor reported an error, or a blue screen that is typical for an unstable processor
        Graphics,   // a graphics driver blue screen and no processor error
        Unclear     // froze, lost power, power button, another blue screen, or the Windows log could not be read
    }

    // One event of the Windows System log, as far as the crash guard needs it.
    public class SystemEvent
    {
        public string Provider = "";
        public int Id;
        public DateTime Utc;
        public uint Bugcheck;          // Kernel-Power 41 and the blue screen report 1001, 0 = none recorded
        public string Text = "";       // the values of the event, only for the graphics driver's
        public DateTime? WentDownLocal; // EventLog 6008: when the previous session stopped, local time
    }

    public class CrashVerdict
    {
        public CrashCause Cause = CrashCause.Unclear;
        public uint Bugcheck;
        public bool ProcessorError;
        public bool LogRead = true;
        public DateTime AtUtc;         // when the PC went down, or when Windows started again if that is not known
    }

    // One PC crash while values were active (kept in tuning-history.json).
    public class CrashRecord
    {
        public DateTime AtUtc { get; set; }
        public CrashCause Cause { get; set; }
        public uint Bugcheck { get; set; }
        public bool ProcessorError { get; set; }
        public string Values { get; set; } = "";
        public bool Test { get; set; }          // during a Curve Optimizer test step
        public bool Passed { get; set; }        // the values were allowed to apply again without asking
        public bool Seen { get; set; }          // the user closed the notice about it
        public string Answer { get; set; } = ""; // what the user said: "other", "changed" or "test"
    }

    // The decisions of the crash guard, without Windows or files, so the automated tests cover them. TuningGuard reads the
    // marker and the Windows log and does what is decided here.
    public static class CrashRules
    {
        public const string KernelPower = "Microsoft-Windows-Kernel-Power";
        public const string EventLogSource = "EventLog";
        public const string BlueScreen = "Microsoft-Windows-WER-SystemErrorReporting";
        public const string Display = "Display", NvidiaDriver = "nvlddmkm";
        public const int PassDays = 7;

        // Windows restarted the NVIDIA driver because it stopped answering: event 4101 of 'Display' names the driver, and the
        // driver itself writes 153 "Resetting TDR occurred on GPUID:100". Its other errors use number 153 too and do not count.
        public static bool IsNvidiaRestart(SystemEvent e)
        {
            return (e.Provider == Display && e.Id == 4101 && e.Text.IndexOf(NvidiaDriver, StringComparison.OrdinalIgnoreCase) >= 0)
                || (e.Provider == NvidiaDriver && e.Id == 153 && e.Text.IndexOf("TDR", StringComparison.Ordinal) >= 0);
        }

        // CLOCK_WATCHDOG_TIMEOUT and WHEA_UNCORRECTABLE_ERROR: a core stopped answering, or the hardware reported an error.
        public static bool IsProcessorCode(uint code) { return code == 0x101 || code == 0x124; }
        // VIDEO_TDR_FAILURE and VIDEO_SCHEDULER_INTERNAL_ERROR.
        public static bool IsGraphicsCode(uint code) { return code == 0x116 || code == 0x119; }

        // True when Windows started again since a note was written. bootThen and boot are calculated from the clock (now minus
        // uptime), so a clock correction moves them. A real restart moves the start time by at least the uptime at the write,
        // and an uptime shorter than the one at the write proves a restart.
        public static bool OtherBoot(DateTime bootThenUtc, DateTime writtenUtc, DateTime bootUtc, TimeSpan uptime)
        {
            double before = (writtenUtc - bootThenUtc).TotalSeconds;
            if (uptime.TotalSeconds < before - 5) return true;
            double moved = Math.Abs((bootUtc - bootThenUtc).TotalSeconds);
            return moved > Math.Max(10, before - 60);
        }

        // Events of "wevtutil qe ... /f:xml" (event elements without a root). Throws when the text is not valid XML.
        public static List<SystemEvent> Parse(string xml)
        {
            var list = new List<SystemEvent>();
            if (string.IsNullOrWhiteSpace(xml)) return list;
            foreach (var ev in XDocument.Parse("<Events>" + xml + "</Events>").Root.Elements().Where(x => x.Name.LocalName == "Event"))
            {
                var sys = Child(ev, "System");
                if (sys == null) continue;
                var e = new SystemEvent { Provider = Attr(Child(sys, "Provider"), "Name") };
                var id = Child(sys, "EventID");
                if (id == null || !int.TryParse(id.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out e.Id)) continue;
                if (!DateTime.TryParse(Attr(Child(sys, "TimeCreated"), "SystemTime"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out e.Utc)) continue;
                var data = Child(ev, "EventData");
                if (data != null)
                {
                    var values = data.Elements().Where(x => x.Name.LocalName == "Data").ToList();
                    if (e.Provider == KernelPower)
                    {
                        var code = values.FirstOrDefault(x => Attr(x, "Name") == "BugcheckCode");
                        if (code != null) e.Bugcheck = Number(code.Value);
                    }
                    // "0x00000116 (0x..., 0x..., 0x..., 0x...)"
                    else if (e.Provider == BlueScreen && values.Count > 0) e.Bugcheck = Number(values[0].Value.Trim().Split(' ')[0]);
                    else if (e.Provider == Display || e.Provider == NvidiaDriver) e.Text = string.Join(" ", values.Select(x => x.Value.Trim()));
                    else if (e.Provider == EventLogSource && e.Id == 6008) e.WentDownLocal = SystemTime(Child(data, "Binary"));
                }
                list.Add(e);
            }
            return list;
        }

        static XElement Child(XElement e, string name) { return e.Elements().FirstOrDefault(x => x.Name.LocalName == name); }
        static string Attr(XElement e, string name) { var a = e == null ? null : e.Attribute(name); return a == null ? "" : a.Value; }

        static uint Number(string s)
        {
            uint v;
            s = s.Trim();
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return uint.TryParse(s.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v) ? v : 0;
            return uint.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : 0;
        }

        // The texts of event 6008 are in the Windows language; its binary part starts with the same time as a SYSTEMTIME.
        static DateTime? SystemTime(XElement binary)
        {
            if (binary == null) return null;
            string h = binary.Value.Trim();
            if (h.Length < 32) return null;
            var w = new int[8];
            for (int i = 0; i < 8; i++)
            {
                int lo, hi;
                if (!int.TryParse(h.Substring(i * 4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out lo)
                    || !int.TryParse(h.Substring(i * 4 + 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out hi)) return null;
                w[i] = lo | hi << 8;
            }
            try { return new DateTime(w[0], w[1], w[3], w[4], w[5], w[6], DateTimeKind.Local); }
            catch (ArgumentException) { return null; }
        }

        // The first Windows start after lastUtc (when the values were last known to be active), or null. Event 6005: the event
        // log service started.
        public static DateTime? NextStart(IEnumerable<SystemEvent> events, DateTime lastUtc)
        {
            var s = events.Where(e => e.Provider == EventLogSource && e.Id == 6005 && e.Utc > lastUtc).OrderBy(e => e.Utc).FirstOrDefault();
            return s == null ? (DateTime?)null : s.Utc;
        }

        // How the session that was running at lastUtc ended. Only what Windows wrote at the next start counts: a crash of a
        // later session has nothing to do with these values. events: null when the log could not be read. ending: Windows had
        // asked to shut down, so without any sign of a crash it did.
        public static CrashVerdict Judge(IList<SystemEvent> events, DateTime lastUtc, bool ending, bool processorError)
        {
            var v = new CrashVerdict { AtUtc = lastUtc, ProcessorError = processorError, LogRead = events != null };
            var start = events == null ? null : NextStart(events, lastUtc);
            // No Windows start in the log although there was one: the log was cleared or the clock was wrong.
            if (start == null) { v.LogRead = false; v.Cause = ending && (events == null || !events.Any(e => e.Utc > lastUtc && IsCrash(e))) ? CrashCause.None : processorError ? CrashCause.Tuning : CrashCause.Unclear; return v; }
            var starts = events.Where(e => e.Provider == EventLogSource && e.Id == 6005).Select(e => e.Utc).ToList();
            // Windows writes the reports around the start they belong to, some a little before event 6005.
            var mine = events.Where(e => e.Utc > lastUtc && IsCrash(e) && starts.OrderBy(s => Math.Abs((s - e.Utc).Ticks)).First() == start.Value).ToList();
            v.AtUtc = start.Value;
            if (mine.Count == 0) { v.Cause = CrashCause.None; return v; }
            v.Bugcheck = mine.Select(e => e.Bugcheck).FirstOrDefault(b => b != 0);
            foreach (var e in mine.Where(e => e.WentDownLocal.HasValue))
            {
                var at = e.WentDownLocal.Value.ToUniversalTime();
                if (at > lastUtc.AddMinutes(-2) && at < start.Value) v.AtUtc = at;
            }
            v.Cause = processorError || IsProcessorCode(v.Bugcheck) ? CrashCause.Tuning : IsGraphicsCode(v.Bugcheck) ? CrashCause.Graphics : CrashCause.Unclear;
            return v;
        }

        public static bool IsCrash(SystemEvent e)
        {
            return (e.Provider == KernelPower && e.Id == 41) || (e.Provider == EventLogSource && e.Id == 6008) || (e.Provider == BlueScreen && e.Id == 1001);
        }

        // May the values apply again without asking? Only after a graphics driver blue screen, never during a Curve Optimizer
        // test (there every crash counts against the value under test), and only when no other crash happened with values
        // active in the last 7 days. history: null when it could not be read, then never. gpuRaised: a raised NVIDIA clock was
        // active, which is itself a likely reason for a graphics driver blue screen, so then never either.
        public static bool FreePass(CrashVerdict v, bool testing, IEnumerable<CrashRecord> history, bool gpuRaised = false)
        {
            if (v.Cause != CrashCause.Graphics || testing || gpuRaised || history == null) return false;
            return !history.Any(h => Math.Abs((v.AtUtc - h.AtUtc).TotalDays) < PassDays);
        }
    }
}
