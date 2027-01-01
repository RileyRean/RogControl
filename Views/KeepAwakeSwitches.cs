using System.Windows;
using System.Windows.Controls;
using RogControl.Services;

namespace RogControl
{
    // 'Keep awake' and 'Screen on too', used in the left menu (below each other) and in the tray panel (side by side).
    public class KeepAwakeSwitches : StackPanel
    {
        readonly MainWindow _w;
        readonly CheckBox _on = new CheckBox { Content = "Keep awake", FontWeight = FontWeights.SemiBold };
        readonly CheckBox _screen = new CheckBox { Content = "Screen on too" };
        // Above the switches: both places hang from the bottom, so the switch stays under the mouse when this appears.
        readonly TextBlock _note = new TextBlock { Foreground = Ui.Warn, FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6), Visibility = Visibility.Collapsed };
        bool _refused;

        public KeepAwakeSwitches(MainWindow w, bool sideBySide)
        {
            _w = w;
            _on.ToolTip = PcInfo.Words("The laptop does not fall asleep by itself; the screen may still switch off. The power button, the lid and Sleep in the Start menu work as always. Off again when RogControl closes.",
                "The PC does not fall asleep by itself; the screen may still switch off. The power button and Sleep in the Start menu work as always. Off again when RogControl closes.");
            _screen.ToolTip = "Also keeps the screen from switching off while Keep awake is on.";
            ToolTipService.SetShowOnDisabled(_screen, true);
            var row = new StackPanel { Orientation = sideBySide ? Orientation.Horizontal : Orientation.Vertical };
            _on.Margin = new Thickness(0);
            _screen.Margin = sideBySide ? new Thickness(24, 0, 0, 0) : new Thickness(0, 8, 0, 0);
            row.Children.Add(_on);
            row.Children.Add(_screen);
            Children.Add(_note);
            Children.Add(row);
            _on.Click += (s, a) => Send();
            _screen.Click += (s, a) => Send();
            Refresh();
        }

        void Send()
        {
            _refused = !KeepAwake.Set(_on.IsChecked == true, _screen.IsChecked == true);
            Refresh();
        }

        // Called every second by the left menu and the tray panel, so both show a change made in the other.
        public void Refresh()
        {
            _on.IsChecked = KeepAwake.On;
            _screen.IsChecked = KeepAwake.Screen;
            _screen.IsEnabled = KeepAwake.On;
            var b = _w.Engine.Battery;
            string note = _refused ? "Windows refused this."
                : KeepAwake.On && PcInfo.ModernStandby && b.Present && !b.OnAc ? "On battery Windows can still put it to sleep after a while." : null;
            _note.Text = note == null ? "" : Loc.T(note);
            _note.Visibility = note == null ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
