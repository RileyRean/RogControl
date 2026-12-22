using System;

namespace RogControl.Services
{
    // Raised on the UI thread after all settings were replaced at once (profile loaded, reset to defaults),
    // so every card that copied values into its controls loads them again.
    public static class SettingsEvents
    {
        public static event Action Replaced;

        // 'Save all' in the title bar: SavingAll copies a card's controls into the settings, SavedAll (after the settings were
        // saved) reloads the controls and shows the text in the card's status line.
        public static event Action SavingAll;
        public static event Action<string> SavedAll;

        public static void RaiseSavingAll()
        {
            var h = SavingAll;
            if (h == null) return;
            foreach (Action a in h.GetInvocationList())
            {
                try { a(); }
                catch (Exception ex) { Log.Warn("A card could not be saved with 'Save all': " + ex.Message); }
            }
        }

        public static void RaiseSavedAll(string status)
        {
            var h = SavedAll;
            if (h == null) return;
            foreach (Action<string> a in h.GetInvocationList())
            {
                try { a(status); }
                catch (Exception ex) { Log.Warn("A card could not be updated after 'Save all': " + ex.Message); }
            }
        }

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
