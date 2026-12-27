using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using RogControl.Services;

namespace RogControl
{
    // Text boxes that only ever hold 0 or a negative whole number (Curve Optimizer counts).
    public static class NegativeBox
    {
        public const string Hint = "Only negative numbers are accepted (for example -15; 0 means no offset). A minus sign is added for you, and positive values are blocked because they would raise the voltage.";

        // The lowest value the boxes accept: -50, or -100 with the extended range (set by the card from the settings).
        public static int Floor = -50;

        // Always returns zero or a negative number in Floor..0, whatever the text contains.
        public static int Parse(string t, int def, int? lowest = null)
        {
            int floor = lowest ?? Floor;
            string digits = new string((t ?? "").Where(ch => ch >= '0' && ch <= '9').ToArray());
            if (digits.Length == 0) return def;
            int v;
            if (digits.Length > 4 || !int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return floor;
            return v == 0 ? 0 : -Math.Min(-floor, v);
        }

        static int MaxDigits(int floor) { return (-floor).ToString(CultureInfo.InvariantCulture).Length; }

        const int AppSettingsFloorHard = RogControl.Models.AppSettings.UvHardFloor;

        // lowest: a fixed lowest value instead of Floor (Intel voltage offsets in millivolts).
        public static TextBox Make(int width, Action<string> warn, int? lowest = null)
        {
            Func<int> floor = () => lowest ?? Floor;
            var t = new TextBox { Width = width, TextAlignment = TextAlignment.Right, Padding = new Thickness(2, 1, 4, 1), VerticalAlignment = VerticalAlignment.Center };
            t.PreviewTextInput += (s, a) =>
            {
                a.Handled = true;
                foreach (char ch in a.Text)
                    if (!(ch >= '0' && ch <= '9') && ch != '-') { warn("Blocked: only negative numbers are allowed. " + Hint); return; }
                string cur = t.Text ?? "";
                int start = Math.Min(t.SelectionStart, cur.Length);
                int len = Math.Min(t.SelectionLength, cur.Length - start);
                string next = cur.Remove(start, len).Insert(start, a.Text);
                string body = new string(next.Where(ch => ch >= '0' && ch <= '9').ToArray());
                int typed;
                if (body.Length > MaxDigits(floor()) || (int.TryParse(body, out typed) && typed > -floor()))
                {
                    warn("Blocked: the lowest possible value is " + floor() + (lowest == null && Floor > AppSettingsFloorHard ? " (tick 'Allow offsets below -50' to go lower)." : "."));
                    return;
                }
                string neg = body.Length == 0 ? "-" : "-" + body;
                t.Text = neg;
                t.CaretIndex = neg.Length;
            };
            DataObject.AddPastingHandler(t, (s, a) =>
            {
                a.CancelCommand();
                string txt = a.SourceDataObject.GetData(DataFormats.UnicodeText) as string;
                string digits = new string((txt ?? "").Where(ch => ch >= '0' && ch <= '9').ToArray());
                int pasted;
                if (digits.Length == 0 || digits.Length > MaxDigits(floor()) || !int.TryParse(digits, out pasted) || pasted > -floor() || (txt ?? "").Trim().StartsWith("+")) { warn("Blocked: only negative numbers down to " + floor() + " are allowed."); return; }
                t.Text = "-" + digits;
                t.CaretIndex = t.Text.Length;
            });
            t.LostFocus += (s, a) => { t.Text = Parse(t.Text, 0, lowest).ToString(CultureInfo.InvariantCulture); };
            return t;
        }
    }

