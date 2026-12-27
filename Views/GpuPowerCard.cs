using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RogControl.Services;

namespace RogControl
{
    // Tuning, NVIDIA GPU: a power limit above the factory one, for RTX 50 laptops (Services/GpuPowerService.cs does the work and
    // says what is allowed). Every button acts at once: nothing here waits for the bar at the bottom. The risk box is saved by its
    // own click and is not collected, so the bar never sees it as a change.
    //
    // The outer element belongs to Views/Places.cs, which shows it only with an NVIDIA GPU. The card inside hides itself on
    // desktops and with a GPU that is not an RTX 50 laptop GPU by its name; the graphics BIOS is read only after the button.
    public class GpuPowerCard : Decorator
    {
        readonly Engine _e;
        readonly Border _card = new Border();
        readonly CheckBox _ack = Ui.Check("I understand that this is experimental and can damage this laptop");
        readonly Button _check = new Button { Content = "Check this laptop", ToolTip = "Reads the graphics BIOS from the NVIDIA driver; nothing is changed. Wakes the GPU." };
        readonly Button _prepare = new Button { Content = "Prepare", ToolTip = "Asks first. The raise starts with the next restart of Windows, on trial." };
        readonly Button _keep = new Button { Content = "Keep", ToolTip = "Uses the raise again after every restart of Windows" };
        readonly Button _back = Ui.Danger(new Button { Content = "Back to factory", ToolTip = "Deletes RogControl's values from the registry, also in dry run" });
        readonly TextBlock _found = Ui.Status(), _blocked = Ui.Status(), _state = Ui.Status(), _keepWaits = Ui.Status(), _message = Ui.Status();
        readonly StackPanel _choice = new StackPanel();
        readonly WrapPanel _raises = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        // Hidden with their buttons, so they leave no gap.
        readonly WrapPanel _checkRow, _stateRow;
        readonly TextBlock _more = Ui.Note("Higher raises can be chosen after a lower one was kept.");
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        // What the raises were built for, and the one picked.
        string _built = "";
        int _picked;
        bool _working, _goingBack;

        public GpuPowerCard(MainWindow w)
        {
            _e = w.Engine;
            GeneralExtras.Style(_card);
            Child = _card;
            foreach (var t in new[] { _blocked, _keepWaits }) t.Foreground = Ui.Warn;
            _state.Foreground = Ui.Text;
            _choice.Children.Add(Ui.Section("Raise above factory"));
            _choice.Children.Add(_raises);
            _choice.Children.Add(_more);
            _choice.Children.Add(Ui.Buttons(_prepare));
            _choice.Children.Add(_blocked);

            _checkRow = Ui.Buttons(_check);
            _stateRow = Ui.Buttons(_keep, _back);
            _card.Child = Ui.Stack(
                Ui.Title("GPU power limit above factory", true),
                Ui.Note("Raises the highest power the NVIDIA driver allows on RTX 50 laptops, for more speed in games that are held back by it. The buttons on this card act at once; the raise itself starts with a restart of Windows."),
                GeneralExtras.Warning("More power means more heat and more load on the laptop's power circuits. That can shorten its life or damage it, and may void the warranty. The graphics driver may fail to start. This has never been tried on a real laptop."),
                _ack,
                _checkRow,
                _found,
                _state,
                _keepWaits,
                _stateRow,
                _choice,
                _message,
                Ui.Advanced(Ui.Stack(
                    Ui.Note("Nothing is written to the BIOS chip. RogControl puts three values for the driver into the registry: the highest limit, the base power and the default, all raised by the same watts. The driver reads them when Windows starts. They are bound to exactly this version of the graphics BIOS, so another version ignores them."),
                    Ui.Note("After the restart the raise is on trial. RogControl checks that the driver uses it and deletes the values from the registry straight away, so any further restart, also after a crash, is back at factory. 'Keep' can be pressed after 10 minutes at 80 % GPU load or more; it writes the values again."),
                    Ui.Note("RogControl takes the raise back by itself after a crash, a restart of the graphics driver, an error in the GPU test, 90 °C for 30 seconds, a battery that drains while the charger is plugged in, another BIOS version, values changed by another program, or when the crash guard or 'Start with Windows' is switched off. The driver works with the raise until Windows restarts."),
                    Ui.Note("A raised limit does not promise that the GPU draws more: Dynamic Boost and the laptop maker's BIOS set the limit it runs with. The first raise is at most 10 W, each further one 5 W more than the last one kept, up to 25 W."),
                    Ui.Note("If Windows no longer starts after the restart, start it in safe mode, where the NVIDIA driver is not loaded, and press 'Back to factory' there."),
                    Ui.Note("Only for RTX 50 laptop GPUs whose graphics BIOS has the layout RogControl knows. The undervolt curve and raised clock offsets have to be off until the raise is kept.")),
                    "How it works"));

            _ack.Click += async (s, a) => await Acknowledge();
            _check.Click += async (s, a) => await Work(async () => { await _e.GpuPower.Look(); return ""; });
            _prepare.Click += async (s, a) => await Prepare();
            _keep.Click += async (s, a) => await Work(() => _e.GpuPower.Keep());
            _back.Click += async (s, a) => await Back();
            SettingsEvents.Reloading += Update;
            Loc.Changed += Update;
            _timer.Tick += (s, a) => { if (Shell.OnScreen(this)) Update(); };
            _timer.Start();
            Shell.WhenShown(this, Update);
            Update();
        }

        // ---------- the buttons ----------

