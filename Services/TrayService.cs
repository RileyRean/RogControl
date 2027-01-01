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
            menu.Items.Add(new WinForms.ToolStripSeparator());
            var modes = new List<WinForms.ToolStripMenuItem>();
            foreach (var m in new[] { Tuple.Create("Mode: Auto", UserMode.Auto), Tuple.Create("Mode: Silent", UserMode.ForceSaver),
                Tuple.Create("Mode: Balanced", UserMode.ForceBalanced), Tuple.Create("Mode: Turbo", UserMode.ForcePerformance) })
            {
                var mode = m.Item2;
                var item = Tr(new WinForms.ToolStripMenuItem(m.Item1) { Tag = mode });
                item.Click += (s, e) => UI(() => _win.SetMode(mode));
                modes.Add(item);
                menu.Items.Add(item);
            }
            menu.Items.Add(new WinForms.ToolStripSeparator());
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
            var awake = Tr(new WinForms.ToolStripMenuItem("Keep awake (the screen may switch off)"));
            awake.Click += (s, e) => UI(() => KeepAwake.Set(!KeepAwake.On, KeepAwake.Screen));
            menu.Items.Add(awake);
            var dry = Tr(new WinForms.ToolStripMenuItem("Dry run (log only, nothing written)"));
            dry.Click += (s, e) => UI(ToggleDryRun);
            menu.Items.Add(dry);
            // The checks follow the settings, which the window and profiles can change at any time.
            menu.Opening += (s, e) =>
            {
                var st = _win.Engine.Settings;
                energy.Checked = st.UseEnergySaver;
                awake.Checked = KeepAwake.On;
                dry.Checked = st.DryRun;
                foreach (var i in modes) i.Checked = (UserMode)i.Tag == _win.Engine.Mode;
                CheckFnItems(fn);
                // Not for parts this PC does not have (SystemCheck).
                fn.Visible = SystemCheck.Now.Asus != Support.No;
                energy.Visible = !EnergySaverRules.CannotWork(PowerNative.EnergySaverWorksOnAc, SystemCheck.Now.Battery, PcInfo.Desktop);
            };
            menu.Items.Add(new WinForms.ToolStripSeparator());
            var tools = Tr(new WinForms.ToolStripMenuItem("Tools"));
            Tr(tools.DropDownItems.Add("Re-apply settings", null, (s, e) => UI(() => _win.ReapplyNow())));
            Tr(tools.DropDownItems.Add("Reset CPU boost to Enabled", null, (s, e) => System.Threading.Tasks.Task.Run(() => BoostGuard.ResetToEnabled(_win.Engine.Settings.DryRun))));
            Tr(tools.DropDownItems.Add("Run diagnostics (report goes to the log)", null, (s, e) => System.Threading.Tasks.Task.Run(() => Log.Info(DiagnosticsService.BuildReport(_win.Engine)))));
            menu.Items.Add(tools);
            menu.Items.Add(new WinForms.ToolStripSeparator());
            Tr(menu.Items.Add("Exit", null, (s, e) => UI(() => _win.ExitApp())));
            Loc.Changed += Translate;
            _ownIcon = AppIcon();
            _icon = new WinForms.NotifyIcon { Icon = _ownIcon ?? SystemIcons.Application, Text = "RogControl", Visible = true, ContextMenuStrip = menu };
            // Left click: the small panel; right click: the menu; double click: the window.
            _icon.MouseClick += (s, e) => { if (e.Button == WinForms.MouseButtons.Left) UI(() => TrayPanel.Toggle(_win, this)); };
            _icon.DoubleClick += (s, e) => UI(() => _win.ShowFromTray());
            // F5 of the software Fn keys (FnKeyHook, used when the firmware has no Fn lock) cycles the mode like the tray items.
            // BeginInvoke: the key worker thread must not wait for a busy UI thread.
            FnKeyHook.CycleMode = () =>
            {
                var app = System.Windows.Application.Current;
                if (app != null) app.Dispatcher.BeginInvoke(new Action(CycleMode));
            };
            FnKeyHook.DryRunOn = () => _win.Engine.Settings.DryRun;
            RogKey.ToggleWindow = () =>
            {
                var app = System.Windows.Application.Current;
                if (app != null) app.Dispatcher.BeginInvoke(new Action(() => { if (_win.IsVisible && _win.IsActive) _win.Hide(); else _win.ShowFromTray(); }));
            };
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

        // Same as a choice in the Function keys card: save, then send (or remove the software remapping) on a pool thread.
        // Only the Function keys card reloads (FnKeyService.Changed): nothing else shows this setting, and the general
        // SettingsEvents.Replaced would also make other cards send their values again.
        internal void SetFnKeys(string mode)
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

        // The Energy saver switch of Automation, applied at once.
        internal void ToggleEnergySaver()
        {
            var e = _win.Engine;
            e.Settings.UseEnergySaver = !e.Settings.UseEnergySaver;
            e.SettingsChanged();
            e.ReapplyPower();
            Log.Info("Power: Energy saver " + (e.Settings.UseEnergySaver ? "on" : "off") + " (tray); settings saved and applied" + (e.Settings.DryRun ? " (dry run: only logged)" : ""));
            Reload();
        }

        // The switch in the window's left menu (MainWindow.ToggleDryRun): turning dry run off asks first.
        void ToggleDryRun()
        {
            Log.Info("Dry run is " + (_win.ToggleDryRun() ? "ON" : "OFF") + " (tray)");
        }

        // A profile replaces all settings, so the tray asks first like the window does.
        internal void AskLoadProfile(string name)
        {
            if (RogControl.ProfileStore.AskLoad(name)) Log.Info(RogControl.ProfileStore.Load(name, _win));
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
            if (names.Count == 0) { parent.DropDownItems.Add(new WinForms.ToolStripMenuItem(Loc.T("No profiles saved (Settings, Profiles)")) { Enabled = false }); return; }
            string active = _win.Engine.Settings.ActiveProfile ?? "";
            var areas = RogControl.ProfileStore.ChangedAreas(_win.Engine.Settings);
            bool changed = areas != null && areas.Count > 0;
            foreach (var n in names)
            {
                string name = n;
                bool isActive = string.Equals(name, active, StringComparison.CurrentCultureIgnoreCase);
                var item = new WinForms.ToolStripMenuItem(name + (isActive && changed ? Loc.T(" (changed, not saved)") : "")) { Checked = isActive };
                item.Click += (s, e) => UI(() => AskLoadProfile(name));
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
            RogKey.ToggleWindow = null;
            try { FnKeyHook.Stop(); } catch (Exception ex) { Log.Debug("Function keys: stopping the hook at exit failed: " + ex.Message); }
            _icon.Visible = false;
            _icon.Dispose();
            if (_ownIcon != null) _ownIcon.Dispose();
        }
    }
}
