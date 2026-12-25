using System;
using System.Collections.Generic;
using System.Linq;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // The crash guard's decisions: did Windows stop normally, what caused the crash, and may the values apply again.
    public class CrashRulesTests
    {
        static readonly DateTime Last = new DateTime(2026, 12, 20, 18, 0, 0, DateTimeKind.Utc);
        static readonly DateTime Start = Last.AddHours(2);

        static SystemEvent Ev(string provider, int id, DateTime utc, uint code = 0) { return new SystemEvent { Provider = provider, Id = id, Utc = utc, Bugcheck = code }; }
        static SystemEvent Boot(DateTime utc) { return Ev(CrashRules.EventLogSource, 6005, utc); }
        static SystemEvent Dirty(DateTime utc, uint code = 0) { return Ev(CrashRules.KernelPower, 41, utc, code); }
        static CrashVerdict Judge(params SystemEvent[] e) { return CrashRules.Judge(e, Last, false, false); }

        [Fact]
        public void NormalShutdown_IsNoCrash() { Assert.Equal(CrashCause.None, Judge(Boot(Start)).Cause); }

        [Theory]
        [InlineData(0u, CrashCause.Unclear)]
        [InlineData(0x116u, CrashCause.Graphics)]
        [InlineData(0x119u, CrashCause.Graphics)]
        [InlineData(0x124u, CrashCause.Tuning)]
        [InlineData(0x101u, CrashCause.Tuning)]
        [InlineData(0xAu, CrashCause.Unclear)]
        [InlineData(0x3Bu, CrashCause.Unclear)]
        public void Cause_FollowsTheBlueScreen(uint code, CrashCause cause)
        {
            // Kernel-Power 41 may be written a little before or after event 6005.
            Assert.Equal(cause, Judge(Boot(Start), Dirty(Start.AddSeconds(-4), code)).Cause);
            Assert.Equal(cause, Judge(Boot(Start), Dirty(Start.AddSeconds(4), code)).Cause);
        }

        // The shape of 'wevtutil qe /f:xml'; the data of these events as people quote them, not read from a real log yet.
        [Theory]
        [InlineData("Display", 4101, "<Data>nvlddmkm</Data><Data></Data>", true)]
        [InlineData("Display", 4101, "<Data>amdkmdag</Data>", false)]
        [InlineData("nvlddmkm", 153, "<Data>\\Device\\Video3</Data><Data>Resetting TDR occurred on GPUID:100</Data>", true)]
        [InlineData("nvlddmkm", 153, "<Data>\\Device\\Video3</Data><Data>Error occurred on GPUID: 100</Data>", false)]
        [InlineData("nvlddmkm", 14, "<Data>TDR</Data>", false)]
        public void NvidiaRestart_IsRecognised(string provider, int id, string data, bool restart)
        {
            string xml = "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='" + provider + "'/><EventID Qualifiers='0'>" + id
                + "</EventID><TimeCreated SystemTime='2026-12-20T18:00:00.0000000Z'/></System><EventData>" + data + "</EventData></Event>";
            Assert.Equal(restart, CrashRules.IsNvidiaRestart(Assert.Single(CrashRules.Parse(xml))));
        }

        [Fact]
        public void ProcessorError_OutweighsAGraphicsBlueScreen()
        {
            Assert.Equal(CrashCause.Tuning, CrashRules.Judge(new[] { Boot(Start), Dirty(Start, 0x116) }, Last, false, true).Cause);
        }

        [Fact]
        public void BlueScreenReport_FillsInAMissingCode()
        {
            Assert.Equal(CrashCause.Graphics, Judge(Boot(Start), Dirty(Start), Ev(CrashRules.BlueScreen, 1001, Start.AddMinutes(1), 0x116)).Cause);
        }

        [Fact]
        public void CrashOfALaterSession_IsNotBlamed()
        {
            var later = Start.AddHours(5);
            Assert.Equal(CrashCause.None, Judge(Boot(Start), Boot(later), Dirty(later.AddSeconds(-3))).Cause);
        }

        [Fact]
        public void UnreadableLog_HoldsTheValuesBack()
        {
            Assert.Equal(CrashCause.Unclear, CrashRules.Judge(null, Last, false, false).Cause);
            Assert.Equal(CrashCause.Unclear, Judge().Cause);
            // Windows had asked to shut down: without a sign of a crash it did.
            Assert.Equal(CrashCause.None, CrashRules.Judge(null, Last, true, false).Cause);
            Assert.Equal(CrashCause.Unclear, CrashRules.Judge(new[] { Dirty(Start) }, Last, true, false).Cause);
        }

        [Fact]
        public void CancelledShutdownThenCrash_IsACrash()
        {
            Assert.Equal(CrashCause.Unclear, CrashRules.Judge(new[] { Boot(Start), Dirty(Start) }, Last, true, false).Cause);
        }

        [Fact]
        public void FreePass_OnlyOnceAndNeverInATest()
        {
            var v = Judge(Boot(Start), Dirty(Start, 0x116));
            var none = new List<CrashRecord>();
            Assert.True(CrashRules.FreePass(v, false, none));
            Assert.False(CrashRules.FreePass(v, true, none));
            Assert.False(CrashRules.FreePass(v, false, null));
            Assert.False(CrashRules.FreePass(v, false, new[] { new CrashRecord { AtUtc = Start.AddDays(-6), Cause = CrashCause.Unclear } }));
            Assert.True(CrashRules.FreePass(v, false, new[] { new CrashRecord { AtUtc = Start.AddDays(-8), Cause = CrashCause.Graphics } }));
        }

        [Theory]
        [InlineData(0u)]
        [InlineData(0x124u)]
        [InlineData(0xAu)]
        public void FreePass_OnlyAfterAGraphicsBlueScreen(uint code)
        {
            Assert.False(CrashRules.FreePass(Judge(Boot(Start), Dirty(Start, code)), false, new List<CrashRecord>()));
        }

        [Fact]
        public void OtherBoot_IgnoresClockCorrections()
        {
            var boot = Last;
            var written = boot.AddHours(3);
            // The same start, clock moved by 12 seconds and by 20 minutes.
            Assert.False(CrashRules.OtherBoot(boot, written, boot.AddSeconds(12), TimeSpan.FromHours(4)));
            Assert.False(CrashRules.OtherBoot(boot, written, boot.AddMinutes(-20), TimeSpan.FromHours(4)));
            // Restarted: seen from the short uptime, and later from the start time.
            Assert.True(CrashRules.OtherBoot(boot, written, written.AddMinutes(1), TimeSpan.FromMinutes(2)));
            Assert.True(CrashRules.OtherBoot(boot, written, written.AddMinutes(1), TimeSpan.FromHours(9)));
            // Written right after the start.
            Assert.True(CrashRules.OtherBoot(boot, boot.AddSeconds(20), boot.AddSeconds(50), TimeSpan.FromMinutes(5)));
        }

        [Fact]
        public void Parse_ReadsWevtutilXml()
        {
            const string ns = "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='";
            var went = new DateTime(2026, 12, 20, 19, 58, 7, DateTimeKind.Local);
            string bin = string.Concat(new[] { 2026, 12, 0, 20, 19, 58, 7, 0 }.Select(x => (x & 255).ToString("X2") + (x >> 8).ToString("X2")));
            string xml = ns + "Microsoft-Windows-Kernel-Power' Guid='{x}'/><EventID>41</EventID><TimeCreated SystemTime='2026-12-20T20:00:01.1234567Z'/></System><EventData><Data Name='BugcheckCode'>278</Data><Data Name='SleepInProgress'>0</Data></EventData></Event>"
                + ns + "EventLog'/><EventID Qualifiers='32768'>6008</EventID><TimeCreated SystemTime='2026-12-20T20:00:05.0Z'/></System><EventData><Data>19:58:07</Data><Data>20. 12. 2026</Data><Binary>" + bin + "0000</Binary></EventData></Event>"
                + ns + "Microsoft-Windows-WER-SystemErrorReporting'/><EventID Qualifiers='16384'>1001</EventID><TimeCreated SystemTime='2026-12-20T20:01:00.0Z'/></System><EventData><Data Name='param1'>0x00000124 (0x0, 0x1, 0x2, 0x3)</Data></EventData></Event>";
            var l = CrashRules.Parse(xml);
            Assert.Equal(new[] { 41, 6008, 1001 }, l.Select(e => e.Id));
            Assert.Equal(0x116u, l[0].Bugcheck);
            Assert.Equal(DateTimeKind.Utc, l[0].Utc.Kind);
            Assert.Equal(went, l[1].WentDownLocal);
            Assert.Equal(0x124u, l[2].Bugcheck);
            Assert.Empty(CrashRules.Parse(""));
        }

        [Fact]
        public void TimeOfTheCrash_ComesFromTheLogWhenPlausible()
        {
            var e = Ev(CrashRules.EventLogSource, 6008, Start.AddSeconds(1));
            e.WentDownLocal = Start.AddMinutes(-3).ToLocalTime();
            Assert.Equal(Start.AddMinutes(-3), Judge(Boot(Start), e).AtUtc);
            e.WentDownLocal = Start.AddYears(-3).ToLocalTime();
            Assert.Equal(Start, Judge(Boot(Start), e).AtUtc);
        }
    }
}
