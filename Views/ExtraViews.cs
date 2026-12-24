using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using RogControl.Services;

namespace RogControl
{
    // Brushes and the card look.
    public static class UiExtras
    {
        static readonly Dictionary<string, Brush> BrushCache = new Dictionary<string, Brush>(StringComparer.OrdinalIgnoreCase);

        // Frozen and cached: timers ask for the same colours every few seconds.
        public static Brush Br(string hex)
        {
            lock (BrushCache)
            {
                Brush b;
                if (BrushCache.TryGetValue(hex, out b)) return b;
                b = (Brush)new BrushConverter().ConvertFromString(hex);
                b.Freeze();
                BrushCache[hex] = b;
                return b;
            }
        }

        public static void CardStyle(Border b, Thickness margin)
        {
            b.Background = Br("#2D3137");
            b.CornerRadius = new CornerRadius(10);
            b.Padding = new Thickness(20, 16, 20, 18);
            b.Margin = margin;
        }
    }

    // Diagnostics (Settings, When something is wrong): one card with the main actions (run, copy report) and the rarely used log tools folded away,
    // then the report and the live list of warnings and errors filling the rest of the tab.
    public class DiagnosticsView : UserControl
    {
        readonly Engine _e;
        readonly TextBox _report = new TextBox();
        readonly TextBox _problems = new TextBox();
        readonly TextBlock _status = Ui.Status();
        readonly Button _run = new Button { Content = "Run diagnostics" };

        public DiagnosticsView(Engine e)
        {
            _e = e;
            var copyReport = new Button { Content = "Copy report" };
            var copyLog = new Button { Content = "Copy full log" };
            var folder = new Button { Content = "Open log folder" };
            _run.Click += RunDiag;
            copyReport.Click += (s, a) => { if (_report.Text.Length > 0) CopyText(_report.Text); else _status.Text = Loc.T("Run the diagnostics first."); };
            copyLog.Click += (s, a) => CopyText(Log.Dump());
            folder.Click += (s, a) =>
            {
                try
                {
                    string exe = Proc.SystemExe("explorer.exe");
                    if (exe == null) { _status.Text = "explorer.exe not found. The log folder is " + Log.Dir; return; }
                    using (Process.Start(new ProcessStartInfo(exe, "\"" + Log.Dir + "\"") { UseShellExecute = false })) { }
                }
                catch (Exception ex) { _status.Text = ex.Message; }
            };

            var card = Ui.Card(Ui.Stack(
                Ui.Title("Diagnostics", _run, copyReport),
                Ui.Note("Press 'Run diagnostics' while the slowdown or stutter is happening, then copy the report."),
                Ui.Advanced(Ui.Stack(
                    Ui.Note("The log files are kept in the log folder. Turn on the verbose log (Log card below) for more detail."),
                    Ui.Buttons(copyLog, folder)), "More log tools"),
                _status));
            card.Margin = new Thickness(0, 0, 0, 10);

            StyleBox(_report);
            StyleBox(_problems);
            // Shown once there is a report.
            _report.Visibility = Visibility.Collapsed;

            // The page scrolls as a whole, so the boxes have a fixed height.
            _report.Height = 320;
            _problems.Height = 200;
            var label = Ui.Section("Warnings and errors from the log");
            Content = Ui.Stack(card, _report, label, _problems);
            Margin = new Thickness(0, 0, 0, 14);

            foreach (var line in Log.Dump().Split('\n'))
            {
                string l = line.TrimEnd('\r');
                if (IsProblem(l)) _problems.AppendText(l + Environment.NewLine);
            }
            Log.Line += OnLogLine;
        }

        static void StyleBox(TextBox t)
        {
            t.IsReadOnly = true;
            t.Background = UiExtras.Br("#16181B");
            t.Foreground = Ui.Text;
            t.FontFamily = Ui.Mono;
            t.FontSize = 13;
            t.TextWrapping = TextWrapping.Wrap;
            t.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }

        static bool IsProblem(string l) { return l.Contains("[WARN]") || l.Contains("[ERROR]"); }

        void OnLogLine(string line)
        {
            if (!IsProblem(line)) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _problems.AppendText(line + Environment.NewLine);
                if (_problems.Text.Length > 60000) _problems.Text = _problems.Text.Substring(30000);
                _problems.ScrollToEnd();
            }));
        }

        void CopyText(string text)
        {
            try { Clipboard.SetText(text ?? ""); _status.Text = "Copied"; }
            catch (Exception ex) { _status.Text = "Copy failed: " + ex.Message; }
        }

        async void RunDiag(object sender, RoutedEventArgs a)
        {
            _run.IsEnabled = false;
            _status.Text = "Running...";
            try
            {
                string r = await Task.Run(() => DiagnosticsService.BuildReport(_e));
                _report.Text = r;
                _report.Visibility = Visibility.Visible;
                _status.Text = "Done " + DateTime.Now.ToString("HH:mm:ss");
                Log.Info("Diagnostics report generated from the window");
            }
            catch (Exception ex)
            {
                _status.Text = "Failed: " + ex.Message;
                Log.Error("Diagnostics failed: " + ex);
            }
            finally { _run.IsEnabled = true; }
        }
    }
}
