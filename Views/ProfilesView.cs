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
        // The PC it was saved on. Missing in files of earlier versions, which count as this PC's (ProfileRules).
        public string Maker { get; set; }
        public string Model { get; set; }
        public string Cpu { get; set; }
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
            "UvCrashGuard", "UvStartDelayMinutes", "GpuCurveAck", "GpuClockAck", "Language", "IgpuMemory",
            // Laptops of other makers: the tick that anything may be sent, and what the battery limit is set to.
            "MakerControl", "MakerBatteryLimit"
        };

        static readonly string MyCpu = ReadCpu();
        static string ReadCpu()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                    return ((k == null ? null : k.GetValue("ProcessorNameString") as string) ?? "").Trim();
            }
            catch { return ""; }
        }

        static bool OtherPc(ProfileData d) { return ProfileRules.OtherPc(d.Maker, d.Model, d.Cpu, PcInfo.Maker, PcInfo.Model, MyCpu); }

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
                    Maker = PcInfo.Maker,
                    Model = PcInfo.Model,
                    Cpu = MyCpu,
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
            // From another PC: what fits only that hardware stays as it is here.
            bool other = OtherPc(d);
            foreach (var p in typeof(AppSettings).GetProperties())
            {
                if (!p.CanWrite || !p.CanRead || Kept.Contains(p.Name) || (other && ProfileRules.OnlyThatPc(p.Name))) continue;
                p.SetValue(s, p.GetValue(d.Settings));
            }
            s.ActiveProfile = name;
            s.Normalize();

            if (d.PowerLimits != null && !other)
            {
                // Updated in place: the rows in Tuning hold on to these entries.
                d.PowerLimits.CopyTo(PowerLimitStore.Data);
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
            if (!other) e.ProfileUndervoltChanged();
            w.ReloadAllSettings("after loading a profile");
            Log.Info("Profile '" + name + "' loaded" + (other ? "; saved on another PC (" + d.Maker + " " + d.Model + ", " + d.Cpu + "), so fans, undervolt, power limits, GPU and CPU clocks and the charge limit were left out" : ""));
            RaiseChanged();
            // A dialog, because the tray and the list at the top of the window have no line for a result.
            if (other)
                MessageBox.Show(Loc.F("The profile '{0}' was saved on another PC. Its fan curves, undervolt, power limits, clock limits and charge limit fit only that PC, so they were left out and yours stay as they are. Everything else was loaded.", name),
                    Loc.T("Load profile"), MessageBoxButton.OK, MessageBoxImage.Information);
            string note = s.UvApplyOnStart && !s.UvAck && !other ? " Its undervolt is not applied until you tick the risk box in Tuning, Processor." : "";
            return "Profile '" + name + "' loaded " + DateTime.Now.ToString("HH:mm:ss") + "." + (s.DryRun ? " Dry run is on, so nothing is written to " + PcInfo.Words("the laptop", "the PC") + "." : "") + note;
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
        // Not compared: the values a profile never sets, plus the core tests' choices and view options, which change
        // while you use the app and would mark every profile as changed.
        static bool NotCompared(string n)
        {
            return Kept.Contains(n) || n == "UpdateToken" || n == "DashThreadsByCore" || n.StartsWith("Stats", StringComparison.Ordinal) || n.StartsWith("Fps", StringComparison.Ordinal) || n == "YCruncherExe" || n.StartsWith("CpuScan", StringComparison.Ordinal)
                || n.StartsWith("CpuAllCore", StringComparison.Ordinal) || n.StartsWith("CpuTune", StringComparison.Ordinal);
        }

        // The area a setting belongs to, as the user sees it in the tabs.
        static string Area(string n)
        {
            if (n.StartsWith("Uv", StringComparison.Ordinal) || n.StartsWith("GpuCurve", StringComparison.Ordinal)) return "undervolt";
            if (n.StartsWith("Fan", StringComparison.Ordinal) || n.StartsWith("MidFan", StringComparison.Ordinal) || n.EndsWith("FanCurve", StringComparison.Ordinal)) return "fans";
            if (n.StartsWith("Keyboard", StringComparison.Ordinal) || n.StartsWith("KbLevel", StringComparison.Ordinal) || n.StartsWith("BacklightOff", StringComparison.Ordinal) || n == "WinKeyLock" || n == "RogKeyAction" || n == "SavedColors") return "keyboard";
            if (n.StartsWith("Charge", StringComparison.Ordinal) || n.StartsWith("Calibration", StringComparison.Ordinal) || n.StartsWith("PluggedMinutes", StringComparison.Ordinal) || n.StartsWith("AsusBattery", StringComparison.Ordinal)) return "battery";
            if (n.StartsWith("GpuWake", StringComparison.Ordinal) || n == "GpuPollSeconds" || n == "GameGpuPreference" || n == "EcoInSaver" || n == "EcoStopNvServices" || n == "EcoCloseGpuApps") return "graphics";
            if (n.StartsWith("Hz", StringComparison.Ordinal) || n.StartsWith("Display", StringComparison.Ordinal) || n.StartsWith("Vrr", StringComparison.Ordinal) || n == "OptimalBrightness") return "display";
            if (n.StartsWith("EnergySaver", StringComparison.Ordinal) || n.StartsWith("UseEnergySaver", StringComparison.Ordinal) || n == "SaverVisualEffects") return "energy saver";
            if (n == "SteamPath" || n == "ExtraGameFolders" || n == "ManualProcesses" || n == "IgnoredProcesses" || n.StartsWith("Heavy", StringComparison.Ordinal) || n.StartsWith("Install", StringComparison.Ordinal) || n == "GameDetectionEnabled" || n == "GameCcd") return "games and heavy work";
            if (n == "PollSeconds" || n == "CloseToTray" || n == "StartMinimized" || n == "AlwaysOnTop" || n == "ClamshellMode") return "general";
            if (n == "VerboseLog") return "log";
            if (n.StartsWith("Standby", StringComparison.Ordinal)) return "memory";
            if (n == "SaverCpuCap" || n == "SaverMaxCpuPercent" || n == "SaverEpp" || n == "PerformanceMaxCpuPercent" || n == "PerformanceEpp") return "power limits";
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
            // The values Load left out differ for good and are no change of the user's.
            bool other = OtherPc(d);
            var areas = new List<string>();
            Action<string> add = a => { if (!areas.Contains(a)) areas.Add(a); };
            foreach (var p in typeof(AppSettings).GetProperties())
            {
                if (!p.CanWrite || !p.CanRead || NotCompared(p.Name) || (other && ProfileRules.OnlyThatPc(p.Name))) continue;
                try { if (!Same(p.GetValue(s), p.GetValue(d.Settings))) add(Area(p.Name)); }
                catch { }
            }
            if (d.PowerLimits != null && !other && !SameLimits(PowerLimitStore.Data, d.PowerLimits)) add("power limits");
            if (d.DisplayColor != null && !SameColour(DisplayColorService.Values, d.DisplayColor)) add("display colour");
            return areas;
        }

        // Compared the way Load applies them: an entry the profile does not list counts as not used.
        static bool SameLimits(PlFile cur, PlFile saved)
        {
            if (cur == null) return true;
            if (cur.On(false) != saved.On(false) || cur.On(true) != saved.On(true) || cur.ShowSmu != saved.ShowSmu) return false;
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

    // Settings, Profiles: choose and load (the shared ProfilePicker, the same control as in
    // the header), save as a new profile, delete.
    public class ProfileCard : Border
    {
        readonly MainWindow _w;
        readonly ProfilePicker _picker;
        readonly TextBox _name = new TextBox { Width = 220, Margin = new Thickness(0, 2, 8, 2), VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        readonly Button _delete = new Button { Content = "Delete a profile \u25BE" };
        readonly TextBlock _status = Ui.Status();

        public ProfileCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            _picker = new ProfilePicker(w) { Margin = new Thickness(0, 4, 0, 6) };
            var save = new Button { Content = "Save current settings as profile" };
            System.Windows.Automation.AutomationProperties.SetName(_name, "New profile name");
            Child = Ui.Stack(
                Ui.Title("Profiles"),
                Ui.Note("Choosing a profile in the list loads it (after a confirmation): it replaces the current settings and applies them. Profiles can also be switched at the top of the window and from the tray."),
                _picker,
                Ui.Row(null, _name, Ui.Primary(save), Ui.Danger(_delete)),
                Ui.Advanced(Ui.Stack(Parts.When(Ui.Note("A profile stores all RogControl settings: power and games, fans, battery, display, keyboard, undervolt, power limits and display colour. Dry run, the undervolt risk box, start with Windows and the update settings are never changed by a profile."), Parts.MaybeAsus), Parts.When(Ui.Note("A profile stores all RogControl settings. Dry run, the undervolt risk box, start with Windows and the update settings are never changed by a profile."), Parts.NoAsus)), "What a profile includes"),
                _status);

            save.Click += (s, a) =>
            {
                string n = ProfileStore.Clean(_name.Text);
                if (n.Length > 0 && ProfileStore.Exists(n)
                    && MessageBox.Show("A profile named '" + n + "' exists. Replace it with the current settings?", "Save profile", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                _status.Text = ProfileStore.Save(n, _w.Engine);
            };
            // Delete works on any profile, not only the loaded one: a menu of the saved profiles (arrow keys and Enter work in it).
            _delete.Click += (s, a) =>
            {
                var menu = new ContextMenu { PlacementTarget = _delete, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
                foreach (var n in ProfileStore.Names())
                {
                    string name = n;
                    var item = new MenuItem { Header = name };
                    item.Click += (o, b) =>
                    {
                        if (MessageBox.Show("Delete the profile '" + name + "'? The current settings are not changed.", "Delete profile", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                        _status.Text = ProfileStore.Delete(name, _w.Engine);
                    };
                    menu.Items.Add(item);
                }
                if (menu.Items.Count == 0) { _status.Text = "There are no saved profiles."; return; }
                menu.IsOpen = true;
            };
            ProfileStore.Changed += () => Dispatcher.BeginInvoke(new Action(Fill));
            SettingsEvents.Replaced += Fill;
            Fill();
        }

        // The name box starts with the active profile's name, so 'Save' updates it unless another name is typed.
        void Fill()
        {
            var names = ProfileStore.Names();
            string active = _w.Engine.Settings.ActiveProfile ?? "";
            if (active.Length > 0 && _name.Text.Trim().Length == 0) _name.Text = active;
            _delete.IsEnabled = names.Count > 0;
            if (names.Count == 0) _status.Text = "No profiles yet. Set everything up, type a name (for example 'Gaming' or 'Travel') and save.";
        }
    }
}
