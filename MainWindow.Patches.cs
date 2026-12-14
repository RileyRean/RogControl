using RogControl.Services;

namespace RogControl
{
    // Small hooks used by the views that are added at startup (see Views/PowerView.cs).
    public partial class MainWindow
    {
        public KeyboardLightingService Kb { get { return _kb; } }

        // 'Reset all settings to defaults' (the Reset section's button).
        public void ResetAllToDefaults() { BtnReset_Click(null, null); }

        // Copies the current settings into the controls of the XAML tabs, so "Save all" never writes stale values back
        // after code changed the settings (for example 'Hand control back to Windows').
        public void ReloadXamlControls() { LoadToUi(); }

        // After all settings were replaced (profile loaded, reset): reload every control, the poll interval and the keyboard.
        public void ReloadAllSettings(string why)
        {
            LoadToUi();
            _timer.Interval = System.TimeSpan.FromSeconds(System.Math.Max(1, Engine.Settings.PollSeconds));
            SettingsEvents.RaiseReplaced();
            ApplyKeyboardLater(why);
            var _ = TickAsync();
        }
    }
}
