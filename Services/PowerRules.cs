using System;
using System.Collections.Generic;

namespace RogControl.Services
{
    // When a new situation (game, everyday, battery, weak charger) may change the refresh rate, so a short one does not blink
    // the screen twice. A game gets its rate at once; every other situation has to last first: a launcher that ends and starts the
    // game, or a charger that loses contact for a moment, then changes nothing.
    public sealed class RateHold
    {
        public const int HoldSeconds = 30, GameSeconds = 60;
        string _situation;
        DateTime _since;

        // After a wake, a settings change or a dry run change the next situation counts at once.
        public void Reset() { _situation = null; }

        // Called in every tick. True when the rate of this situation may be set now.
        public bool Ready(string situation, bool gaming, DateTime now)
        {
            if (situation != _situation)
            {
                _since = _situation == null && !gaming ? DateTime.MinValue : now;
                _situation = situation;
            }
            return gaming || (now - _since).TotalSeconds >= HoldSeconds;
        }

        // A game was full screen since its start, so its rate could not be set. Later the full screen only ends because the user
        // switched to another window (Alt+Tab) or left the game: too late for this game.
        public bool TooLateForGame(DateTime now) { return (now - _since).TotalSeconds >= GameSeconds; }
    }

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

        // Whether a weak charger gets its own refresh rate. Not in Ultimate mode (mux 0; any other answer is not Ultimate): the
        // battery can drain there for a moment with the normal charger too, and each change of the rate can blink the screen.
        // Games and unplugging still change it (Riley, 2026-12-28).
        public static bool WeakChargerRate(bool weak, int mux) { return weak && mux != 0; }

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

    // The Windows power modes to put back, one for each power source (WindowsMode in Services/ModeBack.cs keeps it on disk).
    // Modes are ids as Windows gives them.
    public sealed class ModeMemory
    {
        public static readonly string Balanced = Guid.Empty.ToString();

        // {the mode from before RogControl's first change, the one RogControl set last} per power source.
        public readonly Dictionary<string, string[]> Slots = new Dictionary<string, string[]>();

        // RogControl changes the mode of this source from now to set. A mode that is not the one it set last is the user's own.
        public void Changed(string source, string now, string set)
        {
            string[] slot;
            string before = Slots.TryGetValue(source, out slot) && slot[1] == now ? slot[0] : now;
            if (before == set) Slots.Remove(source);
            else Slots[source] = new[] { before, set };
        }

        // Windows took another mode than the one asked for.
        public void Took(string source, string set)
        {
            string[] slot;
            if (!Slots.TryGetValue(source, out slot)) return;
            if (slot[0] == set) Slots.Remove(source);
            else slot[1] = set;
        }

        // The mode to put back, or null for none: only while Windows still has the one RogControl set. now: the readings, null =
        // not known; without any the mode goes back.
        public string Back(string source, params string[] now)
        {
            string[] slot;
            if (!Slots.TryGetValue(source, out slot)) return null;
            return Array.TrueForAll(now, n => n == null) || Array.IndexOf(now, slot[1]) >= 0 ? slot[0] : null;
        }
    }

    // Eco waits while a monitor hangs on the NVIDIA GPU, and until none was seen for Gone: a cable that is moved, or a monitor
    // that comes back a moment after a wake, must not lose its GPU.
    public sealed class ScreenHold
    {
        public static readonly TimeSpan Gone = TimeSpan.FromSeconds(10), Again = TimeSpan.FromSeconds(15);
        bool _seen;
        DateTime _goneAt;

        // there: a monitor was found just now. True: Eco has to wait.
        public bool Waits(bool there, DateTime now)
        {
            if (there) { _seen = true; _goneAt = DateTime.MinValue; return true; }
            if (!_seen) return false;
            if (_goneAt == DateTime.MinValue) _goneAt = now;
            if ((now - _goneAt).Duration() < Gone) return true;
            _seen = false;
            return false;
        }

        // The firmware's answer to 0x00090030: the low four bits are the outputs in use, the next four the ones that count
        // (G-Helper AsusACPI.IsExternalDisplayConnected). Negative: not supported or no answer, which never holds Eco back.
        public static bool Connected(int answer) { return answer >= 0 && ((answer >> 4) & answer & 0xF) != 0; }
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
