using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using RogControl.Services;

namespace RogControl
{
    // Adds the 'Hand control back to Windows' and 'Updates' cards to the end of the General tab.
    public static class GeneralExtras
    {
        public static void Install(MainWindow w)
        {
            try
            {
                var panel = FindPanel(w.chkStartWin);
                if (panel == null) { Log.Warn("General tab layout not recognised: reset and update cards not added"); return; }
                panel.Children.Insert(0, new ProfileCard(w));
                panel.Children.Add(new ResetCard(w));
                panel.Children.Add(new UpdateCard(w));
                panel.Children.Add(new PrerequisitesCard(w));
            }
            catch (Exception ex) { Log.Error("Installing the General tab cards failed: " + ex); }
        }

        static StackPanel FindPanel(DependencyObject start)
        {
            DependencyObject cur = start;
            while (cur != null)
            {
                var parent = LogicalTreeHelper.GetParent(cur);
                if (parent is ScrollViewer && cur is StackPanel) return (StackPanel)cur;
                cur = parent;
            }
            return null;
        }

        internal static TextBlock Note(string t)
        {
            return new TextBlock { Text = t, Foreground = UiExtras.Br("#A8A8A8"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
        }

        internal static void Style(Border b)
        {
            b.Background = UiExtras.Br("#242424");
            b.BorderBrush = UiExtras.Br("#373737");
            b.BorderThickness = new Thickness(1);
            b.CornerRadius = new CornerRadius(6);
            b.Padding = new Thickness(14, 10, 14, 12);
            b.Margin = new Thickness(0, 18, 0, 0);
        }
    }

    public class ResetCard : Border
    {
        readonly MainWindow _w;
        readonly TextBlock _status = new TextBlock { Foreground = UiExtras.Br("#A8A8A8"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };

        public ResetCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            var restore = new Button { Content = "Restore Windows values and stop automation" };
            var factory = new Button { Content = "Reset Windows power plans to factory defaults" };
            restore.Click += Restore;
            factory.Click += Factory;
            var row = new WrapPanel();
            row.Children.Add(restore);
            row.Children.Add(factory);
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = "Hand control back to Windows", FontSize = 15, FontWeight = FontWeights.SemiBold });
            stack.Children.Add(GeneralExtras.Note("First button: switches RogControl's automation off (power manager, energy saver, refresh rate, fan control, charge limit, Eco, VRR) and puts Windows values back: CPU boost (the values saved at start, otherwise Enabled), energy saver off if RogControl turned it on and its threshold back to battery 20% / plugged in never, transparency and animations back to your values, maximum processor state 100%, power mode Balanced, refresh rate maximum, charge limit 100%, NVIDIA GPU on, fans back to firmware. Your RogControl settings are switched off, not deleted; tick them again on the Power tab (restart RogControl so the tab shows the new state). Automatic power limits are switched off (values already sent stay until a restart) and a Curve Optimizer undervolt is set back to 0 if you used it. The ASUS firmware performance mode and keyboard lighting are not touched. Second button: Windows' own reset of all power plans; custom power plans are lost."));
            stack.Children.Add(row);
            stack.Children.Add(_status);
            Child = stack;
        }

