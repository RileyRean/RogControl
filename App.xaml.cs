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
            base.OnStartup(e);
            if (!SingleInstance()) { Shutdown(); return; }
            if (!PawnIoCheck.Confirm()) { Shutdown(); return; }
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _win = new MainWindow();
            // Interface language (Services/Loc.cs): read through the window's Engine, so a replaced settings object still counts.
            Loc.Init(() => _win != null && _win.Engine != null ? _win.Engine.Settings : null);
            try { _win.Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new System.Uri("pack://application:,,,/Assets/RogControl.ico")); }
            catch (System.Exception ex) { Log.Debug("Window icon not set: " + ex.Message); }
            MainWindow = _win;
            Updater = new UpdateService(_win.Engine, () => _win.ExitApp());
            AddSelfTestTab(_win);
            UiExtras.Install(_win);
            DashboardExtras.Install(_win);
            UiPatches.Install(_win);
            KeyboardColorHelper.Install(_win);
            FnKeysCard.Install(_win);
            GeneralExtras.Install(_win);
            FanExtras.Install(_win);
            DisplayExtras.Install(_win);
            DisplayColorExtras.Install(_win);
            LimitsExtras.Install(_win);
            CpuTestExtras.Install(_win);
            StatsExtras.Install(_win);
            // Section order and which card goes where (Views/SectionPlan.cs), then the one-page layout.
            SectionPlan.Apply(_win);
            // Last: turns all tabs into one scrolling page with a left menu and the search box.
            Shell.Install(_win);
            // After the layout: translates every text of the window (cards built later are translated when they load).
            Loc.Apply(_win);
            Updater.Start();
            PrerequisiteService.Start(_win.Engine);
            CoreTuner.Init(_win.Engine);
            GpuWakeGuard.Init(_win.Engine);
            if (_win.Engine.Settings.StartWithWindows) { bool dry = _win.Engine.Settings.DryRun; System.Threading.Tasks.Task.Run(() => StartupService.EnsureTarget(dry)); }
            // Without this, hiding the window to the tray on close would block Windows logoff and shutdown.
            // Shut down or restart: the crash-guard marker is removed at once (Windows may end the process before OnExit has
            // finished), and CoreTuner.SessionEnding keeps a Curve Optimizer step from looking like a crash at the next start.
            // Log off: Windows keeps running with the values RogControl sent, so the marker stays while they are active, and
            // an interrupted test step is set back to 0 at the next start like any other app exit.
            SessionEnding += (s, a) =>
            {
                if (a.ReasonSessionEnding == ReasonSessionEnding.Shutdown) { TuningGuard.WindowsShutdown(); CoreTuner.SessionEnding(); }
                else { CoreTuner.Stop(); TuningGuard.AppExit(); }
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

        static bool OtherInstanceRuns()
        {
            int me = System.Environment.ProcessId;
            string self = System.IO.Path.GetFileNameWithoutExtension(System.Environment.ProcessPath ?? "RogControl.App");
            bool found = false;
            foreach (var p in System.Diagnostics.Process.GetProcessesByName(self))
            {
                try { if (p.Id != me) found = true; }
                finally { p.Dispose(); }
            }
            return found;
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (Updater != null) Updater.Dispose();
            PrerequisiteService.Stop();
            CoreTuner.Shutdown();
            Recorder.Shutdown();
            if (_tray != null) _tray.Dispose();
            if (_win != null) _win.Engine.Shutdown();
            base.OnExit(e);
        }

        // Adds the Self-test tab (before the Log tab); UiExtras.Install then merges it with Diagnostics into one section.
        static void AddSelfTestTab(MainWindow w)
        {
            var tabs = FindTabs(w);
            if (tabs == null) return;
            var item = new System.Windows.Controls.TabItem { Header = "Self-test", Content = new SelfTestView() };
            tabs.Items.Insert(System.Math.Max(0, tabs.Items.Count - 1), item);
        }

        internal static System.Windows.Controls.TabControl FindTabs(object node)
        {
            var dep = node as DependencyObject;
            if (dep == null) return null;
            var t = dep as System.Windows.Controls.TabControl;
            if (t != null) return t;
            foreach (object child in LogicalTreeHelper.GetChildren(dep))
            {
                var r = FindTabs(child);
                if (r != null) return r;
            }
            return null;
        }
    }
}
