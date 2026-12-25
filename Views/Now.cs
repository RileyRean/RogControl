using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RogControl.Services;

namespace RogControl
{
    // The current value of a setting: what the hardware, the firmware or Windows reports now, not what RogControl saved.
    // Every setting that ends up outside RogControl has one, as a line under it (Line) or a column of a table (Watch).
    // Reading never writes anything, so it also runs in dry run. A reading that wakes the NVIDIA GPU does not belong here.
    public static class Now
    {
        sealed class Watched
        {
            public FrameworkElement Owner;
            public Func<Task> Run;
            public int Seconds;
            public DateTime Next = DateTime.MinValue;
            public bool Busy;
        }

        static readonly List<Watched> All = new List<Watched>();
        static DispatcherTimer _timer;

        // Reads off the UI thread when the owner comes on screen and every few seconds while it stays there; show runs on the UI
        // thread. The returned action reads again at once, for after a change.
        public static Action Watch<T>(FrameworkElement owner, Func<T> read, Action<T> show, int seconds = 5)
        {
            bool have = false;
            T last = default(T);
            var w = new Watched { Owner = owner, Seconds = seconds };
            w.Run = async () =>
            {
                if (w.Busy) return;
                w.Busy = true;
                w.Next = DateTime.UtcNow.AddSeconds(w.Seconds);
                try
                {
                    last = await Task.Run(read);
                    have = true;
                    show(last);
                }
                catch (Exception ex) { Log.Debug("A current value could not be read: " + ex.Message); }
                finally { w.Busy = false; }
            };
            All.Add(w);
            Loc.Changed += () => { if (have) show(last); };
            owner.IsVisibleChanged += (s, a) => w.Next = DateTime.MinValue;
            if (_timer == null)
            {
                _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                _timer.Tick += (s, a) => Tick();
                _timer.Start();
            }
            return () => w.Next = DateTime.MinValue;
        }

        static void Tick()
        {
            var now = DateTime.UtcNow;
            foreach (var w in All)
                if (!w.Busy && now >= w.Next && Shell.OnScreen(w.Owner)) { var _ = w.Run(); }
        }

        // 'Now: ...' under a setting. text gets the reading on the UI thread and returns the translated value, null when nothing
        // was reported.
        public static TextBlock Line<T>(Func<T> read, Func<T, string> text, int seconds = 5, double indent = 0)
        {
            var t = new TextBlock { Text = Loc.F("Now: {0}", Loc.T("Checking...")), Foreground = Ui.Text, FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(indent, 2, 0, 6) };
            Watch(t, read, v => t.Text = Loc.F("Now: {0}", text(v) ?? Loc.T("not reported")), seconds);
            return t;
        }

        // {plugged in, battery} of a Windows power plan: one text when both are the same. one returns English.
        public static string Plan(int[] v, Func<int, string> one)
        {
            if (v == null) return null;
            string ac = Loc.T(one(v[0]) ?? "not reported"), dc = Loc.T(one(v[1]) ?? "not reported");
            return ac == dc || PcInfo.Desktop ? ac : Loc.F("plugged in: {0}, on battery: {1}", ac, dc);
        }
    }
}
