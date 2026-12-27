using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using RogControl.Services;

namespace RogControl
{
    // Helpers for cards that are Border subclasses.
    public static class GeneralExtras
    {
        // The Ui.Card look for cards that are Border subclasses (Ui.Card wraps a child in a new Border instead).
        internal static void Style(Border b)
        {
            UiExtras.CardStyle(b, new Thickness(0, 0, 0, 14));
        }

        // A warning line that must stay visible (dry run, restart, data loss, crash risk).
        internal static TextBlock Warning(string t)
        {
            var n = Ui.Note(t);
            n.Foreground = Ui.Warn;
            return n;
        }
    }

    public class ResetCard : Border
    {
        readonly MainWindow _w;
        readonly TextBlock _status = Ui.Status();

        public ResetCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            var restore = new Button { Content = "Restore Windows values and stop automation" };
            var factory = new Button { Content = "Reset Windows power plans to factory defaults" };
            restore.Click += Restore;
            factory.Click += Factory;
            Child = Ui.Stack(
                Ui.Title("Hand control back to Windows"),
                Ui.Note("Switches RogControl's automation off and puts the Windows values back. Your RogControl settings are switched off, not deleted."),
                Ui.Buttons(Ui.Danger(restore), Ui.Danger(factory)),
                GeneralExtras.Warning(PcInfo.Words("Resetting the power plans deletes custom power plans, also ones installed by the laptop maker.", "Resetting the power plans deletes custom power plans, also ones installed by the maker of the PC.")),
                Ui.Advanced(Ui.Stack(
                    Parts.When(Ui.Note("Restore Windows values switches off the power manager, energy saver, refresh rate, fan control, charge limit, Eco, VRR and the cleaning of standby memory, and puts back: CPU boost (the values saved at start, otherwise Enabled), energy saver off if RogControl turned it on and its threshold back to battery 20% / plugged in never, transparency and animations back to your values, your own maximum processor state and energy preference (100% if RogControl never changed them), the Windows power mode from before RogControl changed it (Balanced if that is not known), the refresh rate from before RogControl changed it, charge limit 100%, NVIDIA GPU on, fans back to firmware, and your own values for the settings in Sleep and lid."), Parts.MaybeAsus),
                    Parts.When(Ui.Note(PcInfo.Desktop || !PcInfo.Lid
                        ? "Restore Windows values switches off the power manager, energy saver, refresh rate, VRR and the cleaning of standby memory, and puts back: CPU boost (the values saved at start, otherwise Enabled), energy saver off if RogControl turned it on and its threshold back to battery 20% / plugged in never, transparency and animations back to your values, your own maximum processor state and energy preference (100% if RogControl never changed them), the Windows power mode from before RogControl changed it (Balanced if that is not known), the refresh rate from before RogControl changed it, and your own values for the settings in Sleep."
                        : "Restore Windows values switches off the power manager, energy saver, refresh rate, VRR and the cleaning of standby memory, and puts back: CPU boost (the values saved at start, otherwise Enabled), energy saver off if RogControl turned it on and its threshold back to battery 20% / plugged in never, transparency and animations back to your values, your own maximum processor state and energy preference (100% if RogControl never changed them), the Windows power mode from before RogControl changed it (Balanced if that is not known), the refresh rate from before RogControl changed it, and your own values for the settings in Sleep and lid."), Parts.NoAsus),
                    Parts.When(Ui.Note("The laptop's own power mode, fans and battery limit are put back too."), c => c.Maker == Support.Yes),
                    Parts.When(Ui.Note("Automatic power limits are switched off (values already sent stay until a restart) and a Curve Optimizer undervolt is set back to 0 if you used it, and the NVIDIA GPU gets its stock curve back. The ASUS firmware mode goes back too if RogControl set it (Balanced if the laptop does not say which one it had). Keyboard lighting is not touched. The NVIDIA wake fallback, display colour, function keys and Win key lock keep working, because they have their own switches. To use RogControl again, switch the settings on in Automation, Tuning and Laptop, or load a profile."), Parts.MaybeAsus),
                    Parts.When(Ui.Note("Automatic power limits are switched off (values already sent stay until a restart) and an undervolt of the processor is set back to 0 if you used it. Display colour and Win key lock keep working, because they have their own switches. To use RogControl again, switch the settings on in Automation and Tuning, or load a profile."), Parts.NoAsus),
                    Parts.When(Ui.Note("The NVIDIA GPU gets its stock curve back."), c => c.Asus == Support.No && c.Nvidia != Support.No),
                    Parts.When(Ui.Note("RogControl's values for a raised GPU power limit are deleted; the driver keeps the raise until Windows restarts."), c => _w.Engine.GpuPower.Active || !PcInfo.Desktop && GpuPowerRules.IsRtx50Laptop(GpuAdapters.Now.Names)),
                    Ui.Note("Reset Windows power plans is Windows' own reset of all power plans.")), "What exactly is restored"),
                _status);
        }

