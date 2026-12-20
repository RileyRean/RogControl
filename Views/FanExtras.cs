using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RogControl.Models;
using RogControl.Services;

namespace RogControl
{
    // Fans section: puts the curve graph editor (Views/FanCurveEditor.cs) into the Fan curves card, under the safety
    // temperature row and above the curve text boxes it edits, and adds the 'Fan response' card after the Fan curves card
    // (its buttons save at once, so it is not part of the card that 'Apply fan settings' saves).
    public static class FanExtras
    {
        public static void Install(MainWindow w)
        {
            // Linked fans read the GPU temperature at least every 5 s, whatever the GPU poll interval.
            var e = w.Engine;
            e.Sensors.FansLinked = () => e.Settings.FanLinkEnabled;
            try
            {
                var safetyRow = w.tbSafety.Parent as StackPanel;
                var card = safetyRow != null ? safetyRow.Parent as StackPanel : null;
                if (card == null) { Log.Warn("Fans tab layout not recognised: fan curve graph not added"); }
                else
                {
                    try { card.Children.Insert(card.Children.IndexOf(safetyRow) + 1, new FanCurveEditor(w)); }
                    catch (Exception ex) { Log.Error("Installing the fan curve graph failed: " + ex); }
                }
                var panel = GeneralExtras.FindPanel(w.tbSafety);
                if (panel == null) { Log.Warn("Fans tab layout not recognised: fan response card not added"); return; }
                panel.Children.Add(new FanResponseCard(w));
            }
            catch (Exception ex) { Log.Error("Installing the fan response card failed: " + ex); }
        }
    }

    // Fan response as rows of buttons. A click saves at once; the active choice is highlighted.
    // The presets are the main control; the four separate values are under 'Fine tuning'.
    public class FanResponseCard : Border
    {
        class OptRow
        {
            public List<Border> Buttons = new List<Border>();
            public double[] Values;
            public Func<AppSettings, double> Get;
            public TextBlock Custom;
        }

        static readonly Brush Idle = UiExtras.Br("#33363F");
        static readonly Brush Hover = UiExtras.Br("#454A5A");
        static readonly Brush Active = Ui.Accent;
        static readonly Brush Grey = Ui.Muted;

        // Order of every preset: averaging seconds, spin up seconds, spin down seconds, jump degrees.
        static readonly string[] PresetNames = { "Quiet", "Balanced", "Responsive", "Instant" };
        static readonly double[][] PresetValues =
        {
            new double[] { 10, 8, 40, 6 },
            new double[] { 6, 4, 20, 4 },
            new double[] { 3, 2, 10, 3 },
            new double[] { 0, 0, 0, 0 }
        };

        readonly MainWindow _w;
        readonly List<OptRow> _rows = new List<OptRow>();
        readonly List<Border> _presetButtons = new List<Border>();
        readonly TextBlock _status = Ui.Status();
        readonly TextBlock _presetCustom = new TextBlock { Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4), Text = "Custom values are in use (see fine tuning).", Visibility = Visibility.Collapsed };

        public FanResponseCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            var stack = new StackPanel();
            stack.Children.Add(Ui.Title("Fan response"));
            stack.Children.Add(Ui.Note("How quickly the fans follow the temperature while linked fans are on. A click is saved at once and used at the next poll (no Apply needed); the safety temperature in the Fan curves card always forces 100% at once."));

            var presetWrap = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            for (int p = 0; p < PresetNames.Length; p++)
            {
                int index = p;
                var b = MakeButton(PresetNames[p], () => ApplyPreset(index));
                _presetButtons.Add(b);
                presetWrap.Children.Add(b);
            }
            stack.Children.Add(presetWrap);
            stack.Children.Add(_presetCustom);

            var fine = new StackPanel();
            AddRow(fine, "Temperature averaging", "G-Helper averages over about 6 seconds, which stops the fans from jumping on short spikes.",
                new[] { "Off", "3 s", "6 s", "10 s", "15 s" }, new double[] { 0, 3, 6, 10, 15 },
                s => s.FanTempAvgSeconds, (s, v) => s.FanTempAvgSeconds = v);
            AddRow(fine, "Spin up", "Time the fans need to go from 0 to 100% when it gets hotter.",
                new[] { "Instant", "2 s", "4 s", "8 s", "15 s" }, new double[] { 0, 2, 4, 8, 15 },
                s => s.FanRampUpSeconds, (s, v) => s.FanRampUpSeconds = v);
            AddRow(fine, "Spin down", "Time the fans need to go from 100% to 0 when it cools down.",
                new[] { "Instant", "10 s", "20 s", "40 s", "90 s" }, new double[] { 0, 10, 20, 40, 90 },
                s => s.FanRampDownSeconds, (s, v) => s.FanRampDownSeconds = v);
            AddRow(fine, "Jump on sudden heat", "Skip the spin-up and go straight to the curve value when the temperature rises this much within one poll.",
                new[] { "Off", "3 \u00B0C", "4 \u00B0C", "6 \u00B0C", "10 \u00B0C" }, new double[] { 0, 3, 4, 6, 10 },
                s => s.FanSuddenRiseC, (s, v) => s.FanSuddenRiseC = v);

