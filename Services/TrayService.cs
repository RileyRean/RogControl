using System;
using System.Collections.Generic;
using System.Drawing;
using WinForms = System.Windows.Forms;

namespace RogControl.Services
{
    public class TrayService : IDisposable
    {
        readonly WinForms.NotifyIcon _icon;
        // The icon loaded from the app's resources (disposed with the tray); null when Windows' shared default icon is used.
        readonly Icon _ownIcon;
        readonly MainWindow _win;
        static TrayService _current;
        // Menu items with their English text, set again in the current language after a language change (Services/Loc.cs).
        readonly List<KeyValuePair<WinForms.ToolStripItem, string>> _texts = new List<KeyValuePair<WinForms.ToolStripItem, string>>();

        // A balloon from the tray icon; safe to call from any thread, ignored before the tray exists.
        public static void Notify(string title, string text) { Notify(title, text, false); }

        // info: a short information balloon (for example the mode picked with F5) instead of a warning.
        public static void Notify(string title, string text, bool info)
        {
            var t = _current;
            var app = System.Windows.Application.Current;
            if (t == null || app == null) return;
            text = text ?? "";
            // BeginInvoke: a pool thread calling this must not wait for (or deadlock with) a busy UI thread.
            app.Dispatcher.BeginInvoke(new Action(() =>
            {
                try { t._icon.ShowBalloonTip(info ? 3000 : 15000, title, text.Length > 250 ? text.Substring(0, 247) + "..." : text, info ? WinForms.ToolTipIcon.Info : WinForms.ToolTipIcon.Warning); }
                catch { }
            }));
        }

        public TrayService(MainWindow win)
        {
            _win = win;
            _current = this;
            var menu = new WinForms.ContextMenuStrip();
            Tr(menu.Items.Add("Open RogControl", null, (s, e) => UI(() => _win.ShowFromTray())));
            Tr(menu.Items.Add("Mode: Auto", null, (s, e) => UI(() => _win.SetMode(UserMode.Auto))));
            Tr(menu.Items.Add("Mode: Silent", null, (s, e) => UI(() => _win.SetMode(UserMode.ForceSaver))));
            Tr(menu.Items.Add("Mode: Balanced", null, (s, e) => UI(() => _win.SetMode(UserMode.ForceBalanced))));
            Tr(menu.Items.Add("Mode: Turbo", null, (s, e) => UI(() => _win.SetMode(UserMode.ForcePerformance))));
            var profiles = Tr(new WinForms.ToolStripMenuItem("Profile"));
            profiles.DropDownItems.Add(Loc.T("(none)"));
            profiles.DropDownOpening += (s, e) => FillProfiles(profiles);
            menu.Items.Add(profiles);
            var fn = Tr(new WinForms.ToolStripMenuItem("Function keys"));
            fn.DropDownItems.Add(FnItem("Leave as it is (Fn+Esc switches it)", FnKeyService.Unchanged));
            fn.DropDownItems.Add(FnItem("Plain F keys (for games)", FnKeyService.PlainFKeys));
            fn.DropDownItems.Add(FnItem("Laptop functions without Fn", FnKeyService.SystemKeys));
            fn.DropDownOpening += (s, e) => CheckFnItems(fn);
            menu.Items.Add(fn);
            var energy = Tr(new WinForms.ToolStripMenuItem("Energy saver (managed by RogControl)"));
            energy.Click += (s, e) => UI(ToggleEnergySaver);
            menu.Items.Add(energy);
            var dry = Tr(new WinForms.ToolStripMenuItem("Dry run (log only, nothing written)"));
            dry.Click += (s, e) => UI(ToggleDryRun);
            menu.Items.Add(dry);
            // The checks follow the settings, which the window and profiles can change at any time.
            menu.Opening += (s, e) =>
            {
                var st = _win.Engine.Settings;
                energy.Checked = st.UseEnergySaver;
                dry.Checked = st.DryRun;
                CheckFnItems(fn);
            };
            Tr(menu.Items.Add("Re-apply settings", null, (s, e) => UI(() => _win.ReapplyNow())));
            Tr(menu.Items.Add("Reset CPU boost to Enabled", null, (s, e) => System.Threading.Tasks.Task.Run(() => BoostGuard.ResetToEnabled(_win.Engine.Settings.DryRun))));
            Tr(menu.Items.Add("Run diagnostics (report goes to the Log section)", null, (s, e) => System.Threading.Tasks.Task.Run(() => Log.Info(DiagnosticsService.BuildReport(_win.Engine)))));
            Tr(menu.Items.Add("Exit", null, (s, e) => UI(() => _win.ExitApp())));
            Loc.Changed += Translate;
            _ownIcon = AppIcon();
            _icon = new WinForms.NotifyIcon { Icon = _ownIcon ?? SystemIcons.Application, Text = "RogControl", Visible = true, ContextMenuStrip = menu };
            _icon.DoubleClick += (s, e) => UI(() => _win.ShowFromTray());
            // F5 of the software Fn keys (FnKeyHook, used when the firmware has no Fn lock) cycles the mode like the tray items.
            // BeginInvoke: the key worker thread must not wait for a busy UI thread.
            FnKeyHook.CycleMode = () =>
            {
                var app = System.Windows.Application.Current;
                if (app != null) app.Dispatcher.BeginInvoke(new Action(CycleMode));
            };
            FnKeyHook.DryRunOn = () => _win.Engine.Settings.DryRun;
        }

