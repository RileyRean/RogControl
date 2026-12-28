using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using RogControl.Models;
using RogControl.Services;

namespace RogControl
{
    // Automation: one table that says what the laptop does in each situation (power mode, refresh rate, energy saver, keyboard light), what each
    // power mode sets, and how RogControl recognises a situation. Everything typed or picked here waits for the bar at the
    // bottom (SettingsEvents.Collecting); the column of the situation the laptop is in now is marked.
    public class AutomationView : StackPanel
    {
        static readonly string[] BoostItems = { "Don't change", "Disabled", "Enabled", "Aggressive", "Efficient enabled", "Efficient aggressive" };
        static readonly string[] OvLabels = { "Don't change", "Best power efficiency", "Balanced", "Higher performance", "Best performance" };
        static readonly string[] OvValues = { "", "OVERLAY_SCHEME_MIN", "OVERLAY_SCHEME_NONE", "OVERLAY_SCHEME_HIGH", "OVERLAY_SCHEME_MAX" };
        static readonly string[] Heads = { PcInfo.Words("On battery", "On UPS"), "Weak charger", "Everyday", "Gaming", "Heavy work" };

        readonly MainWindow _w;
        readonly Engine _e;
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };

        // The table
        readonly Grid _table = new Grid();
        readonly Border _mark = new Border { Background = UiExtras.Br("#3A4049"), CornerRadius = new CornerRadius(8), Margin = new Thickness(2, 0, 2, 0) };
        readonly TextBlock[] _sub = new TextBlock[5];
        readonly CheckBox _swMode = Ui.Check("Power mode"), _swHz = Ui.Check("Refresh rate"), _swSaver = Ui.Check("Energy saver"), _swKb = Ui.Check("Keyboard light");
        readonly ComboBox[] _kb = { Cell(KeyboardLevels.Names), Cell(KeyboardLevels.Names), Cell(KeyboardLevels.Names), Cell(KeyboardLevels.Names), Cell(KeyboardLevels.Names) };
        readonly TextBlock _kbNote = Ui.Note("Keyboard light: a level you set with the keyboard's own keys stays until the situation changes. A game on battery keeps the light of the battery column.");
        readonly ComboBox _mBatt = Cell("Silent", "Same as plugged in"), _mLow = Cell("Silent", "Same as a strong charger"), _mIdle = Cell("Silent", "Balanced"),
            _mGame = Cell("Turbo", "Not detected"), _mHeavy = Cell("Turbo", "Not detected");
        readonly ComboBox[] _hz = { Cell(), Cell(), Cell(), Cell() };
        // The saved or picked rate per situation (0 = highest). The boxes show only rates the screen offers, so a saved rate it
        // does not have appears as the one used instead; the saved value stays until another one is picked.
        readonly int[] _hzWant = new int[4];
        string _hzItems = "";
        bool _hzFilling;
        readonly TextBlock _hzNote = Ui.Status();
        readonly TextBlock _hzHeavy = CellText("Same as everyday");
        readonly TextBlock[] _es = { CellText(""), CellText(""), CellText(""), CellText(""), CellText("") };
        readonly TextBlock _batteryNote = Ui.Note(PcInfo.Words("A game on battery stays in Silent, but gets Turbo's settings and the gaming refresh rate. A weak charger keeps its own refresh rate.", "A game on the UPS stays in Silent, but gets Turbo's settings and the gaming refresh rate."));
        // The same for a screen with one refresh rate.
        readonly TextBlock _batteryNoteOneHz = Ui.Note(PcInfo.Words("A game on battery stays in Silent, but gets Turbo's settings.", "A game on the UPS stays in Silent, but gets Turbo's settings."));
        readonly TextBlock _ultimateNote = Ui.Note("In Ultimate mode a weak charger does not change the refresh rate; games and unplugging still do.");
        readonly TextBlock _lowNote = Ui.Status();
        Expander _chargerFold, _saverFold;
        readonly TextBlock _state = new TextBlock { Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };

        // What each mode does
        readonly ComboBox _bSaver = Cell(BoostItems), _bBal = Cell(BoostItems), _bPerf = Cell(BoostItems);
        readonly ComboBox _oSaver = Cell(OvLabels), _oBal = Cell(OvLabels), _oPerf = Cell(OvLabels);
        readonly CheckBox _chkOverlay = Ui.Check("Windows power mode");
        readonly CheckBox _chkFw = Ui.Check("ASUS firmware mode");
        static readonly int[] Clocks = { 0, 1500, 2000, 2500, 3000, 3500, 4000, 4500, 5000 };
        static readonly int[] Shares = { 0, 25, 50, 75, 100 };
        readonly ComboBox[] _mhz = { Cell(), Cell(), Cell() }, _minCores = { Cell(), Cell(), Cell() }, _maxCores = { Cell(), Cell(), Cell() };
        readonly ComboBox _ccd = new ComboBox { MinWidth = 300 };
        readonly TextBlock _ccdState = Ui.Status();
        StackPanel _ccdBox;
        Border _gamesCard;
        readonly ComboBox _eco = Cell("On", "Switched off (Eco)");
        readonly CheckBox _chkBoostOv = Ui.Check("Also write boost and CPU limits into the Windows power mode itself (needed when the power mode overrides the plan)");
        readonly CheckBox _chkCap = Ui.Check("Limit the processor through Windows: cap the maximum processor state and set the energy preference");
        readonly TextBox _tbCapS = Ui.Number(), _tbEppS = Ui.Number(), _tbCapP = Ui.Number(), _tbEppP = Ui.Number();
        readonly TextBlock _check = Ui.Status();
        readonly Grid _modes = new Grid();
        Expander _ecoFold;
        readonly TextBlock _fwNote = Ui.Note("Experimental: the ASUS firmware mode is the same control G-Helper uses."),
            _ecoNote = Ui.Note(RyzenSmu.IsAmd() ? "Eco switches the NVIDIA GPU off in Silent and on again when a game starts; a game that is already running stays on the AMD graphics until you restart it. Eco is not possible in Ultimate GPU mode. It waits while a monitor is connected to the NVIDIA GPU. A monitor connected while the GPU is off stays dark until you pick Balanced or Turbo."
                : "Eco switches the NVIDIA GPU off in Silent and on again when a game starts; a game that is already running stays on the built-in graphics until you restart it. Eco is not possible in Ultimate GPU mode. It waits while a monitor is connected to the NVIDIA GPU. A monitor connected while the GPU is off stays dark until you pick Balanced or Turbo."),
            _ecoState = Ui.Status(),
            _makerNote = Ui.Note("The laptop's own power mode can follow Silent, Balanced and Turbo too. Switch it on in Tuning, Fans.");

        // Energy saver
        readonly CheckBox _chkEsSilent = Ui.Check("Only in Silent (off in Balanced and Turbo)");
        readonly TextBox _tbEsDelay = Ui.Number();
        readonly CheckBox _chkEsLoad = Ui.Check("Also keep it off during sustained load above");
        readonly TextBox _tbEsCpu = Ui.Number(), _tbEsGpu = Ui.Number();
        readonly CheckBox _chkVisual = Ui.Check("Together with energy saver turn off transparency and animation effects (your own settings come back when energy saver goes off)");

