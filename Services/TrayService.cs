using System;
using System.Drawing;
using WinForms = System.Windows.Forms;

namespace RogControl.Services
{
    public class TrayService : IDisposable
    {
        readonly WinForms.NotifyIcon _icon;
        readonly MainWindow _win;

        public TrayService(MainWindow win)
        {
            _win = win;
            var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add("Open RogControl", null, (s, e) => UI(() => _win.ShowFromTray()));
            menu.Items.Add("Mode: Auto", null, (s, e) => UI(() => _win.SetMode(UserMode.Auto)));
            menu.Items.Add("Mode: Force performance", null, (s, e) => UI(() => _win.SetMode(UserMode.ForcePerformance)));
            menu.Items.Add("Mode: Force saver", null, (s, e) => UI(() => _win.SetMode(UserMode.ForceSaver)));
            menu.Items.Add("Re-apply settings", null, (s, e) => UI(() => _win.ReapplyNow()));
            menu.Items.Add("Exit", null, (s, e) => UI(() => _win.ExitApp()));
            _icon = new WinForms.NotifyIcon { Icon = SystemIcons.Application, Text = "RogControl", Visible = true, ContextMenuStrip = menu };
            _icon.DoubleClick += (s, e) => UI(() => _win.ShowFromTray());
        }

        static void UI(Action a) { System.Windows.Application.Current.Dispatcher.Invoke(a); }

        public void Dispose() { _icon.Visible = false; _icon.Dispose(); }
    }
}
