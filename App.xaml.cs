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

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            bool created;
            _mutex = new Mutex(true, "RogControl_SingleInstance", out created);
            if (!created) { Shutdown(); return; }
            if (!PawnIoCheck.Confirm()) { Shutdown(); return; }
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _win = new MainWindow();
            MainWindow = _win;
            _tray = new TrayService(_win);
            if (!_win.Engine.Settings.StartMinimized) _win.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (_tray != null) _tray.Dispose();
            if (_win != null) _win.Engine.Shutdown();
            base.OnExit(e);
        }
    }
}
