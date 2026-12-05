using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using RogControl.Models;
using RogControl.Services;

namespace RogControl
{
    // One saved profile: all app settings, the power limits and the display colour values.
    public class ProfileData
    {
        public string Name { get; set; } = "";
        public DateTime SavedAt { get; set; }
        public AppSettings Settings { get; set; }
        public PlFile PowerLimits { get; set; }
        public ColorValues DisplayColor { get; set; }
    }

    // Profiles are files in %APPDATA%\RogControl\profiles. Loading one copies its values over the current settings,
    // except the values below, which belong to this PC or are safety switches and never come from a profile.
    public static class ProfileStore
    {
        public static event Action Changed;

        static readonly HashSet<string> Kept = new HashSet<string>(StringComparer.Ordinal)
        {
            "SettingsVersion", "DryRun", "UvAck", "UvExtendedRange", "ChargeBypassTest", "StartWithWindows",
            "UpdateMode", "UpdateEvery", "UpdateUnit", "UpdateAutoInstall", "UpdateRepo", "UpdateToken", "UpdateLastCheck",
            "LastCalibration", "ActiveProfile", "PrereqAutoUpdate"
        };

        static string Dir { get { return System.IO.Path.Combine(Log.Dir, "profiles"); } }

        static string FileName(string name)
        {
            var bad = System.IO.Path.GetInvalidFileNameChars();
            string f = new string(name.Trim().Select(c => bad.Contains(c) ? '_' : c).ToArray());
            return System.IO.Path.Combine(Dir, f + ".json");
        }

        public static string Clean(string name)
        {
            name = (name ?? "").Trim();
            return name.Length > 40 ? name.Substring(0, 40).Trim() : name;
        }

        public static List<string> Names()
        {
            var list = new List<string>();
            try
            {
                if (!Directory.Exists(Dir)) return list;
                foreach (var f in Directory.GetFiles(Dir, "*.json"))
                {
                    string n = System.IO.Path.GetFileNameWithoutExtension(f);
                    try
                    {
                        var d = JsonSerializer.Deserialize<ProfileData>(File.ReadAllText(f));
                        if (d != null && !string.IsNullOrWhiteSpace(d.Name)) n = d.Name;
                    }
                    catch { }
                    list.Add(n);
                }
            }
            catch (Exception ex) { Log.Warn("Profiles could not be listed: " + ex.Message); }
            return list.OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public static bool Exists(string name) { return File.Exists(FileName(name)); }

        static void RaiseChanged()
        {
            var h = Changed;
            if (h != null) h();
        }

        public static string Save(string name, Engine e)
        {
            name = Clean(name);
            if (name.Length == 0) return "Type a name for the profile first.";
            try
            {
                // A copy, so the update token is never written into a profile file.
                var copy = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(e.Settings));
                copy.UpdateToken = "";
                var d = new ProfileData
                {
                    Name = name,
                    SavedAt = DateTime.Now,
                    Settings = copy,
                    PowerLimits = JsonSerializer.Deserialize<PlFile>(JsonSerializer.Serialize(PowerLimitStore.Data)),
                    DisplayColor = JsonSerializer.Deserialize<ColorValues>(JsonSerializer.Serialize(DisplayColorService.Values))
                };
                ConfigService.WriteAtomic(FileName(name), JsonSerializer.Serialize(d, new JsonSerializerOptions { WriteIndented = true }));
                e.Settings.ActiveProfile = name;
                ConfigService.Save(e.Settings);
                Log.Info("Profile '" + name + "' saved");
                RaiseChanged();
                return "Profile '" + name + "' saved " + DateTime.Now.ToString("HH:mm:ss") + ".";
            }
            catch (Exception ex)
            {
                Log.Warn("Profile '" + name + "' could not be saved: " + ex.Message);
                return "Could not save: " + ex.Message;
            }
        }