    // Tuning, Processor: Curve Optimizer undervolt sent straight to the AMD SMU, for all cores or per core. The bar at the bottom
    // only saves the values. They go to the processor with 'Send now', or at start when that is ticked.
    public class CurveOptimizerCard : Border, IPendingSource
    {
        readonly Engine _e;
        readonly TextBlock _cpu = new TextBlock { Text = "Checking the CPU...", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
        readonly CheckBox _ack = Ui.Check("I understand that a too low value can crash or freeze this PC");
        readonly RadioButton _modeAll = new RadioButton { Content = "Same offset for all cores", GroupName = "CoMode", Margin = new Thickness(0, 8, 18, 0) };
        readonly RadioButton _modeCore = new RadioButton { Content = "One offset per core", GroupName = "CoMode", Margin = new Thickness(0, 8, 0, 0) };
        // Shown when the settings hold one offset per core and this processor cannot take them.
        readonly TextBlock _perCoreOff = new TextBlock { Text = "The settings hold one offset per core, which this processor cannot take, so nothing is sent. Choose 'Same offset for all cores' to use the value below.", Foreground = Ui.Warn, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
        readonly StackPanel _modes = new StackPanel { Orientation = Orientation.Horizontal };
        // False once it is certain that this processor takes only one value for all cores.
        bool _perCorePossible = true;
        readonly TextBox _all;
        readonly TextBox _min;
        readonly WrapPanel _allRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        readonly StackPanel _coreBox = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        readonly StackPanel _grid = new StackPanel();
        readonly List<TextBox> _cores = new List<TextBox>();
        // The offset the processor reports for each core, on its tile, and all of them in one line.
        readonly List<TextBlock> _coresNow = new List<TextBlock>();
        readonly TextBlock _allNow = new TextBlock { FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        readonly Action _readNow;
        readonly TextBlock _warn = new TextBlock { Foreground = Ui.Warn, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        readonly CheckBox _extended = Ui.Check("Allow offsets below -50, down to -100 (beyond the usual Curve Optimizer range)");
        readonly CheckBox _start = Ui.Check("Apply automatically at start (after the start delay) and after sleep");
        readonly TextBlock _status = Ui.Status();
        readonly Button _now = new Button { Content = "Send now", ToolTip = "Sends the saved values to the processor at once, without waiting for the start delay" };
        readonly Button _read = new Button { Content = "Read from CPU", IsEnabled = false };
        readonly Expander _limits;
        string _loaded = "";

        public CurveOptimizerCard(Engine e)
        {
            _e = e;
            // Same look as Ui.Card (the card is a Border itself so a section can hold it directly).
            GeneralExtras.Style(this);
            Action<string> warn = m => { _warn.Text = m; _warn.Foreground = Ui.Bad; };
            _all = NegativeBox.Make(64, warn);
            _min = NegativeBox.Make(64, warn);

            var reset = new Button { Content = "Send 0 to all cores now", ToolTip = "Sends offset 0 (stock voltage curve) to every core at once; the saved settings are not changed" };
            _now.Click += async (s, a) =>
            {
                if (Changes().Count > 0) { _status.Text = Loc.T("Press Apply at the bottom first; this button sends the saved values."); return; }
                await Run(false);
            };
            _ack.Click += (s, a) =>
            {
                var st = _e.Settings;
                st.UvAck = _ack.IsChecked == true;
                _now.IsEnabled = st.UvAck;
                _e.SettingsChanged();
                _loaded = Saved(st);
                Log.Info("Curve Optimizer: risk box " + (st.UvAck ? "ticked" : "cleared"));
            };
            reset.Click += async (s, a) => await Run(true);
            _read.Click += async (s, a) =>
            {
                _status.Text = "Reading...";
                _status.Text = await Task.Run(() => _e.Undervolt.ReadBack());
            };

            _modes.Children.Add(_modeAll);
            _modes.Children.Add(_modeCore);

            _allRow.Children.Add(new TextBlock { Text = "Offset for all cores", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            _allRow.Children.Add(_all);
            foreach (int v in new[] { 0, -5, -10, -15, -20, -25, -30 })
            {
                int val = v;
                var b = new Button { Content = v.ToString(CultureInfo.InvariantCulture), Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8, 2, 8, 2) };
                b.Click += (s, a) => _all.Text = val.ToString(CultureInfo.InvariantCulture);
                _allRow.Children.Add(b);
            }

            _coreBox.Children.Add(Ui.Note("Each tile is one physical core, numbered as in History, CPU cores. CCD = the core complex (chiplet) the core is on; on X3D processors the one marked 'V-Cache' has the large cache. The CPU numbers are the core's two threads as Windows numbers them."));
            _coreBox.Children.Add(_grid);
            var copy = new Button { Content = "Copy the all-core value to every core" };
            var zero = new Button { Content = "Fill every box with 0", ToolTip = "Only fills the boxes below; nothing is saved or sent" };
            copy.Click += (s, a) => { int v = NegativeBox.Parse(_all.Text, 0); foreach (var t in _cores) t.Text = v.ToString(CultureInfo.InvariantCulture); };
            zero.Click += (s, a) => { foreach (var t in _cores) t.Text = "0"; };
            var down = new Button { Content = "All cores -5", ToolTip = "Lowers every box by 5; nothing is saved or sent" };
            var up = new Button { Content = "All cores +5", ToolTip = "Raises every box by 5, never above 0; nothing is saved or sent" };
            down.Click += (s, a) => Shift(-5);
            up.Click += (s, a) => Shift(5);
            _coreBox.Children.Add(Ui.Buttons(down, up, copy, zero));

            _limits = Ui.Advanced(Ui.Stack(
                Ui.Row("Lowest allowed offset (every value is clamped to it; default -30)", _min),
                _extended,
                Ui.Note("Never below -50 unless the box above is ticked. -50 is the usual lowest Curve Optimizer value on Ryzen 7000, 8000HX and 9000, and where Universal x86 Tuning Utility stops (G-Helper stops at -40 by default). Lower values are sent as typed; the CPU may limit them itself, so use 'Read from CPU' to see what it took. Each step this low is a real crash risk: test with the crash guard on and without 'Apply automatically at start'.")),
                "Lowest offset and extended range");
            _extended.Click += (s, a) =>
            {
                if (_extended.IsChecked == true && MessageBox.Show("Allow Curve Optimizer offsets below -50, down to -100?" + Environment.NewLine + Environment.NewLine
                    + "This is past the usual Curve Optimizer range for this CPU. Values this low often crash or freeze the PC, usually at idle or under light load. Go down in small steps and keep the crash guard on.",
                    "Curve Optimizer", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                {
                    _extended.IsChecked = false;
                    return;
                }
                var st = _e.Settings;
                st.UvExtendedRange = _extended.IsChecked == true;
                NegativeBox.Floor = st.UvFloor;
                _e.SettingsChanged();
                Log.Info("Curve Optimizer extended range " + (st.UvExtendedRange ? "ON (down to " + RogControl.Models.AppSettings.UvHardFloor + ")" : "off (down to -50)"));
                _warn.Text = st.UvExtendedRange ? "Offsets down to " + st.UvFloor + " are accepted now. Values below -50 are sent as typed; check with 'Read from CPU'." : "Offsets below -50 are blocked again; lower values already typed are sent as -50.";
                _warn.Foreground = Ui.Warn;
            };

            Child = Ui.Stack(
                Ui.Title("Curve Optimizer", true, _now, _read),
                _status,
                Ui.Note("A negative offset lowers the CPU voltage at each clock: less heat and often more boost. Start small (for example -5), test stability for a while, then go lower in small steps."),
                new TextBlock
                {
                    Text = "Too much undervolt makes the PC crash or freeze, usually at idle or under light load. The CPU forgets the values at a restart; the start delay and crash guard (Tuning, Safety) decide when they are applied again. Dry run only logs what would be sent.",
                    Foreground = Ui.Warn, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4)
                },
                _cpu,
                _ack,
                _modes,
                _perCoreOff,
                _allRow,
                _allNow,
                _coreBox,
                _start,
                _warn,
                Ui.Buttons(reset),
                _limits,
                Ui.Advanced(Ui.Note("RogControl sends the Curve Optimizer values straight to the CPU's System Management Unit through the PawnIO driver, with the same commands G-Helper and Universal x86 Tuning Utility use; no external tool is needed. Each core can take a different value; the best cores often take less."),
                    "How it works"));

            _allNow.Text = Loc.F("Now: {0}", Loc.T("Checking..."));
            _readNow = Now.Watch(_allNow, UndervoltService.CoresNow, ShowNow, 60);
            _modeAll.Checked += (s, a) => ShowMode();
            _modeCore.Checked += (s, a) => ShowMode();
            BuildGrid(warn);
            // Typed values are kept when the section is scrolled away and back; they are reloaded only when the saved
            // values changed elsewhere (for example 'Use these results' of the core test) or all settings were replaced.
            Shell.WhenShown(this, () => { if (Saved(_e.Settings) != _loaded) Load(); else ShowStatus(); });
            SettingsEvents.Replaced += Load;
            PendingBar.Register(this);
            Load();
            Task.Run(() => RyzenSmu.Shared.Describe()).ContinueWith(t => Dispatcher.BeginInvoke(new Action(() => ShowCpu())));
        }

        void ShowNow(int?[] v)
        {
            for (int i = 0; i < _coresNow.Count; i++) _coresNow[i].Text = v == null ? "" : Loc.F("Now: {0}", v[i].HasValue ? Text(v[i].Value) : Loc.T("not reported"));
            _allNow.Text = Loc.F("Now: {0}", OffsetsText(v) ?? Loc.T("not reported"));
        }

        // The offsets of all cores in one line (UndervoltService.CoresNow), null when nothing is known. Also on the Core tests page.
        internal static string OffsetsText(int?[] v)
        {
            var known = v == null ? new List<int>() : v.Where(x => x.HasValue).Select(x => x.Value).ToList();
            var sent = UndervoltService.UserVector;
            return CoreTuner.Active ? Loc.T("the core test sets the offsets")
                : known.Count > 0 ? Range(known)
                : sent != null ? Loc.F("the processor does not report it, last sent {0}", Range(sent)) : null;
        }

        static string Range(List<int> v) { return v.Min() == v.Max() ? Loc.F("{0} on all cores", Text(v[0])) : Loc.F("{0} to {1}, different per core", Text(v.Min()), Text(v.Max())); }

        void ShowCpu()
        {
            var smu = RyzenSmu.Shared;
            int ccds = CpuTopology.Ccds.Count;
            string topo = CpuTopology.Describe() + (ccds > 1 ? " in " + ccds + " CCDs" : "");
            if (smu.CanCurve)
            {
                _cpu.Text = "Found: " + smu.Describe() + ". " + topo + ".";
                _cpu.Foreground = Ui.Good;
            }
            else
            {
                _cpu.Text = "Not available: " + (smu.Error.Length > 0 ? smu.Error : "the SMU did not answer") + " (" + topo + ")";
                _cpu.Foreground = Ui.Bad;
            }
            _read.IsEnabled = smu.CanReadCurve;
            // One value for all cores only: the choice stays as saved, and RyzenSmu refuses per-core values as well.
            string one = smu.PerCoreProblem;
            _perCorePossible = one == null;
            ShowMode();
            if (one != null) _cpu.Text += " Only one offset for all cores is possible: " + one + ".";
        }

        void BuildGrid(Action<string> warn)
        {
            int big = CpuTopology.BigCacheCcd, shown = -1;
            bool several = CpuTopology.Ccds.Count > 1;
            UniformGrid tiles = null;
            foreach (var c in CpuTopology.Cores)
            {
                // The cores of one chiplet stand together under its name.
                if (tiles == null || (several && c.Ccd != shown))
                {
                    shown = c.Ccd;
                    if (several) _grid.Children.Add(Ui.Section("CCD " + (c.Ccd + 1) + (c.Ccd == big ? " (V-Cache)" : "")));
                    _grid.Children.Add(tiles = new UniformGrid { Columns = 4, Margin = new Thickness(-3, 0, -3, 0) });
                }
                var box = NegativeBox.Make(64, warn);
                _cores.Add(box);
                var head = new Grid();
                head.ColumnDefinitions.Add(new ColumnDefinition());
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                head.Children.Add(new TextBlock { Text = CpuTopology.CoreName(c.Index + 1, c.Kind), TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
                Grid.SetColumn(box, 1);
                head.Children.Add(box);
                var st = new StackPanel();
                st.Children.Add(head);
                var now = Ui.HideEmpty(new TextBlock { Foreground = Ui.Text, FontSize = 14, Margin = new Thickness(0, 4, 0, 0) });
                _coresNow.Add(now);
                st.Children.Add(now);
                st.Children.Add(new TextBlock { Text = CpuTopology.ThreadsText(c), Foreground = Ui.Muted, FontSize = 14, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap });
                tiles.Children.Add(new Border
                {
                    Background = UiExtras.Br("#24272C"), BorderBrush = UiExtras.Br("#434953"), BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5), Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(3), Child = st
                });
            }
        }

        // Moves every core's box by the same step. The result stays between the lowest accepted value and 0: never positive.
        void Shift(int by)
        {
            foreach (var t in _cores)
                t.Text = Math.Max(NegativeBox.Floor, Math.Min(0, NegativeBox.Parse(t.Text, 0) + by)).ToString(CultureInfo.InvariantCulture);
        }

        void ShowMode()
        {
            bool chosen = _modeCore.IsChecked == true, per = chosen && _perCorePossible;
            _coreBox.Visibility = per ? Visibility.Visible : Visibility.Collapsed;
            _modeCore.Visibility = _perCorePossible ? Visibility.Visible : Visibility.Collapsed;
            // Without a choice only the row for all cores is left, unless the settings still hold the other one.
            _modes.Visibility = _perCorePossible || chosen ? Visibility.Visible : Visibility.Collapsed;
            _perCoreOff.Visibility = chosen && !_perCorePossible ? Visibility.Visible : Visibility.Collapsed;
            _allRow.Opacity = per ? 0.6 : 1;
        }

        void Load()
        {
            var s = _e.Settings;
            _ack.IsChecked = _now.IsEnabled = s.UvAck;
            _extended.IsChecked = s.UvExtendedRange;
            NegativeBox.Floor = s.UvFloor;
            _modeAll.IsChecked = !s.UvPerCore;
            _modeCore.IsChecked = s.UvPerCore;
            _all.Text = s.UvOffset.ToString(CultureInfo.InvariantCulture);
            _min.Text = s.UvMin.ToString(CultureInfo.InvariantCulture);
            for (int i = 0; i < _cores.Count; i++)
                _cores[i].Text = (i < s.UvCoreOffsets.Count ? s.UvCoreOffsets[i] : s.UvOffset).ToString(CultureInfo.InvariantCulture);
            _start.IsChecked = s.UvApplyOnStart;
            _warn.Text = NegativeBox.Hint;
            _warn.Foreground = Ui.Warn;
            // The extended range is a crash risk: keep its section open while it is on, so it is never hidden.
            if (s.UvExtendedRange) _limits.IsExpanded = true;
            ShowStatus();
            ShowMode();
            _loaded = Saved(s);
        }

        void ShowStatus()
        {
            _status.Text = "Last result: " + _e.Undervolt.Status + (_e.UvStartStatus.Length > 0 ? "  " + _e.UvStartStatus : "");
        }

        // The saved values this card shows in its edit controls (UvExtendedRange is saved by its own checkbox at once).
        static string Saved(RogControl.Models.AppSettings s)
        {
            return string.Join("|", s.UvAck, s.UvPerCore, s.UvOffset, s.UvMin, s.UvApplyOnStart, string.Join(" ", s.UvCoreOffsets));
        }

        // ---------- the bar at the bottom ----------

        public List<PendingChange> Changes()
        {
            var list = new List<PendingChange>();
            var s = _e.Settings;
            // Changed elsewhere and not shown here yet: the boxes hold old values, not the user's.
            if (Saved(s) != _loaded) return list;
            Action<string, string, string> add = (name, old, now) => { if (old != now) list.Add(new PendingChange { Name = name, Old = old, New = now }); };
            bool per = _modeCore.IsChecked == true;
            add("Undervolt", s.UvPerCore ? "One offset per core" : "Same offset for all cores", per ? "One offset per core" : "Same offset for all cores");
            add("Undervolt, all cores", Text(s.UvOffset), Text(NegativeBox.Parse(_all.Text, 0)));
            // A core without a saved value of its own uses the one for all cores.
            var was = _cores.Select((t, i) => i < s.UvCoreOffsets.Count ? s.UvCoreOffsets[i] : s.UvOffset).ToList();
            var now = _cores.Select(t => NegativeBox.Parse(t.Text, 0)).ToList();
            if (per || s.UvCoreOffsets.Count > 0) add("Undervolt per core", string.Join(" ", was.Select(Text)), string.Join(" ", now.Select(Text)));
            add("Lowest allowed undervolt", Text(s.UvMin), Text(NegativeBox.Parse(_min.Text, -30)));
            add("Undervolt at start", s.UvApplyOnStart ? "On" : "Off", _start.IsChecked == true ? "On" : "Off");
            return list;
        }

        static string Text(int v) { return v.ToString(CultureInfo.InvariantCulture); }

        public string Problem() { return null; }

        public void Apply()
        {
            Save();
            _status.Text = Loc.T(_e.Settings.UvAck ? "Saved. 'Send now' sends it to the processor." : "Saved. Tick the box about the risk before it can be sent.");
        }

        public void Discard() { Load(); }

        void Save()
        {
            var s = _e.Settings;
            s.UvPerCore = _modeCore.IsChecked == true;
            s.UvMin = NegativeBox.Parse(_min.Text, -30);
            s.UvOffset = NegativeBox.Parse(_all.Text, 0);
            s.UvCoreOffsets = _cores.Select(t => NegativeBox.Parse(t.Text, 0)).ToList();
            s.UvApplyOnStart = _start.IsChecked == true;
            _e.SettingsChanged();
            _loaded = Saved(s);
            var below = UndervoltService.Planned(s);
            int limit = Math.Max(s.UvFloor, s.UvMin);
            bool clamped = s.UvPerCore ? s.UvCoreOffsets.Any(v => v < limit) : s.UvOffset < limit;
            bool deep = below.Any(v => v < -30);
            _warn.Text = clamped ? "Some values are below the lowest allowed offset (" + limit + ") and are sent as " + limit + "."
                : deep ? PcInfo.Words("Values below -30 are deep for a laptop CPU: many crash or freeze there, often at idle or light load rather than under full load. Go down in small steps and test each one.", "Values below -30 are deep for a processor: many crash or freeze there, often at idle or light load rather than under full load. Go down in small steps and test each one.") : NegativeBox.Hint;
            _warn.Foreground = Ui.Warn;
            Log.Info("Curve Optimizer settings saved: " + (s.UvPerCore ? "per core " + string.Join(" ", below) : "all cores " + below.FirstOrDefault()) + ", lowest " + s.UvMin + ", apply at start " + s.UvApplyOnStart);
        }

        async Task Run(bool zero)
        {
            var s = _e.Settings;
            _status.Text = "Sending...";
            string r = await Task.Run(() => zero ? _e.Undervolt.Reset(s, s.DryRun) : _e.Undervolt.Apply(s, s.DryRun));
            _status.Text = "Last result: " + r;
            _readNow();
        }
    }
}
