using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using RogControl.Models;
using Xunit;

namespace RogControl.Tests
{
    // AppSettings repairs hand-edited or old settings files and profiles. Undervolt values never leave -100..0.
    public class AppSettingsNormalizeTests
    {
        [Fact]
        public void Defaults_AreSafe()
        {
            var s = new AppSettings();
            Assert.True(s.DryRun);
            Assert.False(s.UvAck);
            Assert.False(s.UvExtendedRange);
            Assert.False(s.UvApplyOnStart);
            Assert.True(s.UvCrashGuard);
            Assert.Equal(0, s.UvOffset);
            Assert.Equal("unchanged", s.FnKeysMode);
            Assert.Equal("0x00120057", s.AsusBatteryLimitDeviceId);
        }

        [Theory]
        [InlineData(-5, 1, 0)]
        [InlineData(5, 5, 5)]
        [InlineData(int.MaxValue, 60, 120)]
        public void PollTimes_StayInTheirBoxesRange(int value, int poll, int gpu)
        {
            var s = new AppSettings { PollSeconds = value, GpuPollSeconds = value };
            s.Normalize();
            Assert.Equal(poll, s.PollSeconds);
            Assert.Equal(gpu, s.GpuPollSeconds);
        }

        [Fact]
        public void UvFloor_IsMinus50UnlessExtendedRange()
        {
            var s = new AppSettings();
            Assert.Equal(-50, s.UvFloor);
            s.UvExtendedRange = true;
            Assert.Equal(-100, s.UvFloor);
            Assert.Equal(AppSettings.UvHardFloor, s.UvFloor);
        }

        [Fact]
        public void UndervoltValues_ClampToMinus100To0()
        {
            for (int v = -300; v <= 300; v++)
            {
                var s = new AppSettings { UvOffset = v, UvMin = v, UvCoreOffsets = new List<int> { v, v } };
                int expected = Math.Max(-100, Math.Min(0, v));
                Assert.Equal(expected, s.UvOffset);
                Assert.Equal(expected, s.UvMin);
                Assert.All(s.UvCoreOffsets, c => Assert.Equal(expected, c));
            }
        }

        [Theory]
        [InlineData(int.MaxValue)]
        [InlineData(int.MinValue)]
        public void UndervoltValues_ClampExtremes(int v)
        {
            var s = new AppSettings { UvOffset = v, UvMin = v, UvCoreOffsets = new List<int> { v } };
            Assert.InRange(s.UvOffset, -100, 0);
            Assert.InRange(s.UvMin, -100, 0);
            Assert.InRange(s.UvCoreOffsets[0], -100, 0);
        }

        [Fact]
        public void UndervoltValues_FromJson_AreClamped()
        {
            // settings.json and profiles are read with System.Text.Json (ConfigService, ProfileStore).
            var s = JsonSerializer.Deserialize<AppSettings>("{\"UvOffset\": 30, \"UvMin\": -500, \"UvCoreOffsets\": [5, -20, -150, 0, 2147483647]}");
            s.Normalize();
            Assert.Equal(0, s.UvOffset);
            Assert.Equal(-100, s.UvMin);
            Assert.Equal(new List<int> { 0, -20, -100, 0, 0 }, s.UvCoreOffsets);
        }

        [Fact]
        public void UvCoreOffsets_NullBecomesEmptyList()
        {
            var s = new AppSettings { UvCoreOffsets = null };
            Assert.NotNull(s.UvCoreOffsets);
            Assert.Empty(s.UvCoreOffsets);
            var j = JsonSerializer.Deserialize<AppSettings>("{\"UvCoreOffsets\": null}");
            j.Normalize();
            Assert.NotNull(j.UvCoreOffsets);
        }

        [Fact]
        public void MemoryCleaning_OnlyAfterAGameByDefault_AndNumbersStayInRange()
        {
            var s = new AppSettings();
            Assert.True(s.StandbyClosedGame);
            Assert.False(s.StandbyIdle || s.StandbyInGame);
            Assert.Equal(60, s.StandbyWindowsMinutes);
            s.StandbyAfterGameMinutes = -1;
            s.StandbyLeastMb = 0;
            s.StandbyWindowsMinutes = 100000;
            s.Normalize();
            Assert.Equal(1, s.StandbyAfterGameMinutes);
            Assert.Equal(256, s.StandbyLeastMb);
            Assert.Equal(480, s.StandbyWindowsMinutes);
        }

        // The cleaner reads the app's own choice, not the default of its interface.
        [Fact]
        public void WindowsOwnFiles_AreNeverCleaned_UnlessTheOwnerWants()
        {
            var s = new AppSettings();
            StandbyCore.IStandbySettings i = s;
            Assert.False(s.StandbyWindowsToo);
            Assert.Equal(StandbyCore.StandbyWindowsFiles.Never, i.StandbyWindows);
            s.Normalize();
            Assert.False(s.StandbyWindowsToo);
            s.StandbyWindowsToo = true;
            s.StandbyWindowsMinutes = 90;
            s.Normalize();
            Assert.Equal(StandbyCore.StandbyWindowsFiles.OwnTime, i.StandbyWindows);
            Assert.Equal(90, i.StandbyWindowsMinutes);
            string json = JsonSerializer.Serialize(s);
            Assert.Contains("\"StandbyWindowsToo\":true", json);
            Assert.DoesNotContain("\"StandbyWindows\"", json);
            Assert.True(JsonSerializer.Deserialize<AppSettings>(json).StandbyWindowsToo);
        }

