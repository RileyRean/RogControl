using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using RogControl.Models;
using RogControl.Services;

namespace RogControl
{
    // Tuning, Processor on an Intel PC: a voltage offset for the cores and one for the cache, never above 0. Same risk box, start
    // delay and crash guard as the Curve Optimizer card of AMD processors, and the same way of saving and sending.
    public class IntelUndervoltCard : Border, IPendingSource
    {
        const int Floor = IntelRules.MinMv;

        readonly Engine _e;
        readonly TextBlock _cpu = new TextBlock { Text = "Checking the CPU...", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
        readonly CheckBox _ack = Ui.Check("I understand that a too low value can crash or freeze this PC");
        readonly CheckBox _start = Ui.Check("Apply automatically at start (after the start delay) and after sleep");
        readonly TextBox _core, _cache;
        readonly TextBlock _warn = new TextBlock { Foreground = Ui.Warn, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        readonly TextBlock _status = Ui.Status();
        readonly Button _now = new Button { Content = "Send now", ToolTip = "Sends the saved values to the processor at once, without waiting for the start delay" };
        string _loaded = "";

        public IntelUndervoltCard(Engine e)
        {
            _e = e;
            GeneralExtras.Style(this);
            Action<string> warn = m => { _warn.Text = m; _warn.Foreground = Ui.Bad; };
            _core = NegativeBox.Make(70, warn, Floor);
            _cache = NegativeBox.Make(70, warn, Floor);
            var reset = new Button { Content = "Take the undervolt back now", ToolTip = "Sets the voltage back to what it was before RogControl; the saved settings are not changed" };
            _now.Click += async (s, a) =>
            {
                if (Changes().Count > 0) { _status.Text = Loc.T("Press Apply at the bottom first; this button sends the saved values."); return; }
                await Run(false);
            };
            reset.Click += async (s, a) => await Run(true);
            _ack.Click += (s, a) =>
            {
                var st = _e.Settings;
                st.UvAck = _ack.IsChecked == true;
                _now.IsEnabled = st.UvAck;
                _e.SettingsChanged();
                _loaded = Saved(st);
                Log.Info("Intel undervolt: risk box " + (st.UvAck ? "ticked" : "cleared"));
            };

            Child = Ui.Stack(
                Ui.Title("Undervolt", true, _now),
                Ui.Note("A negative offset lowers the voltage: less heat and often more speed. Start small (for example -30 mV), test for a while, then go lower in small steps."),
                new TextBlock
                {
                    Text = "Too much undervolt makes the PC crash or freeze, often at idle or under light load. The processor forgets the values at a restart; the start delay and crash guard (Tuning, Safety) decide when they are applied again. Dry run only logs what would be sent.",
                    Foreground = Ui.Warn, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4)
                },
                _cpu,
                _ack,
                Ui.Row("Processor cores", _core, Unit()),
                Ui.Row("Processor cache", _cache, Unit()),
                Now.Line(() => IntelCpu.Shared.VoltageNow(), v => v == null ? null : Loc.F("cores {0} mV, cache {1} mV", v[0], v[1]), 10),
                Ui.Note("On most processors cores and cache share one supply, and the smaller undervolt of the two counts. Use the same value for both to begin with."),
                _start,
                _warn,
                Ui.Buttons(reset),
                Ui.Advanced(Ui.Stack(
                    Ui.Note("RogControl only sends 0 or negative values, down to -150 mV, and reads each one back. It uses the same processor commands as Universal x86 Tuning Utility, through the PawnIO driver."),
                    Ui.Note(PcInfo.Words("Many laptops lock undervolting in the BIOS since 2019. Then the processor refuses the value and the line below says so. Some BIOS versions have a setting to allow it. Windows' memory integrity can block it as well.",
                        "Some main boards lock undervolting in the BIOS. Then the processor refuses the value and the line below says so. Many BIOS versions have a setting to allow it. Windows' memory integrity can block it as well."))),
                    "How it works, and when it is refused"),
                _status);

            Shell.WhenShown(this, () => { if (Saved(_e.Settings) != _loaded) Load(); else ShowStatus(); });
            SettingsEvents.Replaced += Load;
            PendingBar.Register(this);
            Load();
            Task.Run(() => IntelCpu.Shared).ContinueWith(t => Dispatcher.BeginInvoke(new Action(() =>
            {
                var cpu = IntelCpu.Shared;
                _cpu.Text = cpu.CanUndervolt ? "Found: " + cpu.Name + "." : "Not available: " + (cpu.Error.Length > 0 ? cpu.Error : "the undervolt of this model is not known.");
                _cpu.Foreground = cpu.CanUndervolt ? Ui.Good : Ui.Bad;
            })));
        }

        static TextBlock Unit() { return new TextBlock { Text = "mV", Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) }; }

        static string Text(int v) { return v.ToString(CultureInfo.InvariantCulture); }
        static string Mv(int v) { return Text(v) + " mV"; }
        static int Value(TextBox t) { return NegativeBox.Parse(t.Text, 0, Floor); }

        void Load()
        {
            var s = _e.Settings;
            _ack.IsChecked = _now.IsEnabled = s.UvAck;
            _core.Text = Text(s.UvIntelCoreMv);
            _cache.Text = Text(s.UvIntelCacheMv);
            _start.IsChecked = s.UvApplyOnStart;
            _warn.Text = "";
            _loaded = Saved(s);
            ShowStatus();
        }

        void ShowStatus() { _status.Text = "Last result: " + _e.Undervolt.Status + (_e.UvStartStatus.Length > 0 ? "  " + _e.UvStartStatus : ""); }

        static string Saved(AppSettings s) { return string.Join("|", s.UvAck, s.UvIntelCoreMv, s.UvIntelCacheMv, s.UvApplyOnStart); }

        public List<PendingChange> Changes()
        {
            var list = new List<PendingChange>();
            var s = _e.Settings;
            // Changed elsewhere and not shown here yet: the boxes hold old values, not the user's.
            if (Saved(s) != _loaded) return list;
            Action<string, string, string> add = (name, old, now) => { if (old != now) list.Add(new PendingChange { Name = name, Old = old, New = now }); };
            add("Undervolt, processor cores", Mv(s.UvIntelCoreMv), Mv(Value(_core)));
            add("Undervolt, processor cache", Mv(s.UvIntelCacheMv), Mv(Value(_cache)));
            add("Undervolt at start", s.UvApplyOnStart ? "On" : "Off", _start.IsChecked == true ? "On" : "Off");
            return list;
        }

        public string Problem() { return null; }

        public void Apply()
        {
            var s = _e.Settings;
            s.UvIntelCoreMv = Value(_core);
            s.UvIntelCacheMv = Value(_cache);
            s.UvApplyOnStart = _start.IsChecked == true;
            _e.SettingsChanged();
            Load();
            Log.Info("Intel undervolt saved: cores " + Mv(s.UvIntelCoreMv) + ", cache " + Mv(s.UvIntelCacheMv) + ", apply at start " + s.UvApplyOnStart);
            _status.Text = Loc.T(s.UvAck ? "Saved. 'Send now' sends it to the processor." : "Saved. Tick the box about the risk before it can be sent.");
        }

        public void Discard() { Load(); }

        async Task Run(bool zero)
        {
            var s = _e.Settings;
            _status.Text = "Sending...";
            string r = await Task.Run(() => zero ? _e.Undervolt.Reset(s, s.DryRun) : _e.Undervolt.Apply(s, s.DryRun));
            _status.Text = "Last result: " + r;
        }
    }
}
