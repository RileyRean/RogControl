using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using RogControl.Services;

namespace RogControl
{
    // The Auto / Silent / Balanced / Turbo choice, on Home and in the tray panel. The chosen one has a light fill. A click calls
    // MainWindow.SetMode, then 'picked' so the host can refresh its own text. Arrow keys move inside the row.
    public class ModeSelector : Border
    {
        static int _count;
        readonly MainWindow _w;
        readonly List<KeyValuePair<UserMode, RadioButton>> _items = new List<KeyValuePair<UserMode, RadioButton>>();
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        bool _setting;

        public ModeSelector(MainWindow w, Action picked = null, bool small = false)
        {
            _w = w;
            Background = UiExtras.Br("#16181B");
            CornerRadius = new CornerRadius(10);
            Padding = new Thickness(4);
            HorizontalAlignment = small ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
            var row = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
            string group = "ModeSelector" + _count++;
            foreach (var m in new[] { UserMode.Auto, UserMode.ForceSaver, UserMode.ForceBalanced, UserMode.ForcePerformance })
            {
                var mode = m;
                string text = m == UserMode.Auto ? "Auto" : m == UserMode.ForceSaver ? "Silent" : m == UserMode.ForceBalanced ? "Balanced" : "Turbo";
                var b = new RadioButton
                {
                    Content = text, GroupName = group, Style = Application.Current.TryFindResource("SegmentStrong") as Style,
                    MinWidth = small ? 0 : 104, MinHeight = small ? 36 : 44, Padding = new Thickness(small ? 6 : 14, 0, small ? 6 : 14, 0), FontSize = small ? 14 : 16
                };
                AutomationProperties.SetName(b, "Mode " + text);
                b.Checked += (s, a) =>
                {
                    if (_setting) return;
                    _w.SetMode(mode);
                    if (picked != null) picked();
                };
                _items.Add(new KeyValuePair<UserMode, RadioButton>(mode, b));
                row.Children.Add(b);
            }
            Child = row;
            // The mode can also change in the tray menu, with F5 or when the power manager is switched off.
            _timer.Tick += (s, a) => { if (Shell.OnScreen(this)) Refresh(); };
            // Only while it is in a window: a running timer would keep every closed tray panel alive.
            Loaded += (s, a) => { Refresh(); _timer.Start(); };
            Unloaded += (s, a) => _timer.Stop();
            Refresh();
        }

        public void Refresh()
        {
            _setting = true;
            foreach (var i in _items) i.Value.IsChecked = _w.Engine.Mode == i.Key;
            _setting = false;
        }
    }
}
