using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using RogControl.Services;

namespace RogControl
{
    public partial class SelfTestView : UserControl
    {
        readonly ObservableCollection<TestResult> _rows = new ObservableCollection<TestResult>();
        Engine _e;

        public SelfTestView()
        {
            InitializeComponent();
            icResults.ItemsSource = _rows;
            Loaded += OnLoaded;
            SystemCheck.Changed += () => Dispatcher.BeginInvoke(new Action(ShowSupported));
            ShowSupported();
        }

        // The write tests are for ASUS laptops; elsewhere they, their results and 'Reset test results' are hidden.
        bool HasFanTest { get { return SystemCheck.Now.Asus != Support.No; } }
        bool HasChargeTest { get { return HasFanTest && SystemCheck.Now.Battery != Support.No; } }

        void ShowSupported()
        {
            Func<bool, Visibility> v = on => on ? Visibility.Visible : Visibility.Collapsed;
            btnFan.Visibility = txGateFan.Visibility = btnReset.Visibility = txIntro.Visibility = v(HasFanTest);
            btnCharge.Visibility = txGateCharge.Visibility = v(HasChargeTest);
            txIntroReadOnly.Visibility = v(!HasFanTest);
        }

        void OnLoaded(object sender, RoutedEventArgs ev)
        {
            var w = Window.GetWindow(this) as MainWindow;
            if (w != null) _e = w.Engine;
            UpdateGates();
        }

        void UpdateGates()
        {
            if (_e == null) return;
            txGateCharge.Text = "Charge limit: " + SelfTestGate.ChargeInfo(_e.Settings);
            txGateFan.Text = "Fan writes: " + SelfTestGate.FanInfo();
        }

        void SetBusy(bool busy)
        {
            btnRun.IsEnabled = !busy;
            btnCharge.IsEnabled = !busy;
            btnFan.IsEnabled = !busy;
        }

        void Summary()
        {
            int p = _rows.Count(r => r.Status == TestStatus.Pass), w = _rows.Count(r => r.Status == TestStatus.Warn);
            int f = _rows.Count(r => r.Status == TestStatus.Fail), s = _rows.Count(r => r.Status == TestStatus.Skip);
            txSummary.Text = p + " passed, " + w + " warnings, " + f + " failed, " + s + " skipped";
        }

        async void BtnRun_Click(object sender, RoutedEventArgs ev)
        {
            if (_e == null) return;
            SetBusy(true);
            txSummary.Text = "Running...";
            try
            {
                var list = await Task.Run(() => new SelfTest(_e).RunChecks());
                _rows.Clear();
                foreach (var r in list) _rows.Add(r);
                Summary();
                Log.Info("Self-test (read-only) finished: " + txSummary.Text);
            }
            catch (Exception ex) { txSummary.Text = "Self-test failed: " + ex.Message; }
            finally { SetBusy(false); UpdateGates(); }
        }

        async void BtnCharge_Click(object sender, RoutedEventArgs ev)
        {
            if (_e == null) return;
            var ask = MessageBox.Show("This briefly sets the battery charge limit to 98%, reads it back, and then restores the previous value. It writes to the firmware even while dry run is on.\n\nContinue?", "Battery write test", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (ask != MessageBoxResult.Yes) return;
            SetBusy(true);
            try
            {
                var r = await Task.Run(() => new SelfTest(_e).ChargeWriteTest());
                _rows.Add(r);
                Summary();
            }
            catch (Exception ex) { txSummary.Text = "Battery test failed: " + ex.Message; }
            finally { SetBusy(false); UpdateGates(); }
        }

        async void BtnFan_Click(object sender, RoutedEventArgs ev)
        {
            if (_e == null) return;
            var ask = MessageBox.Show("Both fans will be forced to 100% (loud). You will be asked whether you saw and heard it, then normal fan control is restored. It writes to the firmware even while dry run is on.\n\nContinue?", "Fan test", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (ask != MessageBoxResult.Yes) return;
            SetBusy(true);
            var test = new SelfTest(_e);
            try
            {
                var start = await Task.Run(() => test.FanTestStart());
                _rows.Add(start);
                if (start.Status == TestStatus.Pass)
                {
                    var ans = MessageBox.Show("Did BOTH fans ramp up to full speed?\n\nThe fans are restored to normal after you answer.", "Fan test", MessageBoxButton.YesNo, MessageBoxImage.Question);
                    var fin = await Task.Run(() => test.FanTestFinish(ans == MessageBoxResult.Yes));
                    _rows.Add(fin);
                }
                Summary();
            }
            catch (Exception ex)
            {
                txSummary.Text = "Fan test failed: " + ex.Message;
                try { test.FanTestFinish(false); } catch { }
            }
            finally { SetBusy(false); UpdateGates(); }
        }

        void BtnCopy_Click(object sender, RoutedEventArgs ev)
        {
            var sb = new StringBuilder();
            sb.AppendLine("RogControl self-test report " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
            if (_e != null && HasChargeTest) sb.AppendLine("Charge limit: " + SelfTestGate.ChargeInfo(_e.Settings));
            if (_e != null && HasFanTest) sb.AppendLine("Fan writes: " + SelfTestGate.FanInfo());
            foreach (var r in _rows) sb.AppendLine("[" + r.Icon + "] " + r.Area + " / " + r.Name + ": " + r.Message);
            try { Clipboard.SetText(sb.ToString()); txSummary.Text = "Report copied to the clipboard"; }
            catch (Exception ex) { txSummary.Text = "Copy failed: " + ex.Message; }
        }

        void BtnReset_Click(object sender, RoutedEventArgs ev)
        {
            if (System.Windows.MessageBox.Show(HasChargeTest ? "Reset the self-test results?\n\nThe charge limit and fan writes are locked again until their tests pass once more."
                : Loc.T("Reset the self-test results? Fan writes are locked again until the fan test passes once more."),
                "Reset test results", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            SelfTestGate.Reset();
            UpdateGates();
            Log.Info("Self-test results reset; charge limit and fan writes are locked again");
        }
    }
}