        async Task Acknowledge()
        {
            var s = _e.Settings;
            s.GpuPowerAck = _ack.IsChecked == true;
            ConfigService.Save(s);
            Log.Info("GPU power limit: risk box " + (s.GpuPowerAck ? "ticked" : "cleared, a raise is taken back"));
            _message.Text = "";
            // Also when nothing is there yet: a raise may be in preparation.
            if (!s.GpuPowerAck) await Back(); else Update();
        }

        async Task Prepare()
        {
            var p = _e.GpuPower;
            var f = p.Factory;
            int raise = _picked;
            if (f == null || raise == 0) return;
            uint max = f.MaxMw / 1000;
            // In dry run nothing is written; the answer says what would be.
            if (!_e.Settings.DryRun && MessageBox.Show(Loc.F("Raise the power limit of the NVIDIA GPU by {0} W, from {1} W to {2} W?", raise, max, max + raise) + Environment.NewLine + Environment.NewLine
                + Loc.T("This can damage the laptop. The raise starts when Windows restarts: save your work and choose Restart, not Shut down. It is then on trial and ends with the restart after that, unless you press 'Keep'."),
                Loc.T("GPU power limit"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            await Work(() => p.Stage(raise));
        }

        // One of the calls that read the driver. The answer is null or empty when the state line says it all.
        async Task Work(Func<Task<string>> call)
        {
            if (_working) return;
            _working = true;
            _message.Text = "";
            Update();
            try { _message.Text = await call() ?? ""; }
            finally { _working = false; }
            Update();
        }

        // Always possible, also while a call into the driver hangs. May wait for one, so never on the UI thread.
        async Task Back()
        {
            if (_goingBack) return;
            _goingBack = true;
            _message.Text = "";
            Update();
            try { await Task.Run(() => _e.GpuPower.TakeBackNow(null)); }
            catch (Exception ex) { Log.Error("GPU power limit, back to factory: " + ex); _message.Text = Loc.T("That did not work:") + " " + ex.Message; }
            finally { _goingBack = false; }
            Update();
        }

        // ---------- what is shown ----------

        static Visibility Shown(bool on) { return on ? Visibility.Visible : Visibility.Collapsed; }

        void Update()
        {
            var p = _e.GpuPower;
            var state = p.State;
            bool ack = _e.Settings.GpuPowerAck, on = state == GpuPowerState.Staged || state == GpuPowerState.Trial || state == GpuPowerState.Kept;
            // A raise that is still there is shown in any case, so it can be taken back.
            bool show = p.Active || p.RestartNeeded || !PcInfo.Desktop && GpuPowerRules.IsRtx50Laptop(GpuAdapters.Now.Names);
            _card.Visibility = Shown(show);
            if (!show) return;

            _ack.IsChecked = ack;
            _checkRow.Visibility = Shown(!on);
            _check.IsEnabled = ack && !_working && !p.Busy;
            var f = p.Factory;
            bool usable = f != null && (state == GpuPowerState.Off || state == GpuPowerState.Kept);
            bool wrong = !on && p.Reason.Length > 0;
            _found.Foreground = wrong ? Ui.Warn : Ui.Muted;
            _found.Text = _working && !on ? Loc.T("Working...")
                : state == GpuPowerState.Unsupported ? Loc.T("Not supported:") + " " + p.Reason + "."
                : wrong ? Loc.T("The graphics BIOS could not be used:") + " " + p.Reason + "."
                : f != null ? Loc.F("Factory values: highest limit {0} W, base power {1} W, default after a start {2} W.", f.MaxMw / 1000, f.BaseMw / 1000, f.DefaultMw / 1000)
                : ack ? Loc.T("Press 'Check this laptop' first. It says whether the graphics BIOS of this laptop can be used.") : "";

            _choice.Visibility = Shown(usable && ack && !_goingBack);
            if (usable && ack)
            {
                BuildRaises(f, p.KeptW, p.RaiseW);
                string no = _working ? null : p.BlockedBy();
                _blocked.Text = no ?? "";
                _prepare.IsEnabled = !_working && no == null && _picked > 0;
            }

            _state.Text = _goingBack ? Loc.T("Working...") : p.Status;
            _state.Foreground = p.RestartNeeded ? Ui.Warn : on ? Ui.Text : Ui.Muted;
            bool trial = state == GpuPowerState.Trial;
            _keep.Visibility = Shown(trial);
            string wait = trial && !_working ? p.KeepBlockedBy() : null;
            _keep.IsEnabled = trial && !_working && !_goingBack && wait == null;
            _keepWaits.Text = wait ?? "";
            _back.Visibility = _stateRow.Visibility = Shown(p.Active);
            _back.IsEnabled = !_goingBack;
        }

        // The raises that may be chosen now, without the one in use.
        void BuildRaises(GpuPowerTable f, int keptW, int raiseW)
        {
            int most = GpuPowerRules.MostNow(keptW);
            string key = Loc.Language + " " + f.MaxMw + " " + most + " " + raiseW;
            if (key == _built) return;
            _built = key;
            _raises.Children.Clear();
            var all = Enumerable.Range(1, most / GpuPowerRules.Step).Select(i => i * GpuPowerRules.Step).Where(x => x != raiseW).ToList();
            if (!all.Contains(_picked)) _picked = all.Where(x => x > raiseW).DefaultIfEmpty(all.LastOrDefault()).First();
            foreach (int raise in all)
            {
                var b = new RadioButton { Content = Loc.F("{0} W more: at most {1} W", raise, f.MaxMw / 1000 + raise), GroupName = "GpuPowerRaise", IsChecked = raise == _picked, Margin = new Thickness(0, 0, 20, 4) };
                b.Checked += (s, a) => _picked = raise;
                _raises.Children.Add(b);
            }
            _more.Visibility = Shown(most < GpuPowerRules.Most);
        }
    }
}