        // Must run on the UI thread.
        public static string Load(string name, MainWindow w)
        {
            name = Clean(name);
            ProfileData d;
            try { d = JsonSerializer.Deserialize<ProfileData>(File.ReadAllText(FileName(name))); }
            catch (Exception ex) { return "Could not read profile '" + name + "': " + ex.Message; }
            if (d == null || d.Settings == null) return "Profile '" + name + "' is empty or damaged.";

            var e = w.Engine;
            var s = e.Settings;
            foreach (var p in typeof(AppSettings).GetProperties())
            {
                if (!p.CanWrite || !p.CanRead || Kept.Contains(p.Name)) continue;
                p.SetValue(s, p.GetValue(d.Settings));
            }
            s.ActiveProfile = name;
            s.Normalize();

            if (d.PowerLimits != null)
            {
                // Updated in place: the Power limits tab holds on to these entries.
                var cur = PowerLimitStore.Data;
                cur.Enabled = d.PowerLimits.Enabled;
                cur.ShowSmu = d.PowerLimits.ShowSmu;
                var src = d.PowerLimits.Entries ?? new Dictionary<string, PlEntry>();
                foreach (var kv in cur.Entries)
                    if (!src.ContainsKey(kv.Key)) kv.Value.Use = false;
                foreach (var kv in src)
                {
                    if (kv.Value == null) continue;
                    PlEntry pe;
                    if (cur.Entries.TryGetValue(kv.Key, out pe)) { pe.Use = kv.Value.Use; pe.Value = kv.Value.Value; }
                    else cur.Entries[kv.Key] = new PlEntry { Use = kv.Value.Use, Value = kv.Value.Value };
                }
                PowerLimitStore.Save();
            }
            if (d.DisplayColor != null)
            {
                // Also in place: the colour sliders keep references to these arrays.
                d.DisplayColor.Fix();
                var v = DisplayColorService.Values;
                v.Fix();
                v.Enabled = d.DisplayColor.Enabled;
                Array.Copy(d.DisplayColor.Brightness, v.Brightness, 4);
                Array.Copy(d.DisplayColor.Contrast, v.Contrast, 4);
                Array.Copy(d.DisplayColor.Gamma, v.Gamma, 4);
                DisplayColorService.Save();
            }

            e.SettingsChanged();
            e.ReapplyAll();
            e.ProfileUndervoltChanged();
            w.ReloadAllSettings("after loading a profile");
            Log.Info("Profile '" + name + "' loaded");
            RaiseChanged();
            string note = s.UvApplyOnStart && !s.UvAck ? " Its undervolt is not applied until you tick the risk box in the Advanced tab." : "";
            return "Profile '" + name + "' loaded " + DateTime.Now.ToString("HH:mm:ss") + "." + (s.DryRun ? " Dry run is on, so nothing is written to the laptop." : "") + note;
        }

        public static string Delete(string name, Engine e)
        {
            name = Clean(name);
            try
            {
                File.Delete(FileName(name));
                if (string.Equals(e.Settings.ActiveProfile, name, StringComparison.CurrentCultureIgnoreCase))
                {
                    e.Settings.ActiveProfile = "";
                    ConfigService.Save(e.Settings);
                }
                Log.Info("Profile '" + name + "' deleted");
                RaiseChanged();
                return "Profile '" + name + "' deleted.";
            }
            catch (Exception ex) { return "Could not delete: " + ex.Message; }
        }

        public static bool AskLoad(string name)
        {
            return MessageBox.Show("Load the profile '" + name + "'?" + Environment.NewLine + Environment.NewLine
                + "All current settings are replaced by the profile (dry run, the undervolt risk box, start with Windows and the update settings stay as they are). Save the current settings as a profile first if you want to keep them.",
                "Load profile", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
        }
    }

    // Card at the top of the General tab: choose, load, save and delete profiles.
    public class ProfileCard : Border
    {
        readonly MainWindow _w;
        readonly ComboBox _list = new ComboBox { MinWidth = 220, Margin = new Thickness(0, 0, 8, 0) };
        readonly TextBox _name = new TextBox { Width = 220, Margin = new Thickness(0, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center };
        readonly TextBlock _status = new TextBlock { Foreground = UiExtras.Br("#A8A8A8"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };

        public ProfileCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            Margin = new Thickness(0, 0, 0, 8);
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = "Profiles", FontSize = 15, FontWeight = FontWeights.SemiBold });
            stack.Children.Add(GeneralExtras.Note("A profile stores all RogControl settings: power and games, fans, battery, display, keyboard, undervolt, power limits and display colour. Loading one replaces the current settings and applies them. Dry run, the undervolt risk box, start with Windows and the update settings are never changed by a profile. Profiles can also be switched on the Dashboard and in the tray menu."));

