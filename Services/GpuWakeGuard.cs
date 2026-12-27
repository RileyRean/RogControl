using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace RogControl.Services
{
    // NVIDIA wake fallback. In Ultimate mode (MUX 0) the laptop screen hangs on the NVIDIA GPU; when its driver does not come
    // back after sleep the screen stays black and Windows restarts. The MUX switch cannot move the screen to the AMD graphics
    // while Windows runs, but a MUX value written now is used at the next start. So:
    //  1. After every wake in Ultimate mode, watch the NVIDIA GPU for 90 s (NVML answers, and the main display is still
    //     driven by NVIDIA, not by Microsoft's basic display driver). If it does not recover, set the MUX to Standard: the
    //     restart that follows (by Windows, or by RogControl if the user allows it) comes up on the AMD graphics.
    //  2. At start, look in the Windows log for the same failure before this start (an unexpected shutdown shortly after a
    //     wake, with NVIDIA driver errors or a display bugcheck) that step 1 did not get to handle, and set Standard for the
    //     next start.
    // Standard keeps the NVIDIA GPU for games (Optimus); only G-Sync on the laptop screen needs Ultimate. Switching back is
    // the GPU mode card's button. Every write respects dry run.
    public static class GpuWakeGuard
    {
        public sealed class Record
        {
            public DateTime Time { get; set; }
            public string Reason { get; set; } = "";
            public bool Switched { get; set; }
            public DateTime LastCheckedBootUtc { get; set; }
        }

        static Engine _e;
        // Counts the wakes: a newer one ends the watch of the one before.
        static int _wakes;
        static readonly object ProbeGate = new object();
        static Task<bool?> _probe;
        public static event Action Changed;
        public static string Status { get; private set; } = "";

        static string FilePath { get { return Path.Combine(Log.Dir, "gpu-wake.json"); } }

        public static Record Last
        {
            get
            {
                try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<Record>(File.ReadAllText(FilePath)) ?? new Record() : new Record(); }
                catch { return new Record(); }
            }
        }

        static void Save(Record r)
        {
            try { ConfigService.WriteAtomic(FilePath, JsonSerializer.Serialize(r, new JsonSerializerOptions { WriteIndented = true })); }
            catch (Exception ex) { Log.Warn("GPU wake guard: record not saved: " + ex.Message); }
        }

        static void Raise(string status)
        {
            Status = status;
            var h = Changed;
            if (h != null) h();
        }

        public static void Init(Engine e)
        {
            _e = e;
            e.Resumed += () => { int wake = Interlocked.Increment(ref _wakes); if (e.Settings.GpuWakeGuard) Task.Run(() => WatchAfterWake(wake)); };
            Task.Run(() =>
            {
                // A little later, so the tray icon exists for the message.
                Thread.Sleep(10000);
                try { CheckPreviousStart(); }
                catch (Exception ex) { Log.Warn("GPU wake guard: start check failed: " + ex.Message); }
            });
        }

        // MUX: 0 = Ultimate, 1 = Standard; Eco (0x00090020 = 1) means the NVIDIA GPU is off.
        static bool InUltimate(out string why)
        {
            why = "";
            var acpi = _e.Acpi;
            if (!acpi.TryOpen()) { why = "the ASUS firmware could not be opened"; return false; }
            int mux = acpi.DeviceGet(AsusAcpi.DEV_GPU_MUX);
            if (mux != 0) { why = mux == 1 ? "Standard mode" : "no MUX switch"; return false; }
            return true;
        }

        // ---------- 1. after a wake ----------

        // Seconds since Windows started without the time asleep, so the limits of the watch do not run out during a second sleep.
        static double AwakeSeconds()
        {
            ulong t;
            return QueryUnbiasedInterruptTime(out t) ? t / 1e7 : Environment.TickCount64 / 1000.0;
        }

        [DllImport("kernel32.dll")]
        static extern bool QueryUnbiasedInterruptTime(out ulong time);

        static void WatchAfterWake(int wake)
        {
            try
            {
                string why;
                if (!InUltimate(out why)) return;
                Raise("Watching the NVIDIA GPU after the wake...");
                double start = AwakeSeconds();
                var watch = new WakeWatch();
                while (true)
                {
                    long clock = Environment.TickCount64;
                    double awake = AwakeSeconds();
                    Thread.Sleep(3000);
                    // A newer wake has its own watch.
                    if (wake != Volatile.Read(ref _wakes)) return;
                    bool slept = Environment.TickCount64 - clock > 30000;
                    string problem = Problem();
                    if (wake != Volatile.Read(ref _wakes)) return;
                    // Asleep during this round, and Windows has not reported the wake yet: the probe says nothing, start again.
                    if (slept || (Environment.TickCount64 - clock) / 1000.0 - (AwakeSeconds() - awake) > 5)
                    {
                        start = AwakeSeconds();
                        watch = new WakeWatch();
                        continue;
                    }
                    double secs = AwakeSeconds() - start;
                    var state = watch.Next(secs, problem);
                    if (state == WakeState.Healthy)
                    {
                        Log.Info("GPU wake guard: the NVIDIA GPU woke up normally (" + (int)secs + " s)");
                        Raise("The NVIDIA GPU woke up normally at " + DateTime.Now.ToString("HH:mm") + ".");
                        return;
                    }
                    if (state == WakeState.Failed)
                    {
                        Fallback("after waking from sleep the NVIDIA GPU " + problem, true);
                        return;
                    }
                }
            }
            catch (Exception ex) { Log.Warn("GPU wake guard: watch failed: " + ex.Message); }
        }

        // Null when the NVIDIA GPU answers and drives the main display, otherwise what is wrong.
        static string Problem()
        {
            string adapter = PrimaryAdapter();
            if (adapter != null && adapter.IndexOf("Basic Display", StringComparison.OrdinalIgnoreCase) >= 0)
                return "is not driving the screen (Windows fell back to the Microsoft basic display driver)";
            if (adapter == null) return "is not driving the screen (no active display)";
            // One NVML probe at a time: a probe stuck in a hung driver is waited on again instead of starting another
            // thread that would hang as well.
            Task<bool?> probe;
            lock (ProbeGate)
            {
                if (_probe == null || _probe.IsCompleted) _probe = Task.Run(() => NvmlAnswers());
                probe = _probe;
            }
            if (!probe.Wait(5000)) return "does not answer (the NVIDIA driver hangs)";
            if (probe.Result == false) return "does not answer (NVML reports an error)";
            // A main screen on a port wired to the AMD graphics (for example a USB-C monitor) is fine while the NVIDIA GPU
            // still drives another active screen (the laptop panel in Ultimate mode); only no NVIDIA screen at all is a problem.
            if (adapter.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) < 0 && !NvidiaDrivesAScreen()) return "is not driving the screen (" + adapter + ")";
            return null;
        }

        // True: NVML answers; false: it reports an error; null: NVML is not available at all (no NVIDIA driver).
        static bool? NvmlAnswers()
        {
            bool init = false;
            try
            {
                if (Nvml.Init() != 0) return false;
                init = true;
                IntPtr dev;
                if (Nvml.GetHandle(0, out dev) != 0) return false;
                uint t;
                return Nvml.GetTemp(dev, 0, out t) == 0;
            }
            catch (DllNotFoundException) { return null; }
            catch (EntryPointNotFoundException) { return null; }
            catch { return false; }
            // NVML counts Init calls: without this SensorService's own Shutdown would no longer restart NVML after a failure.
            finally { if (init) { try { Nvml.Shutdown(); } catch { } } }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool EnumDisplayDevices(string device, uint index, ref DISPLAY_DEVICE dd, uint flags);

        const int PrimaryDevice = 0x4;

        // The name of the graphics adapter that drives the main display, or null when there is none.
        static string PrimaryAdapter()
        {
            for (uint i = 0; i < 16; i++)
            {
                var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE)) };
                if (!EnumDisplayDevices(null, i, ref dd, 0)) break;
                if ((dd.StateFlags & PrimaryDevice) != 0) return dd.DeviceString ?? "";
            }
            return null;
        }

        const int AttachedToDesktop = 0x1;

        // True when an adapter attached to the desktop (driving an active screen) is the NVIDIA GPU.
        internal static bool NvidiaDrivesAScreen()
        {
            for (uint i = 0; i < 16; i++)
            {
                var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE)) };
                if (!EnumDisplayDevices(null, i, ref dd, 0)) break;
                if ((dd.StateFlags & AttachedToDesktop) != 0 && (dd.DeviceString ?? "").IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        // ---------- 2. at start ----------

        static void CheckPreviousStart()
        {
            var rec = Last;
            var boot = TuningGuard.BootUtc;
            if (Math.Abs((rec.LastCheckedBootUtc - boot).TotalSeconds) < 30) return;   // this Windows start was checked already
            rec.LastCheckedBootUtc = boot;
            Save(rec);
            if (!_e.Settings.GpuWakeGuard) return;
            string why;
            if (!InUltimate(out why)) return;

            DateTime from = boot.AddMinutes(-30), to = boot.AddMinutes(10);
            bool unexpected = Any(from, to, "Microsoft-Windows-Kernel-Power", "41") || Any(from, to, "EventLog", "6008");
            if (!unexpected) return;
            bool woke = Any(from, boot, "Microsoft-Windows-Power-Troubleshooter", "1") || Any(from, boot, "Microsoft-Windows-Kernel-Power", "107 or EventID=507");
            if (!woke) return;
            bool nvidia = Any(from, boot.AddMinutes(1), "nvlddmkm", null) || Any(from, boot.AddMinutes(1), "Display", "4101") || DisplayBugcheck(boot, to);
            if (!nvidia) return;
            Fallback("the NVIDIA GPU did not wake up before the last restart (unexpected shutdown after waking from sleep, with NVIDIA display driver errors)", false);
        }

        static string Wevtutil { get { return Path.Combine(Environment.SystemDirectory, "wevtutil.exe"); } }

        static string Iso(DateTime utc) { return utc.ToString("yyyy-MM-ddTHH:mm:ss.000Z", CultureInfo.InvariantCulture); }

        // True when the System log has an event of this provider (and event ids, written as an XPath tail) in the time span.
        internal static bool Any(DateTime fromUtc, DateTime toUtc, string provider, string ids)
        {
            string q = "*[System[Provider[@Name='" + provider + "']" + (ids != null ? " and (EventID=" + ids + ")" : " and (Level=1 or Level=2 or Level=3)")
                + " and TimeCreated[@SystemTime>='" + Iso(fromUtc) + "' and @SystemTime<='" + Iso(toUtc) + "']]]";
            string output;
            int code = Proc.Run(Wevtutil, "qe System /q:\"" + q + "\" /c:1 /f:xml", out output, 15000);
            // XML, because the labels of the text form follow the Windows display language.
            return code == 0 && output != null && output.IndexOf("<Event", StringComparison.Ordinal) >= 0;
        }

        // A bugcheck after this start whose code is a display driver failure (0x116 VIDEO_TDR_FAILURE, 0x117, 0x119, 0x10E, 0x141).
        static bool DisplayBugcheck(DateTime boot, DateTime toUtc)
        {
            string q = "*[System[Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and (EventID=1001) and TimeCreated[@SystemTime>='" + Iso(boot.AddMinutes(-1)) + "' and @SystemTime<='" + Iso(toUtc) + "']]]";
            string output;
            if (Proc.Run(Wevtutil, "qe System /q:\"" + q + "\" /c:3 /f:xml", out output, 15000) != 0) return false;
            foreach (var code in new[] { "0x00000116", "0x00000117", "0x00000119", "0x0000010e", "0x00000141" })
                if (output.IndexOf(code, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        // ---------- the switch ----------

        static void Fallback(string reason, bool afterWake)
        {
            var s = _e.Settings;
            var rec = Last;
            rec.Time = DateTime.Now;
            rec.Reason = reason;
            rec.Switched = false;
            string text;
            if (s.DryRun)
            {
                Log.Warn("[DRYRUN] GPU wake guard: " + reason + ". Would set the GPU mode to Standard (AMD graphics drive the screen from the next start).");
                text = "Dry run: would switch to Standard because " + reason + ".";
            }
            else
            {
                int r = MuxSwitch.Set(_e.Acpi, 1);
                rec.Switched = r == 1;
                Log.Warn("GPU wake guard: " + reason + ". GPU mode set to Standard for the next start (firmware answered " + r + ").");
                text = rec.Switched
                    ? "Switched to Standard: " + reason + ". From the next start the AMD graphics drive the screen; switch back to Ultimate in Laptop, Screen and graphics."
                    : "Could not switch to Standard (firmware answered " + r + "): " + reason + ".";
                if (rec.Switched && afterWake && s.GpuWakeGuardRestart)
                {
                    Log.Warn("GPU wake guard: restarting Windows in 15 s so the AMD graphics take over the screen.");
                    try
                    {
                        Proc.Run(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/r /t 15 /c \"RogControl: the NVIDIA GPU did not wake up. Restarting with the AMD graphics.\"", out _, 5000);
                    }
                    catch (Exception ex) { Log.Warn("GPU wake guard: restart failed: " + ex.Message); }
                }
            }
            Save(rec);
            Raise(text);
            TrayService.Notify("NVIDIA GPU did not wake up", text);
        }
    }

    // Every write of the GPU mode (MUX) and every 'NVIDIA GPU off' (Eco) goes through here, one at a time. An accepted MUX
    // change is used at the next restart. Until then Eco must stay out: after 'Standard' the laptop screen still hangs on the
    // NVIDIA GPU although the firmware may already report Standard, and after 'Ultimate' the restart would come up on a GPU
    // that is off. The change is kept in mux-changed.json, so it also counts after RogControl was restarted; when it is over
    // says PowerRules.MuxWaits. Switching Eco off (NVIDIA GPU on) does not go through here and is always allowed.
    public static class MuxSwitch
    {
        // Answer of Set: Ultimate was not sent, because the NVIDIA GPU is off.
        public const int EcoIsOn = -1000;

        public sealed class Note
        {
            public DateTime BootUtc { get; set; }
            public DateTime AtUtc { get; set; }
            public int Mux { get; set; }
        }

        static readonly object Gate = new object();
        static Note _note;
        static bool _read;

        static string FilePath { get { return Path.Combine(Log.Dir, "mux-changed.json"); } }

        // 0 Ultimate, 1 Standard. Returns the firmware's answer (1 = accepted). The caller checks dry run.
        public static int Set(AsusAcpi acpi, int mux)
        {
            lock (Gate)
            {
                if (mux == 0 && acpi.DeviceGet(AsusAcpi.DEV_GPU_ECO) == 1) return EcoIsOn;
                int r = acpi.DeviceSet(AsusAcpi.DEV_GPU_MUX, mux);
                if (r != 1) return r;
                _read = true;
                _note = new Note { BootUtc = TuningGuard.BootUtc, AtUtc = DateTime.UtcNow, Mux = mux };
                try { ConfigService.WriteAtomic(FilePath, JsonSerializer.Serialize(_note)); }
                catch (Exception ex) { Log.Warn("The GPU mode change could not be noted (" + ex.Message + "): restart Windows before RogControl is started again"); }
                return r;
            }
        }

        // The refusals for a monitor, by who reports it; PowerManager asks again soon after one of these.
        public const string ScreenByFirmware = "a monitor is connected to the NVIDIA GPU (the laptop's firmware reports it) and would go dark",
            ScreenByWindows = "a screen runs on the NVIDIA GPU (Windows reports it) and would go dark";
        public static bool IsScreen(string refused) { return refused == ScreenByFirmware || refused == ScreenByWindows; }

        // Why Eco must not be sent now, or null.
        public static string EcoRefused(AsusAcpi acpi)
        {
            lock (Gate)
            {
                int mux = acpi.DeviceGet(AsusAcpi.DEV_GPU_MUX);
                if (mux == int.MinValue) return "the firmware does not say which GPU drives the laptop screen";
                if (mux == 0) return "the GPU is in Ultimate mode (MUX), where the NVIDIA GPU drives the screen and cannot be switched off";
                return Waits(mux) ? "the GPU mode (MUX) was changed and Windows has not been restarted since. Choose Restart, not Shut down"
                    : ScreenHold.Connected(acpi.DeviceGet(AsusAcpi.DEV_GPU_DISPLAY)) ? ScreenByFirmware
                    // In Standard mode the laptop panel hangs on the other GPU, so only a monitor can be meant.
                    : GpuWakeGuard.NvidiaDrivesAScreen() ? ScreenByWindows : null;
            }
        }

        // Says that RogControl switched the NVIDIA GPU off, so the next start switches it on again after a crash.
        static string EcoPath { get { return Path.Combine(Log.Dir, "eco-on.txt"); } }

        public static bool EcoNoted { get { return File.Exists(EcoPath); } }

        // The NVIDIA GPU is on again (PowerManager.DgpuOff).
        public static void EcoOver()
        {
            try { if (File.Exists(EcoPath)) File.Delete(EcoPath); }
            catch (Exception ex) { Log.Warn("The note about Eco was not deleted: " + ex.Message); }
        }

        // The last check and the write in one step. refused: why nothing was sent, or null.
        public static int EcoOn(AsusAcpi acpi, out string refused)
        {
            lock (Gate)
            {
                refused = EcoRefused(acpi);
                if (refused != null) return 0;
                // Before the write, so a crash between the two cannot leave the GPU off for good.
                try { ConfigService.WriteAtomic(EcoPath, DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)); }
                catch (Exception ex) { refused = "it could not be noted for the next start (" + ex.Message + ")"; return 0; }
                int r = acpi.DeviceSet(AsusAcpi.DEV_GPU_ECO, 1);
                if (r != 1 && !PowerRules.EcoNoteStays(r, acpi.DeviceGet(AsusAcpi.DEV_GPU_ECO))) EcoOver();
                return r;
            }
        }

        static bool Waits(int muxNow)
        {
            if (!_read)
            {
                _read = true;
                if (File.Exists(FilePath))
                {
                    try { _note = JsonSerializer.Deserialize<Note>(File.ReadAllText(FilePath)); }
                    catch (Exception ex) { Log.Warn("The note about the last GPU mode change is not readable: " + ex.Message); }
                    // Not readable: a change of unknown direction at the time the file was written.
                    if (_note == null) { var t = File.GetLastWriteTimeUtc(FilePath); _note = new Note { BootUtc = t, AtUtc = t, Mux = -1 }; }
                }
            }
            if (_note == null) return false;
            // Kernel-Boot 27 is written at every start, also after Fast Startup and hibernation.
            bool poweredOff = GpuWakeGuard.Any(_note.AtUtc, DateTime.UtcNow, "Microsoft-Windows-Kernel-Boot", "27");
            // Only the way to Standard can be seen on the screens: in Ultimate mode Eco is refused anyway.
            bool switched = _note.Mux == 1 && muxNow == 1 && !GpuWakeGuard.NvidiaDrivesAScreen();
            if (PowerRules.MuxWaits(_note.BootUtc, _note.AtUtc, TuningGuard.BootUtc, TimeSpan.FromMilliseconds(Environment.TickCount64), poweredOff, switched)) return true;
            _note = null;
            try { File.Delete(FilePath); } catch (Exception ex) { Log.Debug("mux-changed.json not deleted: " + ex.Message); }
            return false;
        }
    }
}
