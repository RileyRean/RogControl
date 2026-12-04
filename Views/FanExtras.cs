using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using RogControl.Services;

namespace RogControl
{
    // Adds the 'Fan response' card to the Fans tab (below the safety temperature row).
    public static class FanExtras
    {
        public static void Install(MainWindow w)
        {
            try
            {
                var safetyRow = w.tbSafety.Parent as StackPanel;
                var panel = safetyRow != null ? safetyRow.Parent as StackPanel : null;
                if (panel == null) { Log.Warn("Fans tab layout not recognised: fan response card not added"); return; }
                panel.Children.Insert(panel.Children.IndexOf(safetyRow) + 1, new FanResponseCard(w));
            }
            catch (Exception ex) { Log.Error("Installing the fan response card failed: " + ex); }
        }
    }

    public class FanResponseCard : Border
    {
        readonly MainWindow _w;
        readonly TextBox _avg = new TextBox { Width = 70 };
        readonly TextBox _up = new TextBox { Width = 70 };
        readonly TextBox _down = new TextBox { Width = 70 };
        readonly TextBox _jump = new TextBox { Width = 70 };
        readonly TextBlock _status = new TextBlock { Foreground = UiExtras.Br("#A8A8A8"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };

        public FanResponseCard(MainWindow w)
        {
            _w = w;
            UiExtras.CardStyle(this, new Thickness(0, 10, 0, 6));
            var apply = new Button { Content = "Apply fan response" };
            apply.Click += (s, a) => { Save(); _status.Text = "Saved " + DateTime.Now.ToString("HH:mm:ss"); };
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            bar.Children.Add(apply);
            bar.Children.Add(_status);
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = "Fan response (how fast the fans spin up and down)", FontSize = 15, FontWeight = FontWeights.SemiBold });
            stack.Children.Add(new TextBlock
            {
                Text = "G-Helper averages the temperature over about 6 seconds before it reads the curve; the other settings come from RogControl's own ramp. They only matter while linked fans are on, and take effect at the next poll. 0 means instant.",
                Foreground = UiExtras.Br("#A8A8A8"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8)
            });
            stack.Children.Add(Row("Temperature averaging (seconds, G-Helper uses 6)", _avg));
            stack.Children.Add(Row("Spin up: seconds to go from 0 to 100%", _up));
            stack.Children.Add(Row("Spin down: seconds to go from 100% to 0", _down));
            stack.Children.Add(Row("Jump straight to the curve value when the temperature rises by (C) within one poll", _jump));
            stack.Children.Add(new TextBlock { Text = "The safety temperature above always forces 100% at once.", Foreground = UiExtras.Br("#A8A8A8"), Margin = new Thickness(0, 4, 0, 0) });
            stack.Children.Add(bar);
            Child = stack;
            Load();
        }

        static StackPanel Row(string label, TextBox box)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
            row.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 5, 10, 0) });
            row.Children.Add(box);
            return row;
        }

        static string F(double v) { return v.ToString("0.##", CultureInfo.InvariantCulture); }

        static double P(string t, double def, double min, double max)
        {
            double v;
            if (!double.TryParse((t ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return def;
            return Math.Max(min, Math.Min(max, v));
        }

        void Load()
        {
            var s = _w.Engine.Settings;
            _avg.Text = F(s.FanTempAvgSeconds);
            _up.Text = F(s.FanRampUpSeconds);
            _down.Text = F(s.FanRampDownSeconds);
            _jump.Text = F(s.FanSuddenRiseC);
        }

        void Save()
        {
            var s = _w.Engine.Settings;
            s.FanTempAvgSeconds = P(_avg.Text, 6, 0, 60);
            s.FanRampUpSeconds = P(_up.Text, 4, 0, 120);
            s.FanRampDownSeconds = P(_down.Text, 20, 0, 600);
            s.FanSuddenRiseC = P(_jump.Text, 4, 0, 30);
            ConfigService.Save(s);
            Load();
            Log.Info("Fan response saved: averaging " + s.FanTempAvgSeconds + " s, spin up " + s.FanRampUpSeconds + " s, spin down " + s.FanRampDownSeconds + " s, jump " + s.FanSuddenRiseC + " C");
        }
    }
}