        // How a situation is recognised
        readonly TextBox _tbLowW = Ui.Number();
        readonly CheckBox _chkUsbC = Ui.Check("A USB-C charger always counts as weak (read from the ASUS firmware)");
        readonly CheckBox _chkFb = Ui.Check("If Windows does not report the wattage, detect a weak charger when the battery drains while plugged in");
        readonly CheckBox _chkFbGame = Ui.Check("...but never use that detection while a game is running", 24);
        readonly CheckBox _chkGpu = Ui.Check("GPU load above the threshold means Turbo");
        readonly TextBox _tbGpu = Ui.Number();
        readonly CheckBox _chkCpu = Ui.Check("Sustained CPU load above the threshold means Turbo (CPU-heavy games such as Stellaris)");
        readonly TextBox _tbCpu = Ui.Number(), _tbToIdle = Ui.Number(), _tbToPerf = Ui.Number();
        readonly CheckBox _chkNoCap = Ui.Check("In Silent, use Turbo's settings while a game or heavy work is running");
        // Without an NVIDIA GPU, 'High performance' is the faster one of the two.
        static readonly bool NoNvidia = GpuAdapters.Now.Nvidia == Support.No;
        readonly CheckBox _gamePref = Ui.Check(NoNvidia ? "Games use the faster GPU (Windows graphics preference). Saved at once." : "Games use the NVIDIA GPU (Windows graphics preference). Saved at once.");
        readonly TextBlock _gamePrefState = Ui.Status();
        StackPanel _gamePrefBox;
        readonly TextBlock _steamNote = Ui.Status();
        readonly TextBox _tbSteam = new TextBox { VerticalContentAlignment = VerticalAlignment.Center };
        readonly TextBox _tbFolders = Lines(80), _tbManual = Lines(80), _tbIgnore = Lines(80), _tbHeavy = Lines(140), _tbInstall = Lines(140);
        readonly CheckBox _chkGameLoad = Ui.Check("A program that draws hard in the front window is a game"), _chkHeavyLoad = Ui.Check("Any other program that works hard is heavy work");
        readonly TextBox _tbLoadGpu = Ui.Number(), _tbLoadCpu = Ui.Number();
        readonly StackPanel _found = new StackPanel(), _foundWork = new StackPanel();
        string _foundShown;
        readonly CheckBox _chkInstall = Ui.Check("Installations and updates do not switch to Turbo");
        readonly TextBox _tbInstalled = new TextBox { Height = 150, IsReadOnly = true, TextWrapping = TextWrapping.NoWrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        public AutomationView(MainWindow w)
        {
            _w = w;
            _e = w.Engine;
            Children.Add(BuildTable());
            Children.Add(BuildModes());
            Children.Add(BuildDetection());
            Children.Add(BuildGames());

            Load();
            SettingsEvents.Collecting += Collect;
            SettingsEvents.Reloading += Load;
            // The engine went back to Auto because the power manager was switched off.
            _e.ModeReset += () => Dispatcher.BeginInvoke(new Action(() => { _w.SetMode(_e.Mode); UpdateLive(); }));
            SystemCheck.Changed += () => Dispatcher.BeginInvoke(new Action(() => { ShowSupported(); UpdateLive(); }));
            ShowSupported();
            GpuPreference.Changed += () => Dispatcher.BeginInvoke(new Action(ShowGamePref));
            _timer.Tick += (s, a) => { if (Shell.OnScreen(this)) UpdateLive(); };
            _timer.Start();
            Shell.WhenShown(this, () =>
            {
                UpdateLive();
                // The rates the screen offers are otherwise read only while RogControl switches the refresh rate.
                Task.Run(() => { try { return _e.Display.ReadModes(); } catch { return false; } }).ContinueWith(t => Dispatcher.BeginInvoke(new Action(FillHz)));
            });
            UpdateLive();
        }

        // ---------- helpers ----------

        static ComboBox Cell(params string[] items)
        {
            var c = new ComboBox { Margin = new Thickness(8, 4, 8, 4), MinWidth = 0 };
            foreach (var i in items) c.Items.Add(i);
            return c;
        }

        static TextBlock CellText(string t)
        {
            return new TextBlock { Text = t, Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 8, 8, 8) };
        }

        static TextBox Lines(double height)
        {
            return new TextBox { Height = height, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }

        static List<string> Lines(TextBox t)
        {
            return t.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        }

        static string Join(IEnumerable<string> l) { return string.Join(Environment.NewLine, l); }

        // A unit or connecting word after a number box ("W", "%", "min").
        static TextBlock Unit(string t)
        {
            return new TextBlock { Text = t, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        }

        static TextBlock Label(string t)
        {
            return new TextBlock { Text = t, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 4) };
        }

        static void Put(Grid g, UIElement el, int row, int col)
        {
            Grid.SetRow(el, row);
            Grid.SetColumn(el, col);
            g.Children.Add(el);
        }

        static Border Line()
        {
            return new Border { Height = 1, Background = UiExtras.Br("#434953"), VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
        }

        static int PI(TextBox t, int def, int min, int max)
        {
            int v;
            if (!int.TryParse(t.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return def;
            return Math.Max(min, Math.Min(max, v));
        }

        // A typed number of minutes: 'NaN', 'Infinity' and other non-finite values keep the default; the result is 0..max.
        static double PD(TextBox t, double def, double max = 240)
        {
            double v;
            if (!double.TryParse(t.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) || double.IsNaN(v) || double.IsInfinity(v)) return def;
            return Math.Max(0, Math.Min(max, v));
        }

        static void SetBoost(ComboBox c, bool write, int value) { c.SelectedIndex = write ? Math.Max(0, Math.Min(4, value)) + 1 : 0; }

        // A value that is not in the list (set in settings.json or by a profile) shows as a 'Custom' item; it is
        // replaced or removed on every load, so an older custom value never stays in the list.
        static void SetOv(ComboBox c, string value)
        {
            string v = value ?? "";
            int idx = Array.IndexOf(OvValues, v);
            while (c.Items.Count > OvLabels.Length) c.Items.RemoveAt(c.Items.Count - 1);
            c.Tag = null;
            if (idx < 0)
            {
                c.Tag = v;
                c.Items.Add("Custom: " + v);
                idx = OvLabels.Length;
            }
            c.SelectedIndex = idx;
        }

        static string GetOv(ComboBox c)
        {
            int i = c.SelectedIndex;
            if (i >= 0 && i < OvValues.Length) return OvValues[i];
            return c.Tag as string ?? "";
        }

        // ---------- the table ----------

        Border BuildTable()
        {
            _table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(164) });
            for (int i = 0; i < 5; i++) _table.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < 5; i++) _table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = i == 0 ? 0 : 52 });
            Grid.SetRowSpan(_mark, 5);
            Grid.SetColumn(_mark, 3);
            _table.Children.Add(_mark);
            for (int r = 1; r < 5; r++) { var line = Line(); Grid.SetColumnSpan(line, 6); Put(_table, line, r, 0); }

