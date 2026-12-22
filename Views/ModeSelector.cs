using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RogControl.Services;

namespace RogControl
{
    // The Auto / Silent / Balanced / Turbo choice. One control with one look, used by the Dashboard mode bar (ModeBar,
    // Views/SectionPlan.cs) and the Power modes section's Mode card (Views/PowerView.cs): the chosen mode has the accent fill, the
    // profile running now has a light outline. Each button is a Tab stop (Ui.Clickable: Enter or Space picks it).
    // A click calls MainWindow.SetMode, the same as before in both places, then 'picked' so the host can refresh its own text.
    public class ModeSelector : WrapPanel
    {
        static readonly Brush Idle = UiExtras.Br("#33363F");
        static readonly Brush Hover = UiExtras.Br("#454A5A");

        readonly MainWindow _w;
        readonly Action _picked;
        readonly List<Tuple<UserMode, PState, Border>> _items = new List<Tuple<UserMode, PState, Border>>();
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };

        public ModeSelector(MainWindow w, Action picked = null)
        {
            _w = w;
            _picked = picked;
            VerticalAlignment = VerticalAlignment.Center;
            Add(UserMode.Auto, PState.Unknown, "Auto");
            Add(UserMode.ForceSaver, PState.Saver, "Silent");
            Add(UserMode.ForceBalanced, PState.Balanced, "Balanced");
            Add(UserMode.ForcePerformance, PState.Performance, "Turbo");
            _timer.Tick += (s, a) => { if (Shell.OnScreen(this)) Refresh(); };
            _timer.Start();
            Refresh();
        }

        void Add(UserMode mode, PState runs, string text)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(18, 7, 18, 7), Margin = new Thickness(0, 2, 6, 2),
                Cursor = Cursors.Hand, BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent, Background = Idle,
                Child = new TextBlock { Text = text, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Text }
            };
            Action pick = () => { _w.SetMode(mode); Refresh(); if (_picked != null) _picked(); };
            b.MouseEnter += (s, a) => { if (_w.Engine.Mode != mode) b.Background = Hover; };
            b.MouseLeave += (s, a) => Refresh();
            b.MouseLeftButtonUp += (s, a) => pick();
            Ui.Clickable(b, "Mode " + text, pick);
            _items.Add(Tuple.Create(mode, runs, b));
            Children.Add(b);
        }

        // Chosen mode: accent fill. Profile running now (Silent, Balanced or Turbo; Auto itself never runs): outline.
        public void Refresh()
        {
            var e = _w.Engine;
            if (e == null) return;
            foreach (var t in _items)
            {
                bool chosen = e.Mode == t.Item1;
                bool running = t.Item2 != PState.Unknown && e.Power.Current == t.Item2;
                var b = t.Item3;
                b.Background = chosen ? Ui.Accent : b.IsMouseOver ? Hover : Idle;
                b.BorderBrush = running ? Ui.Text : Brushes.Transparent;
                b.ToolTip = (chosen ? "Chosen" : "") + (chosen && running ? ", " : "") + (running ? "running now" : "");
                if (b.ToolTip as string == "") b.ToolTip = null;
                System.Windows.Automation.AutomationProperties.SetItemStatus(b, (chosen ? "chosen" : "") + (running ? (chosen ? ", running" : "running") : ""));
            }
        }
    }
}
