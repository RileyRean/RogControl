using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using RogControl.Services;

namespace RogControl
{
    // Keyboard lighting section, first card: F1-F12 as plain F keys (for games) or as the laptop's functions (FnKeyService).
    public class FnKeysCard : Border
    {
        readonly MainWindow _w;
        readonly RadioButton _keep = new RadioButton { Content = "Leave as it is (Fn+Esc on the keyboard switches it)", Margin = new Thickness(0, 3, 0, 3) };
        readonly RadioButton _plain = new RadioButton { Content = "F1-F12 are plain F keys (for games); hold Fn for volume, brightness and the other functions", Margin = new Thickness(0, 3, 0, 3) };
        readonly RadioButton _system = new RadioButton { Content = "F1-F12 are the laptop functions; hold Fn for the F keys", Margin = new Thickness(0, 3, 0, 3) };
        readonly TextBlock _status = Ui.Status();
        string _applied;
        // While Apply runs, and shortly after it wrote its own text, a status change it caused itself does not overwrite it.
        bool _sending;
        DateTime _ownTextUntil;

        public static void Install(MainWindow w)
        {
            try
            {
                var tabs = App.FindTabs(w);
                if (tabs == null) return;
                foreach (object o in tabs.Items)
                {
                    var ti = o as TabItem;
                    if (ti == null || !(ti.Header is string) || (string)ti.Header != "Keyboard lighting") continue;
                    var dock = ti.Content as DockPanel;
                    var sv = dock == null ? null : dock.Children.OfType<ScrollViewer>().FirstOrDefault();
                    var panel = sv != null ? sv.Content as StackPanel : null;
                    if (panel == null) { Log.Warn("Function keys card not installed: the Keyboard lighting section has an unexpected layout"); return; }
                    panel.Children.Insert(0, new FnKeysCard(w));
                    return;
                }
            }
            catch (Exception ex) { Log.Error("Installing the function keys card failed: " + ex); }
        }

        public FnKeysCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            var apply = new Button { Content = "Apply", ToolTip = "Saves the choice and sends it to the keyboard now" };
            apply.Click += async (s, a) => await Apply();
            Child = Ui.Stack(
                Ui.Title("Function keys (F1-F12)", apply),
                Ui.Note("Choose what the top row does without Fn. RogControl sets it again at start, after sleep and after a profile is loaded, because Fn+Esc can switch it. If the firmware has no Fn lock, RogControl remaps F1-F11 itself for the laptop functions (not in dry run); the status line says which way is used."),
                _keep, _plain, _system,
                _status);
            SettingsEvents.Replaced += Reload;
            // A new status (start, wake, profile load) or a choice made in the tray menu.
            FnKeyService.Changed += mode => Dispatcher.BeginInvoke(new Action(() => { if (mode) Reload(); else if (!_sending && DateTime.UtcNow > _ownTextUntil) ShowStatus(); }));
            Shell.WhenShown(this, ShowStatus);
            Load();
            _applied = FnKeyService.Normalize(_w.Engine.Settings.FnKeysMode);
        }

        string Chosen()
        {
            return _plain.IsChecked == true ? FnKeyService.PlainFKeys : _system.IsChecked == true ? FnKeyService.SystemKeys : FnKeyService.Unchanged;
        }

        void Load()
        {
            string m = FnKeyService.Normalize(_w.Engine.Settings.FnKeysMode);
            _keep.IsChecked = m == FnKeyService.Unchanged;
            _plain.IsChecked = m == FnKeyService.PlainFKeys;
            _system.IsChecked = m == FnKeyService.SystemKeys;
            ShowStatus();
        }

        // After a profile load or Reset to defaults. Engine.ReapplyAll (called by the profile load) sends the new choice.
        void Reload()
        {
            Load();
            _applied = FnKeyService.Normalize(_w.Engine.Settings.FnKeysMode);
        }

        void ShowStatus() { _status.Text = FnKeyService.Status; }

        async Task Apply()
        {
            var st = _w.Engine.Settings;
            string mode = Chosen();
            st.FnKeysMode = mode;
            _w.Engine.SettingsChanged();
            if (mode == FnKeyService.Unchanged)
            {
                _sending = true;
                bool remapped;
                try { remapped = await Task.Run(() => FnKeyService.StopSoftware()); }
                finally { _sending = false; }
                _status.Text = remapped
                    ? "Saved. RogControl no longer remaps F1-F11; they are plain F keys again."
                    : _applied == FnKeyService.Unchanged
                    ? "Saved. RogControl does not change the F keys."
                    : "Saved. RogControl no longer sets the F keys; they stay as they are now until Fn+Esc or a restart changes them.";
                _applied = mode;
                _ownTextUntil = DateTime.UtcNow.AddSeconds(2);
                return;
            }
            bool dry = st.DryRun;
            var acpi = _w.Engine.Acpi;
            _status.Text = "Sending...";
            int kb = st.KeyboardBrightness;
            _sending = true;
            string r;
            try { r = await Task.Run(() => FnKeyService.Apply(mode, dry, acpi, kb)); }
            finally { _sending = false; }
            Log.Info("Function keys (Apply): " + r);
            _status.Text = r;
            _applied = mode;
        }
    }
}
