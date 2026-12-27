using System;
using System.Collections.Generic;

namespace RogControl.Services
{
    // Decisions about the GPU switches, the watch after a wake and the refresh rate, without Windows or hardware calls, so
    // the tests can run them.
    public static class PowerRules
    {
        // Whether a GPU mode (MUX) change accepted by the firmware still waits for its restart. bootThen and boot are calculated
        // from the clock (now minus uptime), so a clock correction moves them.
        // poweredOff: Windows logged a start of any kind (restart, Fast Startup, hibernation) since the change.
        // A restart is only believed with proof: an uptime shorter than at the change, or a logged start together with a start
        // time that moved by about the uptime at the change (a real restart moves it by at least that much).
        // After Fast Startup or hibernation the uptime keeps counting although the laptop was really off and the switch normally
        // is done. So that counts as finished only when the screens agree (switched: the firmware reports the new mode and the
        // GPU of the old one drives no screen). A wrong 'waits' costs Eco until the next restart; a wrong 'done' leaves the
        // laptop screen on a GPU that is switched off.
        public static bool MuxWaits(DateTime bootThenUtc, DateTime changedUtc, DateTime bootUtc, TimeSpan uptime, bool poweredOff, bool switched)
        {
            double before = (changedUtc - bootThenUtc).TotalSeconds;
            if (uptime.TotalSeconds < before - 5) return false;
            if (!poweredOff) return true;
            if (Math.Abs((bootUtc - bootThenUtc).TotalSeconds) > Math.Max(60, before - 60)) return false;
            return !switched;
        }

        // The refresh rate to put back, or 0 for none: only while the screen still has the rate RogControl set (a rate chosen
        // later by the user or a program stays). Windows may report 59 for 60.
        public static int RateBack(int before, int set, int current, ICollection<int> rates)
        {
            if (before <= 0 || Math.Abs(current - set) > 1) return 0;
            int hz = SupportRules.Resolve(rates, current, before);
            return hz == current ? 0 : hz;
        }

        // The rate to remember before RogControl sets another one: the one from before its first change, but only while the
        // screen still has the rate it set (before and set, 0 = none); otherwise the user chose the current one since.
        public static int RateBefore(int before, int set, int current)
        {
            return before > 0 && Math.Abs(current - set) <= 1 ? before : current;
        }

        // Whether RogControl switched the NVIDIA GPU off and has to switch it on again. noted: its own note is there; eco: the
        // firmware's answer (1 = off). Without the note somebody else did it.
        public static bool EcoIsOurs(bool noted, int eco) { return noted && eco == 1; }

        // Whether the note about Eco stays after the write: only a refusal with the GPU still on removes it.
        public static bool EcoNoteStays(int answer, int ecoNow) { return answer == 1 || ecoNow != 0; }

        // A boost value is back when Windows took it, or when it refused the write but has that value anyway.
        public static bool BoostBack(bool written, int[] saved, int[] now)
        {
            return written || (saved != null && now != null && saved.Length >= 2 && now.Length >= 2 && saved[0] == now[0] && saved[1] == now[1]);
        }

        // Tries to put boost back after each write of RogControl; the exit tries once more.
        public const int BoostTries = 3;

        // What may go to the NVIDIA driver without the crash guard's marker: a clock offset back to 0, nothing else.
        public static bool WithoutMarker(string key, int value) { return value == 0 && (key == "NV_Core" || key == "NV_Mem"); }
    }

    public enum WakeState { Watching, Healthy, Failed }

    // The verdict of the watch after a wake (GpuWakeGuard). Only the newest probe decides, and only the time the PC was awake
    // counts.
    public sealed class WakeWatch
    {
        int _good;

        // problem: null when the NVIDIA GPU answers and drives a screen.
        public WakeState Next(double awakeSeconds, string problem)
        {
            if (problem == null) return ++_good >= 2 ? WakeState.Healthy : WakeState.Watching;
            _good = 0;
            // The driver gets 60 s to come back; a basic display driver on the main screen is final at once after 20 s.
            return awakeSeconds >= 60 || (awakeSeconds >= 20 && problem.Contains("basic display")) ? WakeState.Failed : WakeState.Watching;
        }
    }
}
