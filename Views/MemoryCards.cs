using System;
using System.Collections.Generic;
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
using StandbyCore;

namespace RogControl
{
    // Laptop, Memory: how the memory is used now, 'Clean now' and when RogControl cleans standby memory by itself. The texts avoid
    // the word 'standby': the first users did not know it.
    // Every choice is saved at once. Nothing here ever pops up; the last clean-up is one line on the card and in the log.
    public class StandbyCard : Border
    {
        static readonly Brush InUse = UiExtras.Br("#C9CED6"), Standby = UiExtras.Br("#7C8694"), Free = UiExtras.Br("#3A4049");

        readonly Engine _e;
        readonly Grid _bar = new Grid { Height = 18, Margin = new Thickness(0, 8, 0, 8) };
        readonly TextBlock _inUse = Value(), _standby = Value(), _free = Value();
        readonly CheckBox _afterGame = Ui.Check("After I close a game or a demanding program"), _idle = Ui.Check("When I am away from the PC"), _inGame = Ui.Check("While I play"), _windows = Ui.Check("Windows' own files too");
        readonly TextBox _afterMinutes = Ui.Number(), _idleMinutes = Ui.Number(), _least = Ui.Number(80), _below = Ui.Number(80), _windowsMinutes = Ui.Number();
        readonly TextBlock _hint = Ui.Status(), _demanding = Ui.Status(), _status = Ui.Status(), _verdict = Ui.Status();
        readonly Button _clean = new Button { Content = "Clean now" };
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        bool _reading;

        public StandbyCard(MainWindow w)
        {
            _e = w.Engine;
            GeneralExtras.Style(this);
            AutomationProperties.SetName(_afterMinutes, "Minutes after a game or a demanding program closes");
            AutomationProperties.SetName(_idleMinutes, "Minutes without input");
            AutomationProperties.SetName(_least, "Least memory to clean in MB");
            AutomationProperties.SetName(_below, "Empty memory limit in MB");
            AutomationProperties.SetName(_windowsMinutes, "Minutes without input before Windows' own files are cleaned");
            _clean.Click += async (s, a) => await CleanNow();
            foreach (var c in new[] { _afterGame, _idle, _inGame, _windows }) c.Click += (s, a) => Save();
            foreach (var t in new[] { _afterMinutes, _idleMinutes, _least, _below, _windowsMinutes })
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
            legend.Children.Add(Legend("Used by programs", InUse, _inUse));
            legend.Children.Add(Legend("Kept by Windows", Standby, _standby));
            legend.Children.Add(Legend("Empty", Free, _free));

            var gameRow = new DockPanel { LastChildFill = false };
            gameRow.Children.Add(_inGame);
            gameRow.Children.Add(Ui.Experimental());

            Child = Ui.Stack(
                Ui.Title("Clean memory", _clean),
                Ui.Note("After you close a game or program, Windows keeps its files in memory, so it opens faster next time. Cleaning removes these copies, so that memory is empty again. Windows' own files, small files and program code stay. Nothing is deleted from your drive."),
                _bar, legend, _verdict, _status,
                Ui.Section("Clean by itself"),
                Ui.AtOnce(),
                _afterGame,
                Detail(Ui.Row("Wait", _afterMinutes, Unit("minutes, then remove its files from memory.")),
                    Ui.Note("RogControl also notices programs that work the graphics card or processor hard for a minute, such as games, renders and benchmarks."), _demanding),
                _idle,
                Detail(Ui.Row("After", _idleMinutes, Unit("minutes without mouse or keyboard, if empty memory is low.")), Ui.Note("Removes what games and programs left, once per break. Windows' own files stay.")),
                gameRow,
                Detail(Ui.Note("If empty memory is low, removes files of other games and programs. The game you play and anti-cheat programs are left alone. A program that works the graphics card hard for a minute counts as a game here.")),
                _windows,
                Detail(Ui.Row("After", _windowsMinutes, Unit("minutes without mouse or keyboard, if empty memory is low, and never during a game.")), Ui.Note("Removes everything Windows kept, once per break. Waits until every program that was demanding is closed. When this is off, Windows' own files are never cleaned. Clean now always leaves them alone.")),
                _hint,
                Ui.Advanced(Ui.Stack(
                    Ui.Note("For the last three switches, and for the line under the bar:"),
                    Ui.Row("It is low below", _below, Unit("MB")),
                    Ui.Row("Clean only if Windows keeps at least", _least, Unit("MB"))), "When is empty memory low?"),
                Ui.Advanced(Ui.Stack(
                    Ui.Note("While a game runs, only big files of other things are removed: other games, closed programs, downloads and videos. This also goes for Clean now. The game's folder, anti-cheat programs, Windows, drivers, saves, mods, shaders and files that are open stay."),
                    Ui.Note("While you play, RogControl looks at most every 15 minutes, or every hour when the last time freed little. It takes a few seconds in the background and never opens the game's process."),
                    Ui.Note("A program is demanding when it used at least 40% of a graphics card or 25% of the whole processor for a minute. Only files in its own folder are removed after it closes, not your projects or other files elsewhere. RogControl waits while a game it detects runs, and up to 30 minutes longer while another demanding program is working or was in the last 5 minutes. As long as a demanding program runs, its files stay."),
                    Ui.Note("When you are away, it waits while heavy work, an installation, a core test or a full-screen or demanding program runs, or the graphics card is working. Add games RogControl does not know under Automation, Which programs are games."),
                    Ui.Note("After a game, if RogControl does not know the game's folder, the files of all games and programs are removed instead, but not Windows' own. If Windows does not let go of the files, they stay, and this card says so."),
                    Ui.Note("Windows' own files are the Windows folder, the page file, and what Windows and Microsoft's Store apps keep in other folders."),
                    Ui.Note("Files are removed one by one, so small files, program code, anti-cheat programs and files that are open stay. Only the switch for Windows' own files removes everything at once."),
                    Ui.Note("There are no messages: each time is one line on this card and in the log. Windows calls this memory standby memory; RAMMap and ISLC show it under that name.")), "How it works"));
            SettingsEvents.Replaced += Load;
            Loc.Changed += ShowState;
            _timer.Tick += async (s, a) => { if (Shell.OnScreen(this)) await Read(); };
            _timer.Start();
            Shell.WhenShown(this, async () => await Read());
            Load();
        }

