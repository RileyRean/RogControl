using System;
using System.IO;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // The product's crash guard with real files in a temporary folder. Every FreshStart.Run is one start of RogControl.
    public class TuningGuardTests : IDisposable
    {
        readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "TuningGuard-" + Guid.NewGuid().ToString("N"))).FullName;
        public void Dispose() { Directory.Delete(_dir, true); }

        static string Marker(string dir) { return Path.Combine(dir, "tuning-active.txt"); }
        static string Suspect(string dir) { return Path.Combine(dir, "tuning-crash.txt"); }

        // A folder where the marker's temporary file goes makes every write of the marker fail.
        static string Block(string dir) { return Marker(dir) + ".tmp"; }

        static string At(DateTime utc) { return utc.ToString("o"); }

        // The marker of a session that began days before this Windows start and was active until a day before it.
        static void WriteOldMarker(string dir, string body)
        {
            var boot = TuningGuard.BootUtc;
            File.WriteAllText(Marker(dir), At(boot.AddDays(-1)) + "\nboot " + At(boot.AddDays(-10)) + "\n" + body);
        }

        static string Event(string provider, int id, string data) { return "<Event><System><Provider Name='" + provider + "'/><EventID>" + id + "</EventID><TimeCreated SystemTime='" + At(TuningGuard.BootUtc) + "'/></System><EventData>" + data + "</EventData></Event>"; }
        static string WindowsStarted { get { return Event("EventLog", 6005, ""); } }
        static string BlueScreen(int code) { return Event("Microsoft-Windows-Kernel-Power", 41, "<Data Name='BugcheckCode'>" + code + "</Data>"); }

        [Fact]
        public void BeforeAValueIsSent_TheMarkerNamesIt()
        {
            FreshStart.Run(_dir, dir =>
            {
                Assert.True(TuningGuard.CurveSending(1, -10));
                Assert.Contains("active curve", File.ReadAllText(Marker(dir)));
                Assert.Contains("curve per core -10", File.ReadAllText(Marker(dir)));
                Assert.True(TuningGuard.LimitsSending("CPU 80 W"));
                Assert.True(TuningGuard.GpuCurve("NVIDIA GPU curve up to 2000 MHz"));
                string all = File.ReadAllText(Marker(dir));
                Assert.Contains("active curve limits", all);
                Assert.Contains("limits CPU 80 W", all);
                Assert.Contains("gpucurve NVIDIA GPU curve up to 2000 MHz", all);
                Assert.Contains("boot ", all);
            });
        }

        [Fact]
        public void AFailedMarkerWrite_RefusesEverySend_AndNotesNothing()
        {
            FreshStart.Run(_dir, dir =>
            {
                Assert.True(TuningGuard.CurveSending(1, -10));
                string was = File.ReadAllText(Marker(dir));
                var since = TuningGuard.CurveSinceUtc;
                Directory.CreateDirectory(Block(dir));

                Assert.False(TuningGuard.CurveSending(TuningGuard.AllCores, -20));
                Assert.False(TuningGuard.CurveSending(2, -20));
                Assert.False(TuningGuard.VoltageSending("voltage -50 mV"));
                Assert.False(TuningGuard.LimitsSending("CPU 80 W"));
                Assert.False(TuningGuard.GpuCurve("NVIDIA GPU curve"));

                Assert.True(TuningGuard.CurveActive);
                Assert.False(TuningGuard.LimitsActive || TuningGuard.GpuCurveActive || TuningGuard.GpuTuned);
                Assert.Equal("", TuningGuard.LimitsText);
                Assert.Equal(since, TuningGuard.CurveSinceUtc);
                Assert.Equal(was, File.ReadAllText(Marker(dir)));

                // Core 1 is still the only one noted: back at 0 it leaves nothing.
                TuningGuard.CurveSent(1, 0, true);
                Assert.False(TuningGuard.ValuesActive);
            });
        }

        [Fact]
        public void WithTheCrashGuardOff_AMissingMarkerRefusesNothing()
        {
            FreshStart.Run(_dir, dir =>
            {
                Directory.CreateDirectory(Block(dir));
                TuningGuard.GuardOn = () => false;
                Assert.True(TuningGuard.CurveSending(TuningGuard.AllCores, -20));
                Assert.True(TuningGuard.CurveActive);
            });
        }

        [Fact]
        public void ZeroIsAlwaysAllowed_AlsoWithoutAMarkerAndAfterACrash()
        {
            WriteOldMarker(_dir, "active curve\ncurve all cores -30");
            FreshStart.Run(_dir, dir =>
            {
                Assert.True(TuningGuard.CurveSuspected);
                Directory.CreateDirectory(Block(dir));
                Assert.True(TuningGuard.CurveSending(TuningGuard.AllCores, 0));
                Assert.True(TuningGuard.CurveSending(1, 0));
                Assert.True(TuningGuard.GpuCurve(""));
            });
        }

        [Fact]
        public void SetBackToZero_TheMarkerGoes()
        {
            FreshStart.Run(_dir, dir =>
            {
                Assert.True(TuningGuard.CurveSending(TuningGuard.AllCores, -20));
                // The processor did not take the 0: the value is still there.
                TuningGuard.CurveSent(TuningGuard.AllCores, 0, false);
                Assert.True(File.Exists(Marker(dir)));
                TuningGuard.CurveSent(TuningGuard.AllCores, 0, true);
                Assert.False(File.Exists(Marker(dir)) || TuningGuard.ValuesActive);
            });
        }

        [Fact]
        public void AMarkerNobodyCanRead_CountsAsACrash_AndIsKept()
        {
            File.WriteAllText(Marker(_dir), At(DateTime.UtcNow) + "\nactive curve");
            string text = File.ReadAllText(Marker(_dir));
            FreshStart.Run(_dir, dir =>
            {
                using (new FileStream(Marker(dir), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    Assert.True(TuningGuard.SuspectedCrash);
                    Assert.True(TuningGuard.CurveSuspected && TuningGuard.LimitsSuspected);
                    Assert.False(TuningGuard.LimitsAllowed(true, 0));
                }
                TuningGuard.AppExit();
            });
            Assert.Equal(text, File.ReadAllText(Marker(_dir)));
        }

        [Fact]
        public void AfterACrash_TheValuesStayOff_AlsoAfterTheNextNormalStart_UntilTheAnswer()
        {
            WriteOldMarker(_dir, "active curve limits\ncurve all cores -30\nlimits CPU 80 W");
            FreshStart.Run(_dir, dir =>
            {
                Assert.True(TuningGuard.CurveSuspected && TuningGuard.LimitsSuspected);
                Assert.Contains("all cores -30", TuningGuard.Suspect.Values);
                TuningGuard.AppExit();
            });
            // Nothing was active in the session in between, and it ended normally.
            for (int start = 2; start <= 3; start++)
                FreshStart.Run(_dir, dir =>
                {
                    Assert.False(File.Exists(Marker(dir)));
                    Assert.True(TuningGuard.CurveSuspected && TuningGuard.LimitsSuspected, "forgotten at a later start");
                    Assert.False(TuningGuard.LimitsAllowed(true, 0));
                    // Only the crash guard holds them back.
                    Assert.True(TuningGuard.LimitsAllowed(false, 0));
                    TuningGuard.AppExit();
                });
            FreshStart.Run(_dir, dir => { TuningGuard.Clear("other"); Assert.True(TuningGuard.LimitsAllowed(true, 0)); });
            FreshStart.Run(_dir, dir => Assert.False(TuningGuard.SuspectedCrash || File.Exists(Suspect(dir))));
        }

        [Fact]
        public void OnlyTheKindThatWasActive_IsHeldBack()
        {
            WriteOldMarker(_dir, "active curve\ncurve all cores -30");
            FreshStart.Run(_dir, dir => Assert.True(TuningGuard.CurveSuspected && !TuningGuard.LimitsSuspected && TuningGuard.LimitsAllowed(true, 0)));
        }

        [Fact]
        public void ANormalShutDown_IsNoCrash()
        {
            WriteOldMarker(_dir, "active curve\ncurve all cores -30");
            FreshStart.Run(_dir, dir =>
            {
                Proc.SystemLog = WindowsStarted;
                Assert.False(TuningGuard.SuspectedCrash || File.Exists(Marker(dir)));
            });
        }

        [Fact]
        public void RestartedInTheSameWindowsStart_TheValuesAreStillActive_AndNoCrash()
        {
            FreshStart.Run(_dir, dir => Assert.True(TuningGuard.CurveSending(TuningGuard.AllCores, -20)));
            FreshStart.Run(_dir, dir => Assert.True(TuningGuard.CurveActive && !TuningGuard.SuspectedCrash && File.Exists(Marker(dir))));
        }

        // 0x116, the graphics driver.
        [Fact]
        public void AGraphicsBlueScreen_LetsTheValuesApplyOnceMore()
        {
            WriteOldMarker(_dir, "active curve limits\ncurve all cores -30\nlimits CPU 80 W");
            FreshStart.Run(_dir, dir =>
            {
                Proc.SystemLog = WindowsStarted + BlueScreen(0x116);
                Assert.False(TuningGuard.SuspectedCrash);
                Assert.Equal(CrashCause.Graphics, TuningGuard.PassNotice.Cause);
            });
            WriteOldMarker(_dir, "active curve\ncurve all cores -30");
            FreshStart.Run(_dir, dir =>
            {
                Proc.SystemLog = WindowsStarted + BlueScreen(0x116);
                Assert.True(TuningGuard.CurveSuspected, "a second crash within 7 days");
            });
        }

        [Fact]
        public void AGraphicsBlueScreen_WithARaisedGpuClock_HoldsTheValuesBack()
        {
            WriteOldMarker(_dir, "active limits\nlimits NVIDIA core clock offset 150 MHz");
            FreshStart.Run(_dir, dir =>
            {
                Proc.SystemLog = WindowsStarted + BlueScreen(0x116);
                Assert.True(TuningGuard.LimitsSuspected);
            });
        }

        [Fact]
        public void AGraphicsBlueScreen_WithAGpuCurve_HoldsTheValuesBack()
        {
            WriteOldMarker(_dir, "active limits\ngpucurve NVIDIA GPU curve up to 2000 MHz");
            FreshStart.Run(_dir, dir =>
            {
                Proc.SystemLog = WindowsStarted + BlueScreen(0x116);
                Assert.True(TuningGuard.LimitsSuspected);
            });
        }

        const string Raise = "NVIDIA GPU power limit raised +10 W";

        // The driver already has the raise when it is noted, so it stays noted also when the marker cannot be written; the caller is
        // told and takes it back.
        [Fact]
        public void ARaisedGpuPowerLimit_IsNotForgottenWhenTheMarkerFails()
        {
            FreshStart.Run(_dir, dir =>
            {
                Assert.True(TuningGuard.MarkerWorks());
                Assert.False(File.Exists(Marker(dir)));
                Directory.CreateDirectory(Block(dir));
                Assert.False(TuningGuard.MarkerWorks());
                Assert.False(TuningGuard.GpuPower(Raise));
                TuningGuard.GuardOn = () => false;
                Assert.False(TuningGuard.GpuPower(Raise));
                Assert.True(TuningGuard.GpuPowerActive && TuningGuard.GpuTuned);
                TuningGuard.GuardOn = () => true;
                // Another value that is refused does not take it away.
                Assert.False(TuningGuard.GpuCurve("NVIDIA GPU curve"));
                Assert.True(TuningGuard.GpuPowerActive && !TuningGuard.GpuCurveActive);
                Directory.Delete(Block(dir));
                Assert.True(TuningGuard.GpuPower(Raise));
                Assert.Contains("active limits", File.ReadAllText(Marker(dir)));
                Assert.Contains("gpupower " + Raise, File.ReadAllText(Marker(dir)));
                Assert.True(TuningGuard.GpuPower(""));
                Assert.False(File.Exists(Marker(dir)) || TuningGuard.ValuesActive);
            });
        }

        [Fact]
        public void ARaisedGpuPowerLimit_SurvivesARestartOfRogControl()
        {
            FreshStart.Run(_dir, dir =>
            {
                Assert.True(TuningGuard.GpuPower(Raise));
                File.WriteAllText(Path.Combine(dir, "since.txt"), TuningGuard.GpuSinceUtc.Ticks.ToString());
                TuningGuard.AppExit();
            });
            FreshStart.Run(_dir, dir =>
            {
                var since = new DateTime(long.Parse(File.ReadAllText(Path.Combine(dir, "since.txt"))), DateTimeKind.Utc);
                Assert.True(TuningGuard.GpuPowerActive && !TuningGuard.LimitsActive && !TuningGuard.SuspectedCrash);
                Assert.Equal(Raise, TuningGuard.GpuTuning);
                Assert.Equal(since, TuningGuard.GpuSinceUtc);
                // Noted again at every check: the driver watch must not start its time again.
                Assert.True(TuningGuard.GpuPower(Raise));
                Assert.Equal(since, TuningGuard.GpuSinceUtc);
            });
        }

        [Fact]
        public void AGraphicsBlueScreen_WithARaisedGpuPowerLimit_HoldsTheValuesBack()
        {
            WriteOldMarker(_dir, "active limits\ngpupower " + Raise);
            FreshStart.Run(_dir, dir =>
            {
                Proc.SystemLog = WindowsStarted + BlueScreen(0x116);
                Assert.True(TuningGuard.LimitsSuspected && !TuningGuard.CurveSuspected);
                Assert.Equal(Raise, TuningGuard.Suspect.Values);
                Assert.False(TuningGuard.GpuPowerActive);
            });
        }

        [Fact]
        public void TheStartDelay_HoldsAutomaticLimitsBack()
        {
            FreshStart.Run(_dir, dir =>
            {
                Assert.True(TuningGuard.LimitsAllowed(true, 0));
                // Counted from the start of the test run.
                Assert.False(TuningGuard.LimitsAllowed(true, 240));
                Assert.False(TuningGuard.LimitsAllowed(false, 240));
            });
        }
    }
}
