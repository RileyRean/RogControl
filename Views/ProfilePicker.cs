using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RogControl.Services;

namespace RogControl
{
    // The profile choice. One control with one look and one behaviour, used in the header (compact) and in Settings, Profiles
    // (ProfileCard, Views/ProfilesView.cs): 'Profile', the list (the active profile is selected), a status that
    // says 'changed since saved' with a 'Save changes' button while the settings differ from the active profile.
    // A profile is loaded (after the usual confirmation) only when the list is closed with a different profile chosen, or
    // with Enter. Arrow keys on the closed list only move the selection; leaving the list without loading shows the active
    // profile again, so the list never shows a profile that is not loaded.
    public class ProfilePicker : DockPanel
    {
        readonly MainWindow _w;
        readonly ComboBox _list = new ComboBox { MinWidth = 200, Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock _status = new TextBlock { Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly Button _saveChanges = new Button { Content = "Save changes", Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        string _note = "", _said = "";
        List<string> _areas;
        bool _filling, _asking;

        // compact: for the header, without the status text (it is the tooltip of the button then).
        public ProfilePicker(MainWindow w, bool compact = false)
        {
            _w = w;
            LastChildFill = true;
            var label = new TextBlock { Text = "Profile", FontWeight = FontWeights.SemiBold, Foreground = Ui.Text, VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(_list, "Profile");
            DockPanel.SetDock(label, Dock.Left);
            DockPanel.SetDock(_list, Dock.Left);
            DockPanel.SetDock(_saveChanges, Dock.Right);
            Children.Add(label);
            Children.Add(_list);
            Children.Add(_saveChanges);
            Children.Add(_status);
            if (compact) { _status.Visibility = Visibility.Collapsed; _list.MinWidth = 150; }

            // After the popup has closed, so the confirmation dialog does not open over a closing list.
            _list.DropDownClosed += (s, a) => Dispatcher.BeginInvoke(new Action(LoadChosen));
            _list.PreviewKeyDown += (s, a) =>
            {
                // With the list open, Enter closes it and DropDownClosed loads.
                if (a.Key == Key.Enter && !_list.IsDropDownOpen) { a.Handled = true; LoadChosen(); }
                else if (a.Key == Key.Escape && !_list.IsDropDownOpen) Fill();
            };
            _list.IsKeyboardFocusWithinChanged += (s, a) =>
            {
                if ((bool)a.NewValue || _list.IsDropDownOpen || _asking) return;
                Dispatcher.BeginInvoke(new Action(() => { if (!_list.IsKeyboardFocusWithin && !_list.IsDropDownOpen && !_asking && Chosen() != null) Fill(); }));
            };
            _saveChanges.Click += (s, a) => { var r = ProfileStore.SaveActive(_w.Engine, _areas); if (r != null) { Say(r); Check(); } };
            ProfileStore.Changed += () => Dispatcher.BeginInvoke(new Action(() => { Fill(); Check(); }));
            // Reset to defaults clears ActiveProfile without ProfileStore.Changed.
            SettingsEvents.Replaced += () => { Fill(); Check(); };
            Fill();
            Check();
            ProfileWatch.Start(this, Check);
        }

        // Shows a result (load, save) in the status line until the next change check replaces it.
        public void Say(string text)
        {
            _said = text ?? "";
            _note = _said;
            _status.Text = _note;
            _status.Foreground = Ui.Muted;
            _status.ToolTip = text;
        }

        // The selected profile when it is not the active one, else null.
        string Chosen()
        {
            string n = _list.SelectedItem as string;
            if (n == null || string.Equals(n, _w.Engine.Settings.ActiveProfile, StringComparison.CurrentCultureIgnoreCase)) return null;
            return n;
        }

        void LoadChosen()
        {
            if (_filling || _asking) return;
            string n = Chosen();
            if (n == null) return;
            _asking = true;
            bool yes;
            try { yes = ProfileStore.AskLoad(n); }
            finally { _asking = false; }
            if (!yes) { Fill(); return; }
            Say(ProfileStore.Load(n, _w));
        }

        // Shows "changed since saved" (and the Save changes button) while the settings differ from the active profile.
        public void Check()
        {
            var s = _w.Engine.Settings;
            _areas = ProfileStore.ChangedAreas(s);
            bool changed = _areas != null && _areas.Count > 0;
            _saveChanges.Visibility = changed ? Visibility.Visible : Visibility.Collapsed;
            if (changed)
            {
                _status.Text = "Changed since saved: " + string.Join(", ", _areas);
                _status.Foreground = Ui.Warn;
                _status.ToolTip = ProfileStore.ChangedText(s, _areas);
                _saveChanges.ToolTip = _status.ToolTip;
            }
            else if (_status.Foreground == Ui.Warn)
            {
                _status.Text = _note;
                _status.Foreground = Ui.Muted;
                _status.ToolTip = null;
            }
        }

        // The list again, with the active profile selected.
        void Fill()
        {
            _filling = true;
            try
            {
                string active = _w.Engine.Settings.ActiveProfile ?? "";
                _list.Items.Clear();
                foreach (var n in ProfileStore.Names()) _list.Items.Add(n);
                var hit = _list.Items.Cast<string>().FirstOrDefault(n => string.Equals(n, active, StringComparison.CurrentCultureIgnoreCase));
                _list.SelectedItem = hit;
                _list.IsEnabled = _list.Items.Count > 0;
                _note = _list.Items.Count == 0 ? "No profiles saved yet (Settings, Profiles)." : hit == null ? "Current settings are not a saved profile." : _said;
                _status.Text = _note;
                _status.Foreground = Ui.Muted;
                _status.ToolTip = _note.Length > 0 ? _note : null;
            }
            finally { _filling = false; }
        }
    }
}
