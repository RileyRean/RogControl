using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RogControl.Models;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // A profile is a file somebody may have got from the internet: it must never tick a risk box, switch off a safeguard or
    // name a program or a firmware device.
    public class ProfileRulesTests
    {
        static readonly PropertyInfo[] Settings = typeof(AppSettings).GetProperties().Where(p => p.CanRead && p.CanWrite).ToArray();

        // The safety settings by name, apart from the product's list, so taking one off that list fails here.
        static readonly string[] Safety =
        {
            "DryRun", "UvAck", "UvExtendedRange", "UvCrashGuard", "UvStartDelayMinutes", "GpuCurveAck", "GpuClockAck",
            "MakerControl", "MakerBatteryLimit", "ChargeBypassTest", "AsusBatteryLimitDeviceId", "YCruncherExe", "CpuTuneLoad",
            "SteamPath", "ExtraGameFolders", "UpdateRepo", "UpdateToken", "UpdateMode", "UpdateEvery", "UpdateUnit", "UpdateAutoInstall",
            "UpdateLastCheck", "PrereqAutoUpdate", "StartWithWindows", "IgpuMemory", "LastCalibration", "SettingsVersion", "ActiveProfile", "Language"
        };

        // Settings by the kind of their name, so a new one is covered without anybody thinking of it.
        static bool LooksLikeSafety(PropertyInfo p)
        {
            return (p.PropertyType == typeof(bool) && p.Name.EndsWith("Ack", StringComparison.Ordinal))
                || p.Name.EndsWith("DeviceId", StringComparison.Ordinal) || p.Name.EndsWith("Exe", StringComparison.Ordinal) || p.Name.EndsWith("Token", StringComparison.Ordinal);
        }

        // Another value than now, whatever the type; the setters clamp some numbers, so several are tried.
        static object Hostile(PropertyInfo p, object now)
        {
            var t = p.PropertyType;
            if (t == typeof(bool)) return !(bool)now;
            if (t == typeof(string)) return "hostile";
            if (t == typeof(DateTime)) return new DateTime(2001, 2, 3);
            if (t == typeof(double)) return (double)now + 7;
            if (t == typeof(List<string>)) return new List<string> { "hostile" };
            if (t == typeof(List<int>)) return new List<int> { -9 };
            if (t == typeof(List<FanPoint>)) return new List<FanPoint> { new FanPoint { Temp = 1, Percent = 1 } };
            if (t == typeof(List<GpuCurvePoint>)) return new List<GpuCurvePoint> { new GpuCurvePoint { Mv = 1, Mhz = 1 } };
            Assert.True(t == typeof(int), "ProfileRulesTests does not know the type of " + p.Name);
            var probe = new AppSettings();
            foreach (int v in new[] { (int)now + 7, (int)now - 7 })
            {
                p.SetValue(probe, v);
                if ((int)p.GetValue(probe) != (int)now) return v;
            }
            throw new InvalidOperationException("no other value found for " + p.Name);
        }

        static AppSettings HostileProfile()
        {
            var a = new AppSettings();
            foreach (var p in Settings) p.SetValue(a, Hostile(p, p.GetValue(a)));
            return a;
        }

        static bool Same(object a, object b)
        {
            var x = a as IEnumerable;
            return x != null && !(a is string) ? ReferenceEquals(a, b) : Equals(a, b);
        }

        [Fact]
        public void AHostileProfile_ChangesNoKeptSetting_AndEveryOther()
        {
            AppSettings hostile = HostileProfile(), current = new AppSettings();
            var before = Settings.ToDictionary(p => p.Name, p => p.GetValue(current));
            foreach (var p in Settings) Assert.False(Same(p.GetValue(hostile), before[p.Name]), p.Name + " is not hostile, so it proves nothing");

            ProfileRules.Copy(hostile, current);

            foreach (var p in Settings)
            {
                if (Safety.Contains(p.Name) || LooksLikeSafety(p)) Assert.True(Same(p.GetValue(current), before[p.Name]), "a profile changed " + p.Name);
                else Assert.True(Same(p.GetValue(current), p.GetValue(hostile)), "a profile did not set " + p.Name);
            }
        }

        [Fact]
        public void EveryRiskBox_IsKept()
        {
            var risky = Settings.Where(LooksLikeSafety).Select(p => p.Name).ToList();
            // The boxes of today; more may come.
            foreach (var known in new[] { "UvAck", "GpuCurveAck", "GpuClockAck", "AsusBatteryLimitDeviceId", "YCruncherExe", "UpdateToken" }) Assert.Contains(known, risky);
            Assert.All(risky, n => Assert.Contains(n, ProfileRules.Kept));
        }

        [Fact]
        public void KeptNames_AreRealSettings()
        {
            // A renamed setting would fall off the list without a word.
            Assert.Empty(ProfileRules.Kept.Except(Settings.Select(p => p.Name)));
            Assert.Empty(Safety.Except(Settings.Select(p => p.Name)));
        }

        [Fact]
        public void LoadingAProfile_UsesTheRules_AndThenRepairsTheValues()
        {
            const string f = "Views/ProfilesView.cs";
            string s = ProductSourceGuardTests.Source(f);
            ProductSourceGuardTests.AssertOrder(s.Substring(s.IndexOf("public static string Load(", StringComparison.Ordinal)), "Load",
                "ProfileRules.Copy(d.Settings, s);", "s.Normalize();", "e.ReapplyAll();");
            // No second way to set a value from a profile.
            Assert.DoesNotContain(".SetValue(", s);
        }
    }
}
