using System.Threading;
using System.Windows;
using RogControl.Services;

namespace RogControl
{
    public partial class App : System.Windows.Application
    {
        Mutex _mutex;
        MainWindow _win;
        TrayService _tray;
        internal static UpdateService Updater;

        protected override void OnStartup(StartupEventArgs e)
        {
            ResetPath();
            base.OnStartup(e);
            // The load of the GPU test, started by GpuTest: no window, no settings, no driver writes.
            if (e.Args.Length == 1 && e.Args[0] == GpuLoad.Argument) { GpuLoad.Run(); System.Environment.Exit(0); }
            // The uninstaller: deletes the records of a raised GPU power limit, without a window.
            if (e.Args.Length == 1 && e.Args[0] == GpuPowerService.UninstallArgument) System.Environment.Exit(GpuPowerService.RemoveForUninstall() ? 0 : 1);
            if (!SingleInstance()) { Shutdown(); return; }
            // Not after the question below or anything that asks the graphics driver: a raise that crashed the PC has to go in any case.
            GpuPowerService.StartEarly();
            if (!PawnIoCheck.Confirm()) { Shutdown(); return; }
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _win = new MainWindow();
            // Interface language (Services/Loc.cs): read through the window's Engine, so a replaced settings object still counts.
            Loc.Init(() => _win != null && _win.Engine != null ? _win.Engine.Settings : null);
            try { _win.Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new System.Uri("pack://application:,,,/Assets/RogControl.ico")); }
            catch (System.Exception ex) { Log.Debug("Window icon not set: " + ex.Message); }
            MainWindow = _win;
            Updater = new UpdateService(_win.Engine, () => _win.ExitApp());
            // The six places with every card (Views/Places.cs).
            Places.Build(_win);
            // After the layout: translates every text of the window (cards built later are translated when they load).
            Loc.Apply(_win);
            // What the laptop and the screen can do; the pages hide what is missing as soon as it is known.
            SystemCheck.Start(_win.Engine);
            Updater.Start();
            PrerequisiteService.Start(_win.Engine);
            CoreTuner.Init(_win.Engine);
            IdleSaving.Init();
            GpuTest.Init(_win.Engine);
            GpuWakeGuard.Init(_win.Engine);
            KeyboardTimeout.Start(_win.Engine);
            FpsOverlay.Init(_win.Engine);
            if (_win.Engine.Settings.StartWithWindows) { bool dry = _win.Engine.Settings.DryRun; System.Threading.Tasks.Task.Run(() => StartupService.EnsureTarget(dry)); }
            // Without this, hiding the window to the tray on close would block Windows logoff and shutdown.
            // Shut down or restart: the crash-guard marker is removed at once (Windows may end the process before OnExit has
            // finished), and CoreTuner.SessionEnding keeps a Curve Optimizer step from looking like a crash at the next start.
            // Log off: Windows keeps running with the values RogControl sent, so the marker stays while they are active, and
            // an interrupted test step is set back to 0 at the next start like any other app exit.
            SessionEnding += (s, a) =>
            {
                if (a.ReasonSessionEnding == ReasonSessionEnding.Shutdown) { TuningGuard.WindowsShutdown(); CoreTuner.SessionEnding(); GpuTest.Shutdown(); }
                else { CoreTuner.Stop(); GpuTest.Shutdown(); TuningGuard.AppExit(); }
                if (_win != null) _win.Exiting = true;
            };
            _tray = new TrayService(_win);
            if (!_win.Engine.Settings.StartMinimized) _win.Show();
        }

        // Per user (the SID is in the name); Launcher/Program.cs checks the same name. Any process of this user can create or
        // lock this name, so an existing or locked mutex only ends this start when another RogControl.App really runs.
        internal static string SingleInstanceName
        {
            get
            {
                string sid = "unknown";
                try { using (var id = System.Security.Principal.WindowsIdentity.GetCurrent()) sid = id.User != null ? id.User.Value : sid; } catch { }
                return @"Local\RogControl_SingleInstance_" + sid;
            }
        }

