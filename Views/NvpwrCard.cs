using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RogControl.Services;

namespace RogControl
{
    // Tuning, Power limits, only with an NVIDIA GPU: opens the user's own copy of NvpwrControl, which can raise the GPU's power
    // limit above the maker's maximum. NvpwrControl is proprietary (LevinAI), so none of its code or files are in RogControl and
    // RogControl does not download it. Locked until the warning is ticked. Both settings are saved at once.
    public class NvpwrCard : Border
    {
        readonly MainWindow _w;
        readonly CheckBox _ack = Ui.Check("I understand that this is experimental and dangerous, and I take the risk");
        readonly Button _choose = new Button { Content = "Choose NvpwrControl.exe" };
        readonly Button _open = new Button { Content = "Open NvpwrControl" };
        readonly TextBlock _chosen = Ui.Note("");
        readonly TextBlock _power = Ui.Note("");
        readonly TextBlock _status = Ui.Status();
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

        public NvpwrCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            Child = Ui.Stack(
                Ui.Title("Raise the NVIDIA power limit above the maker's maximum (NvpwrControl)"),
                Ui.Note("NvpwrControl is a separate program by LevinAI, not part of RogControl. RogControl opens the copy you installed and shows what the NVIDIA driver reports. The power limits themselves are set in NvpwrControl."),
                new TextBlock { Text = "Experimental and dangerous. More power than the maker allows means more heat and more load on the GPU, its power supply parts and the charger. It can crash the PC, leave Windows without a picture, damage the laptop for good and cost you the warranty. RogControl's crash guard does not know these values and cannot undo them.", Foreground = Ui.Bad, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) },
                _ack,
                Ui.Buttons(_choose, _open),
                _chosen,
                _power,
                Ui.Advanced(Ui.Stack(
                    Ui.Note("Leave its voltage settings alone. NvpwrControl can also raise voltages, which RogControl never does."),
                    Ui.Note("Older versions (up to 1.8.0) need Secure Boot off and Windows test mode on. Many online games with anti-cheat then refuse to start, and Windows is less protected. Do not use those versions."),
                    Ui.Note("Switch off 'NVIDIA GPU extra power' and 'NVIDIA GPU boost' above while you use it. RogControl sends them again every 5 minutes, which can work against the raised limit."),
                    Ui.Note("Put the program in a folder under Program Files. RogControl runs as administrator, so it does not start programs from folders like Downloads, where another program could swap the file.")),
                    "Before you use it"),
                _status);

            _ack.Click += (s, a) =>
            {
                var st = _w.Engine.Settings;
                st.NvpwrAck = _ack.IsChecked == true;
                ConfigService.Save(st);
                Log.Info("NvpwrControl: warning " + (st.NvpwrAck ? "accepted" : "no longer accepted"));
                _status.Text = "";
                Refresh();
            };
            _choose.Click += (s, a) => Choose();
            _open.Click += (s, a) => Open();
            _timer.Tick += (s, a) => { if (Shell.OnScreen(this)) ShowPower(); };
            _timer.Start();
            SettingsEvents.Replaced += Refresh;
            Loc.Changed += Refresh;
            Refresh();
        }

        // Why this file is not started (null = fine).
        static string Problem(string exe)
        {
            if (!string.IsNullOrWhiteSpace(exe) && !ExtraRules.IsNvpwr(exe)) return Loc.T("That file is not NvpwrControl.");
            return ToolPath.Problem(exe, "NvpwrControl.exe", "only a copy under Program Files is started, because RogControl runs as administrator", false);
        }

        void Choose()
        {
            var st = _w.Engine.Settings;
            if (!st.NvpwrAck) return;
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = Loc.T("Choose NvpwrControl.exe"), Filter = "NvpwrControl (NvpwrControl*.exe)|NvpwrControl*.exe" };
            try { dlg.InitialDirectory = File.Exists(st.NvpwrExe) ? Path.GetDirectoryName(st.NvpwrExe) : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles); } catch { }
            if (dlg.ShowDialog() != true) return;
            string bad = Problem(dlg.FileName);
            if (bad != null) { _status.Text = Loc.F("NvpwrControl was not opened: {0}", bad); return; }
            st.NvpwrExe = dlg.FileName;
            ConfigService.Save(st);
            _status.Text = "";
            Refresh();
        }

        void Open()
        {
            var st = _w.Engine.Settings;
            if (!st.NvpwrAck) return;
            string exe = (st.NvpwrExe ?? "").Trim();
            // Checked again at every start: the file can have moved or become a link since it was chosen.
            string bad = Problem(exe);
            if (bad != null) { _status.Text = Loc.F("NvpwrControl was not opened: {0}", bad); Log.Warn("NvpwrControl not opened: " + bad); return; }
            if (st.DryRun) { Log.Info("[DRYRUN] would open " + exe); _status.Text = Loc.T("Dry run is on: NvpwrControl was not opened."); return; }
            try
            {
                // Started directly (no shell, so no file association or verb). It stays open when RogControl closes.
                using (Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) })) { }
                Log.Info("NvpwrControl opened: " + exe);
                _status.Text = Loc.T("NvpwrControl was opened.");
            }
            catch (Exception ex)
            {
                Log.Warn("NvpwrControl not opened: " + ex.Message);
                _status.Text = Loc.F("NvpwrControl was not opened: {0}", ex.Message);
            }
        }

        void Refresh()
        {
            var st = _w.Engine.Settings;
            bool has = !string.IsNullOrWhiteSpace(st.NvpwrExe);
            _ack.IsChecked = st.NvpwrAck;
            _choose.IsEnabled = st.NvpwrAck;
            _open.IsEnabled = st.NvpwrAck && has;
            _chosen.Text = !st.NvpwrAck ? Loc.T("Tick the box above to unlock this.") : has ? Loc.F("Chosen: {0}", st.NvpwrExe) : Loc.T("No copy of NvpwrControl chosen yet.");
            ShowPower();
        }

        // The readings the Engine already has, so this card never wakes a sleeping GPU.
        void ShowPower()
        {
            var e = _w.Engine;
            _power.Text = double.IsNaN(e.GpuLimitW) || double.IsNaN(e.GpuPowerW)
                ? Loc.T("The NVIDIA GPU does not report its power now (asleep, off in Eco or not read yet).")
                : Loc.F("The NVIDIA driver reports a limit of {0} W. The GPU draws {1} W now.", e.GpuLimitW.ToString("0"), e.GpuPowerW.ToString("0"));
        }
    }
}
