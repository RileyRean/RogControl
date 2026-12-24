using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RogControl.Services;

namespace RogControl
{
    // One look for the whole window: the same colours, spacing, titles, notes, rows and a fold-out 'Advanced' section.
    // Views build their cards from these helpers instead of their own copies.
    //
    // One way to apply for the whole window:
    //   - Settings a view collects (SettingsEvents.Collecting) and power limits wait for the bar at the bottom
    //     (Views/PendingBar.cs): it lists what differs from the settings in use, with Discard and Apply. Their cards have
    //     no Apply button of their own.
    //   - Switches and buttons that act at once save at once; their card says so.
    //     The line is Ui.AtOnce.
    //   - Everything in Tuning waits for the bar. 'Send now' sends what is in use without the start delay; the processor's
    //     undervolt goes out only that way or at start, because a wrong value can crash the PC.
    //
    // Colour: greys, plus the colour of the power mode (Silent blue, Balanced green, Turbo orange). Nothing else is coloured
    // except states (good, warning, problem) and the lines in graphs.
    public static class Ui
    {
        public static readonly Brush Text = UiExtras.Br("#F0F1F3");
        public static readonly Brush Muted = UiExtras.Br("#B2B9C3");
        public static readonly Brush Good = UiExtras.Br("#5CC49C");
        public static readonly Brush Warn = UiExtras.Br("#F0C064");
        public static readonly Brush Bad = UiExtras.Br("#F6A599");
        // The chosen one of several buttons: a light fill with dark text.
        public static readonly Brush Accent = UiExtras.Br("#F0F1F3");
        public static readonly Brush OnAccent = UiExtras.Br("#16181B");
        // Dark text on a surface in the colour of the power mode.
        public static readonly Brush OnMode = UiExtras.Br("#111315");
        // Mono-spaced text in reports and logs; everything else uses the window's Barlow.
        public static readonly FontFamily Mono = new FontFamily("Consolas");

        static FontFamily _font;
        // The window's font (App.xaml AppFont), for text drawn in graphs.
        public static FontFamily Font
        {
            get { return _font ?? (_font = (Application.Current == null ? null : Application.Current.TryFindResource("AppFont") as FontFamily) ?? new FontFamily("Segoe UI")); }
        }

        // The colour of a power mode: for surfaces and marks, and the lighter one for text on the dark cards.
        public static Brush ModeFill(PState p) { return UiExtras.Br(p == PState.Saver ? "#5B9BD9" : p == PState.Balanced ? "#3FAE86" : p == PState.Performance ? "#E0912A" : "#98A2B0"); }
        public static Brush ModeText(PState p) { return UiExtras.Br(p == PState.Saver ? "#7DB4EA" : p == PState.Balanced ? "#5CC49C" : p == PState.Performance ? "#EBA548" : "#B2B9C3"); }
        public static string ModeName(PState p) { return p == PState.Saver ? "Silent" : p == PState.Balanced ? "Balanced" : p == PState.Performance ? "Turbo" : ""; }

        // A square in the colour of a power mode, in front of its name.
        public static FrameworkElement ModeMark(PState p, double size = 12)
        {
            return new Border { Width = size, Height = size, CornerRadius = new CornerRadius(3), Background = ModeFill(p), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        }

        // A card: a panel a little lighter than the page, round corners, a gap below.
        public static Border Card(UIElement child)
        {
            var b = new Border { Child = child };
            UiExtras.CardStyle(b, new Thickness(0, 0, 0, 14));
            return b;
        }

        // The line on every card whose switches do not wait for the bar at the bottom.
        public static TextBlock AtOnce() { return Note("Changes on this card are used at once."); }

        // The one mark for features that have not been confirmed on real laptops yet.
        public static Border Experimental()
        {
            return new Border
            {
                BorderBrush = Warn, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 0, 7, 1), Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, ToolTip = "Not confirmed on real laptops yet. Start with small changes.",
                Child = new TextBlock { Text = "Experimental", Foreground = Warn, FontSize = 13 }
            };
        }

        // A text with the mark after it.
        public static FrameworkElement Marked(TextBlock text)
        {
            var d = new DockPanel { LastChildFill = false };
            d.Children.Add(text);
            d.Children.Add(Experimental());
            return d;
        }

        // Card title (17 px semibold) with optional buttons on the right.
        public static UIElement Title(string text, params UIElement[] right) { return Title(text, false, right); }

        public static UIElement Title(string text, bool experimental, params UIElement[] right)
        {
            var name = new TextBlock { Text = text, FontSize = 17, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            FrameworkElement t = experimental ? Marked(name) : name;
            if (right == null || right.Length == 0) return t;
            var dock = new DockPanel { LastChildFill = true };
            var bar = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            foreach (var r in right) { if (r is FrameworkElement fe) fe.Margin = new Thickness(8, 0, 0, 0); bar.Children.Add(r); }
            DockPanel.SetDock(bar, Dock.Right);
            dock.Children.Add(bar);
            dock.Children.Add(t);
            return dock;
        }

        // A sub-heading inside a card.
        public static TextBlock Section(string text)
        {
            return new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 4) };
        }

