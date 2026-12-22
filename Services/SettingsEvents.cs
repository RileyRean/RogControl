using System;
using RogControl.Models;

namespace RogControl.Services
{
    // How the views and the settings talk to each other (all on the UI thread).
    //
    // Settings that wait for the bar at the bottom (Views/PendingBar.cs):
    //   Collecting: a view copies its controls into the settings object it is given. It must only write into that object,
    //               because the bar asks about once a second to see what differs from the live settings.
    //   Reloading:  a view copies the live settings back into its controls ('Discard', after 'Apply', and with Replaced).
    // Replaced: all settings were replaced at once (profile loaded, reset to defaults), so views that act at once load again
    // too. Some of them send their values to the laptop again, so 'Discard' must not raise it.
    public static class SettingsEvents
    {
        public static event Action Replaced;
        public static event Action<AppSettings> Collecting;
        public static event Action Reloading;

        public static void Collect(AppSettings into)
        {
            var h = Collecting;
            if (h == null) return;
            foreach (Action<AppSettings> a in h.GetInvocationList())
            {
                try { a(into); }
                catch (Exception ex) { Log.Warn("A view's settings could not be read: " + ex.Message); }
            }
        }

        public static void RaiseReloading() { Run(Reloading); }

        public static void RaiseReplaced()
        {
            Run(Reloading);
            Run(Replaced);
        }

        static void Run(Action h)
        {
            if (h == null) return;
            foreach (Action a in h.GetInvocationList())
            {
                try { a(); }
                catch (Exception ex) { Log.Warn("A view could not reload the settings: " + ex.Message); }
            }
        }
    }
}
