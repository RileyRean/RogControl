using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RogControl.Services;

namespace RogControl
{
    // Laptop, Memory: how the memory is used now, 'Clean now' and when RogControl cleans standby memory by itself.
    // Every choice is saved at once. Nothing here ever pops up; the last clean-up is one line on the card and in the log.
    public class StandbyCard : Border
    {
        static readonly Brush InUse = UiExtras.Br("#C9CED6"), Standby = UiExtras.Br("#7C8694"), Free = UiExtras.Br("#3A4049");

        readonly Engine _e;
        readonly Grid _bar = new Grid { Height = 18, Margin = new Thickness(0, 8, 0, 8) };
        readonly TextBlock _inUse = Value(), _standby = Value(), _free = Value();
        readonly CheckBox _afterGame = Ui.Check("After a game closes"), _idle = Ui.Check("When the PC is not in use"), _inGame = Ui.Check("During a game, only files of other programs");
        readonly TextBox _afterMinutes = Ui.Number(), _idleMinutes = Ui.Number(), _least = Ui.Number(80), _below = Ui.Number(80);
        readonly TextBlock _hint = Ui.Status(), _status = Ui.Status();
        readonly Button _clean = new Button { Content = "Clean now" };
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        bool _reading;

        public StandbyCard(MainWindow w)
        {
            _e = w.Engine;
            GeneralExtras.Style(this);
            AutomationProperties.SetName(_afterMinutes, "Minutes after a game closes");
            AutomationProperties.SetName(_idleMinutes, "Minutes without input");
            AutomationProperties.SetName(_least, "Least standby memory in MB");
            AutomationProperties.SetName(_below, "Free memory limit in MB");
            _clean.Click += async (s, a) => await CleanNow();
            foreach (var c in new[] { _afterGame, _idle, _inGame }) c.Click += (s, a) => Save();
            foreach (var t in new[] { _afterMinutes, _idleMinutes, _least, _below })
            {
                t.LostKeyboardFocus += (s, a) => Save();
                t.KeyDown += (s, a) => { if (a.Key == Key.Enter) { Save(); a.Handled = true; } };
            }
            for (int i = 0; i < 3; i++) _bar.ColumnDefinitions.Add(new ColumnDefinition());
            var fills = new[] { InUse, Standby, Free };
            for (int i = 0; i < 3; i++)
            {
                var part = new Border { Background = fills[i], CornerRadius = new CornerRadius(i == 0 ? 4 : 0, i == 2 ? 4 : 0, i == 2 ? 4 : 0, i == 0 ? 4 : 0) };
                Grid.SetColumn(part, i);
                _bar.Children.Add(part);
            }
            var legend = new WrapPanel();
            legend.Children.Add(Legend("In use", InUse, _inUse));
            legend.Children.Add(Legend("Standby", Standby, _standby));
            legend.Children.Add(Legend("Free", Free, _free));

            var gameRow = new DockPanel { LastChildFill = false };
            gameRow.Children.Add(_inGame);
            gameRow.Children.Add(Ui.Experimental());

            Child = Ui.Stack(
                Ui.Title("Standby memory", _clean),
                Ui.Note("Files that Windows keeps in memory after use, so they open faster next time. Windows gives this memory away when a program needs it, so a lot of it is normal. Cleaning it can help when a game stutters while little memory is free; what was in it loads more slowly once."),
                _bar, legend,
                Ui.Section("Clean by itself"),
                Ui.AtOnce(),
                With(_afterGame, _afterMinutes, "minutes later, when no other game or work runs"),
                With(_idle, _idleMinutes, "minutes without input, once per break"),
                gameRow, _hint,
                Ui.Section("Only when"),
                Ui.Row("Standby memory is at least", _least, Unit("MB")),
                Ui.Row("Free memory is below", _below, Unit("MB (does not count after a game)")),
                _status,
                Ui.Advanced(Ui.Stack(
                    Ui.Note("While a game runs, only big files that clearly belong to something else are cleaned: other games, closed programs, downloads and videos. This also goes for Clean now. The game's folder, Windows, drivers, saves, mods, shaders and files that are open stay."),
                    Ui.Note("The switch for games searches at most every 15 minutes, or every hour when the last search freed little. A search takes a few seconds of processor time in the background. RogControl never opens the game's process for it."),
                    Ui.Note("The other two also wait while heavy work, an installation, a core test or a full-screen program runs, or the GPU is working. Add games it does not know under Automation, Games."),
                    Ui.Note("No program loses memory it uses, and nothing is deleted from the drive. There are no messages: each clean-up is one line here and in the log.")), "How games are protected"));
            SettingsEvents.Replaced += Load;
            Loc.Changed += ShowState;
            _timer.Tick += async (s, a) => { if (Shell.OnScreen(this)) await Read(); };
            _timer.Start();
            Shell.WhenShown(this, async () => await Read());
            Load();
        }

