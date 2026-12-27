using System;
using System.Collections.Generic;
using System.Linq;
using RogControl.Services;

namespace RogControl
{
    // What the crash guard found, in words (Home, Tuning, Safety).
    public static class CrashText
    {
        static string When(CrashRecord c) { return c.AtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"); }

        // What Windows recorded and what it means.
        public static string Reason(CrashRecord c)
        {
            string code = "0x" + c.Bugcheck.ToString("X");
            if (c.ProcessorError) return Loc.T("Windows logged a processor hardware error, so your tuning is the likely cause.");
            if (c.Cause == CrashCause.Tuning) return Loc.F("Windows recorded blue screen {0}, which is typical for an unstable processor, so your tuning is the likely cause.", code);
            bool gpu = ExtraRules.GpuClockRaised(c.Values);
            bool curve = ExtraRules.HasGpuCurve(c.Values);
            if (c.Cause == CrashCause.Graphics && ExtraRules.HasGpuPower(c.Values)) return Loc.F("Windows recorded a graphics driver blue screen ({0}), so your NVIDIA tuning with the raised power limit is the likely cause.", code);
            if (c.Cause == CrashCause.Graphics && gpu && curve) return Loc.F("Windows recorded a graphics driver blue screen ({0}), so your NVIDIA undervolt curve or clock offset is the likely cause.", code);
            if (c.Cause == CrashCause.Graphics && curve) return Loc.F("Windows recorded a graphics driver blue screen ({0}), so your NVIDIA undervolt curve is the likely cause.", code);
            if (c.Cause == CrashCause.Graphics && gpu) return Loc.F("Windows recorded a graphics driver blue screen ({0}), so your NVIDIA clock offset is the likely cause.", code);
            if (c.Cause == CrashCause.Graphics) return Loc.F("Windows recorded a graphics driver blue screen ({0}), so your tuning is probably not the cause.", code);
            if (c.Bugcheck != 0) return Loc.F("Windows recorded blue screen {0}. A driver, a program or your tuning can cause it.", code);
            return Loc.T("Windows recorded no reason. A freeze, an empty battery, the power button and a too low undervolt all look like this.");
        }

        public static string Suspect(CrashRecord c)
        {
            string t = Loc.F("The PC went down around {0} while these were active: {1}.", When(c), c.Values.Length > 0 ? c.Values : Loc.T("undervolt or power limits")) + " " + Reason(c);
            if (c.Test) return t + " " + Loc.T("It happened during the Curve Optimizer test, so it counts against the value that was tested.");
            if (c.Cause == CrashCause.Graphics && !ExtraRules.GpuClockRaised(c.Values) && !ExtraRules.HasGpuCurve(c.Values) && !ExtraRules.HasGpuPower(c.Values)) return t + " " + Loc.T("But it was not the first crash within 7 days.");
            return t;
        }

        public static string Pass(CrashRecord c)
        {
            return Loc.F("The PC went down around {0}.", When(c)) + " " + Reason(c) + " " + Loc.T("Your values may be applied again. If it happens again within 7 days, they wait for your answer.");
        }

        public static string Whea { get { return Loc.T("Windows logged a processor hardware error since the undervolt was sent. It is probably too low: make it less negative before the PC crashes."); } }

        public static string History(List<CrashRecord> list)
        {
            if (list.Count == 0) return Loc.T("No PC crash with active values recorded yet.");
            return Loc.T("PC crashes with active values:") + Environment.NewLine + string.Join(Environment.NewLine, list.Take(5).Select(c => When(c) + "  " + c.Values + ". " + Reason(c)));
        }
    }
}
