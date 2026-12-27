using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace RogControl.Tests
{
    // Every place in the product that writes to the ASUS firmware, the processor or the NVIDIA GPU, or the registry values the NVIDIA
    // driver raises its power limit with (NvidiaBios.Write). A new one fails here until it
    // is added to the list with what keeps it from writing in dry run (AI_README rule 3), or why it may write anyway.
    public class HardwareWriteCallersTests
    {
        static readonly Regex Write = new Regex(@"(?<!\b(?:int|string|bool|void|SmuResult) )(?<!VfTables\.)\b(?:DeviceSet|SetCurve\w*|SetLimits?|SetVoltage|SetOffsets|SendVector)\(|\b(?:[aA]cpi|MuxSwitch|AsusMode)\.(?:Set|SetMode|EcoOn)\(|\bNvidiaBios\.Write\(");

        // From: the start of the method. Steps: code that must stand in this order between there and the write. A dry-run check
        // is always followed by its return.
        sealed class Gate
        {
            public string From;
            public string[] Steps;
        }

        sealed class Caller
        {
            public string File, Undo = "";   // Undo: the calls that need no check, because they only take back RogControl's own write, or why there is none
            public int Calls;
            public Gate[] Gates;
        }

        static Gate G(string from, params string[] steps) { return new Gate { From = from, Steps = steps }; }
        static Caller C(string file, int calls, string undo, params Gate[] gates) { return new Caller { File = file, Calls = calls, Undo = undo, Gates = gates }; }

        static readonly Caller[] Callers =
        {
            C("Services/AsusAcpi.cs", 2, "SetMode itself; its callers are in this list"),
            C("Services/ChargeManager.cs", 3, "",
                G("bool SetLimit(int pct,", "if (dry) {", "return true; }", "acpi.DeviceSet(dev, pct);")),
            C("Services/CoreTuner.cs", 4, "SendRetrying: every core back to 0 after an interrupted step",
                G("if (s.DryRun) return \"Dry run is on: the test has to send Curve Optimizer values.")),
            C("Services/FanLinkService.cs", 5, "Restore: the fans back to the firmware",
                G("string TickCore(", "if (dry) {", "return head + \" (dry run)\"; }", "acpi.DeviceSet(AsusAcpi.DEV_CPU_FAN_CURVE", "acpi.DeviceSet(AsusAcpi.DEV_GPU_FAN_CURVE", "acpi.DeviceSet(AsusAcpi.DEV_MID_FAN_CURVE")),
            C("Services/FnKeyService.cs", 1, "",
                G("The firmware does it: no software remapping on top.", "if (dry) {", "return Set(\"Dry run: would set", "acpi.DeviceSet(DEV_FN_LOCK")),
            C("Services/GpuCurveService.cs", 5, "SetCurveLimit(null) removes the clock limit of the curve",
                G("if (Active && key == _sent) return;", "if (s.DryRun) {", "return; }", "if (!s.UvCrashGuard) {", "return; }", "if (!TuningGuard.LimitsAllowed(", "return; }", "Run(Send);"),
                G("public async Task SendNow()", "if (s.DryRun) {", "return; }", "if (!s.UvCrashGuard) {", "return; }", "await Start(Send);"),
                G("string TrySend(", "if (!TuningGuard.GpuCurve(words)) return", "NvidiaClocks.SetCurveLimit(top)", "NvidiaCurve.Send(")),
            C("Services/GpuPowerService.cs", 2, "",
                G("string StageNow(", "if (dry) {", "return instead; }", "if (!TuningGuard.MarkerWorks()) return", "if (_e.Settings.DryRun) return", "NvidiaBios.Write(r.Key, records)"),
                G("public string KeepBlockedBy()", "if (_e.Settings.DryRun) return"),
                G("string KeepNow(", "if (_e.Settings.DryRun) return", "if (!TuningGuard.GpuPower(", "return", "NvidiaBios.Write(f.Key,")),
            C("Services/GpuWakeGuard.cs", 3, "MuxSwitch.Set and EcoOn only write; their callers are in this list",
                G("static void Fallback(", "if (s.DryRun) {", "} else {", "MuxSwitch.Set(_e.Acpi, 1);")),
            C("Services/IntelCpu.cs", 1, "ResetVoltage: back to the maker's own voltage"),
            C("Services/ModeBack.cs", 3, "AsusMode.Set only writes; its caller is in this list. PutBack: the ASUS mode from before RogControl's first change"),
            C("Services/PowerManager.cs", 4, "RestoreGpu: the NVIDIA GPU on again",
                G("_ecoWaiting = false; if (dry) {", "return; }", "if (s.DryRun) refused =", "MuxSwitch.EcoOn(acpi, out refused);", "acpi.DeviceSet(AsusAcpi.DEV_GPU_ECO, 0);"),
                G("public void Apply(PState st,", "if (dry) {", "return; }", "ApplyFirmware(fw, s, acpi);"),
                G("public bool RestoreGpu(", "if (dry ||", "return false;", "acpi.DeviceSet(AsusAcpi.DEV_GPU_ECO, 0);")),
            C("Services/RogExtras.cs", 1, "",
                G("public static class OptimalBrightness", "if (dry) {", "return; }", "acpi.DeviceSet(AsusAcpi.DEV_OPTIMAL_BRIGHTNESS")),
            C("Services/SelfTest.cs", 7, "the battery and fan write tests also run in dry run, after a question (AI_README rule 3)"),
            C("Services/TuneCompare.cs", 1, "part of the Curve Optimizer test",
                G("static void Compare(", "return CannotTune(_e.Settings, t)", "UndervoltService.SendVector(")),
            C("Services/UndervoltService.cs", 4, "",
                G("string SendLocked(", "if (!s.UvAck && !zero) return", "if (dry) {", "return Set(\"Dry run:", "smu.SetCurveAll(", "smu.SetCurveCore("),
                G("string SendIntel(", "if (dry) {", "return Set(\"Dry run:", "cpu.SetVoltage("),
                G("public static string SendVector(", "if (values[i] > MaxOffset || values[i] < s.UvFloor) return", "smu.SetCurveCore(")),
            C("Views/DisplayExtras.cs", 4, "",
                G("void Set(int value, string what)", "if (_w.Engine.Settings.DryRun) {", "return; }", "DeviceSet(_endpoint, value);"),
                G("void SetOverdrive(", "if (_w.Engine.Settings.DryRun) {", "return; }", "DeviceSet(Overdrive, value);"),
                G("async void Switch(int mux)", "if (e.Settings.DryRun) {", "return; }", "acpi.DeviceSet(AsusAcpi.DEV_GPU_ECO, 0);", "MuxSwitch.Set(acpi, mux)")),
            C("Views/LimitsExtras.cs", 9, "ResetNv: NVIDIA clocks and power back to the card's own",
                G("void SendRows(", "if (!dry && !TuningGuard.LimitsSending(", "return; }", "if (withNv && !dry) maybeSent |= SendNv(", "if (IsNv(r) && !dry) continue;", "if (dry) {", "continue; }",
                    "IntelCpu.Shared.SetLimits(", "RyzenSmu.Shared.SetLimit(", "acpi.DeviceSet(r.Id, v);"),
                G("async Task Tick()", "if ((!cpu && !gpu) || s.DryRun) return;", "if (!TuningGuard.LimitsAllowed(s.UvCrashGuard, s.UvStartDelayMinutes)) return;", "Send(false, snap, withNv)"),
                G("public async Task SendNow(", "bool dry = _w.Engine.Settings.DryRun;", "Send(dry, snap, gpu)")),
            C("Views/RogExtrasCards.cs", 2, "",
                G("void SetMemory()", "if (_w.Engine.Settings.DryRun) {", "return; }", "DeviceSet(AsusAcpi.DEV_VRAM, v);"),
                G("void Switch(CheckBox box,", "if (_w.Engine.Settings.DryRun) {", "return; }", "DeviceSet(id, on ? onValue : 0);"))
        };

        // The product's files with the number of hardware writes in each. Comments do not count.
        static Dictionary<string, int> Found()
        {
            string root = ProductSourceGuardTests.Root();
            var skip = new[] { "Tests", "bin", "obj", ".git" };
            var found = new Dictionary<string, int>();
            foreach (var f in Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                string name = Path.GetRelativePath(root, f).Replace('\\', '/');
                if (name.Split('/').Any(skip.Contains)) continue;
                int n = Write.Matches(Regex.Replace(File.ReadAllText(f), @"(?m)(^|\s)//.*$", "")).Count;
                if (n > 0) found[name] = n;
            }
            return found;
        }

        [Fact]
        public void EveryHardwareWrite_IsInTheList()
        {
            Func<IEnumerable<KeyValuePair<string, int>>, string> text = l => string.Join("\n", l.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Key + ": " + x.Value));
            string want = text(Callers.Select(c => new KeyValuePair<string, int>(c.File, c.Calls))), is_ = text(Found());
            Assert.True(want == is_, "The hardware writes changed. Add a new one to HardwareWriteCallersTests.Callers with its dry-run check.\nIn the list:\n" + want + "\n\nIn the code:\n" + is_);
        }

        [Fact]
        public void EveryCaller_ChecksDryRunBeforeItWrites_OrSaysWhyNot()
        {
            foreach (var c in Callers)
            {
                Assert.True(c.Gates.Length > 0 || c.Undo.Length > 0, c.File + " has neither a check nor a reason");
                string s = ProductSourceGuardTests.Source(c.File);
                foreach (var g in c.Gates)
                {
                    int start = s.IndexOf(ProductSourceGuardTests.Squash(g.From), StringComparison.Ordinal);
                    Assert.True(start >= 0, c.File + " no longer contains: " + g.From);
                    ProductSourceGuardTests.AssertOrder(s.Substring(start), c.File + ", " + g.From, g.Steps);
                }
            }
        }

        // The driver behind AsusAcpi and the processor's register writer have no second way in.
        [Fact]
        public void TheRawDrivers_AreUsedInOneFileOnly()
        {
            string root = ProductSourceGuardTests.Root();
            Func<string, string[]> users = text => Directory.GetFiles(Path.Combine(root, "Services")).Concat(Directory.GetFiles(Path.Combine(root, "Views"))).Concat(Directory.GetFiles(root, "*.cs"))
                .Where(f => File.ReadAllText(f).Contains(text)).Select(Path.GetFileName).ToArray();
            Assert.Equal(new[] { "AsusAcpi.cs" }, users(@"\\.\ATKACPI"));
            Assert.Equal(new[] { "IntelCpu.cs" }, users("\"ioctl_write_msr\""));
            Assert.Equal(new[] { "NvidiaClocks.cs" }, users("SetPerformanceStates20("));
            Assert.Equal(new[] { "NvidiaBios.cs" }, users(".SetValue(GpuPowerRules.Name("));
        }
    }
}