        async void Restore(object sender, RoutedEventArgs a)
        {
            var e = _w.Engine;
            var s = e.Settings;
            string warn = s.DryRun
                ? e.GpuPower.Active ? "DRY RUN is on, so nothing will be changed, except that the GPU preferences RogControl set for games are put back and a raised GPU power limit is taken back. The other steps are only listed in the log."
                    : "DRY RUN is on, so nothing will be changed, except that the GPU preferences RogControl set for games are put back. The other steps are only listed in the log."
                : SystemCheck.Now.Asus != Support.No ? "RogControl stops managing power, refresh rate, fans, charge limit, Eco, VRR, power limits and undervolt, and puts the Windows values back."
                : SystemCheck.Now.Maker == Support.Yes ? Loc.T("RogControl stops managing power, the laptop's own power mode, fans and battery limit, refresh rate, VRR, power limits and undervolt, and puts the Windows values back.")
                : Loc.T("RogControl stops managing power, refresh rate, VRR, power limits and undervolt, and puts the Windows values back.");
            if (MessageBox.Show(warn + Environment.NewLine + Environment.NewLine + "Continue?", "Hand control back to Windows", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (!s.DryRun)
            {
                s.PowerManagerEnabled = false; s.DisplayEnabled = false; s.FanLinkEnabled = false; s.FanWritesEnabled = false;
                s.EcoInSaver = false; s.SaverCpuCap = false; s.VrrEnsure = false; s.UvApplyOnStart = false; s.GpuCurveEnabled = false; s.UseEnergySaver = false; s.KbLevelAuto = false;
                s.ChargeLimitEnabled = false; s.FirmwareModeEnabled = false; s.ClamshellMode = false;
                s.MakerControl = false; s.MakerModeFollow = false; s.MakerBatteryLimit = 0;
                s.SaverMaxMhz = s.BalancedMaxMhz = s.PerformanceMaxMhz = 0;
                s.SaverMinCores = s.BalancedMinCores = s.PerformanceMinCores = s.SaverMaxCores = s.BalancedMaxCores = s.PerformanceMaxCores = 0;
                s.GameCcd = 0;
                s.StandbyClosedGame = s.StandbyIdle = s.StandbyInGame = s.StandbyWindowsToo = false;
                PowerLimitStore.Data.SwitchOff();
                PowerLimitStore.Save();
                e.SettingsChanged();
                // Every card copies settings into its controls: load them again, so a later Apply cannot write the old choices back.
                SettingsEvents.RaiseReplaced();
            }
            _status.Text = "Working...";
            try { _status.Text = await Task.Run(() => ResetService.RestoreWindowsValues(e)); }
            catch (Exception ex) { _status.Text = "Failed: " + ex.Message; Log.Error("Hand back to Windows failed: " + ex); }
        }

        async void Factory(object sender, RoutedEventArgs a)
        {
            var e = _w.Engine;
            if (e.Settings.DryRun) { _status.Text = "Dry run is ON: nothing was changed."; Log.Info("[DRYRUN] Would run powercfg /restoredefaultschemes"); return; }
            if (MessageBox.Show("This resets ALL Windows power plans to their factory defaults. Custom power plans (also ones installed by the " + PcInfo.Words("laptop maker", "maker of the PC") + ") are lost." + Environment.NewLine + Environment.NewLine + "Continue?", "Reset Windows power plans", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            _status.Text = "Working...";
            try { _status.Text = await Task.Run(() => ResetService.FactoryPowerPlans()); }
            catch (Exception ex) { _status.Text = "Failed: " + ex.Message; }
        }
    }

    public class UpdateCard : Border
    {
        static readonly string[] Units = { "hours", "days", "weeks", "months" };

        readonly MainWindow _w;
        readonly UpdateService _u;
        readonly TextBlock _ver = new TextBlock { Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap };
        readonly TextBlock _status = Ui.Status();
        readonly TextBlock _notes = new TextBlock { Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        readonly ComboBox _mode = new ComboBox { MinWidth = 300, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 2) };
        readonly TextBox _every = Ui.Number();
        readonly ComboBox _unit = new ComboBox { Width = 110 };
        readonly CheckBox _auto = Ui.Check("Install a found update automatically (RogControl restarts itself). Off = it only tells you.");
        readonly TextBox _repo = new TextBox();
        // A password box, so the token is not shown on screen (it is still stored in settings.json as plain text).
        readonly PasswordBox _token = new PasswordBox();
        readonly Button _check = new Button { Content = "Check now" };
        readonly Button _install = new Button { Content = "Install update", IsEnabled = false };
        readonly Button _page = new Button { Content = "Open release page" };
        readonly Button _save = new Button { Content = "Save update settings" };

        public UpdateCard(MainWindow w)
        {
            _w = w;
            _u = App.Updater;
            GeneralExtras.Style(this);
            _mode.Items.Add("Off - I check and update by hand");
            _mode.Items.Add("Check automatically every ...");
            foreach (var u in Units) _unit.Items.Add(u);

            Child = Ui.Stack(
                Ui.Title("Updates", _check, _install, _page),
                Ui.Note("Updates come from the latest GitHub release of the repository in the update settings. Nothing is downloaded or installed while dry run is on."),
                _ver,
                _notes,
                Ui.Advanced(Ui.Stack(
                    Ui.Section("Automatic checks"),
                    _mode,
                    Ui.Row("Every", _every, _unit),
                    _auto,
                    Ui.Section("Source"),
                    Ui.Note("A release is a tag like v10.0.1 with a RogControl .zip file, ideally plus RogControl.zip.sha256. The old version is kept in a folder next to the program with the ending .previous."),
                    new TextBlock { Text = "Repository (owner/name)", Margin = new Thickness(0, 4, 0, 3) },
                    _repo,
                    new TextBlock { Text = "GitHub access token (fine-grained, read-only Contents access to this one repository; needed because the repository is private). Stored in settings.json as plain text.", Margin = new Thickness(0, 8, 0, 3), TextWrapping = TextWrapping.Wrap },
                    _token,
                    Ui.Buttons(Ui.Primary(_save))), "Update settings"),
                _status);

            _check.Click += CheckNow;
            _install.Click += InstallNow;
            _page.Click += OpenPage;
            _save.Click += (s, a) => { Save(); _status.Text = "Update settings saved " + DateTime.Now.ToString("HH:mm:ss"); };
            if (_u != null) _u.Changed += () => Dispatcher.BeginInvoke(new Action(Refresh));
            SettingsEvents.Replaced += Load;
            Load();
            Refresh();
        }

        void Load()
        {
            var s = _w.Engine.Settings;
            _mode.SelectedIndex = s.UpdateMode == "timer" ? 1 : 0;
            _every.Text = s.UpdateEvery.ToString(CultureInfo.InvariantCulture);
            _unit.SelectedIndex = Math.Max(0, Array.IndexOf(Units, (s.UpdateUnit ?? "days").ToLowerInvariant()));
            _auto.IsChecked = s.UpdateAutoInstall;
            _repo.Text = s.UpdateRepo;
            _token.Password = s.UpdateToken ?? "";
        }

        void Save()
        {
            var s = _w.Engine.Settings;
            s.UpdateMode = _mode.SelectedIndex == 1 ? "timer" : "off";
            int n;
            if (!int.TryParse(_every.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) n = 1;
            s.UpdateEvery = Math.Max(1, Math.Min(999, n));
            s.UpdateUnit = Units[Math.Max(0, Math.Min(Units.Length - 1, _unit.SelectedIndex))];
            s.UpdateAutoInstall = _auto.IsChecked == true;
            s.UpdateRepo = _repo.Text.Trim();
            s.UpdateToken = _token.Password.Trim();
            ConfigService.Save(s);
        }

        void Refresh()
        {
            if (_u == null) { _status.Text = "Updater not available."; return; }
            var l = _u.Latest;
            _ver.Text = "Installed version " + _u.CurrentText + (l != null && l.Found ? "    latest release " + l.Tag : "");
            _status.Text = _u.Status;
            _install.IsEnabled = l != null && l.Newer && l.AssetUrl.Length > 0;
            string notes = l != null && l.Found ? (l.Notes ?? "") : "";
            if (notes.Length > 700) notes = notes.Substring(0, 700) + "...";
            _notes.Text = notes;
            _notes.Visibility = notes.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        async void CheckNow(object sender, RoutedEventArgs a)
        {
            if (_u == null) return;
            Save();
            _check.IsEnabled = false;
            try { await _u.CheckAsync(); }
            finally { _check.IsEnabled = true; Refresh(); }
        }

        async void InstallNow(object sender, RoutedEventArgs a)
        {
            if (_u == null) return;
            if (MessageBox.Show("RogControl will download the update, close itself and start the new version." + Environment.NewLine + Environment.NewLine + "Continue?", "Install update", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            Save();
            await _u.InstallAsync();
            Refresh();
        }

        void OpenPage(object sender, RoutedEventArgs a)
        {
            try
            {
                var l = _u != null ? _u.Latest : null;
                string url = l != null && l.PageUrl.Length > 0 ? l.PageUrl : "https://github.com/" + _repo.Text.Trim() + "/releases";
                // Not elevated, https only (the page address comes from GitHub or the repository box).
                OpenLink.Open(url);
            }
            catch (Exception ex) { _status.Text = ex.Message; }
        }
    }
}
