using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RogControl.Services;

namespace RogControl
{
    // One line at the top of Tuning, Processor and Tuning, NVIDIA GPU: whether the start delay or the crash guard holds the values
    // back, with a button to Tuning, Safety where both are set.
    public class SafetyLine : DockPanel
    {
        readonly MainWindow _w;
        readonly bool _gpu;
        readonly TextBlock _text = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };

        public SafetyLine(MainWindow w, bool gpu)
        {
            _w = w;
            _gpu = gpu;
            Margin = new Thickness(0, 0, 0, 12);
            var open = new Button { Content = "Open Safety", Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            open.Click += (s, a) => Shell.Open("Tuning", "Safety");
            SetDock(open, Dock.Right);
            Children.Add(open);
            Children.Add(_text);
            Shell.WhenShown(this, Show);
            _timer.Tick += (s, a) => { if (Shell.OnScreen(this)) Show(); };
            _timer.Start();
            Loc.Changed += Show;
            Show();
        }

        void Show()
        {
            var s = _w.Engine.Settings;
            // The processor page has values of both kinds.
            bool held = s.UvCrashGuard && (TuningGuard.LimitsSuspected || (!_gpu && TuningGuard.CurveSuspected));
            double left = s.UvStartDelayMinutes - TuningGuard.MinutesSinceStart;
            string delay = left > 0 ? Loc.F("The start delay ends in {0} min.", Math.Ceiling(left).ToString("0", CultureInfo.CurrentCulture))
                : s.UvStartDelayMinutes == 0 ? Loc.T("No start delay.") : Loc.F("The start delay of {0} min has passed.", s.UvStartDelayMinutes);
            _text.Text = held ? Loc.T("The PC went down while tuning values were active. They are held back until you answer in Safety.")
                : delay + " " + Loc.T(s.UvCrashGuard ? "The crash guard is on." : "The crash guard is off.");
            _text.Foreground = held || !s.UvCrashGuard ? Ui.Warn : Ui.Muted;
        }
    }
}