            stack.Children.Add(Ui.Advanced(fine, "Fine tuning"));
            stack.Children.Add(_status);
            Child = stack;
            SettingsEvents.Replaced += Refresh;
            Refresh();
        }

        static void Paint(Border b, bool selected, bool hover)
        {
            b.Background = selected ? Active : hover ? Hover : Idle;
        }

        static Border MakeButton(string text, Action click)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14, 7, 14, 7),
                Margin = new Thickness(0, 0, 8, 8),
                Cursor = Cursors.Hand,
                Background = Idle,
                Tag = false,
                Child = new TextBlock { Text = text }
            };
            b.MouseEnter += (s, a) => Paint(b, (bool)b.Tag, true);
            b.MouseLeave += (s, a) => Paint(b, (bool)b.Tag, false);
            b.MouseLeftButtonUp += (s, a) => click();
            Ui.Clickable(b, text, click);
            return b;
        }

        void AddRow(StackPanel host, string title, string hint, string[] names, double[] values, Func<AppSettings, double> get, Action<AppSettings, double> set)
        {
            var row = new OptRow { Values = values, Get = get };
            var head = Ui.Section(title);
            head.Margin = new Thickness(0, 8, 0, 0);
            host.Children.Add(head);
            var note = Ui.Note(hint);
            note.Margin = new Thickness(0, 2, 0, 6);
            host.Children.Add(note);
            var wrap = new WrapPanel();
            for (int i = 0; i < names.Length; i++)
            {
                double v = values[i];
                var b = MakeButton(names[i], () => { set(_w.Engine.Settings, v); Saved(); });
                row.Buttons.Add(b);
                wrap.Children.Add(b);
            }
            host.Children.Add(wrap);
            row.Custom = new TextBlock { Foreground = Grey, Margin = new Thickness(0, 0, 0, 4), Visibility = Visibility.Collapsed };
            host.Children.Add(row.Custom);
            _rows.Add(row);
        }

        void ApplyPreset(int p)
        {
            var s = _w.Engine.Settings;
            s.FanTempAvgSeconds = PresetValues[p][0];
            s.FanRampUpSeconds = PresetValues[p][1];
            s.FanRampDownSeconds = PresetValues[p][2];
            s.FanSuddenRiseC = PresetValues[p][3];
            Saved();
        }

        void Saved()
        {
            var s = _w.Engine.Settings;
            ConfigService.Save(s);
            Refresh();
            _status.Text = "Saved " + DateTime.Now.ToString("HH:mm:ss");
            Log.Info("Fan response saved: averaging " + s.FanTempAvgSeconds + " s, spin up " + s.FanRampUpSeconds + " s, spin down " + s.FanRampDownSeconds + " s, jump " + s.FanSuddenRiseC + " C");
        }

        void Refresh()
        {
            var s = _w.Engine.Settings;
            foreach (var r in _rows)
            {
                double cur = r.Get(s);
                bool any = false;
                for (int i = 0; i < r.Buttons.Count; i++)
                {
                    bool sel = Math.Abs(r.Values[i] - cur) < 0.01;
                    any = any || sel;
                    r.Buttons[i].Tag = sel;
                    Paint(r.Buttons[i], sel, false);
                }
                r.Custom.Text = any ? "" : "Current custom value: " + cur.ToString("0.##", CultureInfo.InvariantCulture);
                r.Custom.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
            }
            bool anyPreset = false;
            for (int p = 0; p < PresetNames.Length; p++)
            {
                bool sel = true;
                for (int k = 0; k < 4 && k < _rows.Count; k++)
                    if (Math.Abs(_rows[k].Get(s) - PresetValues[p][k]) >= 0.01) sel = false;
                anyPreset = anyPreset || sel;
                _presetButtons[p].Tag = sel;
                Paint(_presetButtons[p], sel, false);
            }
            _presetCustom.Visibility = anyPreset ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