        static TextBlock Value() { return new TextBlock { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Text = "–" }; }

        static TextBlock Unit(string text) { return new TextBlock { Text = text, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center }; }

        // What a switch does, in line with its text.
        static StackPanel Detail(params UIElement[] items)
        {
            var p = Ui.Stack(items);
            p.Margin = new Thickness(50, -4, 0, 10);
            return p;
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
            _afterGame.IsChecked = s.StandbyClosedGame; _idle.IsChecked = s.StandbyIdle; _inGame.IsChecked = s.StandbyInGame; _windows.IsChecked = s.StandbyWindowsToo;
            _afterMinutes.Text = Num(s.StandbyAfterGameMinutes); _idleMinutes.Text = Num(s.StandbyIdleMinutes);
            _least.Text = Num(s.StandbyLeastMb); _below.Text = Num(s.StandbyFreeBelowMb);
            _windowsMinutes.Text = Num(s.StandbyWindowsMinutes);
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
            s.StandbyClosedGame = _afterGame.IsChecked == true; s.StandbyIdle = _idle.IsChecked == true; s.StandbyInGame = _inGame.IsChecked == true;
            s.StandbyAfterGameMinutes = Parse(_afterMinutes, s.StandbyAfterGameMinutes); s.StandbyIdleMinutes = Parse(_idleMinutes, s.StandbyIdleMinutes);
            s.StandbyLeastMb = Parse(_least, s.StandbyLeastMb); s.StandbyFreeBelowMb = Parse(_below, s.StandbyFreeBelowMb);
            s.StandbyWindowsToo = _windows.IsChecked == true; s.StandbyWindowsMinutes = Parse(_windowsMinutes, s.StandbyWindowsMinutes);
            // Brings the numbers into their ranges.
            s.Normalize();
            ConfigService.Save(s);
            Load();
        }

        void ShowState()
        {
            var s = _e.Settings;
            _hint.Text = (s.StandbyClosedGame || s.StandbyInGame || s.StandbyWindowsToo) && !s.GameDetectionEnabled ? Loc.T("Games are not detected, so a game counts here only after it worked the graphics card hard for a minute. To have games noticed at once: in Automation, set the power mode under Gaming to Turbo.")
                : s.DryRun && StandbyRules.AnyOn(s) ? Loc.T("Dry run is on: clean-ups are only written to the log.") : "";
            List<string> demanding = BusyPrograms.HotNames(), waiting = BusyPrograms.ClosedNames(s.StandbyAfterGameMinutes);
            _demanding.Text = demanding.Count == 0 ? "" : waiting.Count == 0 ? Loc.F("Demanding now: {0}", string.Join(", ", demanding))
                : Loc.F("Demanding now: {0}. Cleaning up after {1} waits for this.", string.Join(", ", demanding), string.Join(", ", waiting));
            _status.Text = StandbyMemory.Last(Loc.F);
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
                var limits = _e.Settings;
                _verdict.Text = !m.Ok ? "" : m.StandbyMb < limits.StandbyLeastMb ? Loc.T("There is almost nothing to clean.")
                    : m.FreeMb >= limits.StandbyFreeBelowMb ? Loc.T("Enough memory is empty. You do not need to clean now.")
                    : Loc.T("Empty memory is low. That is normal; clean if a game stutters.");
                ShowState();
            }
            finally { _reading = false; }
        }

        async Task CleanNow()
        {
            _clean.IsEnabled = false;
            bool dry = _e.Settings.DryRun;
            try { await Task.Run(() => StandbyService.CleanNow(_e, "asked for", dry)); }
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
        readonly Button _look = new Button { Content = "Show list" };
        readonly StackPanel _rows = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        readonly TextBlock _status = Ui.Status();
        MapResult _last;

        public MemoryMapCard(MainWindow w)
        {
            _e = w.Engine;
            GeneralExtras.Style(this);
            _look.Click += async (s, a) => await Look();
            Child = Ui.Stack(
                Ui.Title("What does Windows keep in memory?", true, _look),
                Ui.Note("Lists it by game, program and folder, the biggest first. Click a line to see its files. This only looks and changes nothing; it takes a few seconds."),
                _status, _rows);
            Loc.Changed += () => { if (_last != null) Show(_last); };
        }

        async Task Look()
        {
            _look.IsEnabled = false;
            _status.Text = Loc.T("Looking...");
            try { _last = await MemoryMap.Scan(_e.Settings.ExtraGameFolders); Show(_last); }
            catch (Exception ex) { _status.Text = Loc.T(MemoryMap.NotReadable); Log.Warn("Memory map: " + ex); }
            finally { _look.IsEnabled = true; }
        }

        internal void Show(MapResult r)
        {
            _last = r;
            _rows.Children.Clear();
            if (r.Error != null) { _status.Text = Loc.T(r.Error); return; }
            _status.Text = Loc.F("{0} kept in memory at {1}.", MemoryMapRules.Size(r.Total), r.At.ToString("HH:mm:ss"))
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
