using RogControl.Services;

namespace RogControl
{
    // Small hooks used by the views that are added at startup (see Views/PowerView.cs).
    public partial class MainWindow
    {
        public KeyboardLightingService Kb { get { return _kb; } }

        // The old Power tab controls are no longer shown, but "Save all" still reads them.
        // Copying the current settings into them keeps Save all from restoring stale values.
        public void SyncOldPowerControls() { LoadPower(); }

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
