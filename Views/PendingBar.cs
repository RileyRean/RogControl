using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using RogControl.Models;
using RogControl.Services;

namespace RogControl
{
    // Changes that live outside AppSettings (power limits) and wait for the same bar.
    public interface IPendingSource
    {
        List<PendingChange> Changes();
        // Why the typed values cannot be applied, or null.
        string Problem();
        void Apply();
        void Discard();
    }

    // The bar at the bottom of the window. It appears when a setting in any place differs from the one in use, lists what changed
    // and applies or discards all of it together. In dry run the button says Save, because nothing reaches the laptop.
    public class PendingBar : Border
    {
        static readonly List<IPendingSource> Sources = new List<IPendingSource>();
        public static void Register(IPendingSource s) { Sources.Add(s); }

        static PendingBar _bar;
        // RogControl changed a setting itself (a safety switch-off) and the control shows it. Without this, choosing the old value
        // again would look like no change, because the control started with it.
        public static void Accept(string prop)
        {
            if (_bar == null) return;
            var p = typeof(AppSettings).GetProperty(prop);
            p.SetValue(_bar._clean, p.GetValue(_bar._w.Engine.Settings));
        }

        readonly MainWindow _w;
        readonly TextBlock _head = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 16 };
        readonly TextBlock _list = new TextBlock { Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, MaxHeight = 62, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
        readonly TextBlock _problem = new TextBlock { Foreground = Ui.Bad, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        readonly Button _apply = Ui.Primary(new Button { Content = "Apply", MinWidth = 96 });
        readonly Button _discard = new Button { Content = "Discard" };
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        AppSettings _clean, _now;
        List<PendingChange> _changes = new List<PendingChange>();
        string _shown = "";
        DateTime _doneUntil;

        public PendingBar(MainWindow w)
        {
            _w = w;
            _bar = this;
            Background = UiExtras.Br("#1D2024");
            Padding = new Thickness(28, 12, 28, 14);
            Visibility = Visibility.Collapsed;
            AutomationProperties.SetLiveSetting(_head, AutomationLiveSetting.Polite);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 0, 0) };
            _discard.Margin = new Thickness(0, 0, 8, 0);
            _apply.Margin = new Thickness(0);
            buttons.Children.Add(_discard);
            buttons.Children.Add(_apply);
            var dock = new DockPanel();
            DockPanel.SetDock(buttons, Dock.Right);
            dock.Children.Add(buttons);
            dock.Children.Add(Ui.Stack(_head, _list, _problem));
            Child = dock;

            _apply.Click += (s, a) => Apply();
            _discard.Click += (s, a) => Discard();
            // Subscribed last (Views/Places.cs builds the bar after the views), so every control is loaded when it runs.
            SettingsEvents.Reloading += () => { Capture(); Check(); };
            _timer.Tick += (s, a) => { if (_w.IsVisible && _w.WindowState != WindowState.Minimized) Check(); };
            _timer.Start();
            Capture();
        }

        AppSettings Read()
        {
            var s = PendingChanges.Copy(_w.Engine.Settings);
            SettingsEvents.Collect(s);
            return s;
        }

        void Capture() { _clean = Read(); }

        public void Check()
        {
            _now = Read();
            _changes = PendingChanges.Diff(_w.Engine.Settings, _clean, _now);
            foreach (var src in Sources) _changes.AddRange(src.Changes());
            if (_changes.Count == 0)
            {
                if (DateTime.UtcNow >= _doneUntil) { Visibility = Visibility.Collapsed; _shown = ""; }
                return;
            }
            _doneUntil = DateTime.MinValue;
            string problem = _w.FanCurveProblem() ?? Sources.Select(s => s.Problem()).FirstOrDefault(p => p != null);
            string key = Loc.Language + _w.Engine.Settings.DryRun + problem + string.Join("|", _changes.Select(c => c.Name + c.Old + c.New));
            if (key == _shown) return;
            _shown = key;
            _head.Text = _changes.Count == 1 ? Loc.T("1 change not applied yet") : Loc.F("{0} changes not applied yet", _changes.Count);
            _list.Text = string.Join("    ", _changes.Select(c => Loc.T(c.Name) + ": " + Loc.T(c.Old) + " → " + Loc.T(c.New)));
            _list.ToolTip = string.Join(Environment.NewLine, _changes.Select(c => Loc.T(c.Name) + ": " + Loc.T(c.Old) + " → " + Loc.T(c.New)));
            _list.Visibility = Visibility.Visible;
            _problem.Text = problem ?? "";
            _problem.Visibility = problem == null ? Visibility.Collapsed : Visibility.Visible;
            _apply.Content = Loc.T(_w.Engine.Settings.DryRun ? "Save" : "Apply");
            _apply.IsEnabled = problem == null;
            _apply.Visibility = _discard.Visibility = Visibility.Visible;
            Visibility = Visibility.Visible;
        }

        void Apply()
        {
            Check();
            if (_changes.Count == 0 || !_apply.IsEnabled) return;
            var props = new HashSet<string>(_changes.SelectMany(c => c.Props));
            string what = string.Join(", ", _changes.Select(c => c.Name + " " + c.Old + " -> " + c.New));
            bool dry = _w.Engine.Settings.DryRun;
            if (props.Count > 0)
            {
                PendingChanges.Write(_changes, _now, _w.Engine.Settings);
                _w.ApplySettings(props, _changes.Any(c => c.Power));
            }
            foreach (var src in Sources) if (src.Changes().Count > 0) src.Apply();
            Log.Info("Settings " + (dry ? "saved (dry run: only logged): " : "saved and applied: ") + what);
            SettingsEvents.RaiseReloading();
            _head.Text = Loc.T(dry ? PcInfo.Words("Saved. Dry run is on, so nothing was written to the laptop.", "Saved. Dry run is on, so nothing was written to the PC.") : "Applied.");
            _list.Visibility = _problem.Visibility = _apply.Visibility = _discard.Visibility = Visibility.Collapsed;
            _shown = "";
            _doneUntil = DateTime.UtcNow.AddSeconds(dry ? 5 : 3);
            Visibility = Visibility.Visible;
        }

        void Discard()
        {
            foreach (var src in Sources) src.Discard();
            SettingsEvents.RaiseReloading();
        }
    }
}