            for (int i = 0; i < 5; i++)
            {
                _sub[i] = new TextBlock { Foreground = Ui.Muted, FontSize = 14, TextWrapping = TextWrapping.Wrap };
                var head = Ui.Stack(new TextBlock { Text = Heads[i], FontWeight = FontWeights.SemiBold, FontSize = 16 }, _sub[i]);
                head.Margin = new Thickness(16, 10, 8, 10);
                Put(_table, head, 0, i + 1);
            }
            int row = 1;
            foreach (var sw in new[] { _swMode, _swHz, _swSaver, _swKb })
            {
                sw.VerticalAlignment = VerticalAlignment.Center;
                sw.Click += (s, a) => UpdateLive();
                Put(_table, sw, row++, 0);
            }
            int col = 1;
            foreach (var c in new[] { _mBatt, _mLow, _mIdle, _mGame, _mHeavy }) { Label(c, "Power mode", Heads[col - 1]); Put(_table, c, 1, col++); }
            for (int i = 0; i < 4; i++) { Label(_hz[i], "Refresh rate", Heads[i]); Put(_table, _hz[i], 2, i + 1); }
            Put(_table, _hzHeavy, 2, 5);
            for (int i = 0; i < 5; i++) Put(_table, _es[i], 3, i + 1);
            for (int i = 0; i < 5; i++) { _kb[i].VerticalAlignment = VerticalAlignment.Center; Label(_kb[i], "Keyboard light", Heads[i]); Put(_table, _kb[i], 4, i + 1); }
            foreach (var c in new[] { _mBatt, _mLow, _mIdle, _mGame, _mHeavy }) { c.VerticalAlignment = VerticalAlignment.Center; c.SelectionChanged += (s, a) => ShowCells(); }
            for (int i = 0; i < 4; i++)
            {
                int k = i;
                _hz[i].VerticalAlignment = VerticalAlignment.Center;
                _hz[i].SelectionChanged += (s, a) =>
                {
                    var item = _hz[k].SelectedItem as ComboBoxItem;
                    if (_hzFilling || item == null) return;
                    _hzWant[k] = (int)item.Tag;
                    ShowHzNote();
                };
            }
            _chkEsSilent.Click += (s, a) => ShowCells();

