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
            bool created;
            _mutex = new Mutex(true, "RogControl_SingleInstance", out created);
            if (!created) { Shutdown(); return; }
            if (!PawnIoCheck.Confirm()) { Shutdown(); return; }
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _win = new MainWindow();
            try { _win.Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new System.Uri("pack://application:,,,/Assets/RogControl.ico")); }
            catch (System.Exception ex) { Log.Debug("Window icon not set: " + ex.Message); }
            MainWindow = _win;
            Updater = new UpdateService(_win.Engine, () => _win.ExitApp());
            AddSelfTestTab(_win);
            UiExtras.Install(_win);
            DashboardExtras.Install(_win);
            UiPatches.Install(_win);
            KeyboardColorHelper.Install(_win);
            GeneralExtras.Install(_win);
            FanExtras.Install(_win);
            DisplayExtras.Install(_win);
            DisplayColorExtras.Install(_win);
            LimitsExtras.Install(_win);
            CpuTestExtras.Install(_win);
            StatsExtras.Install(_win);
            // Last: turns all tabs into one scrolling page with a left menu and the search box.
            Shell.Install(_win);
            Updater.Start();
            PrerequisiteService.Start(_win.Engine);
            CoreTuner.Init(_win.Engine);
            GpuWakeGuard.Init(_win.Engine);
            if (_win.Engine.Settings.StartWithWindows) System.Threading.Tasks.Task.Run(() => StartupService.EnsureTarget());
            // Without this, hiding the window to the tray on close would block Windows logoff and shutdown.
            // The crash-guard marker is removed at once, because Windows may end the process before OnExit has finished.
            // CoreTuner.Stop: a Windows shut down during a Curve Optimizer step must not look like a crash at the next start.
            SessionEnding += (s, a) => { TuningGuard.Disarm(); CoreTuner.SessionEnding(); if (_win != null) _win.Exiting = true; };
            _tray = new TrayService(_win);
            if (!_win.Engine.Settings.StartMinimized) _win.Show();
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