        void CycleMode()
        {
            var e = _win.Engine;
            UserMode next = e.Mode == UserMode.Auto ? UserMode.ForceSaver : e.Mode == UserMode.ForceSaver ? UserMode.ForceBalanced
                : e.Mode == UserMode.ForceBalanced ? UserMode.ForcePerformance : UserMode.Auto;
            _win.SetMode(next);
            string name = next == UserMode.ForceSaver ? "Silent" : next == UserMode.ForceBalanced ? "Balanced" : next == UserMode.ForcePerformance ? "Turbo" : "Auto";
            Notify("RogControl", Loc.T("Mode: " + name) + (e.Settings.DryRun ? Loc.T(" (dry run: only logged)") : ""), true);
        }

        WinForms.ToolStripMenuItem FnItem(string text, string mode)
        {
            var item = Tr(new WinForms.ToolStripMenuItem(text) { Tag = mode });
            item.Click += (s, e) => UI(() => SetFnKeys(mode));
            return item;
        }

        void CheckFnItems(WinForms.ToolStripMenuItem parent)
        {
            string cur = FnKeyService.Normalize(_win.Engine.Settings.FnKeysMode);
            foreach (WinForms.ToolStripItem i in parent.DropDownItems)
            {
                var m = i as WinForms.ToolStripMenuItem;
                if (m != null) m.Checked = (m.Tag as string) == cur;
            }
        }

        // Same as the Function keys card's Apply: save, then send (or remove the software remapping) on a pool thread.
        // Only the Function keys card reloads (FnKeyService.Changed): nothing else shows this setting, and the general
        // SettingsEvents.Replaced would also make other cards send their values again.
        void SetFnKeys(string mode)
        {
            var e = _win.Engine;
            var st = e.Settings;
            mode = FnKeyService.Normalize(mode);
            st.FnKeysMode = mode;
            e.SettingsChanged();
            bool dry = st.DryRun;
            int kb = st.KeyboardBrightness;
            var acpi = e.Acpi;
            System.Threading.Tasks.Task.Run(() =>
            {
                string r;
                if (mode == FnKeyService.Unchanged) { FnKeyService.StopSoftware(); r = "Saved: left as it is. " + FnKeyService.Status; }
                else r = FnKeyService.Apply(mode, dry, acpi, kb);
                Log.Info("Function keys (tray): " + r);
            });
            FnKeyService.NotifyModeChanged();
        }

        // Same as the Energy saver card's Apply (PowerView.Commit), for the one switch the tray shows.
        void ToggleEnergySaver()
        {
            var e = _win.Engine;
            e.Settings.UseEnergySaver = !e.Settings.UseEnergySaver;
            e.SettingsChanged();
            e.ReapplyPower();
            Log.Info("Power: Energy saver " + (e.Settings.UseEnergySaver ? "on" : "off") + " (tray); settings saved and applied" + (e.Settings.DryRun ? " (dry run: only logged)" : ""));
            Reload();
        }