            var loadRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            var load = new Button { Content = "Load" };
            var del = new Button { Content = "Delete", Margin = new Thickness(6, 0, 0, 0) };
            loadRow.Children.Add(_list);
            loadRow.Children.Add(load);
            loadRow.Children.Add(del);
            stack.Children.Add(loadRow);

            var saveRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            var save = new Button { Content = "Save current settings as profile" };
            saveRow.Children.Add(_name);
            saveRow.Children.Add(save);
            stack.Children.Add(saveRow);
            stack.Children.Add(_status);
            Child = stack;

            load.Click += (s, a) =>
            {
                string n = _list.SelectedItem as string;
                if (n == null) { _status.Text = "Choose a profile first."; return; }
                if (!ProfileStore.AskLoad(n)) return;
                _status.Text = ProfileStore.Load(n, _w);
            };
            del.Click += (s, a) =>
            {
                string n = _list.SelectedItem as string;
                if (n == null) { _status.Text = "Choose a profile first."; return; }
                if (MessageBox.Show("Delete the profile '" + n + "'? The current settings are not changed.", "Delete profile", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                _status.Text = ProfileStore.Delete(n, _w.Engine);
            };
            save.Click += (s, a) =>
            {
                string n = ProfileStore.Clean(_name.Text);
                if (n.Length > 0 && ProfileStore.Exists(n)
                    && MessageBox.Show("A profile named '" + n + "' exists. Replace it with the current settings?", "Save profile", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                _status.Text = ProfileStore.Save(n, _w.Engine);
            };
            _list.SelectionChanged += (s, a) => { var n = _list.SelectedItem as string; if (n != null) _name.Text = n; };
            ProfileStore.Changed += () => Dispatcher.BeginInvoke(new Action(Fill));
            Fill();
        }

        void Fill()
        {
            string active = _w.Engine.Settings.ActiveProfile ?? "";
            _list.Items.Clear();
            foreach (var n in ProfileStore.Names()) _list.Items.Add(n);
            var hit = _list.Items.Cast<string>().FirstOrDefault(n => string.Equals(n, active, StringComparison.CurrentCultureIgnoreCase));
            if (hit != null) _list.SelectedItem = hit;
            else if (_list.Items.Count > 0) _list.SelectedIndex = 0;
            if (_list.Items.Count == 0) _status.Text = "No profiles yet. Set everything up, type a name (for example 'Gaming' or 'Travel') and save.";
        }
    }

    // Compact selector at the top of the Dashboard.
    public class ProfileBar : Border
    {
        readonly MainWindow _w;
        readonly ComboBox _list = new ComboBox { MinWidth = 200, Margin = new Thickness(8, 0, 8, 0) };
        readonly TextBlock _status = new TextBlock { Foreground = UiExtras.Br("#A8A8A8"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        bool _filling;

        public ProfileBar(MainWindow w)
        {
            _w = w;
            UiExtras.CardStyle(this, new Thickness(0, 0, 8, 10));
            Padding = new Thickness(12, 6, 12, 6);
            var row = new DockPanel();
            var label = new TextBlock { Text = "Profile", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(label, Dock.Left);
            DockPanel.SetDock(_list, Dock.Left);
            row.Children.Add(label);
            row.Children.Add(_list);
            row.Children.Add(_status);
            Child = row;

            _list.SelectionChanged += (s, a) =>
            {
                if (_filling) return;
                string n = _list.SelectedItem as string;
                if (n == null || string.Equals(n, _w.Engine.Settings.ActiveProfile, StringComparison.CurrentCultureIgnoreCase)) return;
                if (!ProfileStore.AskLoad(n)) { Fill(); return; }
                _status.Text = ProfileStore.Load(n, _w);
            };
            ProfileStore.Changed += () => Dispatcher.BeginInvoke(new Action(Fill));
            Fill();
        }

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
                _status.Text = _list.Items.Count == 0 ? "No profiles saved yet (General tab)." : hit == null ? "Current settings are not a saved profile." : "";
            }
            finally { _filling = false; }
        }
    }
}
