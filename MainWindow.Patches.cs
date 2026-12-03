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
    }
}
