using RogControl.Services;

namespace RogControl
{
    // Small hooks used by the views that are added at startup (see Views/Places.cs).
    public partial class MainWindow
    {
        public KeyboardLightingService Kb { get { return _kb; } }

        // 'Reset all settings to defaults' (Settings, Undo).
        public void ResetAllToDefaults() { BtnReset_Click(null, null); }

        // After all settings were replaced (profile loaded, reset): reload every control, the poll interval and the keyboard.
        public void ReloadAllSettings(string why)
        {
            _timer.Interval = System.TimeSpan.FromSeconds(System.Math.Max(1, Engine.Settings.PollSeconds));
            SettingsEvents.RaiseReplaced();
            ApplyKeyboardLater(why);
            var _ = TickAsync();
        }
    }
}
