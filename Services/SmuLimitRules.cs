namespace RogControl.Services
{
    // Limits the SMU can set (values: watts, degrees C or amperes).
    public enum SmuLimit { Stapm, Fast, Slow, Tctl, Tdc, Edc }

    // The allowed range of every SMU limit, checked by RyzenSmu.SetLimit as the last guard before the hardware, whatever the
    // Power limits tab or a power-limits file asks for: power 1..145 W, Tctl 60..95 C, currents 1..240 A (the tab's own
    // ranges, UXTU's Dragon/Fire Range 'Extreme' preset). Pure, so the automated tests (Tests/) cover it.
    public static class SmuLimitRules
    {
        public const int MaxPowerW = 145, MinTctlC = 60, MaxTctlC = 95, MaxCurrentA = 240;

        public static bool Allowed(SmuLimit l, int value)
        {
            switch (l)
            {
                case SmuLimit.Stapm:
                case SmuLimit.Fast:
                case SmuLimit.Slow: return value >= 1 && value <= MaxPowerW;
                case SmuLimit.Tctl: return value >= MinTctlC && value <= MaxTctlC;
                case SmuLimit.Tdc:
                case SmuLimit.Edc: return value >= 1 && value <= MaxCurrentA;
            }
            return false;
        }
    }
}
