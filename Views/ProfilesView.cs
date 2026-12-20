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

    // Profiles are files in %ProgramData%\RogControl\profiles (Log.Dir). Loading one copies its values over the current settings,
    // except the values below, which belong to this PC or are safety switches and never come from a profile.
    public static class ProfileStore
    {
        public static event Action Changed;

        static readonly HashSet<string> Kept = new HashSet<string>(StringComparer.Ordinal)
        {
            "SettingsVersion", "DryRun", "UvAck", "UvExtendedRange", "ChargeBypassTest", "StartWithWindows",
            "UpdateMode", "UpdateEvery", "UpdateUnit", "UpdateAutoInstall", "UpdateRepo", "UpdateToken", "UpdateLastCheck",
            "LastCalibration", "ActiveProfile", "PrereqAutoUpdate",
            // Programs the elevated app starts and the firmware device the charge limit is written to: never from a profile.
            "YCruncherExe", "CpuTuneLoad", "AsusBatteryLimitDeviceId", "SteamPath", "ExtraGameFolders",
            // Start-up safety for undervolt and power limits: a profile can never switch off the crash guard or the delay.
            "UvCrashGuard", "UvStartDelayMinutes"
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
            string note = s.UvApplyOnStart && !s.UvAck ? " Its undervolt is not applied until you tick the risk box in the CPU and undervolt section." : "";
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

        // ---------- changed since saved ----------
        // Not compared: the values a profile never sets, plus the CPU and undervolt section's test choices and view options, which change
        // while you use the app and would mark every profile as changed.
        static bool NotCompared(string n)
        {
            return Kept.Contains(n) || n == "UpdateToken" || n == "DashThreadsByCore" || n.StartsWith("Stats", StringComparison.Ordinal) || n == "YCruncherExe" || n.StartsWith("CpuScan", StringComparison.Ordinal)
                || n.StartsWith("CpuAllCore", StringComparison.Ordinal) || n.StartsWith("CpuTune", StringComparison.Ordinal);
        }

        // The area a setting belongs to, as the user sees it in the tabs.
        static string Area(string n)
        {
            if (n.StartsWith("Uv", StringComparison.Ordinal)) return "undervolt";
            if (n.StartsWith("Fan", StringComparison.Ordinal) || n.StartsWith("MidFan", StringComparison.Ordinal) || n.EndsWith("FanCurve", StringComparison.Ordinal)) return "fans";
            if (n.StartsWith("Keyboard", StringComparison.Ordinal) || n == "SavedColors") return "keyboard";
            if (n.StartsWith("Charge", StringComparison.Ordinal) || n.StartsWith("Calibration", StringComparison.Ordinal) || n.StartsWith("PluggedMinutes", StringComparison.Ordinal) || n.StartsWith("AsusBattery", StringComparison.Ordinal)) return "battery";
            if (n.StartsWith("GpuWake", StringComparison.Ordinal) || n == "GpuPollSeconds" || n == "EcoInSaver") return "graphics";
            if (n.StartsWith("Hz", StringComparison.Ordinal) || n.StartsWith("Display", StringComparison.Ordinal) || n.StartsWith("Vrr", StringComparison.Ordinal)) return "display";
            if (n.StartsWith("EnergySaver", StringComparison.Ordinal) || n.StartsWith("UseEnergySaver", StringComparison.Ordinal) || n == "SaverVisualEffects") return "energy saver";
            if (n == "SteamPath" || n == "ExtraGameFolders" || n == "ManualProcesses" || n == "IgnoredProcesses" || n.StartsWith("Heavy", StringComparison.Ordinal) || n == "GameDetectionEnabled") return "games and heavy work";
            if (n == "PollSeconds" || n == "VerboseLog" || n == "CloseToTray" || n == "StartMinimized") return "general";
            return "power";
        }

        static readonly object CacheLock = new object();
        static string _cacheFile;
        static DateTime _cacheTime;
        static ProfileData _cache;

        // The saved profile, read again only when its file changed.
        static ProfileData ReadCached(string name)
        {
            string f = FileName(name);
            lock (CacheLock)
            {
                try
                {
                    if (!File.Exists(f)) return null;
                    var t = File.GetLastWriteTimeUtc(f);
                    if (f == _cacheFile && t == _cacheTime) return _cache;
                    var d = JsonSerializer.Deserialize<ProfileData>(File.ReadAllText(f));
                    // As Load leaves them, so a profile is not "changed" right after loading it.
                    if (d != null && d.Settings != null) d.Settings.Normalize();
                    _cacheFile = f; _cacheTime = t; _cache = d;
                    return d;
                }
                catch { return null; }
            }
        }

        static bool Same(object a, object b) { return JsonSerializer.Serialize(a) == JsonSerializer.Serialize(b); }

        // What differs between the current settings and the active profile as saved, as areas ("fans", "power limits").
        // Null when no profile is active or its file cannot be read; empty when nothing changed.
        public static List<string> ChangedAreas(AppSettings s)
        {
            string name = s == null ? "" : s.ActiveProfile ?? "";
            if (name.Length == 0) return null;
            var d = ReadCached(name);
            if (d == null || d.Settings == null) return null;
            var areas = new List<string>();
            Action<string> add = a => { if (!areas.Contains(a)) areas.Add(a); };
            foreach (var p in typeof(AppSettings).GetProperties())
            {
                if (!p.CanWrite || !p.CanRead || NotCompared(p.Name)) continue;
                try { if (!Same(p.GetValue(s), p.GetValue(d.Settings))) add(Area(p.Name)); }
                catch { }
            }
            if (d.PowerLimits != null && !SameLimits(PowerLimitStore.Data, d.PowerLimits)) add("power limits");
            if (d.DisplayColor != null && !SameColour(DisplayColorService.Values, d.DisplayColor)) add("display colour");
            return areas;
        }

        // Compared the way Load applies them: an entry the profile does not list counts as not used.
        static bool SameLimits(PlFile cur, PlFile saved)
        {
            if (cur == null) return true;
            if (cur.Enabled != saved.Enabled || cur.ShowSmu != saved.ShowSmu) return false;
            var src = saved.Entries ?? new Dictionary<string, PlEntry>();
            foreach (var kv in cur.Entries)
            {
                PlEntry pe;
                if (!src.TryGetValue(kv.Key, out pe) || pe == null) { if (kv.Value.Use) return false; continue; }
                if (pe.Use != kv.Value.Use || pe.Value != kv.Value.Value) return false;
            }
            foreach (var kv in src)
                if (kv.Value != null && kv.Value.Use && !cur.Entries.ContainsKey(kv.Key)) return false;
            return true;
        }

        static bool SameColour(ColorValues cur, ColorValues saved)
        {
            if (cur == null) return true;
            var copy = JsonSerializer.Deserialize<ColorValues>(JsonSerializer.Serialize(saved));
            copy.Fix();
            return cur.Enabled == copy.Enabled && Same(cur.Brightness, copy.Brightness) && Same(cur.Contrast, copy.Contrast) && Same(cur.Gamma, copy.Gamma);
        }

        // One line for the UI, or "" when there is nothing to say.
        public static string ChangedText(AppSettings s, List<string> areas)
        {
            if (areas == null || areas.Count == 0) return "";
            return "Changed since '" + s.ActiveProfile + "' was saved: " + string.Join(", ", areas) + ".";
        }

        // Saves the current settings over the active profile after a confirmation. Returns null when cancelled.
        public static string SaveActive(Engine e, List<string> areas)
        {
            string name = e.Settings.ActiveProfile ?? "";
            if (name.Length == 0) return null;
            string what = areas != null && areas.Count > 0 ? " (changed: " + string.Join(", ", areas) + ")" : "";
            if (MessageBox.Show("Save the current settings" + what + " into the profile '" + name + "'? The profile's old values are replaced.",
                "Save profile", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return null;
            return Save(name, e);
        }

        public static bool AskLoad(string name)
        {
            return MessageBox.Show("Load the profile '" + name + "'?" + Environment.NewLine + Environment.NewLine
                + "All current settings are replaced by the profile (dry run, the undervolt risk box, start with Windows and the update settings stay as they are). Save the current settings as a profile first if you want to keep them.",
                "Load profile", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
        }
    }

    // Checks every 2 s, while the control is visible, whether the settings differ from the active profile as saved.
    static class ProfileWatch
    {
        public static void Start(FrameworkElement owner, Action check)
        {
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            timer.Tick += (s, a) => { if (Shell.OnScreen(owner)) check(); };
            Shell.WhenShown(owner, check);
            timer.Start();
        }
    }

    // Card at the top of the General section: choose, load, save and delete profiles.
    public class ProfileCard : Border
    {
        readonly MainWindow _w;
        readonly ComboBox _list = new ComboBox { MinWidth = 220, Margin = new Thickness(0, 2, 8, 2), VerticalAlignment = VerticalAlignment.Center };
        readonly TextBox _name = new TextBox { Width = 220, Margin = new Thickness(0, 2, 8, 2), VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock _status = Ui.Status();
        readonly TextBlock _changed = new TextBlock { Foreground = Ui.Warn, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        readonly Button _saveChanges = new Button { Content = "Save changes into the profile" };
        readonly FrameworkElement _changedRow;
        List<string> _areas;

        public ProfileCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            var load = new Button { Content = "Load" };
            var del = new Button { Content = "Delete" };
            var save = new Button { Content = "Save current settings as profile" };
            Child = Ui.Stack(
                Ui.Title("Profiles"),
                Ui.Note("Loading a profile replaces the current settings and applies them. Profiles can also be switched on the Dashboard and in the tray menu."),
                Ui.Row(null, _list, load, del),
                Ui.Row(null, _name, save),
                _changedRow = Ui.Row(null, _changed, _saveChanges),
                Ui.Advanced(Ui.Note("A profile stores all RogControl settings: power and games, fans, battery, display, keyboard, undervolt, power limits and display colour. Dry run, the undervolt risk box, start with Windows and the update settings are never changed by a profile."), "What a profile includes"),
                _status);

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
            _saveChanges.Click += (s, a) => { var r = ProfileStore.SaveActive(_w.Engine, _areas); if (r != null) { _status.Text = r; Check(); } };
            _list.SelectionChanged += (s, a) => { var n = _list.SelectedItem as string; if (n != null) _name.Text = n; };
            ProfileStore.Changed += () => Dispatcher.BeginInvoke(new Action(() => { Fill(); Check(); }));
            // Reset to defaults clears ActiveProfile without ProfileStore.Changed.
            SettingsEvents.Replaced += () => { Fill(); Check(); };
            Fill();
            Check();
            ProfileWatch.Start(this, Check);
        }

        void Check()
        {
            var s = _w.Engine.Settings;
            _areas = ProfileStore.ChangedAreas(s);
            _changed.Text = ProfileStore.ChangedText(s, _areas) + (_areas != null && _areas.Count > 0 ? " Save to keep them in the profile." : "");
            _changedRow.Visibility = _changed.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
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
        readonly TextBlock _status = new TextBlock { Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly Button _saveChanges = new Button { Content = "Save changes", Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        string _note = "";
        List<string> _areas;
        bool _filling;

        public ProfileBar(MainWindow w)
        {
            _w = w;
            UiExtras.CardStyle(this, new Thickness(0, 0, 8, 10));
            Padding = new Thickness(12, 6, 12, 6);
            var row = new DockPanel();
            var label = new TextBlock { Text = "Profile", FontWeight = FontWeights.SemiBold, Foreground = Ui.Text, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(label, Dock.Left);
            DockPanel.SetDock(_list, Dock.Left);
            DockPanel.SetDock(_saveChanges, Dock.Right);
            row.Children.Add(label);
            row.Children.Add(_list);
            row.Children.Add(_saveChanges);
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
            _saveChanges.Click += (s, a) => { var r = ProfileStore.SaveActive(_w.Engine, _areas); if (r != null) { _status.Text = r; Check(); } };
            ProfileStore.Changed += () => Dispatcher.BeginInvoke(new Action(() => { Fill(); Check(); }));
            // Reset to defaults clears ActiveProfile without ProfileStore.Changed.
            SettingsEvents.Replaced += () => { Fill(); Check(); };
            Fill();
            Check();
            ProfileWatch.Start(this, Check);
        }

        // Shows "changed since saved" (and the Save changes button) while the settings differ from the active profile.
        void Check()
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
            }
            else if (_status.Foreground == Ui.Warn)
            {
                _status.Text = _note;
                _status.Foreground = Ui.Muted;
                _status.ToolTip = null;
            }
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
                _note = _list.Items.Count == 0 ? "No profiles saved yet (General section)." : hit == null ? "Current settings are not a saved profile." : "";
                _status.Text = _note;
                _status.Foreground = Ui.Muted;
                _status.ToolTip = null;
            }
            finally { _filling = false; }
        }
    }
}