        [Fact]
        public void Lists_AreNeverNullAfterNormalize()
        {
            var s = new AppSettings
            {
                ExtraGameFolders = null, ManualProcesses = null, IgnoredProcesses = null, HeavyProcesses = null,
                InstallProcesses = null, SavedColors = null, CpuFanCurve = null, GpuFanCurve = null, MidFanCurve = null,
                SteamPath = null, ActiveProfile = null, FnKeysMode = null, AsusBatteryLimitDeviceId = null
            };
            s.Normalize();
            Assert.NotNull(s.ExtraGameFolders);
            Assert.NotNull(s.ManualProcesses);
            Assert.NotNull(s.IgnoredProcesses);
            Assert.NotNull(s.HeavyProcesses);
            Assert.NotNull(s.InstallProcesses);
            Assert.NotNull(s.SavedColors);
            Assert.NotNull(s.UvCoreOffsets);
            Assert.True(s.CpuFanCurve.Count >= 2);
            Assert.True(s.GpuFanCurve.Count >= 2);
            Assert.True(s.MidFanCurve.Count >= 2);
            Assert.Equal("", s.SteamPath);
            Assert.Equal("", s.ActiveProfile);
            Assert.Equal("unchanged", s.FnKeysMode);
            Assert.Equal("0x00120057", s.AsusBatteryLimitDeviceId);
        }

        [Fact]
        public void NullJsonLists_AreRepaired()
        {
            var s = JsonSerializer.Deserialize<AppSettings>(
                "{\"HeavyProcesses\":null,\"InstallProcesses\":null,\"CpuFanCurve\":null,\"GpuFanCurve\":[null,{\"Temp\":50,\"Percent\":40}],\"SavedColors\":null}");
            s.Normalize();
            Assert.NotNull(s.HeavyProcesses);
            Assert.NotNull(s.InstallProcesses);
            Assert.NotNull(s.SavedColors);
            Assert.True(s.CpuFanCurve.Count >= 2);
            Assert.True(s.GpuFanCurve.Count >= 2);
            Assert.DoesNotContain(null, s.GpuFanCurve);
        }

        [Theory]
        [InlineData(0, 60)]
        [InlineData(-5, 60)]
        [InlineData(59, 60)]
        [InlineData(60, 60)]
        [InlineData(75, 75)]
        [InlineData(80, 80)]
        [InlineData(81, 80)]
        [InlineData(100, 80)]
        [InlineData(int.MaxValue, 80)]
        [InlineData(int.MinValue, 60)]
        public void ChargeLimit_ClampsTo60To80(int input, int expected)
        {
            var s = new AppSettings { ChargeLimitPercent = input };
            s.Normalize();
            Assert.Equal(expected, s.ChargeLimitPercent);
        }

        [Theory]
        [InlineData(-1, 0)]
        [InlineData(0, 0)]
        [InlineData(128, 128)]
        [InlineData(255, 255)]
        [InlineData(256, 255)]
        [InlineData(int.MinValue, 0)]
        [InlineData(int.MaxValue, 255)]
        public void KeyboardColour_ClampsToByte(int input, int expected)
        {
            var s = new AppSettings { KeyboardR = input, KeyboardG = input, KeyboardB = input };
            s.Normalize();
            Assert.Equal(expected, s.KeyboardR);
            Assert.Equal(expected, s.KeyboardG);
            Assert.Equal(expected, s.KeyboardB);
        }

        [Theory]
        [InlineData(-10, 0)]
        [InlineData(5, 5)]
        [InlineData(240, 240)]
        [InlineData(10000, 240)]
        public void StartDelay_Clamps(int input, int expected)
        {
            var s = new AppSettings { UvStartDelayMinutes = input };
            s.Normalize();
            Assert.Equal(expected, s.UvStartDelayMinutes);
        }

        [Theory]
        [InlineData(0, 60)]
        [InlineData(88, 88)]
        [InlineData(200, 95)]
        public void FanSafetyTemp_Clamps(int input, int expected)
        {
            var s = new AppSettings { FanSafetyTemp = input };
            s.Normalize();
            Assert.Equal(expected, s.FanSafetyTemp);
        }

