using System.Collections.Generic;

namespace RogControl.Services
{
    // Test stand-ins for what Services/TuningGuard.cs asks Windows: the event log (wevtutil) and the processor's cores.
    public static class Proc
    {
        // The starts and crashes in the Windows log, as wevtutil prints them; null = the log cannot be read.
        public static string SystemLog;

        public static int Run(string file, string args, out string output, int timeoutMs = 0)
        {
            // Processor errors and power-offs are asked for separately; these tests have none.
            bool main = args.Contains("Kernel-Power");
            output = SystemLog == null || !main ? "" : SystemLog;
            return SystemLog == null ? 1 : 0;
        }
    }

    public class TopoCore { }

    public static class CpuTopology
    {
        public static readonly List<TopoCore> Cores = new List<TopoCore> { new TopoCore(), new TopoCore() };
    }
}
