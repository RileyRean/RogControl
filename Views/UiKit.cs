using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace RogControl
{
    // One look for every card RogControl adds: the same colours, spacing, titles, notes, rows and a fold-out
    // 'Advanced' section, so the tabs read the same and the main settings stay short. Views should build their
    // cards from these helpers instead of their own copies.
    //
    // One Apply model for the whole app:
    //   - Typed values (text boxes, sliders, lists of numbers) are saved by the Apply button in the same card, directly
    //     under the controls it saves (PowerView cards: Apply and Revert in the title). The XAML sections Display,
    //     Battery, Fans, Keyboard and General follow this too: their own controls are one card (MainWindow.xaml,
    //     styles SectionCard and ApplyBar) with the section's Apply button at the bottom of that card; 'Save all' in the
    //     title bar saves these and the Power modes, Games, CPU limit and Graphics cards at once (SettingsEvents.SavingAll). Cards that installers add go before or after that card, never inside it,
    //     unless they only edit its controls (the fan curve graph, the keyboard colour picker).
    //   - Switches (check boxes, mode and preset buttons, radio choices that act at once) save at once; their card says
    //     so in its note and has no Apply button.
    public static class Ui
    {
        public static readonly Brush Text = UiExtras.Br("#E6E6E6");
        public static readonly Brush Muted = UiExtras.Br("#A8A8A8");
        public static readonly Brush Good = UiExtras.Br("#7BD88F");
        public static readonly Brush Warn = UiExtras.Br("#FFB74D");
        public static readonly Brush Bad = UiExtras.Br("#FF6E6E");
        public static readonly Brush Accent = UiExtras.Br("#3A5FCD");

        // A card: dark panel, 1 px edge, 6 px corners, 12 px gap below.
        public static Border Card(UIElement child)
        {
            var b = new Border { Child = child };
            UiExtras.CardStyle(b, new Thickness(0, 0, 0, 12));
            b.Padding = new Thickness(14, 10, 14, 12);
            return b;
        }

        // Card title (15 pt semibold) with optional buttons on the right.
        public static UIElement Title(string text, params UIElement[] right)
        {
            var t = new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            if (right == null || right.Length == 0) return t;
            var dock = new DockPanel { LastChildFill = true };
            var bar = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var r in right) { if (r is FrameworkElement fe) fe.Margin = new Thickness(6, 0, 0, 0); bar.Children.Add(r); }
            DockPanel.SetDock(bar, Dock.Right);
            dock.Children.Add(bar);
            dock.Children.Add(t);
            return dock;
        }

        // A sub-heading inside a card.
        public static TextBlock Section(string text)
        {
            return new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 2) };
        }

        // Grey explanation text.
        public static TextBlock Note(string text)
        {
            return new TextBlock { Text = text, Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) };
        }

        // A status line that buttons and timers write to.
        public static TextBlock Status()
        {
            return new TextBlock { Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        }

        public static CheckBox Check(string text, double indent = 0)
        {
            return new CheckBox { Content = text, Margin = new Thickness(indent, 4, 0, 4) };
        }

        public static TextBox Number(double width = 64)
        {
            return new TextBox { Width = width, Margin = new Thickness(0, 2, 8, 2), TextAlignment = TextAlignment.Right, VerticalContentAlignment = VerticalAlignment.Center };
        }

        // A label followed by controls on one line.
        public static StackPanel Row(string label, params UIElement[] items)
        {
            var r = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
            if (!string.IsNullOrEmpty(label)) r.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            foreach (var i in items) r.Children.Add(i);
            return r;
        }

        // The button that applies a card: blue accent (App.xaml PrimaryButton).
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
        public static Expander Advanced(UIElement content, string header = "Advanced settings", bool open = false)
        {
            var e = new Expander
            {
                Header = new TextBlock { Text = header, FontWeight = FontWeights.SemiBold, Foreground = Muted },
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

        // A vertical group of controls.
        public static StackPanel Stack(params UIElement[] items)
        {
            var s = new StackPanel();
            foreach (var i in items) if (i != null) s.Children.Add(i);
            return s;
        }
    }
}
