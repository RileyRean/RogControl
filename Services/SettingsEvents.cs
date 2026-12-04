using System;

namespace RogControl.Services
{
    // Raised on the UI thread after all settings were replaced at once (profile loaded, reset to defaults),
    // so every card that copied values into its controls loads them again.
    public static class SettingsEvents
    {
        public static event Action Replaced;

        public static void RaiseReplaced()
        {
            var h = Replaced;
            if (h == null) return;
            foreach (Action a in h.GetInvocationList())
            {
                try { a(); }
                catch (Exception ex) { Log.Warn("A view could not reload the settings: " + ex.Message); }
            }
        }
    }
}