        // Grey explanation text.
        public static TextBlock Note(string text)
        {
            return new TextBlock { Text = text, Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) };
        }

        // A status line that buttons and timers write to. It takes no room while it is empty.
        public static TextBlock Status()
        {
            return HideEmpty(new TextBlock { Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
        }

        public static TextBlock HideEmpty(TextBlock t)
        {
            var style = new Style(typeof(TextBlock));
            var empty = new Trigger { Property = TextBlock.TextProperty, Value = "" };
            empty.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed));
            style.Triggers.Add(empty);
            t.Style = style;
            return t;
        }

        public static CheckBox Check(string text, double indent = 0)
        {
            return new CheckBox { Content = text, Margin = new Thickness(indent, 6, 0, 6) };
        }

        public static TextBox Number(double width = 64)
        {
            return new TextBox { Width = width, Margin = new Thickness(0, 2, 8, 2), TextAlignment = TextAlignment.Right, VerticalContentAlignment = VerticalAlignment.Center };
        }

        // A label followed by controls on one line.
        public static Panel Row(string label, params UIElement[] items)
        {
            var r = new WrapPanel { Margin = new Thickness(0, 3, 0, 3) };
            if (!string.IsNullOrEmpty(label)) r.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            foreach (var i in items) r.Children.Add(i);
            return r;
        }

        // The button that applies a card: light fill (App.xaml PrimaryButton).
        public static Button Primary(Button b) { return Styled(b, "PrimaryButton"); }

        // A button that resets, deletes or gives something up: red outline (App.xaml DangerButton).
        public static Button Danger(Button b) { return Styled(b, "DangerButton"); }

        static Button Styled(Button b, string key)
        {
            var s = Application.Current == null ? null : Application.Current.TryFindResource(key) as Style;
            if (s != null) b.Style = s;
            return b;
        }

        // Buttons in a row that wraps, with the same gap between them.
        public static WrapPanel Buttons(params Button[] buttons)
        {
            var w = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (var b in buttons) { b.Margin = new Thickness(0, 0, 8, 4); w.Children.Add(b); }
            return w;
        }

        // A fold-out part of a card for settings most people never change. Closed by default.
        public static Expander Advanced(UIElement content, string header = "Advanced settings", bool open = false, bool experimental = false)
        {
            var name = new TextBlock { Text = header, FontWeight = FontWeights.SemiBold, Foreground = Muted };
            var e = new Expander
            {
                Header = experimental ? Marked(name) : name,
                Content = content,
                IsExpanded = open,
                Margin = new Thickness(0, 10, 0, 0)
            };
            // The header toggle (App.xaml) takes its screen-reader name from the Expander.
            System.Windows.Automation.AutomationProperties.SetName(e, header);
            return e;
        }

        // Makes a clickable Border (or other element that is not a Button) usable from the keyboard: a tab stop with the
        // app's focus ring (App.xaml FocusRing), Enter or Space acts like the click, and a name for screen readers.
        // The caller keeps its own mouse handler; click is what Enter and Space do.
        public static void Clickable(FrameworkElement e, string name, Action click)
        {
            e.Focusable = true;
            KeyboardNavigation.SetIsTabStop(e, true);
            e.FocusVisualStyle = Application.Current == null ? null : Application.Current.TryFindResource("FocusRing") as Style;
            AutomationProperties.SetName(e, name);
            e.KeyDown += (s, a) =>
            {
                if (a.Key != Key.Enter && a.Key != Key.Space) return;
                a.Handled = true;
                click();
            };
        }

        // A graph with the text it stands for on its right, or below it while there is no room.
        public static Grid Beside(FrameworkElement graph, UIElement side)
        {
            var right = new ContentControl { Content = side, Focusable = false };
            var g = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.Children.Add(graph);
            g.Children.Add(right);
            Action<bool> arrange = two =>
            {
                Grid.SetColumnSpan(graph, two ? 1 : 2);
                Grid.SetColumnSpan(right, two ? 1 : 2);
                Grid.SetColumn(right, two ? 1 : 0);
                Grid.SetRow(right, two ? 0 : 1);
                right.Width = two ? 190 : double.NaN;
                right.Margin = two ? new Thickness(16, 0, 0, 0) : new Thickness(0, 10, 0, 0);
            };
            arrange(true);
            g.SizeChanged += (s, a) => { if (a.WidthChanged) arrange(a.NewSize.Width >= 620); };
            return g;
        }

        // A vertical group of controls.
        public static StackPanel Stack(params UIElement[] items)
        {
            var s = new StackPanel();
            foreach (var i in items) if (i != null) s.Children.Add(i);
            return s;
        }
    }
}