        static TextBlock Value() { return new TextBlock { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Text = "–" }; }

        static TextBlock Unit(string text) { return new TextBlock { Text = text, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center }; }

        static Panel With(CheckBox c, TextBox box, string unit)
        {
            c.Margin = new Thickness(0, 6, 12, 6);
            return Ui.Row(null, c, box, Unit(unit));
        }

        static StackPanel Legend(string name, Brush fill, TextBlock value)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 24, 4) };
            p.Children.Add(new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(3), Background = fill, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            p.Children.Add(new TextBlock { Text = name, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            p.Children.Add(value);
            return p;
        }

        void Load()
        {
            var s = _e.Settings;
            _afterGame.IsChecked = s.StandbyAfterGame; _idle.IsChecked = s.StandbyIdle; _inGame.IsChecked = s.StandbyInGame;
            _afterMinutes.Text = Num(s.StandbyAfterGameMinutes); _idleMinutes.Text = Num(s.StandbyIdleMinutes);
            _least.Text = Num(s.StandbyLeastMb); _below.Text = Num(s.StandbyFreeBelowMb);
            ShowState();
        }

        static string Num(int v) { return v.ToString(CultureInfo.InvariantCulture); }

        // An unreadable number keeps the value in use.
        static int Parse(TextBox t, int old)
        {
            int v;
            return int.TryParse((t.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : old;
        }

        void Save()
        {
            var s = _e.Settings;
            s.StandbyAfterGame = _afterGame.IsChecked == true; s.StandbyIdle = _idle.IsChecked == true; s.StandbyInGame = _inGame.IsChecked == true;
            s.StandbyAfterGameMinutes = Parse(_afterMinutes, s.StandbyAfterGameMinutes); s.StandbyIdleMinutes = Parse(_idleMinutes, s.StandbyIdleMinutes);
            s.StandbyLeastMb = Parse(_least, s.StandbyLeastMb); s.StandbyFreeBelowMb = Parse(_below, s.StandbyFreeBelowMb);
            // Brings the numbers into their ranges.
            s.Normalize();
            ConfigService.Save(s);
            Load();
        }

        void ShowState()
        {
            var s = _e.Settings;
            _hint.Text = (s.StandbyAfterGame || s.StandbyInGame) && !s.GameDetectionEnabled ? Loc.T("Game detection is off in Automation, so the two switches for games do nothing.")
                : s.DryRun && StandbyRules.AnyOn(s) ? Loc.T("Dry run is on: clean-ups are only written to the log.") : "";
            _status.Text = StandbyMemory.Last;
        }

        async Task Read()
        {
            if (_reading) return;
            _reading = true;
            try
            {
                var m = await Task.Run(() => StandbyMemory.Read());
                _bar.Visibility = m.Ok ? Visibility.Visible : Visibility.Collapsed;
                // The few modified pages wait to be written to the drive; they count as in use here.
                long used = m.InUseMb + m.ModifiedMb;
                long[] parts = { used, m.StandbyMb, m.FreeMb };
                for (int i = 0; i < 3; i++) _bar.ColumnDefinitions[i].Width = new GridLength(Math.Max(0, parts[i]), GridUnitType.Star);
                _inUse.Text = m.Ok ? MemoryMapRules.Size(used << 20) : "–";
                _standby.Text = m.Ok ? MemoryMapRules.Size(m.StandbyMb << 20) : "–";
                _free.Text = m.Ok ? MemoryMapRules.Size(m.FreeMb << 20) : "–";
                ShowState();
            }
            finally { _reading = false; }
        }

        async Task CleanNow()
        {
            _clean.IsEnabled = false;
            bool dry = _e.Settings.DryRun;
            try { await Task.Run(() => StandbyMemory.CleanNow(_e, "asked for", dry)); }
            finally { _clean.IsEnabled = true; }
            await Read();
        }
    }

    // Laptop, Memory: which games, programs and folders the standby memory belongs to. Reads only, and only when asked.
    public class MemoryMapCard : Border
    {
        const int Shown = 15;
        static readonly Brush Fill = UiExtras.Br("#7C8694");

        readonly Engine _e;
        readonly Button _look = new Button { Content = "Look now" };
        readonly StackPanel _rows = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        readonly TextBlock _status = Ui.Status();
        MapResult _last;

        public MemoryMapCard(MainWindow w)
        {
            _e = w.Engine;
            GeneralExtras.Style(this);
            _look.Click += async (s, a) => await Look();
            Child = Ui.Stack(
                Ui.Title("What is in standby memory", true, _look),
                Ui.Note("Shows which games, programs and folders the memory is kept for, the biggest first. Open a line to see its files. Looking only reads and takes a few seconds."),
                _status, _rows);
            Loc.Changed += () => { if (_last != null) Show(_last); };
        }

        async Task Look()
        {
            _look.IsEnabled = false;
            _status.Text = Loc.T("Looking...");
            try { _last = await MemoryMap.Scan(_e.Settings.ExtraGameFolders); Show(_last); }
            catch (Exception ex) { _status.Text = Loc.T("Windows did not let RogControl read this. The log has the reason."); Log.Warn("Memory map: " + ex); }
            finally { _look.IsEnabled = true; }
        }

        internal void Show(MapResult r)
        {
            _last = r;
            _rows.Children.Clear();
            if (r.Error != null) { _status.Text = Loc.T(r.Error); return; }
            _status.Text = Loc.F("{0} in standby memory at {1}.", MemoryMapRules.Size(r.Total), r.At.ToString("HH:mm:ss"))
                + (r.NoNames ? " " + Loc.T("Windows did not give the names of the files, so they are one line.") : "");
            long most = r.Groups.Count == 0 ? 1 : Math.Max(1, r.Groups[0].Bytes);
            foreach (var g in r.Groups.Take(Shown)) _rows.Children.Add(Row(NameOf(g), g, most));
            if (r.Groups.Count > Shown)
            {
                var rest = new MapGroup { Bytes = r.Groups.Skip(Shown).Sum(g => g.Bytes) };
                _rows.Children.Add(Row(Loc.F("{0} smaller ones", r.Groups.Count - Shown), rest, most));
            }
        }

        static string NameOf(MapGroup g)
        {
            switch (g.Kind)
            {
                case MapKind.Files: return g.Name;
                case MapKind.Program: return g.Name.Length > 0 ? Loc.F("{0} (the program's own data)", g.Name) : Loc.T("Data of programs that have ended");
                case MapKind.Shared: return Loc.T("Data shared between programs");
                case MapKind.FileSystem: return Loc.T("Folders and file lists of the drives");
                case MapKind.System: return Loc.T("Windows itself");
                default: return Loc.T("Files without a known name");
            }
        }

        static FrameworkElement Row(string name, MapGroup g, long most)
        {
            var line = new Grid { Width = 640 };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
            line.ColumnDefinitions.Add(new ColumnDefinition());
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            var label = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = name, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            var track = new Grid();
            double share = Math.Min(1, g.Bytes / (double)most);
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) });
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - share, GridUnitType.Star) });
            track.Children.Add(new Border { Background = Fill, Height = 10, MinWidth = 2, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center });
            var size = new TextBlock { Text = MemoryMapRules.Size(g.Bytes), TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(track, 1);
            Grid.SetColumn(size, 2);
            line.Children.Add(label); line.Children.Add(track); line.Children.Add(size);
            if (g.Files.Count == 0)
            {
                // In line with the names of the rows that open.
                line.Margin = new Thickness(18, 5, 0, 5);
                line.HorizontalAlignment = HorizontalAlignment.Left;
                return line;
            }
            var files = new StackPanel { Margin = new Thickness(26, 0, 0, 8) };
            foreach (var f in g.Files)
            {
                var d = new DockPanel { Width = 614, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 1, 0, 1) };
                var s = new TextBlock { Text = MemoryMapRules.Size(f.Bytes), Foreground = Ui.Muted, Width = 90, TextAlignment = TextAlignment.Right };
                DockPanel.SetDock(s, Dock.Right);
                d.Children.Add(s);
                d.Children.Add(new TextBlock { Text = f.Path, Foreground = Ui.Muted, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = f.Path });
                files.Children.Add(d);
            }
            var e = new Expander { Header = line, Content = files, Margin = new Thickness(0, 1, 0, 1) };
            AutomationProperties.SetName(e, name + ", " + MemoryMapRules.Size(g.Bytes));
            return e;
        }
    }
}
