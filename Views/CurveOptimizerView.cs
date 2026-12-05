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
        public const string Hint = "Only NEGATIVE numbers are accepted (for example -15; 0 means no offset). A minus sign is added for you, and positive values are blocked because they would raise the voltage.";

        // The lowest value the boxes accept: -50, or -100 with the extended range (set by the card from the settings).
        public static int Floor = -50;

        // Always returns zero or a negative number in Floor..0, whatever the text contains.
        public static int Parse(string t, int def)
        {
            string digits = new string((t ?? "").Where(ch => ch >= '0' && ch <= '9').ToArray());
            if (digits.Length == 0) return def;
            int v;
            if (digits.Length > 4 || !int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return Floor;
            return v == 0 ? 0 : -Math.Min(-Floor, v);
        }

        static int MaxDigits { get { return (-Floor).ToString(CultureInfo.InvariantCulture).Length; } }

        const int AppSettingsFloorHard = RogControl.Models.AppSettings.UvHardFloor;

        public static TextBox Make(int width, Action<string> warn)
        {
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
                if (body.Length > MaxDigits || (int.TryParse(body, out typed) && typed > -Floor))
                {
                    warn("Blocked: the lowest possible value is " + Floor + (Floor > AppSettingsFloorHard ? " (tick 'Allow offsets below -50' to go lower)." : "."));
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
                if (digits.Length == 0 || digits.Length > MaxDigits || !int.TryParse(digits, out pasted) || pasted > -Floor || (txt ?? "").Trim().StartsWith("+")) { warn("Blocked: only negative numbers down to " + Floor + " are allowed."); return; }
                t.Text = "-" + digits;
                t.CaretIndex = t.Text.Length;
            });
            t.LostFocus += (s, a) => { t.Text = Parse(t.Text, 0).ToString(CultureInfo.InvariantCulture); };
            return t;
        }
    }

    // Advanced tab: Curve Optimizer undervolt sent straight to the AMD SMU, for all cores or per core.
    public class CurveOptimizerCard : Border
    {
        static readonly Brush Grey = UiExtras.Br("#A8A8A8");
        static readonly Brush Amber = UiExtras.Br("#FFB74D");

        readonly Engine _e;
        readonly TextBlock _cpu = new TextBlock { Text = "Checking the CPU...", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
        readonly CheckBox _ack = new CheckBox { Content = "I understand that a too low value can crash or freeze this PC", Margin = new Thickness(0, 6, 0, 0) };
        readonly RadioButton _modeAll = new RadioButton { Content = "Same offset for all cores", GroupName = "CoMode", Margin = new Thickness(0, 8, 18, 0) };
        readonly RadioButton _modeCore = new RadioButton { Content = "One offset per core", GroupName = "CoMode", Margin = new Thickness(0, 8, 0, 0) };
        readonly TextBox _all;
        readonly TextBox _min;
        readonly StackPanel _allRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        readonly StackPanel _coreBox = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        readonly UniformGrid _grid = new UniformGrid { Columns = 4, Margin = new Thickness(-3, 4, -3, 0) };
        readonly List<TextBox> _cores = new List<TextBox>();
        readonly TextBlock _warn = new TextBlock { Foreground = Amber, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        readonly CheckBox _extended = new CheckBox { Content = "Allow offsets below -50, down to -100 (beyond the usual Curve Optimizer range)", Margin = new Thickness(0, 6, 0, 0) };
        readonly CheckBox _start = new CheckBox { Content = "Apply automatically at start (after the start delay in the General tab) and after sleep", Margin = new Thickness(0, 10, 0, 0) };
        readonly TextBlock _status = new TextBlock { Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        readonly Button _read = new Button { Content = "Read values from the CPU", IsEnabled = false };

        public CurveOptimizerCard(Engine e)
        {
            _e = e;
            UiExtras.CardStyle(this, new Thickness(0, 18, 0, 6));
            Action<string> warn = m => { _warn.Text = m; _warn.Foreground = UiExtras.Br("#FF6E6E"); };
            _all = NegativeBox.Make(60, warn);
            _min = NegativeBox.Make(60, warn);

            var p = new StackPanel();
            p.Children.Add(new TextBlock { Text = "CPU undervolt: Curve Optimizer (built in, AMD Ryzen) - EXPERIMENTAL", FontSize = 15, FontWeight = FontWeights.SemiBold });
            p.Children.Add(Note("RogControl sends the Curve Optimizer values straight to the CPU's System Management Unit through the PawnIO driver, with the same commands G-Helper and Universal x86 Tuning Utility use; no external tool is needed. A negative offset lowers the voltage at each clock: less heat and often more boost, but too much makes the PC crash or freeze, usually at idle or under light load. Start small (for example -5), test stability for a while, then go lower in small steps. Each core can take a different value; the best cores often take less. The CPU forgets the values at a restart, and the safety settings in the General tab (start delay, crash guard) decide when they are applied again. Dry run only logs what would be sent."));
            p.Children.Add(_cpu);
            p.Children.Add(_ack);

            var modes = new StackPanel { Orientation = Orientation.Horizontal };
            modes.Children.Add(_modeAll);
            modes.Children.Add(_modeCore);
            p.Children.Add(modes);

            _allRow.Children.Add(new TextBlock { Text = "Offset for all cores", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            _allRow.Children.Add(_all);
            foreach (int v in new[] { 0, -5, -10, -15, -20, -25, -30 })
            {
                int val = v;
                var b = new Button { Content = v.ToString(CultureInfo.InvariantCulture), Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8, 2, 8, 2) };
                b.Click += (s, a) => _all.Text = val.ToString(CultureInfo.InvariantCulture);
                _allRow.Children.Add(b);
            }
            p.Children.Add(_allRow);

            _coreBox.Children.Add(Note("Each tile is one physical core, numbered like the Dashboard. CCD = the core complex (chiplet) the core is on; on X3D processors the one marked 'V-Cache' has the large cache. The CPU numbers are the core's two threads as Windows numbers them."));
            _coreBox.Children.Add(_grid);
            var fill = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            var copy = new Button { Content = "Copy the all-core value to every core" };
            var zero = new Button { Content = "Set every core to 0" };
            copy.Click += (s, a) => { int v = NegativeBox.Parse(_all.Text, 0); foreach (var t in _cores) t.Text = v.ToString(CultureInfo.InvariantCulture); };
            zero.Click += (s, a) => { foreach (var t in _cores) t.Text = "0"; };
            fill.Children.Add(copy);
            fill.Children.Add(zero);
            _coreBox.Children.Add(fill);
            p.Children.Add(_coreBox);

            var minRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            minRow.Children.Add(new TextBlock { Text = "Lowest allowed offset (every value is clamped to this; default -30, never below -50 unless the box below is ticked)", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            minRow.Children.Add(_min);
            p.Children.Add(minRow);
            p.Children.Add(_extended);
            p.Children.Add(Note("-50 is the usual lowest Curve Optimizer value on Ryzen 9000 and where Universal x86 Tuning Utility stops (G-Helper stops at -40 by default). Lower values are sent as typed; the CPU may limit them itself, so use 'Read values from the CPU' to see what it took. Each step this low is a real crash risk: test with the crash guard on and without 'Apply automatically at start'."));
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
                _warn.Text = st.UvExtendedRange ? "Offsets down to " + st.UvFloor + " are accepted now. Values below -50 are sent as typed; check with 'Read values from the CPU'." : "Offsets below -50 are blocked again; lower values already typed are sent as -50.";
                _warn.Foreground = Amber;
            };
            p.Children.Add(_warn);
            p.Children.Add(_start);

            var bar = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            var save = new Button { Content = "Save" };
            var apply = new Button { Content = "Save and apply now" };
            var reset = new Button { Content = "Set all cores to 0 now" };
            save.Click += (s, a) => { Save(); _status.Text = "Saved " + DateTime.Now.ToString("HH:mm:ss") + ". Nothing was sent."; };
            apply.Click += async (s, a) => { Save(); await Run(false); };
            reset.Click += async (s, a) => await Run(true);
            _read.Click += async (s, a) =>
            {
                _status.Text = "Reading...";
                _status.Text = await Task.Run(() => _e.Undervolt.ReadBack());
            };
            bar.Children.Add(save);
            bar.Children.Add(apply);
            bar.Children.Add(reset);
            bar.Children.Add(_read);
            p.Children.Add(bar);
            p.Children.Add(_status);
            Child = p;

            _modeAll.Checked += (s, a) => ShowMode();
            _modeCore.Checked += (s, a) => ShowMode();
            BuildGrid(warn);
            IsVisibleChanged += (s, a) => { if (IsVisible) Load(); };
            SettingsEvents.Replaced += Load;
            Load();
            Task.Run(() => RyzenSmu.Shared.Describe()).ContinueWith(t => Dispatcher.BeginInvoke(new Action(() => ShowCpu())));
        }

        static TextBlock Note(string t) { return new TextBlock { Text = t, Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) }; }

        void ShowCpu()
        {
            var smu = RyzenSmu.Shared;
            var cores = CpuTopology.Cores;
            int ccds = CpuTopology.Ccds.Count;
            string topo = cores.Count + " cores, " + cores.Sum(c => c.Threads.Count) + " threads" + (ccds > 1 ? " in " + ccds + " CCDs" : "");
            if (smu.CanCurve)
            {
                _cpu.Text = "Found: " + smu.Describe() + ". " + topo + ".";
                _cpu.Foreground = UiExtras.Br("#7BD88F");
            }
            else
            {
                _cpu.Text = "Not available: " + (smu.Error.Length > 0 ? smu.Error : "the SMU did not answer") + " (" + topo + ")";
                _cpu.Foreground = UiExtras.Br("#FF6E6E");
            }
            _read.IsEnabled = smu.CanReadCurve;
        }

        void BuildGrid(Action<string> warn)
        {
            int big = CpuTopology.BigCacheCcd;
            foreach (var c in CpuTopology.Cores)
            {
                var box = NegativeBox.Make(54, warn);
                _cores.Add(box);
                var head = new Grid();
                head.ColumnDefinitions.Add(new ColumnDefinition());
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                head.Children.Add(new TextBlock { Text = "Core " + (c.Index + 1), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
                Grid.SetColumn(box, 1);
                head.Children.Add(box);
                var st = new StackPanel();
                st.Children.Add(head);
                string ccd = CpuTopology.Ccds.Count > 1 ? "CCD " + (c.Ccd + 1) + (c.Ccd == big ? " (V-Cache)" : "") + " \u00B7 " : "";
                st.Children.Add(new TextBlock { Text = ccd + CpuTopology.ThreadsText(c), Foreground = Grey, FontSize = 11, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap });
                _grid.Children.Add(new Border
                {
                    Background = UiExtras.Br("#1E1E1E"), BorderBrush = UiExtras.Br("#303030"), BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5), Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(3), Child = st
                });
            }
        }

        void ShowMode()
        {
            bool per = _modeCore.IsChecked == true;
            _coreBox.Visibility = per ? Visibility.Visible : Visibility.Collapsed;
            _allRow.Opacity = per ? 0.6 : 1;
        }

        void Load()
        {
            var s = _e.Settings;
            _ack.IsChecked = s.UvAck;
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
            _warn.Foreground = Amber;
            _status.Text = "Last result: " + _e.Undervolt.Status + (_e.UvStartStatus.Length > 0 ? "  " + _e.UvStartStatus : "");
            ShowMode();
        }

        void Save()
        {
            var s = _e.Settings;
            s.UvAck = _ack.IsChecked == true;
            s.UvPerCore = _modeCore.IsChecked == true;
            s.UvMin = NegativeBox.Parse(_min.Text, -30);
            s.UvOffset = NegativeBox.Parse(_all.Text, 0);
            s.UvCoreOffsets = _cores.Select(t => NegativeBox.Parse(t.Text, 0)).ToList();
            s.UvApplyOnStart = _start.IsChecked == true;
            _e.SettingsChanged();
            var below = UndervoltService.Planned(s);
            int limit = Math.Max(s.UvFloor, s.UvMin);
            bool clamped = s.UvPerCore ? s.UvCoreOffsets.Any(v => v < limit) : s.UvOffset < limit;
            bool deep = below.Any(v => v < -30);
            _warn.Text = clamped ? "Some values are below the lowest allowed offset (" + limit + ") and are sent as " + limit + "."
                : deep ? "Values below -30 are deep for a laptop CPU: many crash or freeze there, often at idle or light load rather than under full load. Go down in small steps and test each one." : NegativeBox.Hint;
            _warn.Foreground = Amber;
            Log.Info("Curve Optimizer settings saved: " + (s.UvPerCore ? "per core " + string.Join(" ", below) : "all cores " + below.FirstOrDefault()) + ", lowest " + s.UvMin + ", apply at start " + s.UvApplyOnStart);
        }

        async Task Run(bool zero)
        {
            var s = _e.Settings;
            _status.Text = "Sending...";
            string r = await Task.Run(() => zero ? _e.Undervolt.Reset(s, s.DryRun) : _e.Undervolt.Apply(s, s.DryRun));
            _status.Text = "Last result: " + r;
        }
    }
}
