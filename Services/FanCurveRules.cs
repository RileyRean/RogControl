using System;
using System.Collections.Generic;
using RogControl.Models;

namespace RogControl.Services
{
    // What is weak about a fan curve as the fan service uses it (FanLinkService.Interp). Only for a warning beside the editor
    // (Views/FanCurveEditor.cs); nothing is refused or changed.
    public sealed class FanCurveWeak
    {
        // The fan speed at 80 °C when it is under the limit, else -1.
        public int At80 = -1;
        // Still 0 % at 70 °C.
        public bool StoppedAt70;
        // The temperature from which the fan slows down although it gets hotter, or -1.
        public int FallsFrom = -1;
        public bool Any { get { return At80 >= 0 || StoppedAt70 || FallsFrom >= 0; } }
    }

    public static class FanCurveRules
    {
        // Under G-Helper's own Silent curves (28 % and 35 % at 80 °C, AppConfig.GetDefaultCurve), so they do not warn.
        public const int LeastAt80 = 25;

        // From the safety temperature on the fans run at 100 %, so the curve above it does not matter.
        public static FanCurveWeak Check(List<FanPoint> curve, int safetyTemp)
        {
            var w = new FanCurveWeak();
            int at80 = FanLinkService.Interp(curve, 80);
            if (safetyTemp > 80 && at80 < LeastAt80) w.At80 = at80;
            w.StoppedAt70 = safetyTemp > 70 && FanLinkService.Interp(curve, 70) == 0;
            for (int t = 60; t + 1 < safetyTemp && w.FallsFrom < 0; t++)
                if (FanLinkService.Interp(curve, t + 1) < FanLinkService.Interp(curve, t)) w.FallsFrom = t;
            return w;
        }
    }
}
