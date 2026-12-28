using System;

namespace RogControl.Services
{
    // What the log says about the refresh rate of the main screen, without Windows calls (Tests/RateLogTests.cs): the reason for
    // each change by RogControl, and changes that somebody else made. Seen is called in every tick and when Windows reports a
    // display change, on different threads.
    public sealed class RateLog
    {
        // How long a change to the rate RogControl asked for counts as its own; Windows reports it several times.
        public const int OwnSeconds = 10;
        // Lines about others in 10 minutes. A game that keeps changing the mode must not fill the log.
        public const int MostLines = 20;

        readonly object _gate = new object();
        int _hz, _w, _h, _ownHz, _lines;
        DateTime _ownAt = DateTime.MinValue, _windowAt = DateTime.MinValue, _lineAt = DateTime.MinValue;

        // Right before RogControl sets a rate, because Windows reports the change before the call returns.
        public void Expect(int hz, DateTime now) { lock (_gate) { _ownHz = hz; _ownAt = now; } }

        // Windows refused it.
        public void Refused() { lock (_gate) _ownAt = DateTime.MinValue; }

        // The line to log, or null. reported: Windows said that something about the screens changed. context: game and power.
        public string Seen(int hz, int w, int h, bool reported, string context, DateTime now)
        {
            if (hz <= 1) return null;
            lock (_gate)
            {
                int oldHz = _hz, oldW = _w, oldH = _h;
                _hz = hz; _w = w; _h = h;
                if (oldHz == 0) return "Refresh rate now: " + hz + " Hz, " + w + "x" + h + " (first look after the start)";
                bool size = w != oldW || h != oldH, rate = hz != oldHz;
                if (!size && hz == _ownHz && (now - _ownAt).TotalSeconds < OwnSeconds) return null;
                // The same event once more, or the end of a burst whose change is already in the log.
                if (!size && !rate && (!reported || (now - _lineAt).TotalSeconds < 3)) return null;
                if ((now - _windowAt).TotalMinutes >= 10) { _windowAt = now; _lines = 0; }
                if (++_lines > MostLines) return null;
                _lineAt = now;
                string sizes = size ? oldW + "x" + oldH + " -> " + w + "x" + h : w + "x" + h;
                string text = rate ? "Refresh rate " + oldHz + " -> " + hz + " Hz, not by RogControl: Windows, a game, the graphics driver or you changed it (" + sizes
                    : size ? "Screen resolution changed, not by RogControl (" + sizes + ", still " + hz + " Hz"
                    : "Windows reported a display change, not by RogControl; the main screen still has " + hz + " Hz (" + sizes;
                return text + (string.IsNullOrEmpty(context) ? "" : "; " + context) + ")"
                    + (_lines == MostLines ? ". More of these are not logged for up to 10 minutes" : "");
            }
        }

        // The situation in words, with what made it one.
        public static string Situation(bool lowCharger, string lowReason, bool gaming, string game, bool onBattery)
        {
            if (lowCharger) return "weak charger" + (string.IsNullOrEmpty(lowReason) ? "" : ": " + lowReason);
            if (gaming) return "game" + (string.IsNullOrEmpty(game) ? "" : ": " + game);
            if (onBattery) return "on battery";
            return string.IsNullOrEmpty(game) ? "everyday use, no game" : "everyday use, because this game was noticed only now: " + game;
        }

        // before: the situation that ended, or null. because: what made RogControl look again (settings, wake), or null.
        public static string Reason(string now, string before, string because)
        {
            return now + (string.IsNullOrEmpty(before) || before == now ? "" : "; before: " + before) + (string.IsNullOrEmpty(because) ? "" : "; checked again after " + because);
        }
    }
}
