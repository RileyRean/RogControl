using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using RogControl.Services;

namespace RogControl
{
    // Builds the window's places and says which card is where:
    //   Home
    //   Automation
    //   Tuning:   Fans (last on a desktop), Processor, NVIDIA GPU, Core tests, Safety (by part of the laptop, not by kind of setting)
    //   Laptop:   Screen and graphics, Battery and sleep, Keyboard, Memory, System ("This PC" on a desktop, with one tab Sleep and keyboard)
    //   History:  Graphs, Power saved, CPU cores
    //   Settings: App, Profiles, Updates, When something is wrong, Undo
    // Texts in other files name these places, so a renamed place or tab needs those texts and Services/LocSk.cs changed too.
    public static class Places
    {
        const string HomeIcon = "M3,9 L10,3 L17,9 V17 H3 Z";
        const string AutoIcon = "M3,5 H17 M3,10 H17 M3,15 H17 M7,3 V7 M13,8 V12 M8,13 V17";
        const string TuneIcon = "M3,16 L7,12 L11,13 L17,4 M14,4 H17 V7";
        const string LaptopIcon = "M4,4 H16 V13 H4 Z M2,16 H18";
        const string HistoryIcon = "M10,3 A7,7 0 1 1 3.5,7.5 M3,3 V8 H8 M10,6 V10 L13,12";
        const string SettingsIcon = "M10,7 A3,3 0 1 0 10,13 A3,3 0 0 0 10,7 M10,2 V4 M10,16 V18 M2,10 H4 M16,10 H18 M4.3,4.3 L5.8,5.8 M14.2,14.2 L15.7,15.7 M4.3,15.7 L5.8,14.2 M14.2,5.8 L15.7,4.3";