        // Same as the DRY RUN checkbox in the title bar (its Click handler runs). Turning dry run off asks first, because
        // RogControl then writes to the laptop; the Engine re-applies everything on its next tick.
        void ToggleDryRun()
        {
            bool on = !_win.Engine.Settings.DryRun;
            if (!on && System.Windows.MessageBox.Show(Loc.T("Turn dry run off?") + Environment.NewLine + Environment.NewLine
                    + Loc.T("RogControl will then write to the laptop: power settings, fans, charge limit, display, keyboard and the other settings you chose."),
                    Loc.T("RogControl - dry run"), System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning, System.Windows.MessageBoxResult.No)
                != System.Windows.MessageBoxResult.Yes) return;
            _win.chkDry.IsChecked = on;
            _win.chkDry.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Log.Info("Dry run turned " + (on ? "ON" : "OFF") + " from the tray");
        }

        // Cards copy settings into their controls; after a change from the tray they load them again, so a later Apply in the
        // window does not save a stale value back. SettingsEvents.Replaced, not MainWindow.ReloadAllSettings (which also
        // sends the keyboard lighting and runs an Engine tick). Some listeners send their own current values again
        // (display colour at once, power limits at their next check when switched on), never anything new.
        static void Reload()
        {
            var app = System.Windows.Application.Current;
            if (app != null) app.Dispatcher.BeginInvoke(new Action(SettingsEvents.RaiseReplaced));
        }

        // The logo in the small tray size, from the icon built into the app; null if that fails (the caller then uses
        // Windows' default icon, which is shared and must not be disposed).
        static Icon AppIcon()
        {
            try
            {
                var info = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/RogControl.ico"));
                if (info != null) using (var s = info.Stream) return new Icon(s, WinForms.SystemInformation.SmallIconSize);
            }
            catch (Exception ex) { Log.Debug("Tray icon not loaded: " + ex.Message); }
            return null;
        }

        // Remembers the item's English text and shows it in the current language.
        T Tr<T>(T item) where T : WinForms.ToolStripItem
        {
            _texts.Add(new KeyValuePair<WinForms.ToolStripItem, string>(item, item.Text));
            item.Text = Loc.T(item.Text);
            return item;
        }

        void Translate()
        {
            foreach (var t in _texts) t.Key.Text = Loc.T(t.Value);
        }

        static void UI(Action a) { System.Windows.Application.Current.Dispatcher.Invoke(a); }

        // Lists the saved profiles each time the menu opens; the active one is ticked.
        void FillProfiles(WinForms.ToolStripMenuItem parent)
        {
            parent.DropDownItems.Clear();
            var names = RogControl.ProfileStore.Names();
            if (names.Count == 0) { parent.DropDownItems.Add(new WinForms.ToolStripMenuItem(Loc.T("No profiles saved (General section)")) { Enabled = false }); return; }
            string active = _win.Engine.Settings.ActiveProfile ?? "";
            var areas = RogControl.ProfileStore.ChangedAreas(_win.Engine.Settings);
            bool changed = areas != null && areas.Count > 0;
            foreach (var n in names)
            {
                string name = n;
                bool isActive = string.Equals(name, active, StringComparison.CurrentCultureIgnoreCase);
                var item = new WinForms.ToolStripMenuItem(name + (isActive && changed ? Loc.T(" (changed, not saved)") : "")) { Checked = isActive };
                item.Click += (s, e) => UI(() => Log.Info(RogControl.ProfileStore.Load(name, _win)));
                parent.DropDownItems.Add(item);
            }
        }

        public void Dispose()
        {
            if (_current == this) _current = null;
            Loc.Changed -= Translate;
            // At exit: the software Fn keys (if running) end with the tray; F1-F11 are plain keys again.
            FnKeyHook.CycleMode = null;
            FnKeyHook.DryRunOn = null;
            try { FnKeyHook.Stop(); } catch (Exception ex) { Log.Debug("Function keys: stopping the hook at exit failed: " + ex.Message); }
            _icon.Visible = false;
            _icon.Dispose();
            if (_ownIcon != null) _ownIcon.Dispose();
        }
    }
}