            return Ui.Card(Ui.Stack(
                _table,
                _hzNote,
                _state,
                Now.Line(() => { _e.Display.ReadModes(); return new { Hz = _e.Display.CurrentHz, Saver = PowerNative.EnergySaverOn(), Light = SystemCheck.Now.KeyboardLevel == Support.No ? -2 : FnKeyHook.BacklightLevel }; },
                    v => Loc.F("refresh rate {0}, energy saver {1}", v.Hz > 1 ? v.Hz + " Hz" : Loc.T("not reported"), Loc.T(v.Saver == null ? "not reported" : v.Saver == true ? "on" : "off"))
                        + (v.Light == -2 ? "" : ", " + (v.Light < 0 ? Loc.T("keyboard light not reported") : Loc.F("keyboard light {0} (last set)", Loc.T(KeyboardLevels.Name(v.Light))))), 3),
                _batteryNote,
                _batteryNoteOneHz,
                _ultimateNote,
                _kbNote,
                _saverFold = Ui.Advanced(Ui.Stack(
                    Ui.Row("Turn it on after a game ends (also after RogControl starts)", _tbEsDelay, Unit("min")),
                    _chkEsSilent,
                    _chkEsLoad,
                    Indent(Ui.Row("CPU", _tbEsCpu, Unit("%"), Unit("or GPU"), _tbEsGpu, Unit("%"))),
                    _chkVisual,
                    Now.Line(VisualEffects.Read, v => Loc.F("transparency {0}, animations {1}", Loc.T(v.Transparency != 0 ? "on" : "off"), Loc.T(v.ClientAnimation && v.MinAnimate != 0 ? "on" : v.ClientAnimation || v.MinAnimate != 0 ? "partly on" : "off")), 5, 50),
                    Ui.Note("Energy saver is the Windows one. Plugged in, it needs Windows 11 24H2 or later. If you switch it by hand, RogControl leaves it until the next change. RogControl sets the power plan's energy saver threshold to 100% (always on) or 0% (off) and turns the switch in Quick Settings with it.")),
                    "Energy saver details")));
        }

        static Panel Indent(Panel row) { row.Margin = new Thickness(50, 0, 0, 4); return row; }

        static void Label(ComboBox c, string what, string where) { AutomationProperties.SetName(c, what + ", " + where); }

        // Only the refresh rates the screen in use offers. While they are not known, the saved values.
        void FillHz()
        {
            // The service replaces its list, it never edits it.
            var rates = _e.Display.Rates;
            string key = (rates.Count > 0 ? string.Join(",", rates) : "saved " + string.Join(",", _hzWant)) + "/" + Loc.Language;
            if (key != _hzItems)
            {
                _hzItems = key;
                _hzFilling = true;
                try
                {
                    foreach (var c in _hz)
                    {
                        c.Items.Clear();
                        c.Items.Add(new ComboBoxItem { Content = Loc.T("Highest"), Tag = 0 });
                        foreach (int r in SupportRules.Choices(rates, _hzWant)) c.Items.Add(new ComboBoxItem { Content = r + " Hz", Tag = r });
                    }
                }
                finally { _hzFilling = false; }
                PickHz();
            }
        }

        // Selects what stands for the saved values.
        void PickHz()
        {
            _hzFilling = true;
            try
            {
                for (int i = 0; i < 4; i++)
                {
                    int shown = SupportRules.Shown(_e.Display.Rates, _hzWant[i]);
                    _hz[i].SelectedItem = _hz[i].Items.OfType<ComboBoxItem>().FirstOrDefault(x => (int)x.Tag == shown);
                }
            }
            finally { _hzFilling = false; }
            ShowHzNote();
        }

        void ShowHzNote()
        {
            var rates = _e.Display.Rates;
            var missing = rates.Count == 0 ? new List<int>() : _hzWant.Where(x => x > 0 && !rates.Contains(x)).Distinct().OrderByDescending(x => x).ToList();
            // With only one rate the row is hidden, so there is nothing to explain.
            _hzNote.Text = SupportRules.Switching(rates) == Support.No ? ""
                : missing.Count > 0 ? Loc.F("This screen does not offer {0} Hz, so the table shows the rate used instead. The saved choice is kept for a screen that has it.", string.Join(", ", missing))
                : "";
        }

        // Hides the rows and settings for parts this laptop does not have (Services/SystemCheck.cs). Hidden controls keep their
        // values, so Collect writes them back unchanged.
        void ShowSupported()
        {
            var c = SystemCheck.Now;
            // Energy saver cannot work on a desktop before Windows 11 24H2.
            var saver = EnergySaverRules.CannotWork(PowerNative.EnergySaverWorksOnAc, c.Battery, PcInfo.Desktop) ? Support.No : Support.Yes;
            RowShown(_table, 2, c.RateSwitching);
            RowShown(_table, 3, saver);
            RowShown(_table, 4, c.KeyboardLevel);
            Shown(_saverFold, saver);
            _makerNote.Visibility = c.MakerModes == Support.Yes ? Visibility.Visible : Visibility.Collapsed;
            Shown(_kbNote, c.KeyboardLevel);
            RowShown(_modes, 4, c.FirmwareMode);
            RowShown(_modes, 5, c.Eco);
            Shown(_fwNote, c.FirmwareMode);
            Shown(_ecoNote, c.Eco);
            Shown(_ecoFold, c.Eco);
            Shown(_chkUsbC, ChargerService.Slim ? Support.No : c.ChargerType);
            var gpus = GpuAdapters.Now;
            Shown(_gamePrefBox, GpuRules.CanChoose(PcInfo.Desktop, gpus.Nvidia, gpus.Others) ? Support.Yes : Support.No);
            ShowGamesCard();
            // Without a battery neither of the first two situations can come up. After the rows: hidden wins.
            Shown(_batteryNote, c.RateSwitching == Support.No ? Support.No : c.Battery);
            Shown(_batteryNoteOneHz, c.RateSwitching == Support.No ? c.Battery : Support.No);
            Shown(_ultimateNote, c.RateSwitching == Support.Yes && c.Mux == Support.Yes ? Support.Yes : Support.No);
            // The battery of a desktop is a UPS, which has no charger.
            var charger = PcInfo.Desktop ? Support.No : c.Battery;
            Shown(_chargerFold, charger);
            for (int col = 1; col <= 2; col++)
            {
                var there = col == 1 ? c.Battery : charger;
                _table.ColumnDefinitions[col].Width = there == Support.No ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
                foreach (UIElement el in _table.Children)
                    if (el != _mark && Grid.GetColumn(el) == col) Shown(el, there == Support.No || (Grid.GetRow(el) == 2 && c.RateSwitching == Support.No) || (Grid.GetRow(el) == 3 && saver == Support.No) || (Grid.GetRow(el) == 4 && c.KeyboardLevel == Support.No) ? Support.No : Support.Yes);
            }
        }

        static void Shown(UIElement el, Support s) { el.Visibility = s == Support.No ? Visibility.Collapsed : Visibility.Visible; }

        static void RowShown(Grid g, int row, Support s)
        {
            g.RowDefinitions[row].MinHeight = s == Support.No ? 0 : 52;
            foreach (UIElement el in g.Children) if (Grid.GetRow(el) == row) Shown(el, s);
        }

        // The cells that follow from others: what energy saver does, and which cells count at all.
        void ShowCells()
        {
            bool mode = _swMode.IsChecked == true, hz = _swHz.IsChecked == true, es = _swSaver.IsChecked == true;
            foreach (var c in new[] { _mBatt, _mLow, _mIdle, _mGame, _mHeavy }) c.IsEnabled = mode;
            for (int i = 0; i < 4; i++) _hz[i].IsEnabled = hz;
            // Without the weak charger rule its refresh rate is not used either.
            _hz[1].IsEnabled = hz && _mLow.SelectedIndex == 0;
            _hzHeavy.Opacity = hz ? 1 : 0.45;
            foreach (var c in _kb) c.IsEnabled = _swKb.IsChecked == true;
            bool silentOnly = _chkEsSilent.IsChecked == true;
            Func<ComboBox, bool> saves = c => !silentOnly || c.SelectedIndex == 0 || (c != _mIdle && _mIdle.SelectedIndex == 0);
            string[] t = { saves(_mBatt) ? "On" : "Off", saves(_mLow) ? "On" : "Off", saves(_mIdle) ? "On" : "Off", "Off", "Off" };
            // Older Windows versions have energy saver only on battery.
            if (SystemCheck.Now.SaverOnAc == Support.No) for (int i = 1; i < 3; i++) if (t[i] == "On") t[i] = "Needs Windows 11 24H2";
            for (int i = 0; i < 5; i++) { _es[i].Text = Loc.T(es ? t[i] : "Left to Windows"); _es[i].Foreground = es ? Ui.Text : Ui.Muted; }
        }

        void UpdateLive()
        {
            try
            {
                FillHz();
                ShowCells();
                ShowCcd();
                ShowFound();
                var now = NowText.Now(_e);
                Grid.SetColumn(_mark, (int)now + 1);
                bool slim = ChargerService.Slim;
                int limit = ChargerRules.Limit(PI(_tbLowW, 120, 10, 400), slim);
                string low = Loc.F("under {0} W", limit);
                _lowNote.Text = slim ? Loc.F("This laptop has no separate GPU, so its USB-C charger is the normal one and does not count as weak by itself. The limit in use is {0} W.", limit) : "";
                for (int i = 0; i < 5; i++)
                {
                    bool here = i == (int)now;
                    _sub[i].Text = here ? Loc.T("Now") : i == 1 ? low : i == 2 && SystemCheck.Now.Battery != Support.No ? Loc.T("plugged in") : "";
                    _sub[i].Foreground = here ? Ui.ModeText(_e.Power.Current) : Ui.Muted;
                    _sub[i].FontWeight = here ? FontWeights.SemiBold : FontWeights.Normal;
                }
                string eco = _e.Power.EcoBlocked;
                _ecoState.Text = eco == null ? "" : Loc.F("Eco waits, the NVIDIA GPU stays on: {0}.", Loc.T(eco));
                string mode = NowText.ModeName(_e);
                _state.Text = NowText.ByHand(_e)
                    ? Loc.F("You picked {0} yourself, so the power mode row waits. Pick Auto on Home to use it again.", mode)
                    : Loc.F("Now: {0}.", mode) + " " + NowText.Why(_e) + " " + NowText.Next(_e);
            }
            catch (Exception ex) { Log.Debug("Automation view: " + ex.Message); }
        }

        // ---------- what each mode does ----------

        Border BuildModes()
        {
            var grid = _modes;
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
            for (int i = 0; i < 4; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (int r = 0; r < 6; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = r == 0 ? 0 : 52 });
            for (int r = 1; r < 6; r++) { var line = Line(); Grid.SetColumnSpan(line, 5); Put(grid, line, r, 0); }
            NowColumn(grid, 5, new TextBlock { Text = "Now", FontWeight = FontWeights.SemiBold, FontSize = 16, Margin = new Thickness(16, 6, 8, 10) }, ModesNow);
            var states = new[] { PState.Saver, PState.Balanced, PState.Performance };
            for (int i = 0; i < 3; i++)
            {
                var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 6, 8, 10) };
                head.Children.Add(Ui.ModeMark(states[i]));
                head.Children.Add(new TextBlock { Text = Ui.ModeName(states[i]), FontWeight = FontWeights.SemiBold, FontSize = 16 });
                Put(grid, head, 0, i + 1);
            }
            _chkOverlay.VerticalAlignment = _chkFw.VerticalAlignment = VerticalAlignment.Center;
            Put(grid, new TextBlock { Text = "CPU boost", VerticalAlignment = VerticalAlignment.Center }, 1, 0);
            ModeRow(grid, 2, "Highest CPU clock", _mhz);
            Put(grid, _chkOverlay, 3, 0);
            Put(grid, _chkFw, 4, 0);
            Put(grid, new TextBlock { Text = "NVIDIA GPU", VerticalAlignment = VerticalAlignment.Center }, 5, 0);
            var boosts = new[] { _bSaver, _bBal, _bPerf };
            var ovs = new[] { _oSaver, _oBal, _oPerf };
            var fw = new TextBlock[3];
            for (int i = 0; i < 3; i++)
            {
                Label(boosts[i], "CPU boost", Ui.ModeName(states[i]));
                Label(ovs[i], "Windows power mode", Ui.ModeName(states[i]));
                boosts[i].VerticalAlignment = ovs[i].VerticalAlignment = VerticalAlignment.Center;
                Put(grid, boosts[i], 1, i + 1);
                Put(grid, ovs[i], 3, i + 1);
                fw[i] = CellText(Ui.ModeName(states[i]));
                Put(grid, fw[i], 4, i + 1);
            }
            Label(_eco, "NVIDIA GPU", "Silent");
            _eco.VerticalAlignment = VerticalAlignment.Center;
            Put(grid, _eco, 5, 1);
            Put(grid, CellText("On"), 5, 2);
            Put(grid, CellText("On"), 5, 3);
            // Core parking, in the fold-out.
            var parking = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            parking.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
            for (int i = 0; i < 4; i++) parking.ColumnDefinitions.Add(new ColumnDefinition());
            for (int r = 0; r < 3; r++) parking.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i < 3; i++) Put(parking, new TextBlock { Text = Ui.ModeName(states[i]), Foreground = Ui.Muted, Margin = new Thickness(16, 0, 8, 2) }, 0, i + 1);
            ModeRow(parking, 1, "Cores awake at least", _minCores);
            ModeRow(parking, 2, "Cores used at most", _maxCores);
            NowColumn(parking, 2, new TextBlock { Text = "Now", Foreground = Ui.Muted, Margin = new Thickness(16, 0, 8, 2) }, () => new[] { WindowsPower.MinCores, WindowsPower.MaxCores }.Select(x => InUse(WindowsPower.Read(x[0]))).Select(v => (Func<string>)(() => v == null ? null : v + " %")).ToArray());
            _chkOverlay.Checked += (s, a) => { foreach (var o in ovs) o.IsEnabled = true; };
            _chkOverlay.Unchecked += (s, a) => { foreach (var o in ovs) o.IsEnabled = false; };
            foreach (var o in ovs) o.IsEnabled = false;
            _chkFw.Checked += (s, a) => { foreach (var t in fw) t.Opacity = 1; };
            _chkFw.Unchecked += (s, a) => { foreach (var t in fw) t.Opacity = 0.45; };
            foreach (var t in fw) t.Opacity = 0.45;

            var reapply = new Button { Content = "Re-apply power now" };
            reapply.Click += (s, a) => { _e.ReapplyPower(); _check.Text = Loc.T("Re-applying power settings") + " " + DateTime.Now.ToString("HH:mm:ss"); Log.Info("Re-applying power settings now"); };
            var check = new Button { Content = "Check boost in Windows" };
            check.Click += async (s, a) =>
            {
                _check.Text = Loc.T("Reading from Windows...");
                try { _check.Text = await Task.Run(() => _e.Power.BoostReadback()); }
                catch (Exception ex) { _check.Text = "Failed: " + ex.Message; }
            };
            _ecoFold = Ui.Advanced(new EcoHelpers(_w), "Before Eco switches the NVIDIA GPU off");
            return Ui.Card(Ui.Stack(
                Ui.Title("What each mode does"),
                grid,
                Ui.Note("'Don't change' leaves the Windows value alone."),
                Ui.Advanced(new BoostChoices(), "What each CPU boost choice does"),
                Ui.Note(RyzenSmu.IsAmd() ? "A lower highest clock keeps the processor cooler and quieter and costs some speed. If Silent uses Turbo's settings in games (switch below), that includes this clock. A Curve Optimizer test runs without these limits."
                    : "A lower highest clock keeps the processor cooler and quieter and costs some speed. If Silent uses Turbo's settings in games (switch below), that includes this clock."),
                _chkNoCap,
                _fwNote,
                _makerNote,
                _ecoNote,
                _ecoState,
                Ui.Advanced(Ui.Stack(
                    _chkBoostOv,
                    _chkCap,
                    Ui.Note("A CPU limit slows the whole PC, so leave it off unless you need it. It does not touch the CPU power limits in Tuning."),
                    Ui.Row("Silent: maximum processor state", _tbCapS, Unit("%")),
                    Ui.Row("Silent: energy preference (100 = efficiency)", _tbEppS),
                    Ui.Row("Balanced and Turbo: maximum processor state", _tbCapP, Unit("%")),
                    Ui.Row("Balanced and Turbo: energy preference (0 = performance)", _tbEppP),
                    Now.Line(() => new { Max = InUse(PowerNative.Read("SCHEME_CURRENT", "SUB_PROCESSOR", "PROCTHROTTLEMAX")), Epp = InUse(PowerNative.Read("SCHEME_CURRENT", "SUB_PROCESSOR", "PERFEPP")) },
                        v => v.Max == null && v.Epp == null ? null : Loc.F("maximum processor state {0}, energy preference {1}", v.Max == null ? Loc.T("not reported") : v.Max + " %", v.Epp == null ? Loc.T("not reported") : v.Epp.ToString())),
                    Ui.Section("Core parking"),
                    Ui.Note("Windows puts idle cores to sleep. Keeping more awake can help against short stutters and uses more power; using fewer saves power and makes heavy work slower."),
                    parking),
                    "Boost details, Windows CPU limits and core parking"),
                _ecoFold,
                Ui.Buttons(reapply, check),
                _check));
        }

        static string Percent(double v) { return double.IsNaN(v) ? null : v.ToString("0", CultureInfo.InvariantCulture) + " %"; }

        // The value of a Windows power plan setting for the power source in use.
        int? InUse(int[] v) { return v == null ? (int?)null : _e.Battery.Present && !_e.Battery.OnAc ? v[1] : v[0]; }

        // The last column of a table: what is set now, whatever set it. read returns one text per row, made on the UI thread.
        static void NowColumn(Grid g, int rows, TextBlock head, Func<Func<string>[]> read)
        {
            int col = g.ColumnDefinitions.Count - 1;
            Put(g, head, 0, col);
            var cells = new TextBlock[rows];
            for (int i = 0; i < rows; i++)
            {
                cells[i] = CellText("Checking...");
                cells[i].Foreground = Ui.Text;
                Put(g, cells[i], i + 1, col);
            }
            Now.Watch(g, read, v => { for (int i = 0; i < rows; i++) cells[i].Text = v[i]() ?? Loc.T("not reported"); });
        }

        // The rows of the table 'What each mode does'.
        Func<string>[] ModesNow()
        {
            int? boost = InUse(PowerNative.Read("SCHEME_CURRENT", "SUB_PROCESSOR", "PERFBOOSTMODE")), clock = InUse(WindowsPower.Read(WindowsPower.MaxClock[0]));
            string mode = PowerNative.PowerModeName();
            bool open = _e.Acpi.TryOpen();
            string firmware = open ? NowRules.FirmwareMode(_e.Acpi.GetMode()) : null;
            int eco = open ? _e.Acpi.DeviceGet(AsusAcpi.DEV_GPU_ECO) : -1;
            return new Func<string>[]
            {
                () => boost == null ? null : Loc.T(BoostModes.Name(boost.Value)),
                () => clock == null ? null : clock == 0 ? Loc.T("No limit") : clock + " MHz",
                () => Loc.T(mode),
                () => Loc.T(firmware),
                () => eco < 0 ? null : Loc.T(eco == 1 ? "Switched off (Eco)" : "On")
            };
        }

        static void ModeRow(Grid g, int row, string name, ComboBox[] cells)
        {
            Put(g, new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center }, row, 0);
            for (int i = 0; i < 3; i++)
            {
                Label(cells[i], name, new[] { "Silent", "Balanced", "Turbo" }[i]);
                cells[i].VerticalAlignment = VerticalAlignment.Center;
                Put(g, cells[i], row, i + 1);
            }
        }

        // Fills a box with the values, and with the saved one when it is not among them (settings.json, a profile).
        static void Pick(ComboBox c, int[] values, int saved, Func<int, string> text)
        {
            c.Items.Clear();
            foreach (int v in values.Concat(new[] { saved }).Distinct().OrderBy(x => x)) c.Items.Add(new ComboBoxItem { Content = text(v), Tag = v });
            c.SelectedItem = c.Items.OfType<ComboBoxItem>().First(x => (int)x.Tag == saved);
        }

        static int Picked(ComboBox c, int saved) { var i = c.SelectedItem as ComboBoxItem; return i == null ? saved : (int)i.Tag; }

        static string ShareText(int v)
        {
            int n = CpuTopology.Cores.Count;
            return v == 0 ? Loc.T("Don't change") : v + " % (" + Loc.F("{0} of {1}", Math.Max(1, (int)Math.Ceiling(n * v / 100.0)), n) + ")";
        }

        // 'CCD 0: cores 1-8', with what sets it apart.
        static string CcdText(int choice)
        {
            if (choice == 0) return Loc.T("All cores (Windows decides)");
            var cores = CpuTopology.Cores.Where(x => x.Ccd == choice - 1).Select(x => x.Index + 1).ToList();
            if (cores.Count == 0) return "CCD " + (choice - 1);
            string t = "CCD " + (choice - 1) + ": " + Loc.F("cores {0}-{1}", cores.Min(), cores.Max());
            if (CpuTopology.BigCacheCcd == choice - 1) return t + ", " + Loc.T("more cache");
            var rank = PreferredCores.SchedulingClass();
            var ranks = CpuTopology.Ccds.Select(d => CpuTopology.Cores.Where(x => x.Ccd == d.Index && rank.ContainsKey(x.Threads[0])).Select(x => rank[x.Threads[0]]).ToList()).ToList();
            return CcdRules.Preferred(ranks) == choice - 1 ? t + ", " + Loc.T("preferred by Windows") : t;
        }

        void ShowCcd()
        {
            _ccdBox.Visibility = GameCcd.Available ? Visibility.Visible : Visibility.Collapsed;
            ShowGamesCard();
            _ccdState.Text = !_e.Settings.GameDetectionEnabled && _e.Settings.GameCcd > 0 ? Loc.T("Game detection is off, so no game is set.") : GameCcd.Status;
        }

        // ---------- how a situation is recognised ----------

        Border BuildDetection()
        {
            var rescan = new Button { Content = "Rescan Steam games", ToolTip = "Looks in the Steam folder typed above" };
            var rescanStatus = Ui.Status();
            var installedFold = Ui.Advanced(_tbInstalled, "Installed Steam games found (read-only)");
            rescan.Click += async (s, a) =>
            {
                // Scans the folder as typed, without saving it; detection uses it only after Apply. When it is the saved
                // folder the detector is refreshed as well.
                string typed = _tbSteam.Text.Trim();
                bool saved = string.Equals(typed, (_e.Settings.SteamPath ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
                rescan.IsEnabled = false;
                rescanStatus.Text = "Scanning " + (typed.Length == 0 ? "(no Steam folder)" : typed) + "...";
                try
                {
                    List<string> games;
                    if (saved) { var st = _e.Settings; await Task.Run(() => _e.Games.Configure(st, true)); games = _e.Games.Installed; }
                    else games = await Task.Run(() => { List<string> r, g; GameDetector.ScanSteam(typed, out r, out g); return g; });
                    ShowInstalled(games);
                    installedFold.IsExpanded = true;
                    rescanStatus.Text = games.Count + (games.Count == 1 ? " game" : " games") + " found " + DateTime.Now.ToString("HH:mm:ss")
                        + (saved ? "" : ". This folder is not saved yet: press Apply at the bottom to use it for game detection.");
                }
                catch (Exception ex) { rescanStatus.Text = "Scan failed: " + ex.Message; }
                finally { rescan.IsEnabled = true; }
            };

            var resetHeavy = new Button { Content = "Default heavy-work list" };
            resetHeavy.Click += (s, a) => _tbHeavy.Text = Join(AppSettings.DefaultHeavy());
            var resetInstall = new Button { Content = "Default installation list" };
            resetInstall.Click += (s, a) => _tbInstall.Text = Join(AppSettings.DefaultInstall());

            _chargerFold = Ui.Advanced(Ui.Stack(
                Ui.Row("A charger counts as weak below", _tbLowW, Unit("W")),
                _lowNote,
                Now.Line(() => _e.ChargerNow, c => !c.OnAc ? Loc.T("no charger connected") : (c.Watts > 0 ? c.Watts.ToString("0", CultureInfo.InvariantCulture) + " W" : Loc.T("wattage not reported")) + ", " + Loc.T(c.IsLow ? "counts as weak" : "counts as strong"), 3),
                _chkUsbC,
                _chkFb,
                _chkFbGame),
                "Weak charger");
            return Ui.Card(Ui.Stack(
                Ui.Title("How a situation is recognised"),
                _chargerFold,
                Ui.Advanced(Ui.Stack(
                    Ui.Note("Games from Steam, Epic, GOG, Xbox, Riot, Ubisoft, EA, Rockstar, Battle.net and Tarkov are found by their folder. A program in the list below always counts as a game while it runs."),
                    Label("Steam folder"),
                    _tbSteam,
                    _steamNote,
                    Ui.Buttons(rescan),
                    rescanStatus,
                    Label("Games added by hand (one per line, without .exe, for example stellaris)"),
                    _tbManual,
                    Label("Extra game folders (one per line: Epic, GOG and so on)"),
                    _tbFolders,
                    Label("Ignored programs (never count as a game, for example Wallpaper Engine)"),
                    _tbIgnore,
                    installedFold),
                    "Which programs are games"),
                Ui.Advanced(Ui.Stack(
                    Ui.Note("Benchmarks, rendering, encoding and stress tests. While one of these runs, Auto uses Turbo and energy saver stays off, like for a game. One program per line, without .exe; a name ending in * matches every name that starts with it."),
                    _tbHeavy,
                    Ui.Buttons(resetHeavy)),
                    "Heavy work"),
                Ui.Advanced(Ui.Stack(
                    Ui.Note("For programs that are on none of the lists. RogControl looks at what each program uses, not at its name."),
                    _chkGameLoad,
                    _chkHeavyLoad,
                    Ui.Row("Hard means for a minute at least", _tbLoadGpu, Unit("% of the GPU or"), _tbLoadCpu, Unit("% of the processor")),
                    Now.Line(() => _e.Games.HeavyByLoad, n => n ?? Loc.T("no heavy work noticed by its load"), 3),
                    Ui.Note("A game is remembered and counts from its next start on as soon as it runs, however light it is. The refresh rate also changes only from the next start on, so the screen does not blink while you play. Heavy work is remembered too and then counts after about 20 seconds of load, but only while it works and for a minute after. It changes nothing on battery, or while you have picked Silent yourself."),
                    Ui.Note("Browsers, video players, calls, launchers, archivers and Windows itself never count. During an installation the processor load does not count."),
                    Ui.Section("Games found by their load"),
                    _found,
                    Ui.Section("Heavy work found by its load"),
                    _foundWork),
                    "Programs noticed by their load"),
                Ui.Advanced(Ui.Stack(
                    _chkInstall,
                    Ui.Note("While one of these works, Auto ignores the processor load and stays in your everyday mode. Energy saver stays off, so it does not lag. A game, heavy work or graphics load still means Turbo."),
                    Ui.Note("One program per line, without .exe: x* starts with, *x ends with, *x* contains. A listed program counts only while it works (5 % of one CPU core or 2 MB/s of disk) and for one minute after, because installer services stay loaded after they finish."),
                    _tbInstall,
                    Ui.Buttons(resetInstall)),
                    "Installations and updates"),
                Ui.Advanced(Ui.Stack(
                    _chkGpu,
                    Indent(Ui.Row("GPU load threshold", _tbGpu, Unit("%"))),
                    Now.Line(() => _e.Power.GpuAverage, Percent, 2, 50),
                    _chkCpu,
                    Indent(Ui.Row("CPU load threshold", _tbCpu, Unit("%"))),
                    Now.Line(() => _e.Power.CpuAverage, Percent, 2, 50),
                    Ui.Row("Go to Turbo after the load starts", _tbToPerf, Unit("min")),
                    Ui.Row("Leave Turbo after the load is gone", _tbToIdle, Unit("min"))),
                    "Sustained load and delays")));
        }

        // ---------- games ----------

        // What a detected game gets, whatever the mode.
        Border BuildGames()
        {
            _gamePref.Click += (s, a) =>
            {
                var st = _e.Settings;
                st.GameGpuPreference = _gamePref.IsChecked == true;
                ConfigService.Save(st);
                Log.Info("Games use the NVIDIA GPU (Windows graphics preference): " + (st.GameGpuPreference ? "on" : "off, earlier values are put back"));
                ShowGamePref();
            };

            _gamePrefBox = Ui.Stack(
                Ui.Section(NoNvidia ? "Games and the faster GPU" : "Games and the NVIDIA GPU"),
                _gamePref,
                _gamePrefState,
                Ui.Note("Each detected game gets 'High performance' in the Windows graphics settings, the same setting Windows writes. It counts from the next start of the game. RogControl writes each game once; if you change a game's setting in Windows afterwards, your choice stays. Switching this off puts back the values from before."));

            _ccdBox = Ui.Stack(
                Ui.Section("Games on one part of the processor"),
                Ui.Row("Games run on", _ccd),
                _ccdState,
                Ui.Note("Your processor is built from separate groups of cores (CCDs), each with its own cache. A game that stays on one of them can run smoother; one that needs more cores than that can get slower. Try both and compare with the FPS counter in History, Graphs. After Apply it also counts for a running game, and it ends with the game."));

            return _gamesCard = Ui.Card(Ui.Stack(
                Ui.Title("Games"),
                _gamePrefBox,
                _ccdBox));
        }

        // With one GPU and with one group of cores there is nothing to choose.
        void ShowGamesCard()
        {
            _gamesCard.Visibility = _gamePrefBox.Visibility == Visibility.Visible || _ccdBox.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        }

        // The remembered programs, except those that are on the ignored programs by now (also when that is not applied yet).
        void ShowFound()
        {
            var ignored = new HashSet<string>(Lines(_tbIgnore).Select(ProcessPattern.Clean), StringComparer.OrdinalIgnoreCase);
            var all = FoundGames.All().Where(g => !ignored.Contains(g.Name)).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            string shown = Loc.Language + "|" + string.Join("|", all.Select(g => g.Work + g.Path));
            if (shown == _foundShown) return;
            _foundShown = shown;
            FillFound(_found, all.Where(g => !g.Work).ToList(), "Not a game");
            FillFound(_foundWork, all.Where(g => g.Work).ToList(), "Not heavy work");
        }

        void FillFound(StackPanel box, List<FoundGame> programs, string button)
        {
            box.Children.Clear();
            foreach (var g in programs)
            {
                string name = g.Name;
                var not = new Button { Content = Loc.T(button), ToolTip = Loc.F("Adds {0} to the ignored programs. Counts after Apply.", name), Margin = new Thickness(0, 0, 10, 0) };
                AutomationProperties.SetName(not, Loc.T(button) + ": " + name);
                not.Click += (o, a) => { _tbIgnore.Text = Join(Lines(_tbIgnore).Concat(new[] { name }).ToList()); ShowFound(); };
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
                row.Children.Add(not);
                row.Children.Add(new TextBlock { Text = name, ToolTip = g.Path, VerticalAlignment = VerticalAlignment.Center });
                box.Children.Add(row);
            }
            if (programs.Count == 0) box.Children.Add(Ui.Note(Loc.T("None yet.")));
        }

        void ShowInstalled(List<string> games = null)
        {
            games = games ?? _e.Games.Installed;
            string saved = (_e.Settings.SteamPath ?? "").Trim(), used = GameDetector.SteamFolder(saved);
            _steamNote.Text = used == saved ? "" : Loc.F("The saved folder does not exist, so RogControl uses the one Steam is installed in: {0}", used);
            _tbInstalled.Text = games.Count == 0 ? Loc.T("None found - check the Steam folder path") : Join(games);
        }

        void ShowGamePref()
        {
            var s = _e.Settings;
            _gamePref.IsChecked = s.GameGpuPreference;
            string st = GpuPreference.Status;
            _gamePrefState.Text = st.Length > 0 ? st
                : Loc.T(s.GameGpuPreference ? (s.GameDetectionEnabled ? "Set when a detected game runs." : "Game detection is off, so no game is set.")
                : NoNvidia ? "Off: Windows decides which GPU a game uses." : "Off: Windows (or the NVIDIA app) decides which GPU a game uses.");
        }

        // ---------- load and collect ----------

        void Load()
        {
            var s = _e.Settings;
            var ci = CultureInfo.InvariantCulture;
            _swMode.IsChecked = s.PowerManagerEnabled; _swHz.IsChecked = s.DisplayEnabled; _swSaver.IsChecked = s.UseEnergySaver; _swKb.IsChecked = s.KbLevelAuto;
            var light = KeyboardLevels.Of(s);
            for (int i = 0; i < 5; i++) _kb[i].SelectedIndex = KeyboardLevels.Fit(light[i]) + 1;
            _mBatt.SelectedIndex = s.SaverOnBattery ? 0 : 1; _mLow.SelectedIndex = s.SaverOnLowCharger ? 0 : 1;
            _mIdle.SelectedIndex = string.Equals(s.AutoIdleProfile, "balanced", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            _mGame.SelectedIndex = s.GameDetectionEnabled ? 0 : 1; _mHeavy.SelectedIndex = s.HeavyAppDetection ? 0 : 1;
            _hzWant[0] = Math.Max(0, s.HzOnBattery); _hzWant[1] = Math.Max(0, s.HzLowCharger); _hzWant[2] = Math.Max(0, s.HzNormal); _hzWant[3] = Math.Max(0, s.HzGaming);
            FillHz();
            PickHz();

            SetBoost(_bSaver, s.SaverBoostWrite, s.SaverBoostMode);
            SetBoost(_bBal, s.BalancedBoostWrite, s.BalancedBoostMode);
            SetBoost(_bPerf, s.PerformanceBoostWrite, s.PerformanceBoostMode);
            SetOv(_oSaver, s.SaverOverlay); SetOv(_oBal, s.BalancedOverlay); SetOv(_oPerf, s.PerformanceOverlay);
            _chkOverlay.IsChecked = s.UseOverlay; _chkBoostOv.IsChecked = s.WriteBoostToOverlay;
            _chkFw.IsChecked = s.FirmwareModeEnabled;
            _eco.SelectedIndex = s.EcoInSaver ? 1 : 0;
            _chkCap.IsChecked = s.SaverCpuCap;
            _tbCapS.Text = s.SaverMaxCpuPercent.ToString(ci); _tbEppS.Text = s.SaverEpp.ToString(ci);
            _tbCapP.Text = s.PerformanceMaxCpuPercent.ToString(ci); _tbEppP.Text = s.PerformanceEpp.ToString(ci);

            int[] mhz = { s.SaverMaxMhz, s.BalancedMaxMhz, s.PerformanceMaxMhz }, min = { s.SaverMinCores, s.BalancedMinCores, s.PerformanceMinCores }, max = { s.SaverMaxCores, s.BalancedMaxCores, s.PerformanceMaxCores };
            for (int i = 0; i < 3; i++)
            {
                Pick(_mhz[i], Clocks, mhz[i], v => v == 0 ? Loc.T("Don't change") : v + " MHz");
                Pick(_minCores[i], Shares, min[i], ShareText);
                Pick(_maxCores[i], Shares, max[i], ShareText);
            }
            Pick(_ccd, Enumerable.Range(0, GameCcd.Available ? CpuTopology.Ccds.Count + 1 : 1).ToArray(), s.GameCcd, CcdText);

            _chkVisual.IsChecked = s.SaverVisualEffects;
            _chkEsSilent.IsChecked = s.EnergySaverOnlyInSilent;
            _chkEsLoad.IsChecked = s.EnergySaverOffOnLoad;
            _tbEsCpu.Text = s.EnergySaverCpuLoad.ToString(ci); _tbEsGpu.Text = s.EnergySaverGpuLoad.ToString(ci);
            _tbEsDelay.Text = s.EnergySaverDelayMinutes.ToString(ci);

            _tbLowW.Text = s.LowChargerWatts.ToString(ci);
            _chkUsbC.IsChecked = s.UsbCCountsAsLow; _chkFb.IsChecked = s.LowChargerFallback; _chkFbGame.IsChecked = s.FallbackNotInGame;
            _chkGpu.IsChecked = s.UseGpuThreshold; _tbGpu.Text = s.GpuThresholdPercent.ToString(ci);
            _chkCpu.IsChecked = s.UseCpuThreshold; _tbCpu.Text = s.CpuThresholdPercent.ToString(ci);
            _tbToIdle.Text = s.EnterSaverAfterMinutes.ToString(ci); _tbToPerf.Text = s.EnterPerformanceAfterMinutes.ToString(ci);
            _chkNoCap.IsChecked = s.NoCapInGame;

            _tbSteam.Text = s.SteamPath;
            _tbFolders.Text = Join(s.ExtraGameFolders); _tbManual.Text = Join(s.ManualProcesses); _tbIgnore.Text = Join(s.IgnoredProcesses);
            _tbHeavy.Text = Join(s.HeavyProcesses);
            _chkGameLoad.IsChecked = s.GameByLoad; _chkHeavyLoad.IsChecked = s.HeavyByLoad;
            _tbLoadGpu.Text = s.LoadGpuPercent.ToString(ci); _tbLoadCpu.Text = s.LoadCpuPercent.ToString(ci);
            ShowFound();
            _chkInstall.IsChecked = s.InstallDetection;
            _tbInstall.Text = Join(s.InstallProcesses);
            ShowInstalled();
            ShowGamePref();
            ShowCcd();
            ShowCells();
        }

        // Writes only into the object it is given (see SettingsEvents). A list keeps its old object when nothing is picked.
        void Collect(AppSettings s)
        {
            s.PowerManagerEnabled = _swMode.IsChecked == true; s.DisplayEnabled = _swHz.IsChecked == true; s.UseEnergySaver = _swSaver.IsChecked == true;
            s.SaverOnBattery = _mBatt.SelectedIndex == 0; s.SaverOnLowCharger = _mLow.SelectedIndex == 0;
            s.AutoIdleProfile = _mIdle.SelectedIndex == 1 ? "balanced" : "silent";
            s.GameDetectionEnabled = _mGame.SelectedIndex == 0; s.HeavyAppDetection = _mHeavy.SelectedIndex == 0;
            s.HzOnBattery = _hzWant[0]; s.HzLowCharger = _hzWant[1]; s.HzNormal = _hzWant[2]; s.HzGaming = _hzWant[3];
            s.KbLevelAuto = _swKb.IsChecked == true;
            s.KbLevelBattery = _kb[0].SelectedIndex - 1; s.KbLevelWeakCharger = _kb[1].SelectedIndex - 1; s.KbLevelEveryday = _kb[2].SelectedIndex - 1;
            s.KbLevelGaming = _kb[3].SelectedIndex - 1; s.KbLevelHeavy = _kb[4].SelectedIndex - 1;

            s.SaverBoostWrite = _bSaver.SelectedIndex > 0; if (_bSaver.SelectedIndex > 0) s.SaverBoostMode = _bSaver.SelectedIndex - 1;
            s.BalancedBoostWrite = _bBal.SelectedIndex > 0; if (_bBal.SelectedIndex > 0) s.BalancedBoostMode = _bBal.SelectedIndex - 1;
            s.PerformanceBoostWrite = _bPerf.SelectedIndex > 0; if (_bPerf.SelectedIndex > 0) s.PerformanceBoostMode = _bPerf.SelectedIndex - 1;
            s.SaverOverlay = GetOv(_oSaver); s.BalancedOverlay = GetOv(_oBal); s.PerformanceOverlay = GetOv(_oPerf);
            s.UseOverlay = _chkOverlay.IsChecked == true; s.WriteBoostToOverlay = _chkBoostOv.IsChecked == true;
            s.FirmwareModeEnabled = _chkFw.IsChecked == true;
            s.EcoInSaver = _eco.SelectedIndex == 1;
            s.SaverCpuCap = _chkCap.IsChecked == true;
            s.SaverMaxCpuPercent = PI(_tbCapS, 60, 5, 100); s.SaverEpp = PI(_tbEppS, 100, 0, 100);
            s.PerformanceMaxCpuPercent = PI(_tbCapP, 100, 5, 100); s.PerformanceEpp = PI(_tbEppP, 33, 0, 100);

            s.SaverMaxMhz = Picked(_mhz[0], s.SaverMaxMhz); s.BalancedMaxMhz = Picked(_mhz[1], s.BalancedMaxMhz); s.PerformanceMaxMhz = Picked(_mhz[2], s.PerformanceMaxMhz);
            s.SaverMinCores = Picked(_minCores[0], s.SaverMinCores); s.BalancedMinCores = Picked(_minCores[1], s.BalancedMinCores); s.PerformanceMinCores = Picked(_minCores[2], s.PerformanceMinCores);
            s.SaverMaxCores = Picked(_maxCores[0], s.SaverMaxCores); s.BalancedMaxCores = Picked(_maxCores[1], s.BalancedMaxCores); s.PerformanceMaxCores = Picked(_maxCores[2], s.PerformanceMaxCores);
            s.GameCcd = Picked(_ccd, s.GameCcd);

            s.SaverVisualEffects = _chkVisual.IsChecked == true;
            s.EnergySaverOnlyInSilent = _chkEsSilent.IsChecked == true;
            s.EnergySaverOffOnLoad = _chkEsLoad.IsChecked == true;
            s.EnergySaverCpuLoad = PI(_tbEsCpu, 50, 5, 100); s.EnergySaverGpuLoad = PI(_tbEsGpu, 50, 5, 100);
            s.EnergySaverDelayMinutes = PD(_tbEsDelay, 2, 120);

            s.LowChargerWatts = PI(_tbLowW, 120, 10, 400);
            s.UsbCCountsAsLow = _chkUsbC.IsChecked == true; s.LowChargerFallback = _chkFb.IsChecked == true; s.FallbackNotInGame = _chkFbGame.IsChecked == true;
            s.UseGpuThreshold = _chkGpu.IsChecked == true; s.GpuThresholdPercent = PI(_tbGpu, 38, 1, 100);
            s.UseCpuThreshold = _chkCpu.IsChecked == true; s.CpuThresholdPercent = PI(_tbCpu, 35, 1, 100);
            s.EnterSaverAfterMinutes = PD(_tbToIdle, 2); s.EnterPerformanceAfterMinutes = PD(_tbToPerf, 0.2);
            s.NoCapInGame = _chkNoCap.IsChecked == true;

            s.SteamPath = _tbSteam.Text.Trim();
            s.ExtraGameFolders = Lines(_tbFolders); s.ManualProcesses = Lines(_tbManual); s.IgnoredProcesses = Lines(_tbIgnore);
            s.HeavyProcesses = Lines(_tbHeavy);
            s.GameByLoad = _chkGameLoad.IsChecked == true; s.HeavyByLoad = _chkHeavyLoad.IsChecked == true;
            s.LoadGpuPercent = PI(_tbLoadGpu, 40, 10, 100); s.LoadCpuPercent = PI(_tbLoadCpu, 25, 10, 100);
            s.InstallDetection = _chkInstall.IsChecked == true;
            s.InstallProcesses = Lines(_tbInstall);
        }
    }
}
