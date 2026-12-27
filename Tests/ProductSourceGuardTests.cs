using System;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace RogControl.Tests
{
    // Fakes/ copies small pure parts of product files that cannot be compiled here (they need Windows). These tests read the
    // product source and fail if the copied lines changed there, so a fake cannot drift unnoticed. They also check that
    // RyzenSmu still runs every Curve Optimizer refusal check, in order, before the hardware write.
    public class ProductSourceGuardTests
    {
        internal static string Root()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "RogControl.csproj"))) d = d.Parent;
            Assert.True(d != null, "RogControl.csproj not found above " + AppContext.BaseDirectory);
            return d.FullName;
        }

        internal static string Source(string relative)
        {
            return Squash(File.ReadAllText(Path.Combine(Root(), relative)));
        }

        // Whitespace-insensitive comparison: line breaks and indentation may change, the code may not.
        internal static string Squash(string s) { return Regex.Replace(s, @"\s+", " "); }

        internal static void AssertContains(string file, string source, string code)
        {
            Assert.True(source.Contains(Squash(code)), file + " no longer contains: " + code + "\nUpdate Tests/Fakes to match the product.");
        }

        // Memzerro compiles this folder without RogControl.
        [Fact]
        public void TheSharedMemoryCleaner_UsesNothingOfRogControl()
        {
            var files = Directory.GetFiles(Path.Combine(Root(), "StandbyCore"), "*.cs", SearchOption.AllDirectories);
            Assert.True(files.Length >= 12, "StandbyCore has only " + files.Length + " files");
            foreach (var f in files) Assert.False(Regex.IsMatch(File.ReadAllText(f), @"\bRogControl\.\w|\busing RogControl\b"), Path.GetFileName(f) + " uses RogControl");
        }

        // An anti-cheat may watch who opens the game's process.
        [Fact]
        public void NoticingDemandingPrograms_OpensNoProcess()
        {
            foreach (var f in new[] { "StandbyCore/BusyPrograms.cs", "StandbyCore/BusyRules.cs" })
                Assert.DoesNotMatch(new Regex(@"OpenProcess|GetProcess|Process\.|ProcessName|MainModule"), Source(f));
        }

        [Fact]
        public void FnKeyServiceFake_MatchesProduct()
        {
            const string f = "Services/FnKeyService.cs";
            string s = Source(f);
            AssertContains(f, s, "public const string Unchanged = \"unchanged\", PlainFKeys = \"fkeys\", SystemKeys = \"system\";");
            AssertContains(f, s, "public static string Normalize(string mode) { return mode == PlainFKeys || mode == SystemKeys ? mode : Unchanged; }");
        }

        [Fact]
        public void LogFake_HasTheProductsMethods()
        {
            const string f = "Services/Log.cs";
            string s = Source(f);
            foreach (var m in new[] { "Debug", "Info", "Warn", "Error" })
                Assert.Matches(new Regex(@"public static void " + m + @"\s*\(\s*string "), s);
        }

        // The order of the checks in a RyzenSmu method body, as indexes into its source; every one must be present.
        internal static void AssertOrder(string body, string what, params string[] steps)
        {
            int at = -1;
            foreach (var step in steps)
            {
                int i = body.IndexOf(Squash(step), at + 1, StringComparison.Ordinal);
                Assert.True(i > at, what + ": '" + step + "' is missing or out of order");
                at = i;
            }
        }

        static string Method(string source, string signature)
        {
            int start = source.IndexOf(Squash(signature), StringComparison.Ordinal);
            Assert.True(start >= 0, "RyzenSmu: " + signature + " not found");
            // Up to the next public member: enough to hold the whole method body.
            int end = source.IndexOf(" public ", start + signature.Length, StringComparison.Ordinal);
            return end < 0 ? source.Substring(start) : source.Substring(start, end - start);
        }

        [Fact]
        public void RyzenSmu_SetCurveAll_RefusesBeforeSending()
        {
            string s = Source("Services/RyzenSmu.cs");
            AssertContains("Services/RyzenSmu.cs", s, "public static bool CurveAllowed(int counts) { return CurveCodec.Allowed(counts); }");
            string m = Method(s, "public SmuResult SetCurveAll(int counts)");
            AssertOrder(m, "SetCurveAll",
                "if (!CurveAllowed(counts)) return RefuseCurve(",
                "uint v = CurveCodec.EncodeAll(counts);",
                "if (!CurveCodec.FieldSafe(v)) return RefuseCurve(",
                "if (!CanCurve)",
                "TuningGuard.CurveSending(",
                "SendCurveAll(v);");
        }

        [Fact]
        public void RyzenSmu_SetCurveCore_RefusesBeforeSending()
        {
            string s = Source("Services/RyzenSmu.cs");
            string m = Method(s, "public SmuResult SetCurveCore(");
            AssertOrder(m, "SetCurveCore",
                "if (!CurveAllowed(counts)) return RefuseCurve(",
                "uint field = CurveCodec.EncodeCoreField(counts);",
                "if (!CurveCodec.FieldSafe(field)) return RefuseCurve(",
                "if (!CanCurve)",
                "string layout = LayoutProblem(ccd, core);",
                "if (layout != null)",
                "uint v = mask | field;",
                "TuningGuard.CurveSending(",
                "SendCurveCore(v);");
        }

        [Fact]
        public void RyzenSmu_CurveWritesHaveNoOtherCaller()
        {
            // The raw senders stay private and are called only from SetCurveAll/SetCurveCore (after the checks above).
            string s = Source("Services/RyzenSmu.cs");
            Assert.Equal(2, Regex.Matches(s, @"\bSendCurveAll\(").Count);
            Assert.Equal(2, Regex.Matches(s, @"\bSendCurveCore\(").Count);
            Assert.DoesNotMatch(new Regex(@"(public|internal)[^;{]*\bSendCurve(All|Core)\("), s);
        }

        [Fact]
        public void RyzenSmu_SetLimit_UsesTheRules()
        {
            string s = Source("Services/RyzenSmu.cs");
            AssertContains("Services/RyzenSmu.cs", s, "public static bool LimitAllowed(SmuLimit l, int value) { return SmuLimitRules.Allowed(l, value); }");
            string m = Method(s, "public SmuResult SetLimit(SmuLimit l, int value)");
            AssertOrder(m, "SetLimit", "if (!LimitAllowed(l, value))", "return SmuResult.OutOfRange;", "TuningGuard.LimitsSending();", "Mailbox(");
        }

        [Fact]
        public void RyzenSmu_SetLimit_DesktopUsesItsRules()
        {
            string s = Source("Services/RyzenSmu.cs");
            int start = s.IndexOf("SmuResult SetDesktopLimit(SmuLimit l, int value) {", StringComparison.Ordinal);
            Assert.True(start > 0);
            AssertOrder(s.Substring(start), "SetDesktopLimit", "if (!DesktopCeilings.Allowed(most, l, value))", "return SmuResult.OutOfRange;", "TuningGuard.LimitsSending();", "Mailbox(");
            AssertContains("Services/RyzenSmu.cs", s, "default: return SmuFamily.Unknown;");
            AssertContains("Services/RyzenSmu.cs", s, "public bool CanCurve { get { return Ready && Family != SmuFamily.Unknown && Family != SmuFamily.Matisse; } }");
        }

        // The register writer is reached only through IntelRegisters, which holds the checks (IntelRulesTests runs them).
        [Fact]
        public void IntelCpu_WritesOnlyThroughTheRules()
        {
            string s = Source("Services/IntelCpu.cs");
            AssertContains("Services/IntelCpu.cs", s, "_registers = new IntelRegisters(Read, Write);");
            Assert.Single(Regex.Matches(s, "ioctl_write_msr"));
            Assert.Single(Regex.Matches(s, @"\bWrite\b(?!\w)(?=\()"));
            AssertOrder(s.Substring(s.IndexOf("public string SetVoltage(", StringComparison.Ordinal)), "SetVoltage",
                "if (!IntelRules.MvAllowed(coreMv) || !IntelRules.MvAllowed(cacheMv))", "if (!CanUndervolt)", "Send(coreMv, cacheMv)", "TuningGuard.VoltageSending(", "_registers.WriteMv(");
        }

        [Fact]
        public void GameDetector_UsesProcessPattern()
        {
            string s = Source("Services/GameDetector.cs");
            AssertContains("Services/GameDetector.cs", s, "static string Clean(string x) { return ProcessPattern.Clean(x); }");
            AssertContains("Services/GameDetector.cs", s, "static bool Matches(string pattern, string name) { return ProcessPattern.Matches(pattern, name); }");
        }
    }
}
