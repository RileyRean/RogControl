using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace RogControl.Services
{
    // One measurement, taken at every Engine poll.
    public sealed class Sample
    {
        public DateTime Time;
        public string Mode = "";
        public string Busy = "";
        public double CpuTemp = double.NaN, GpuTemp = double.NaN, FanTemp = double.NaN;
        public double CpuLoad = double.NaN, GpuLoad = double.NaN;
        public double CpuMhzAvg = double.NaN, CpuMhzMax = double.NaN;
        public double CpuW = double.NaN, GpuW = double.NaN;
        public double CpuFan = double.NaN, GpuFan = double.NaN, MidFan = double.NaN;
        public double Battery = double.NaN;
        public double Fps = double.NaN, FpsLow1 = double.NaN;
        public double[] CoreMhz = new double[0], CoreTemp = new double[0], CoreLoad = new double[0];
    }

    public sealed class RecordingInfo
    {
        public string Path;
        public string Name;
        public DateTime Modified;
        public long Bytes;
    }

    // Keeps the last hour of samples in memory and, while recording, writes every sample to a CSV file in
    // %ProgramData%\RogControl\recordings (Log.Dir). Each line is written at once, so a recording survives a crash up to its last sample.
    // CSV: invariant culture, empty cell = not measured; it opens in Excel or any spreadsheet.
    public static class Recorder
    {
        public static readonly TimeSpan Keep = TimeSpan.FromMinutes(60);
        static readonly object Gate = new object();
        static readonly List<Sample> Recent = new List<Sample>();
        static StreamWriter _writer;
        static int _cores = -1;
        static DateTime _busySince = DateTime.MinValue, _idleSince = DateTime.MinValue;
        // Whether the last sample had a game or heavy work, and whether the user stopped a recording during that busy period:
        // automatic recording then waits until the busy period has ended, instead of starting again 20 s later.
        static bool _lastBusy, _autoSuppressed;

        public static bool Recording { get { lock (Gate) return _writer != null; } }
        public static bool AutoStarted { get; private set; }
        public static string RecordingPath { get; private set; } = "";
        public static DateTime RecordingStarted { get; private set; }
        public static int RecordingSamples { get; private set; }

        // Raised on the Engine's thread (the UI thread) after each sample; StateChanged when recording starts or stops.
        public static event Action<Sample> Added;
        public static event Action StateChanged;

        // Readable for Users (Excel, Explorer without elevation), writable only by the elevated app.
        public static string Dir
        {
            get
            {
                string d = Path.Combine(Log.Dir, "recordings");
                if (!_shared) { try { SecureFolder.ReadableFolder(d); _shared = true; } catch (Exception ex) { Log.Debug("Recordings folder not shared: " + ex.Message); } }
                return d;
            }
        }
        static bool _shared;

        // ---------- sampling ----------

        public static void Add(Engine e)
        {
            Sample s;
            try { s = Take(e); }
            catch (Exception ex) { Log.Debug("Sample not taken: " + ex.Message); return; }
            bool failed = false;
            lock (Gate)
            {
                Recent.Add(s);
                var cut = s.Time - Keep;
                int old = 0;
                while (old < Recent.Count && Recent[old].Time < cut) old++;
                if (old > 0) Recent.RemoveRange(0, old);
                if (_writer != null) failed = !WriteLine(s);
            }
            // A write error ended the recording: tell the UI, which still shows 'Recording'.
            if (failed) RaiseState();
            AutoRecord(e, s);
            var h = Added;
            if (h != null) h(s);
        }

        static Sample Take(Engine e)
        {
            var cpu = e.Cpu ?? new CpuReading();
            var cores = cpu.Cores ?? new List<CoreReading>();
            var mhz = cores.Select(c => c.Mhz).ToArray();
            var valid = mhz.Where(v => !double.IsNaN(v) && v > 0).ToArray();
            var fps = FpsMonitor.Now();
            var s = new Sample
            {
                Time = DateTime.Now,
                Fps = fps.Ok ? fps.Fps : double.NaN,
                FpsLow1 = fps.Ok ? fps.Low1 : double.NaN,
                Mode = ModeName(e),
                Busy = e.Game ?? e.Heavy ?? (e.Installing != null ? "Installing: " + e.Installing : ""),
                CpuTemp = e.CpuTemp,
                GpuTemp = e.GpuOk ? e.GpuTemp : double.NaN,
                FanTemp = e.Fans.EffectiveTemp,
                CpuLoad = cpu.TotalLoad,
                GpuLoad = e.GpuOk ? e.GpuUtil : double.NaN,
                CpuMhzAvg = valid.Length > 0 ? valid.Average() : double.NaN,
                CpuMhzMax = valid.Length > 0 ? valid.Max() : double.NaN,
                CpuW = cpu.PackageW,
                GpuW = e.GpuPowerW,
                CpuFan = e.CpuFanRpm >= 0 ? e.CpuFanRpm : double.NaN,
                GpuFan = e.GpuFanRpm >= 0 ? e.GpuFanRpm : double.NaN,
                MidFan = e.MidFanRpm >= 0 ? e.MidFanRpm : double.NaN,
                Battery = e.Battery != null && e.Battery.Present ? e.Battery.Percent : double.NaN,
                CoreMhz = mhz,
                CoreTemp = cores.Select(c => c.Temp).ToArray(),
                CoreLoad = cores.Select(c => c.Load).ToArray()
            };
            return s;
        }

        static string ModeName(Engine e)
        {
            string p = e.Power.Current == PState.Saver ? "Silent" : e.Power.Current == PState.Performance ? "Turbo" : e.Power.Current == PState.Balanced ? "Balanced" : "";
            return (e.Mode == UserMode.Auto ? "Auto " : "") + p;
        }

        public static List<Sample> RecentSamples()
        {
            lock (Gate) return Recent.ToList();
        }

        // ---------- recording ----------

        public static string Start(bool auto = false)
        {
            lock (Gate)
            {
                if (_writer != null) return "Already recording to " + Path.GetFileName(RecordingPath) + ".";
                try
                {
                    Directory.CreateDirectory(Dir);
                    string path;
                    var fs = CreateNew(Dir, DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture) + (auto ? " auto" : ""), out path);
                    RecordingPath = path;
                    _writer = new StreamWriter(fs, new UTF8Encoding(false)) { AutoFlush = true };
                    _cores = -1;
                    RecordingStarted = DateTime.Now;
                    RecordingSamples = 0;
                    AutoStarted = auto;
                }
                catch (Exception ex)
                {
                    _writer = null;
                    Log.Warn("Recording not started: " + ex.Message);
                    return "Could not start recording: " + ex.Message;
                }
            }
            Log.Info("Recording started" + (auto ? " (game or heavy work)" : "") + ": " + RecordingPath);
            RaiseState();
            return "Recording to " + Path.GetFileName(RecordingPath) + ".";
        }

        // Stop from the user (History, Graphs). During a game or heavy work automatic recording then waits for the next one.
        public static string Stop() { return Stop(true); }

        static string Stop(bool byUser)
        {
            string path;
            int n;
            lock (Gate)
            {
                if (_writer == null) return "Not recording.";
                if (byUser && _lastBusy) _autoSuppressed = true;
                try { _writer.Dispose(); } catch { }
                _writer = null;
                path = RecordingPath;
                n = RecordingSamples;
                AutoStarted = false;
            }
            Log.Info("Recording stopped: " + path + " (" + n + " samples)");
            RaiseState();
            return "Saved " + n + " samples to " + Path.GetFileName(path) + ".";
        }

        // Starts a recording when a game or heavy work begins (if the user wants that) and stops it a minute after the end.
        static void AutoRecord(Engine e, Sample s)
        {
            // Installations alone ('Installing: ...', set in Add) do not start a recording.
            bool busy = s.Busy.Length > 0 && !s.Busy.StartsWith("Installing:", StringComparison.Ordinal);
            _lastBusy = busy;
            if (!busy) _autoSuppressed = false;
            if (!e.Settings.StatsAutoRecord)
            {
                // Switched off while an automatic recording runs: that recording ends now. A recording started by hand stays.
                _busySince = _idleSince = DateTime.MinValue;
                if (Recording && AutoStarted) Stop(false);
                return;
            }
            if (busy)
            {
                _idleSince = DateTime.MinValue;
                if (_busySince == DateTime.MinValue) _busySince = s.Time;
                if (!Recording && !_autoSuppressed && s.Time - _busySince >= TimeSpan.FromSeconds(20)) Start(true);
            }
            else
            {
                _busySince = DateTime.MinValue;
                if (_idleSince == DateTime.MinValue) _idleSince = s.Time;
                if (Recording && AutoStarted && s.Time - _idleSince >= TimeSpan.FromMinutes(1)) Stop(false);
            }
        }

        public static void Shutdown()
        {
            if (Recording) Stop(false);
        }

        // A new file named name.csv in dir; if that exists (two recordings in the same second), name-2.csv, name-3.csv and so
        // on. FileMode.CreateNew never overwrites a file.
        static FileStream CreateNew(string dir, string name, out string path)
        {
            for (int i = 1; ; i++)
            {
                path = Path.Combine(dir, name + (i == 1 ? "" : "-" + i) + ".csv");
                try { return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read); }
                catch (IOException) when (i < 100 && File.Exists(path)) { }
            }
        }

        // Writes the samples kept in memory (up to the last hour) to a new file.
        public static string SaveRecent(int minutes)
        {
            var list = RecentSamples();
            if (minutes > 0) { var cut = DateTime.Now.AddMinutes(-minutes); list = list.Where(x => x.Time >= cut).ToList(); }
            if (list.Count == 0) return "Nothing measured yet.";
            try
            {
                Directory.CreateDirectory(Dir);
                int cores = list.Max(x => x.CoreMhz.Length);
                var sb = new StringBuilder();
                sb.AppendLine(SepLine);
                sb.AppendLine(Header(cores));
                foreach (var x in list) sb.AppendLine(Line(x, cores));
                string path;
                using (var fs = CreateNew(Dir, DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture) + " last " + (minutes > 0 ? minutes + " min" : "hour"), out path))
                using (var w = new StreamWriter(fs, new UTF8Encoding(false)))
                    w.Write(sb.ToString());
                Log.Info("Saved " + list.Count + " samples to " + path);
                return "Saved " + list.Count + " samples to " + Path.GetFileName(path) + ".";
            }
            catch (Exception ex) { return "Could not save: " + ex.Message; }
        }

        // Called inside the lock. Returns false when the write failed and the recording was ended.
        static bool WriteLine(Sample s)
        {
            try
            {
                if (_cores < 0)
                {
                    // The header is written once, so it takes the core count from Windows: the first sample may come before the
                    // core sensors answer (no cores), and the sensors may list more entries than cores.
                    _cores = Math.Max(s.CoreMhz.Length, CpuTopology.Cores.Count);
                    _writer.WriteLine(SepLine);
                    _writer.WriteLine(Header(_cores));
                }
                _writer.WriteLine(Line(s, _cores));
                RecordingSamples++;
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Recording stopped, the file could not be written: " + ex.Message);
                try { _writer.Dispose(); } catch { }
                _writer = null;
                AutoStarted = false;
                return false;
            }
        }

        // ---------- CSV ----------

        static readonly string[] Fixed =
        {
            "time", "mode", "busy", "cpu_temp_c", "gpu_temp_c", "fan_temp_c", "cpu_load_pct", "gpu_load_pct",
            "cpu_clock_avg_mhz", "cpu_clock_max_mhz", "cpu_power_w", "gpu_power_w", "cpu_fan_rpm", "gpu_fan_rpm", "mid_fan_rpm", "battery_pct",
            "fps", "fps_1pct_low"
        };

        // Tells Excel that the columns are separated by commas, also where the list separator is a semicolon (Slovak,
        // German and other locales). Load skips it.
        const string SepLine = "sep=,";

        static string Header(int cores)
        {
            var cols = new List<string>(Fixed);
            for (int i = 1; i <= cores; i++) cols.Add("core" + i + "_mhz");
            for (int i = 1; i <= cores; i++) cols.Add("core" + i + "_temp_c");
            for (int i = 1; i <= cores; i++) cols.Add("core" + i + "_load_pct");
            return string.Join(",", cols);
        }

        static string N(double v, string f = "0.#") { return double.IsNaN(v) || double.IsInfinity(v) ? "" : v.ToString(f, CultureInfo.InvariantCulture); }

        static string Q(string s)
        {
            s = s ?? "";
            return s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }

        static double At(double[] a, int i) { return i < a.Length ? a[i] : double.NaN; }

        static string Line(Sample s, int cores)
        {
            var c = new List<string>
            {
                s.Time.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture), Q(s.Mode), Q(s.Busy),
                N(s.CpuTemp), N(s.GpuTemp), N(s.FanTemp), N(s.CpuLoad), N(s.GpuLoad), N(s.CpuMhzAvg, "0"), N(s.CpuMhzMax, "0"),
                N(s.CpuW), N(s.GpuW), N(s.CpuFan, "0"), N(s.GpuFan, "0"), N(s.MidFan, "0"), N(s.Battery, "0"), N(s.Fps), N(s.FpsLow1)
            };
            for (int i = 0; i < cores; i++) c.Add(N(At(s.CoreMhz, i), "0"));
            for (int i = 0; i < cores; i++) c.Add(N(At(s.CoreTemp, i)));
            for (int i = 0; i < cores; i++) c.Add(N(At(s.CoreLoad, i)));
            return string.Join(",", c);
        }

        static List<string> Split(string line)
        {
            var cells = new List<string>();
            var sb = new StringBuilder();
            bool q = false;
            for (int i = 0; i < line.Length; i++)
            {
                char ch = line[i];
                if (q)
                {
                    if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                    else if (ch == '"') q = false;
                    else sb.Append(ch);
                }
                else if (ch == '"') q = true;
                else if (ch == ',') { cells.Add(sb.ToString()); sb.Clear(); }
                else sb.Append(ch);
            }
            cells.Add(sb.ToString());
            return cells;
        }

        static double P(List<string> cells, Dictionary<string, int> idx, string name)
        {
            int i;
            double v;
            if (!idx.TryGetValue(name, out i) || i >= cells.Count) return double.NaN;
            return double.TryParse(cells[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : double.NaN;
        }

        static string S(List<string> cells, Dictionary<string, int> idx, string name)
        {
            int i;
            return idx.TryGetValue(name, out i) && i < cells.Count ? cells[i] : "";
        }

        // Reads a recording written by this class. Unknown or missing columns are left empty.
        public static List<Sample> Load(string path)
        {
            var list = new List<Sample>();
            // FileShare.ReadWrite: the file may be the one being recorded right now.
            var all = new List<string>();
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var rd = new StreamReader(fs, Encoding.UTF8))
            {
                string l;
                while ((l = rd.ReadLine()) != null) all.Add(l);
            }
            var lines = all.Where(l => !l.StartsWith("sep=", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (lines.Length == 0) return list;
            var head = Split(lines[0]);
            var idx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < head.Count; i++) idx[head[i].Trim()] = i;
            int cores = 0;
            while (idx.ContainsKey("core" + (cores + 1) + "_mhz")) cores++;
            for (int l = 1; l < lines.Length; l++)
            {
                if (lines[l].Trim().Length == 0) continue;
                var c = Split(lines[l]);
                DateTime t;
                if (!DateTime.TryParseExact(S(c, idx, "time"), "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) continue;
                var s = new Sample
                {
                    Time = t, Mode = S(c, idx, "mode"), Busy = S(c, idx, "busy"),
                    CpuTemp = P(c, idx, "cpu_temp_c"), GpuTemp = P(c, idx, "gpu_temp_c"), FanTemp = P(c, idx, "fan_temp_c"),
                    CpuLoad = P(c, idx, "cpu_load_pct"), GpuLoad = P(c, idx, "gpu_load_pct"),
                    CpuMhzAvg = P(c, idx, "cpu_clock_avg_mhz"), CpuMhzMax = P(c, idx, "cpu_clock_max_mhz"),
                    CpuW = P(c, idx, "cpu_power_w"), GpuW = P(c, idx, "gpu_power_w"),
                    CpuFan = P(c, idx, "cpu_fan_rpm"), GpuFan = P(c, idx, "gpu_fan_rpm"), MidFan = P(c, idx, "mid_fan_rpm"),
                    Battery = P(c, idx, "battery_pct"), Fps = P(c, idx, "fps"), FpsLow1 = P(c, idx, "fps_1pct_low"),
                    CoreMhz = new double[cores], CoreTemp = new double[cores], CoreLoad = new double[cores]
                };
                for (int i = 0; i < cores; i++)
                {
                    s.CoreMhz[i] = P(c, idx, "core" + (i + 1) + "_mhz");
                    s.CoreTemp[i] = P(c, idx, "core" + (i + 1) + "_temp_c");
                    s.CoreLoad[i] = P(c, idx, "core" + (i + 1) + "_load_pct");
                }
                list.Add(s);
            }
            return list;
        }

        public static List<RecordingInfo> List()
        {
            var list = new List<RecordingInfo>();
            try
            {
                if (!Directory.Exists(Dir)) return list;
                foreach (var f in new DirectoryInfo(Dir).GetFiles("*.csv"))
                    list.Add(new RecordingInfo { Path = f.FullName, Name = Path.GetFileNameWithoutExtension(f.Name), Modified = f.LastWriteTime, Bytes = f.Length });
            }
            catch (Exception ex) { Log.Warn("Recordings could not be listed: " + ex.Message); }
            return list.OrderByDescending(x => x.Modified).ToList();
        }

        public static string Delete(string path)
        {
            if (string.Equals(path, RecordingPath, StringComparison.OrdinalIgnoreCase) && Recording) return "Stop the recording first.";
            try { File.Delete(path); return "Deleted " + Path.GetFileName(path) + "."; }
            catch (Exception ex) { return "Could not delete: " + ex.Message; }
        }

        static void RaiseState()
        {
            var h = StateChanged;
            if (h != null) h();
        }
    }
}