        public static void Build(MainWindow w)
        {
            var e = w.Engine;
            // Linked fans read the GPU temperature at least every 5 s, whatever the GPU poll interval.
            e.Sensors.FansLinked = () => e.Settings.FanLinkEnabled;

            Shell.AddPlace(w, "Home", HomeIcon, null, null, Page("", () => new HomeView(w)));
            Shell.AddPlace(w, "Automation", AutoIcon, "Automation", PcInfo.Words("What the laptop does in each situation while the mode is Auto. The marked column is happening now.", "What the PC does in each situation while the mode is Auto. The marked column is happening now."),
                Page("", () => new AutomationView(w)));

            // The core tests and the statistics share one view (Views/CpuTestView.cs).
            CpuTestView cpu = null;
            Try("CPU tests", () => { cpu = new CpuTestView(w); return cpu; });
            // One view for the limits of both sides: its cards are on two tabs.
            PowerLimitsView limits = null;
            Try("power limits", () => { limits = new PowerLimitsView(w); return limits; });
            Shell.AddPlace(w, "Tuning", TuneIcon, "Tuning", null, new[] {
                Page("Fans", () => Needs(FanCard(w), c => c.Asus), () => Needs(new FanResponseCard(w), c => c.Asus), () => Has(new MakerCard(w), c => c.Maker)),
                Page("Processor", () => Needs(new SafetyLine(w, false), CpuTuning), () => Needs(new CurveOptimizerCard(e), c => c.Undervolt), () => IntelCpu.IsIntel() ? Needs(new IntelUndervoltCard(e), c => c.VoltageOffset) : null, () => Without("RogControl cannot undervolt this processor. It supports AMD Ryzen and Intel Core processors whose commands are known (Settings, App shows what was found).", c => SupportRules.Any(c.Undervolt, c.VoltageOffset)), () => limits == null ? null : Needs(limits, c => SupportRules.Any(c.Asus, c.CpuLimits))),
                Page("NVIDIA GPU", () => Needs(new SafetyLine(w, true), c => c.Nvidia), () => limits == null ? null : Needs(limits.GpuCard, c => c.Nvidia), () => limits == null ? null : Needs(new GpuCurveCard(w, limits), c => c.Nvidia), () => Needs(new GpuPowerCard(w), c => c.Nvidia), () => Needs(new GpuTestCard(w), c => c.Nvidia), () => limits == null ? null : limits.MemoryCard),
                Page("Core tests", () => cpu),
                Page("Safety", () => new StartupSafetyCard(w))
                // A desktop has no fans here that RogControl can set, so it opens on Processor. OrderBy keeps the order of the others.
                }.OrderBy(p => PcInfo.Desktop && p.Key == "Fans").ToArray());

            // A desktop shows these four on one tab: sleep left, keys right. A battery (UPS) still appears left.
            var battery = Column("Battery", () => Needs(Take(w.cardHealth), c => c.Battery), () => Needs(Take(w.cardCharge), c => c.Asus == Support.No ? Support.No : c.Battery), () => Has(new MakerBatteryCard(w), c => c.MakerBattery));
            var sleep = Column("Sleep", () => new SleepLidCard(w));
            var lighting = Column("Lighting", () => Needs(KeyboardCard(w), c => c.Lighting));
            var keys = Column("Keys", () => Needs(new FnKeysCard(w), c => c.Asus), () => new SpecialKeysCard(w));
            Shell.AddPlace(w, "Laptop", LaptopIcon, PcInfo.Words("Laptop", "This PC"), null, new[] {
                Pair("Screen and graphics",
                    Column("Screen", () => new VrrCard(w), () => Needs(new BacklightCard(w), c => SupportRules.Any(c.LocalDimming, c.Overdrive)), () => Needs(new FirmwareExtrasCard(w, FirmwareExtrasCard.Part.Screen), c => c.OptimalBrightness)),
                    Column("Colour", () => new DisplayColorCard(w)),
                    // Nothing third, so Graphics goes right as well: the two sides are about equally long.
                    Column(""),
                    Column("Graphics", () => Needs(new GpuModeCard(w), c => c.Mux), () => Needs(new FirmwareExtrasCard(w, FirmwareExtrasCard.Part.Graphics), c => c.IgpuMemory)))
                }.Concat(PcInfo.Desktop ? new[] { Pair("Sleep and keyboard", battery, keys, sleep, lighting) }
                    : new[] { Pair("Battery and sleep", battery, sleep), Pair("Keyboard", lighting, keys) }).Concat(new[] {
                Page("Memory", () => new StandbyCard(w), () => new MemoryMapCard(w)),
                Pair("System",
                    Column("Lights and sound", () => Needs(new FirmwareExtrasCard(w, FirmwareExtrasCard.Part.LightsAndSound), c => SupportRules.Any(c.StatusLed, c.BootSound))),
                    Column("Services", () => Needs(new AsusServicesCard(w), c => c.Asus)))
                }).ToArray());

            Shell.AddPlace(w, "History", HistoryIcon, "History", null,
                Page("Graphs", () => new StatsView(w), () => new FpsCard(w)),
                Page("Power saved", () => new IdleSavingCard(w)),
                Page("CPU cores", () => new CoresView(e), () => cpu == null ? null : cpu.CoreStatsCard));

            Shell.AddPlace(w, "Settings", SettingsIcon, "Settings", null,
                Page("App", () => new LanguageCard(w), () => Take(w.cardGeneral), () => new GpuSensorCard(w), () => new SupportCard()),
                Page("Profiles", () => new ProfileCard(w)),
                Page("Updates", () => new UpdateCard(w), () => new PrerequisitesCard(w)),
                Page("When something is wrong", () => Ui.Card(new SelfTestView()), () => new DiagnosticsView(e), () => new LoggingCard(w, w.tbLog)),
                Page("Undo", () => new ResetCard(w), () => new ResetAllCard(w)));

            // Tabs without a setting on this PC. 'What this PC supports' in Settings, App says what is missing.
            Rules.Add(() => Shell.ShowTab("Tuning", "Fans", SupportRules.Any(SystemCheck.Now.Asus, SystemCheck.Now.Maker) != Support.No));
            Rules.Add(() => Shell.ShowTab("Tuning", "Processor", CpuTuning(SystemCheck.Now) != Support.No));
            Rules.Add(() => Shell.ShowTab("Tuning", "Safety", SupportRules.Any(CpuTuning(SystemCheck.Now), SystemCheck.Now.Nvidia) != Support.No));
            Rules.Add(() => Shell.ShowTab("Tuning", "NVIDIA GPU", SystemCheck.Now.Nvidia != Support.No));
            Rules.Add(() => Shell.ShowTab("Laptop", "System", SystemCheck.Now.Asus != Support.No));

            // After every card, so the groups see which of their cards are hidden.
            SystemCheck.Changed += () => w.Dispatcher.BeginInvoke(new Action(ShowSupported));
            ShowSupported();

            Shell.Finish(w);
            Try("rail", () => { w.RailHost.Children.Add(new RailStatus(w)); return null; });
            Try("profile picker", () => { w.ProfileHost.Child = new ProfilePicker(w, true); return null; });
            // Last: it reads every view's controls once to know what is not a change.
            Try("changes bar", () => { w.BarHost.Child = new PendingBar(w); return null; });
        }

        // ---------- what the laptop has ----------

        static readonly List<Action> Rules = new List<Action>();

        // Undervolt or power limits of the processor; the ASUS firmware has limits of its own.
        static Support CpuTuning(SystemCheck c) { return SupportRules.Any(c.Asus, c.Undervolt, c.VoltageOffset, c.CpuLimits); }

        // A card for a part this laptop may not have: hidden once the hardware check (Services/SystemCheck.cs) says so.
        static UIElement Needs(UIElement card, Func<SystemCheck, Support> part)
        {
            Rules.Add(() => card.Visibility = part(SystemCheck.Now) == Support.No ? Visibility.Collapsed : Visibility.Visible);
            return card;
        }

        // A card only for laptops of other makers: hidden until the check has found one, so an ASUS laptop never shows it.
        static UIElement Has(UIElement card, Func<SystemCheck, Support> part)
        {
            Rules.Add(() => card.Visibility = part(SystemCheck.Now) == Support.Yes ? Visibility.Visible : Visibility.Collapsed);
            return card;
        }

