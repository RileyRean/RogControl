using System;
using System.Drawing;
using WinForms = System.Windows.Forms;

namespace RogControl.Services
{
    public class TrayService : IDisposable
    {
        readonly WinForms.NotifyIcon _icon;
        readonly MainWindow _win;
        static TrayService _current;

        // A balloon from the tray icon; safe to call from any thread, ignored before the tray exists.
        public static void Notify(string title, string text)
        {
            var t = _current;
            if (t == null) return;
            UI(() =>
            {
                try { t._icon.ShowBalloonTip(15000, title, text.Length > 250 ? text.Substring(0, 247) + "..." : text, WinForms.ToolTipIcon.Warning); }
                catch { }
            });
        }

        public TrayService(MainWindow win)
        {
            _win = win;
            _current = this;
            var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add("Open RogControl", null, (s, e) => UI(() => _win.ShowFromTray()));
            menu.Items.Add("Mode: Auto", null, (s, e) => UI(() => _win.SetMode(UserMode.Auto)));
            menu.Items.Add("Mode: Silent", null, (s, e) => UI(() => _win.SetMode(UserMode.ForceSaver)));
            menu.Items.Add("Mode: Balanced", null, (s, e) => UI(() => _win.SetMode(UserMode.ForceBalanced)));
            menu.Items.Add("Mode: Turbo", null, (s, e) => UI(() => _win.SetMode(UserMode.ForcePerformance)));
            var profiles = new WinForms.ToolStripMenuItem("Profile");
            profiles.DropDownItems.Add("(none)");
            profiles.DropDownOpening += (s, e) => FillProfiles(profiles);
            menu.Items.Add(profiles);
            menu.Items.Add("Re-apply settings", null, (s, e) => UI(() => _win.ReapplyNow()));
            menu.Items.Add("Reset CPU boost to Enabled", null, (s, e) => System.Threading.Tasks.Task.Run(() => BoostGuard.ResetToEnabled(_win.Engine.Settings.DryRun)));
            menu.Items.Add("Run diagnostics (report goes to the Log tab)", null, (s, e) => System.Threading.Tasks.Task.Run(() => Log.Info(DiagnosticsService.BuildReport(_win.Engine))));
            menu.Items.Add("Exit", null, (s, e) => UI(() => _win.ExitApp()));
            _icon = new WinForms.NotifyIcon { Icon = AppIcon(), Text = "RogControl", Visible = true, ContextMenuStrip = menu };
            _icon.DoubleClick += (s, e) => UI(() => _win.ShowFromTray());
        }

        // The logo in the small tray size, from the icon built into the app; Windows' default icon if that fails.
        static Icon AppIcon()
        {
            try
            {
                var info = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/RogControl.ico"));
                if (info != null) using (var s = info.Stream) return new Icon(s, WinForms.SystemInformation.SmallIconSize);
            }
            catch (Exception ex) { Log.Debug("Tray icon not loaded: " + ex.Message); }
            return SystemIcons.Application;
        }

        static void UI(Action a) { System.Windows.Application.Current.Dispatcher.Invoke(a); }

        // Lists the saved profiles each time the menu opens; the active one is ticked.
        void FillProfiles(WinForms.ToolStripMenuItem parent)
        {
            parent.DropDownItems.Clear();
            var names = RogControl.ProfileStore.Names();
            if (names.Count == 0) { parent.DropDownItems.Add(new WinForms.ToolStripMenuItem("No profiles saved (General section)") { Enabled = false }); return; }
            string active = _win.Engine.Settings.ActiveProfile ?? "";
            var areas = RogControl.ProfileStore.ChangedAreas(_win.Engine.Settings);
            bool changed = areas != null && areas.Count > 0;
            foreach (var n in names)
            {
                string name = n;
                bool isActive = string.Equals(name, active, StringComparison.CurrentCultureIgnoreCase);
                var item = new WinForms.ToolStripMenuItem(name + (isActive && changed ? " (changed, not saved)" : "")) { Checked = isActive };
                item.Click += (s, e) => UI(() => Log.Info(RogControl.ProfileStore.Load(name, _win)));
                parent.DropDownItems.Add(item);
            }
        }

        public void Dispose() { _icon.Visible = false; _icon.Dispose(); }
    }
}
