namespace RogControl.Services
{
    // What values read back from Windows and the ASUS firmware mean, without calls to either, so the tests can run it.
    public static class ReadbackRules
    {
        // EnergySaverState in the registry: 1 = on, 2 = off (G-Helper GetBatterySaverStatus), 0 = off. Others are not known (null).
        public static bool? EnergySaver(int state) { return state == 1 ? true : state == 0 || state == 2 ? false : (bool?)null; }

        // The performance mode to write again so that the firmware takes its fans back without a change of mode.
        // Modes: 0 Balanced, 1 Turbo, 2 Silent, 3 Full speed, 4 Manual (G-Helper AsusACPI).
        // asked: the last mode the firmware accepted from RogControl, -1 = none; readAfterAsk: what it reported right after.
        // A firmware that reported something else than it was told does not report its mode, so the mode asked for counts.
        // 3 is never written back: the G614PW reports it in every mode.
        public static int ModeToKeep(int read, int asked, int readAfterAsk)
        {
            if (asked >= 0 && readAfterAsk != asked) return asked;
            return read == 0 || read == 1 || read == 2 || read == 4 ? read : asked >= 0 ? asked : 0;
        }

        // Whether the reported mode follows RogControl's writes. soFar: null = not shown yet; one miss is enough to stop trusting it.
        // read: what the firmware reported after a write that changed something.
        public static bool? Follows(bool? soFar, int read, int asked) { return soFar != false && read == asked; }

        // Somebody else changed the mode after RogControl's last write (set). Only a reading that follows the writes can tell.
        public static bool ModeChangedSince(int read, int set, bool? follows) { return follows == true && read >= 0 && read != set; }

        // The mode to put back when RogControl stops setting it: the one from before, if it was a real one and the readings can be
        // trusted, else Balanced.
        public static int ModeBack(int before, bool? follows) { return follows == true && before >= 0 && before <= 2 ? before : 0; }
    }
}