        // The opposite of Needs: says why a page is empty, only while the part is missing.
        static UIElement Without(string text, Func<SystemCheck, Support> part)
        {
            var card = Ui.Card(Ui.Note(text));
            Rules.Add(() => card.Visibility = part(SystemCheck.Now) == Support.No ? Visibility.Visible : Visibility.Collapsed);
            return card;
        }

        static void ShowSupported() { foreach (var r in Rules) r(); }

        // Each card on its own, so one that fails to build does not take the page or the window down.
        static UIElement Try(string what, Func<UIElement> build)
        {
            try { return build(); }
            catch (Exception ex)
            {
                Log.Error("Building '" + what + "' failed: " + ex);
                return Ui.Card(Ui.Note("This part could not be shown. The log has the reason."));
            }
        }

        static KeyValuePair<string, FrameworkElement> Page(string name, params Func<UIElement>[] cards)
        {
            return new KeyValuePair<string, FrameworkElement>(name, Fill(new StackPanel(), name, cards));
        }

        static StackPanel Fill(StackPanel p, string name, Func<UIElement>[] cards)
        {
            foreach (var c in cards)
            {
                var card = Try(name, c);
                if (card != null) p.Children.Add(card);
            }
            return p;
        }

        // A headed group of cards on the Laptop page.
        static StackPanel Column(string name, params Func<UIElement>[] cards)
        {
            var p = new StackPanel();
            p.Children.Add(new TextBlock { Text = name, Visibility = name.Length > 0 ? Visibility.Visible : Visibility.Collapsed, FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 10) });
            Fill(p, name, cards);
            // A group without a card left loses its heading too.
            Rules.Add(() => p.Visibility = p.Children.Cast<UIElement>().Skip(1).Any(c => c.Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed);
            return p;
        }

        // Groups side by side in two columns while there is room for them, otherwise below each other.
        static KeyValuePair<string, FrameworkElement> Pair(string name, params StackPanel[] groups)
        {
            var left = new StackPanel();
            var right = new StackPanel();
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i < groups.Length; i++) (i % 2 == 0 ? left : right).Children.Add(groups[i]);
            grid.Children.Add(left);
            grid.Children.Add(right);
            Action<double> arrange = width =>
            {
                bool two = width >= 840 && left.Visibility == Visibility.Visible;
                Grid.SetColumnSpan(left, two ? 1 : 2);
                Grid.SetColumnSpan(right, two ? 1 : 2);
                Grid.SetColumn(right, two ? 1 : 0);
                Grid.SetRow(right, two ? 0 : 1);
                right.MaxWidth = width >= 840 && !two ? width / 2 : double.PositiveInfinity;
                right.HorizontalAlignment = double.IsInfinity(right.MaxWidth) ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
                left.Margin = new Thickness(0, 0, two ? 7 : 0, 0);
                right.Margin = new Thickness(two ? 7 : 0, 0, 0, 0);
            };
            arrange(900);
            grid.SizeChanged += (s, a) => { if (a.WidthChanged) arrange(a.NewSize.Width); };
            // Nothing left in the left column (a desktop without a battery): the right one takes its place. After the groups' own rules.
            Rules.Add(() =>
            {
                left.Visibility = left.Children.Cast<UIElement>().Any(c => c.Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;
                arrange(grid.ActualWidth > 0 ? grid.ActualWidth : 900);
            });
            return new KeyValuePair<string, FrameworkElement>(name, grid);
        }

        // Takes a card out of the hidden 'Parts' panel of MainWindow.xaml.
        static UIElement Take(Border card)
        {
            var p = card.Parent as Panel;
            if (p != null) p.Children.Remove(card);
            return card;
        }

        // Fan curves: the graph and the text boxes it edits go under the safety temperature.
        static UIElement FanCard(MainWindow w)
        {
            var safetyRow = (FrameworkElement)w.tbSafety.Parent;
            w.chkFanWrite.Content = Ui.Marked(new TextBlock { Text = "Allow writing fan curves to firmware", TextWrapping = TextWrapping.Wrap });
            System.Windows.Automation.AutomationProperties.SetName(w.chkFanWrite, "Allow writing fan curves to firmware");
            var graph = new FanCurveEditor(w);
            w.spFanCard.Children.Insert(w.spFanCard.Children.IndexOf(safetyRow) + 1, graph);
            Rules.Add(() =>
            {
                bool mid = SystemCheck.Now.MidFan != Support.No;
                w.spMid.Visibility = mid ? Visibility.Visible : Visibility.Collapsed;
                graph.ShowMid(mid);
            });
            return Take(w.cardFans);
        }

        // Keyboard lighting: the colour picker goes under the hex box it writes into.
        static UIElement KeyboardCard(MainWindow w)
        {
            var row = (FrameworkElement)w.tbKbColor.Parent;
            var card = (Panel)row.Parent;
            card.Children.Insert(card.Children.IndexOf(row) + 1, new KeyboardColorHelper(w));
            return Take(w.cardKeyboard);
        }
    }
}
