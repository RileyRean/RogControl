using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using RogControl.Models;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // The raised GPU power limit outside the pure rules (GpuPowerRulesTests): what the crash guard knows it by, and the order of
    // the steps in GpuPowerService and NvidiaBios, which need Windows and are checked in the source.
    public class GpuPowerGuardTests
    {
        static string Source(string file, [CallerFilePath] string here = "")
        {
            return Regex.Replace(File.ReadAllText(Path.Combine(Path.GetDirectoryName(here), "..", file)), @"\s+", " ");
        }

        static void Order(string source, string from, params string[] steps)
        {
            int at = source.IndexOf(from, StringComparison.Ordinal);
            Assert.True(at >= 0, from + " not found");
            foreach (var step in steps)
            {
                int i = source.IndexOf(step, at + 1, StringComparison.Ordinal);
                Assert.True(i > at, from + ": '" + step + "' is missing or out of order");
                at = i;
            }
        }

        [Fact]
        public void TheRaise_IsFoundInTheValues()
        {
            string words = ExtraRules.GpuPowerName + " +10 W";
            Assert.True(ExtraRules.HasGpuPower("Curve Optimizer all cores -10; " + words));
            Assert.False(ExtraRules.HasGpuPower("power limits NVIDIA power limit 100 W"));
            Assert.False(ExtraRules.HasGpuPower(null));
            Assert.False(ExtraRules.GpuClockRaised(words) || ExtraRules.HasGpuCurve(words));
        }

        [Fact]
        public void TheRiskBox_IsOffAndNeverComesFromAProfile()
        {
            Assert.False(new AppSettings().GpuPowerAck);
            foreach (var file in new[] { "Services/ProfileRules.cs", "Services/SecureFolder.cs" }) Assert.Contains("\"GpuPowerAck\"", Source(file));
        }

        [Fact]
        public void ACrash_NeverGetsAFreePass() { Assert.Contains("CrashRules.FreePass(v, c.Test, history, m.GpuPower.Length > 0 ||", Source("Services/TuningGuard.cs")); }

        [Fact]
        public void TheNote_IsWrittenBeforeTheRegistry()
        {
            string s = Source("Services/GpuPowerService.cs");
            Order(s, "string StageNow(", "GpuPowerRules.Find(", "MaxNow()", "if (dry)", "if (!TuningGuard.MarkerWorks()) return", "lock (_out)", "if (Stale(old) || asked !=", "if (!Save(f)) return", "NvidiaBios.Write(");
            Order(s, "string KeepNow(", "Verify(old)", "lock (_out)", "if (Stale(old) || asked !=", "if (!TuningGuard.GpuPower(", "if (!Save(f)) return", "NvidiaBios.Write(");
            Order(s, "void Remove(", "f.Deleting = true;", "if (!Save(f)) _f = f;", "Delete();");
            Order(s, "void Finish(", "Verify(f)", "lock (_out)", "if (Stale(f)) return;", "n.Deleting = true;", "if (!Save(n))", "Delete();");
            Order(s, "void NewStart(", "TuningGuard.GpuPower(", "TuningGuard.CrashSince(", "AllThere(", "Finish(f)");
            Assert.Equal(2, Regex.Matches(s, @"NvidiaBios\.Write\(").Count);
        }

        // The text of one method: up to the next one at the same depth.
        static string Method(string source, string from)
        {
            int at = source.IndexOf(from, StringComparison.Ordinal), open = source.IndexOf('{', at), depth = 0, i = open;
            do { if (source[i] == '{') depth++; else if (source[i] == '}') depth--; i++; } while (depth > 0);
            return source.Substring(at, i - at);
        }

        // A driver that hangs must not keep the records in the registry.
        [Fact]
        public void TakingBack_DoesNotAskTheDriver()
        {
            string s = Source("Services/GpuPowerService.cs");
            foreach (var m in new[] { "void Remove(string", "void Delete()", "static string DeleteOurs(", "public bool TakeBackNow(", "bool Loaded()" })
                foreach (var driver in new[] { "MaxNow(", "NvidiaBios.Read(", "NvidiaPower.", "Verify(", "Found()" }) Assert.DoesNotContain(driver, Method(s, m));
            // Before the question about PawnIO, and with a timer of its own.
            Order(Source("App.xaml.cs"), "protected override void OnStartup(", "SingleInstance()", "GpuPowerService.StartEarly();", "PawnIoCheck.Confirm()");
            Assert.Contains("GpuPowerService() { Run(() => Check(false, false)); }", s);
            Assert.DoesNotContain("GpuPower.Tick", Source("Services/Engine.cs"));
        }

        [Fact]
        public void TakingBack_IsAlwaysAsked()
        {
            foreach (var file in new[] { "Services/ResetService.cs", "MainWindow.xaml.cs", "Views/GpuPowerCard.cs" })
            {
                string s = Source(file);
                Assert.Contains("TakeBackNow(null)", s);
                Assert.DoesNotMatch(@"if \([^)]*GpuPower\.Active\)", s);
            }
        }

        [Fact]
        public void TheUninstaller_KeepsTheStateFileWhenItFails()
        {
            string s = Source("Installer/RogControl.iss");
            Order(s, "procedure RemoveGpuPower;", "not MayHaveRecords('gpu-power-override.json') and not MayHaveRecords('gpu-power-override.json.bak')", "GpuPowerFailed := True;", "= usPostUninstall) and not GpuPowerFailed then", "DelTree(");
            // What it looks for in the state file, which holds the state as a number.
            Assert.Contains("(Pos('\"State\":2,', Text) = 0) or (Pos('\"Deleting\":false', Text) = 0)", s);
            Assert.Contains("enum GpuPowerState { Unknown, Unsupported, Off,", Source("Services/GpuPowerService.cs"));
        }

        [Fact]
        public void AStateFileThatIsOnlyLocked_IsNotReplacedByItsCopy()
        {
            string s = Source("Services/GpuPowerService.cs");
            Assert.Contains("could not be read: \" + ex.Message); return null; }", Method(s, "static GpuPowerFile Load("));
            Order(s, "bool Loaded()", "if (f == null) return false;", "broken && f.Records.Count == 0 && MayBeLeft()", "Say(Lost, false)", "_loaded = true;");
        }

        [Fact]
        public void Ultimate_AsksAboutTheRaiseAgainRightBefore()
        {
            string s = Source("Views/DisplayExtras.cs");
            Order(s, "async void Switch(int mux)", "RaiseHolds(false)", "DEV_GPU_ECO, 0", "RaiseHolds(!kept)", "if (held != null)", "MuxSwitch.Set(acpi, mux)");
            Assert.Contains("p.Busy ||", Method(s, "string RaiseHolds("));
        }

        [Fact]
        public void WithoutTheMarkerOnTheDisk_TheRaiseGoes()
        {
            string s = Source("Services/GpuPowerService.cs");
            Assert.Contains("if (!TuningGuard.GpuPower(Words(f.RaiseW))) { Remove(NoMarker, false); return; } _waiting = true;", s);
            Assert.Contains("if (TuningGuard.GpuPower(Words(f.RaiseW))) Finish(f); else Remove(NoMarker, false);", s);
            Order(Source("Services/TuningGuard.cs"), "static bool WriteMarker(", "ConfigService.WriteAtomic(", "return true;", "return false;");
        }

        [Fact]
        public void TheGpuExtraPower_WaitsForItsMaximum()
        {
            string s = Source("Views/LimitsExtras.cs");
            Order(s, "PlSnapshot Snapshot(", "kv.Key == \"98\" && kv.Value.Use && !_gpuRowKnown", "hold = true;", "Use = kv.Value.Use && !hold");
            Order(s, "void FitGpuRow(", "GpuPower.Known) gpuMax = -1;", "gpuMax <= 0 || baseW <= 0", "return;", "GpuPower.FactoryMaxW", "AsusLimitRules.GpuExtra(gpuMax, baseW, boost, factory)", "_gpuExtra = max;", "_gpuRowKnown = true;");
            Assert.Single(Regex.Matches(s, "_gpuRowKnown = true"));
            // Not on a laptop of another maker, whose card has no power rows.
            Assert.Contains("if (!_asusFirmware ||", Method(s, "async Task FitGpuRowLater("));
        }

        [Theory]
        [InlineData("NVIDIA GeForce RTX 5080 Laptop GPU", true)]
        [InlineData("NVIDIA GeForce RTX 5070 Ti Laptop GPU", true)]
        [InlineData("NVIDIA GeForce RTX 4080 Laptop GPU", false)]
        [InlineData("NVIDIA GeForce RTX 5080", false)]
        [InlineData("NVIDIA RTX 5000 Ada Generation Laptop GPU", false)]
        [InlineData("AMD Radeon(TM) 610M", false)]
        [InlineData(null, false)]
        public void TheCard_IsOnlyForRtx50Laptops(string name, bool shown) { Assert.Equal(shown, GpuPowerRules.IsRtx50Laptop(new[] { "AMD Radeon(TM) Graphics", name })); }

        [Fact]
        public void TheRegistry_IsChangedInOnePlaceEach()
        {
            string s = Source("Services/NvidiaBios.cs");
            Assert.Single(Regex.Matches(s, @"\.SetValue\("));
            Assert.Single(Regex.Matches(s, @"\.DeleteValue\("));
            Order(s, "public static string Write(", "ValidKey(key)", "Overrides(k).Count > 0", ".SetValue(", ".Flush()", "AllThere(");
            Order(s, "public static string Delete(", "ValidKey(key)", "GpuPowerRules.Ours(Overrides(k), records).Contains(n)", ".DeleteValue(", ".Flush()");
        }
    }
}