        async void Restore(object sender, RoutedEventArgs a)
        {
            var e = _w.Engine;
            var s = e.Settings;
            string warn = s.DryRun
                ? "DRY RUN is on, so nothing will be changed. The steps are only listed in the log."
                : "RogControl stops managing power, refresh rate, fans, charge limit, Eco, VRR, power limits and undervolt, and puts the Windows values back.";
            if (MessageBox.Show(warn + Environment.NewLine + Environment.NewLine + "Continue?", "Hand control back to Windows", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (!s.DryRun)
            {
                s.PowerManagerEnabled = false; s.DisplayEnabled = false; s.FanLinkEnabled = false; s.FanWritesEnabled = false;
                s.EcoInSaver = false; s.SaverCpuCap = false; s.VrrEnsure = false; s.UvApplyOnStart = false; s.UseEnergySaver = false;
                s.ChargeLimitEnabled = false; s.FirmwareModeEnabled = false;
                PowerLimitStore.Data.Enabled = false;
                PowerLimitStore.Save();
                e.SettingsChanged();
                _w.SyncOldPowerControls();
            }
            _status.Text = "Working...";
            try { _status.Text = await Task.Run(() => ResetService.RestoreWindowsValues(e)); }
            catch (Exception ex) { _status.Text = "Failed: " + ex.Message; Log.Error("Hand back to Windows failed: " + ex); }
        }

        async void Factory(object sender, RoutedEventArgs a)
        {
            var e = _w.Engine;
            if (e.Settings.DryRun) { _status.Text = "Dry run is ON: nothing was changed."; Log.Info("[DRYRUN] Would run powercfg /restoredefaultschemes"); return; }
            if (MessageBox.Show("This resets ALL Windows power plans to their factory defaults. Custom power plans (also ones installed by the laptop maker) are lost." + Environment.NewLine + Environment.NewLine + "Continue?", "Reset Windows power plans", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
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
        readonly TextBlock _ver = new TextBlock { Margin = new Thickness(0, 0, 0, 4) };
        readonly TextBlock _status = new TextBlock { Foreground = UiExtras.Br("#A8A8A8"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        readonly TextBlock _notes = new TextBlock { Foreground = UiExtras.Br("#A8A8A8"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        readonly ComboBox _mode = new ComboBox { MinWidth = 300, HorizontalAlignment = HorizontalAlignment.Left };
        readonly TextBox _every = new TextBox { Width = 50 };
        readonly ComboBox _unit = new ComboBox { Width = 110 };
        readonly CheckBox _auto = new CheckBox { Content = "Install a found update automatically (RogControl restarts itself). Off = it only tells you." };
        readonly TextBox _repo = new TextBox();
        readonly TextBox _token = new TextBox();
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

            var every = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            every.Children.Add(new TextBlock { Text = "Every", Margin = new Thickness(0, 5, 8, 0) });
            every.Children.Add(_every);
            every.Children.Add(new TextBlock { Text = " ", Margin = new Thickness(4, 0, 0, 0) });
            every.Children.Add(_unit);

            var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            buttons.Children.Add(_check);
            buttons.Children.Add(_install);
            buttons.Children.Add(_page);
            buttons.Children.Add(_save);

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = "Updates", FontSize = 15, FontWeight = FontWeights.SemiBold });
            stack.Children.Add(GeneralExtras.Note("Updates come from the latest GitHub Release of the repository below (a tag like v10.0.1 with a RogControl .zip file, ideally plus RogControl.zip.sha256). The old version is kept in a folder next to the program with the ending .previous. Nothing is downloaded or installed while DRY RUN is on. Because the repository is private, a read-only access token is needed."));
            stack.Children.Add(_ver);
            stack.Children.Add(_mode);
            stack.Children.Add(every);
            stack.Children.Add(_auto);
            stack.Children.Add(new TextBlock { Text = "Repository (owner/name)", Margin = new Thickness(0, 8, 0, 3) });
            stack.Children.Add(_repo);
            stack.Children.Add(new TextBlock { Text = "GitHub access token (fine-grained, read-only Contents access to this one repository). Stored in settings.json as plain text.", Margin = new Thickness(0, 8, 0, 3), TextWrapping = TextWrapping.Wrap });
            stack.Children.Add(_token);
            stack.Children.Add(buttons);
            stack.Children.Add(_status);
            stack.Children.Add(_notes);
            Child = stack;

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
            _token.Text = s.UpdateToken;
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
            s.UpdateToken = _token.Text.Trim();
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
            try { await _u.CheckAsync(false); }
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
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex) { _status.Text = ex.Message; }
        }
    }
}