        bool SingleInstance()
        {
            string name = SingleInstanceName;
            string why;
            try
            {
                bool created;
                _mutex = new Mutex(true, name, out created);
                if (created) return true;
                why = "already exists";
            }
            catch (System.Exception ex) { why = "cannot be opened (" + ex.GetType().Name + ": " + ex.Message + ")"; }
            if (OtherInstanceRuns())
            {
                Log.Info("RogControl is already running (" + name + " " + why + "); this start ends.");
                return false;
            }
            Log.Warn("Single-instance mutex " + name + " " + why + ", but no other RogControl.App runs: another program holds it. Starting anyway.");
            return true;
        }

        // A process with the app's name in this session that runs as administrator, as every real RogControl does. Its folder
        // does not matter: two copies in different folders must not control the hardware at the same time.
        static bool OtherInstanceRuns()
        {
            bool found = false;
            using (var me = System.Diagnostics.Process.GetCurrentProcess())
                foreach (var p in System.Diagnostics.Process.GetProcessesByName(me.ProcessName))
                    using (p)
                    {
                        try { if (p.Id != me.Id && p.SessionId == me.SessionId && Elevated(p.Id)) found = true; }
                        catch (System.InvalidOperationException) { } // it has just ended
                    }
            return found;
        }

        // Counts as elevated when Windows does not say: rather one start too few than two copies at once.
        static bool Elevated(int pid)
        {
            System.IntPtr process = OpenProcess(0x1000, false, pid), token = System.IntPtr.Zero; // PROCESS_QUERY_LIMITED_INFORMATION
            try
            {
                int elevated, size;
                if (process == System.IntPtr.Zero || !OpenProcessToken(process, 8, out token)) return true; // TOKEN_QUERY
                return !GetTokenInformation(token, 20, out elevated, 4, out size) || elevated != 0; // TokenElevation
            }
            finally
            {
                if (token != System.IntPtr.Zero) CloseHandle(token);
                if (process != System.IntPtr.Zero) CloseHandle(process);
            }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern System.IntPtr OpenProcess(int access, bool inherit, int pid);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool CloseHandle(System.IntPtr handle);
        [System.Runtime.InteropServices.DllImport("advapi32.dll")]
        static extern bool OpenProcessToken(System.IntPtr process, int access, out System.IntPtr token);
        [System.Runtime.InteropServices.DllImport("advapi32.dll")]
        static extern bool GetTokenInformation(System.IntPtr token, int kind, out int value, int size, out int needed);

        // Libraries such as LibreHardwareMonitor and NvAPIWrapper load driver files (nvml.dll, nvapi64.dll, atiadlxx.dll) by bare
        // name. Without that driver Windows would go on to the folders of the user's PATH, where any program of the user can
        // put a file with that name, and load it as administrator. RogControl and what it starts need only the Windows folders
        // (PowerShell for installers that winget starts); only administrators can write to them.
        static void ResetPath()
        {
            string sys = System.Environment.SystemDirectory;
            string win = System.Environment.GetFolderPath(System.Environment.SpecialFolder.Windows);
            System.Environment.SetEnvironmentVariable("PATH", sys + ";" + win + ";" + sys + @"\Wbem;" + sys + @"\WindowsPowerShell\v1.0");
        }

        protected override void OnExit(ExitEventArgs e)
        {
            // Each step by itself: Engine.Shutdown puts back what RogControl changed, so nothing before it may keep it from running.
            Step("updater", () => { if (Updater != null) Updater.Dispose(); });
            Step("prerequisites", PrerequisiteService.Stop);
            Step("hardware check", SystemCheck.Stop);
            Step("core tests", CoreTuner.Shutdown);
            Step("GPU test", GpuTest.Shutdown);
            Step("recorder", Recorder.Shutdown);
            Step("power saved", IdleSaving.Shutdown);
            Step("keep awake", KeepAwake.Shutdown);
            Step("tray icon", () => { if (_tray != null) _tray.Dispose(); });
            Step("putting back what RogControl changed", () => { if (_win != null) _win.Engine.Shutdown(); });
            base.OnExit(e);
        }

        static void Step(string what, System.Action a)
        {
            try { a(); }
            catch (System.Exception ex) { Log.Warn("At exit, " + what + ": " + ex); }
        }
    }
}