        [Fact]
        public void FanCurves_AreClampedAndNullPointsRemoved()
        {
            var s = new AppSettings
            {
                CpuFanCurve = new List<FanPoint> { new FanPoint { Temp = -20, Percent = -5 }, null, new FanPoint { Temp = 500, Percent = 250 } },
                GpuFanCurve = new List<FanPoint> { null, new FanPoint { Temp = 50, Percent = 50 } },
                MidFanCurve = new List<FanPoint>()
            };
            s.Normalize();
            Assert.Equal(2, s.CpuFanCurve.Count);
            Assert.Equal(0, s.CpuFanCurve[0].Temp);
            Assert.Equal(0, s.CpuFanCurve[0].Percent);
            Assert.Equal(110, s.CpuFanCurve[1].Temp);
            Assert.Equal(100, s.CpuFanCurve[1].Percent);
            Assert.Equal(AppSettings.DefaultCurve().Count, s.GpuFanCurve.Count); // one point left: default curve
            Assert.Equal(AppSettings.DefaultCurve().Count, s.MidFanCurve.Count);
        }

        [Fact]
        public void NaNAndInfinity_AreReplaced()
        {
            foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            {
                var s = new AppSettings
                {
                    EnterSaverAfterMinutes = bad, EnterPerformanceAfterMinutes = bad, EnergySaverDelayMinutes = bad,
                    FanRampUpSeconds = bad, FanRampDownSeconds = bad, FanSuddenRiseC = bad, FanTempAvgSeconds = bad,
                    CpuScanSecondsPerCore = bad, CpuAllCoreSeconds = bad, CpuTuneMinutes = bad
                };
                s.Normalize();
                var d = new AppSettings();
                Assert.Equal(d.EnterSaverAfterMinutes, s.EnterSaverAfterMinutes);
                Assert.Equal(d.EnterPerformanceAfterMinutes, s.EnterPerformanceAfterMinutes);
                Assert.Equal(d.EnergySaverDelayMinutes, s.EnergySaverDelayMinutes);
                Assert.Equal(d.FanRampUpSeconds, s.FanRampUpSeconds);
                Assert.Equal(d.FanRampDownSeconds, s.FanRampDownSeconds);
                Assert.Equal(d.FanSuddenRiseC, s.FanSuddenRiseC);
                Assert.Equal(d.FanTempAvgSeconds, s.FanTempAvgSeconds);
                Assert.Equal(d.CpuScanSecondsPerCore, s.CpuScanSecondsPerCore);
                Assert.Equal(d.CpuAllCoreSeconds, s.CpuAllCoreSeconds);
                Assert.Equal(d.CpuTuneMinutes, s.CpuTuneMinutes);
            }
        }

        [Fact]
        public void FiniteValues_AreClampedToTheCardRanges()
        {
            var s = new AppSettings { EnterSaverAfterMinutes = 1e9, FanRampUpSeconds = -4, CpuScanSecondsPerCore = 1, CpuTuneMinutes = 0 };
            s.Normalize();
            Assert.Equal(240, s.EnterSaverAfterMinutes);
            Assert.Equal(0, s.FanRampUpSeconds);
            Assert.Equal(10, s.CpuScanSecondsPerCore);
            Assert.Equal(0.5, s.CpuTuneMinutes);
        }

        [Theory]
        [InlineData("fkeys", "fkeys")]
        [InlineData("system", "system")]
        [InlineData("unchanged", "unchanged")]
        [InlineData(null, "unchanged")]
        [InlineData("", "unchanged")]
        [InlineData("FKEYS", "unchanged")]
        [InlineData(" fkeys", "unchanged")]
        [InlineData("anything", "unchanged")]
        public void FnKeysMode_IsNormalised(string input, string expected)
        {
            var s = new AppSettings { FnKeysMode = input };
            s.Normalize();
            Assert.Equal(expected, s.FnKeysMode);
        }

        [Theory]
        [InlineData("0x00120057", "0x00120057")]
        [InlineData("0x120057", "0x120057")]
        [InlineData(" 0x00120057 ", " 0x00120057 ")]
        [InlineData("0x00120058", "0x00120057")]
        [InlineData("0x00110022", "0x00120057")]
        [InlineData("garbage", "0x00120057")]
        [InlineData("", "0x00120057")]
        [InlineData(null, "0x00120057")]
        public void BatteryDevice_OnlyTheAllowlistedId(string input, string expected)
        {
            var s = new AppSettings { AsusBatteryLimitDeviceId = input };
            s.Normalize();
            Assert.Equal(expected, s.AsusBatteryLimitDeviceId);
        }

        [Fact]
        public void Normalize_IsIdempotent()
        {
            var s = JsonSerializer.Deserialize<AppSettings>("{\"ChargeLimitPercent\":99,\"KeyboardR\":999,\"FanRampUpSeconds\":\"NaN\",\"UvOffset\":12}",
                new JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals });
            s.Normalize();
            string once = JsonSerializer.Serialize(s);
            s.Normalize();
            Assert.Equal(once, JsonSerializer.Serialize(s));
        }

        [Fact]
        public void DefaultSettings_SurviveNormalizeUnchanged()
        {
            var s = new AppSettings();
            string before = JsonSerializer.Serialize(s);
            s.Normalize();
            Assert.Equal(before, JsonSerializer.Serialize(s));
        }
    }
}
