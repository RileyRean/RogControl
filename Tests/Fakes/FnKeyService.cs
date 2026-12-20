namespace RogControl.Services
{
    // Test stand-in for the mode names and Normalize of Services/FnKeyService.cs, which AppSettings.Normalize calls. The real
    // class is not compiled here because it pulls in the keyboard hook, ACPI and HID services (Windows only).
    // ProductSourceGuardTests checks that the product file still has the same constants and Normalize.
    public static class FnKeyService
    {
        public const string Unchanged = "unchanged", PlainFKeys = "fkeys", SystemKeys = "system";

        public static string Normalize(string mode)
        {
            return mode == PlainFKeys || mode == SystemKeys ? mode : Unchanged;
        }
    }
}
