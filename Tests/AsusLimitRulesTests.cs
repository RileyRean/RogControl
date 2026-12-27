using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // The last check of a limit for the ASUS firmware, swept over far more values than a slider or a file could hold.
    public class AsusLimitRulesTests
    {
        static readonly AsusModelLimits.Limits G614 = AsusModelLimits.For("ROG Strix G16 G614PW_G614PW");

        static List<int> Accepted(uint id, AsusModelLimits.Limits model, int? extra = null)
        {
            return Enumerable.Range(-1000, 3001).Concat(new[] { int.MinValue, int.MaxValue, 65536 + 80 }).Where(v => AsusLimitRules.Allowed(id, v, model, extra)).ToList();
        }

        static IEnumerable<int> Steps(int min, int max, int step) { for (int v = min; v <= max; v += step) yield return v; }

        [Theory]
        [InlineData(0x001200A3u, 5, 150, 1)]
        [InlineData(0x001200A0u, 5, 150, 1)]
        [InlineData(0x001200C1u, 5, 150, 1)]
        [InlineData(0x001200B0u, 5, 100, 1)]
        [InlineData(0x0012009Eu, 75, 97, 1)]
        [InlineData(0x001200C0u, 5, 25, 1)]
        [InlineData(0x001200C2u, 75, 87, 1)]
        [InlineData(0x0012009Cu, 0, 10, 5)]
        [InlineData(0x0012009Fu, 0, 40, 1)]
        public void AcceptsExactlyTheRangeOfTheG614PW(uint id, int min, int max, int step)
        {
            Assert.Equal(Steps(min, max, step), Accepted(id, G614));
        }

        [Theory]
        [InlineData("ROG Flow X13", 0x001200A3u, 75)]
        [InlineData("ROG Ally RC71L", 0x001200A0u, 50)]
        [InlineData("GA403UV", 0x001200C1u, 90)]
        [InlineData("GA403UM", 0x001200C0u, 15)]
        [InlineData("GU605MI", 0x001200C0u, 20)]
        public void AWeakerModel_HasALowerEnd(string model, uint id, int max)
        {
            Assert.Equal(Steps(5, max, 1), Accepted(id, AsusModelLimits.For(model)));
        }

        [Fact]
        public void NoModel_IsEverRaised()
        {
            var raised = new AsusModelLimits.Limits { Total = 999, CrossLoad = 999, GpuBoost = 999 };
            foreach (var x in new[] { (0x001200A3u, 150), (0x001200A0u, 150), (0x001200C1u, 150), (0x0012009Fu, 40), (0x001200C0u, 25) })
                Assert.Equal(x.Item2, Accepted(x.Item1, raised).Max());
        }

        [Fact]
        public void ExtraGpuPower_FollowsWhatTheDriverAllows()
        {
            Assert.Equal(50, AsusLimitRules.GpuExtra(140, 65, 25));
            Assert.Equal(0, AsusLimitRules.GpuExtra(80, 65, 25));
            Assert.Equal(Steps(0, 50, 1), Accepted(0x00120098, G614, 50));
            Assert.Equal(new[] { 0 }, Accepted(0x00120098, G614, 0));
            Assert.Equal(250, Accepted(0x00120098, G614, 5000).Max());
            // Unknown: not even 0 is sent.
            Assert.Empty(Accepted(0x00120098, G614));
            // Raised by RogControl from 140 to 165 W: still what the factory limit leaves.
            Assert.Equal(50, AsusLimitRules.GpuExtra(165, 65, 25, 140));
            Assert.Equal(35, AsusLimitRules.GpuExtra(125, 65, 25, 140));
            Assert.Equal(0, AsusLimitRules.GpuExtra(80, 65, 25, 70));
            // It is for this row alone.
            Assert.Equal(150, Accepted(0x001200A3, G614, 5000).Max());
        }

        [Fact]
        public void AnotherDevice_IsRefused()
        {
            foreach (uint id in new uint[] { 0, 0x00120057, 0x00120075, 0x00120099, 0x00110024, 0x00090016, 0x00090020, uint.MaxValue }) Assert.Empty(Accepted(id, G614));
            Assert.Empty(Accepted(0x001200A3, null));
        }

        static string View() { return ProductSourceGuardTests.Source("Views/LimitsExtras.cs"); }

        [Fact]
        public void TheRows_HaveTheRangesOfTheRules()
        {
            var rows = Regex.Matches(View(), @"new PlRow\(""\w+"", (0x[0-9A-Fa-f]+), ""[^""]*"", ""[^""]*"", (\d+), (\d+), (\d+), ""[^""]*""\)( \{ Step = (\d+) \})?").ToList();
            Assert.Equal(10, rows.Count);
            foreach (var m in rows)
            {
                Func<int, int> n = i => int.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture);
                var r = AsusLimitRules.For(Convert.ToUInt32(m.Groups[1].Value, 16), new AsusModelLimits.Limits());
                Assert.True(r.HasValue, m.Value + " is not in AsusLimitRules");
                Assert.Equal((r.Value.Min, r.Value.Max, r.Value.Step), (n(2), n(3), m.Groups[6].Success ? n(6) : 1));
                Assert.InRange(n(4), n(2), n(3));
            }
        }

        [Fact]
        public void TheOnlyWrite_StandsBehindTheCheck()
        {
            string s = View();
            ProductSourceGuardTests.AssertOrder(s.Substring(s.IndexOf("void SendRows(", StringComparison.Ordinal)), "SendRows",
                "int v = Snap(r, e.Value);",
                "if (!AsusLimitRules.Allowed(r.Id, v, _asusLimits, (int?)_gpuExtra)) { answer =",
                "else if (!_asusFirmware || !acpi.TryOpen())", "else {", "acpi.DeviceSet(r.Id, v);");
            Assert.Single(Regex.Matches(s, @"\bDeviceSet\("));
        }

        [Fact]
        public void TheRows_AreFittedToTheModel_AndTheValueToTheRow()
        {
            string s = View();
            foreach (var code in new[]
            {
                "var r = Fit(Copy(proto), lim);", "_asusLimits = lim;",
                "var range = AsusLimitRules.For(r.Id, lim); if (range.HasValue) r.Max = Math.Min(r.Max, range.Value.Max);",
                "static int Snap(PlRow r, int v) { v = Math.Max(r.Min, Math.Min(r.Max, v));"
            }) ProductSourceGuardTests.AssertContains("Views/LimitsExtras.cs", s, code);
        }
    }
}
