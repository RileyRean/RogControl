using System;

namespace RogControl.Services
{
    public static class StartupService
    {
        const string TaskName = "RogControl";

        public static void Set(bool enable)
        {
            string o;
            if (enable)
            {
                string exe = Environment.ProcessPath ?? "";
                int c = Proc.Run("schtasks", "/Create /TN " + TaskName + " /TR \"\\\"" + exe + "\\\"\" /SC ONLOGON /RL HIGHEST /F", out o);
                Log.Info(c == 0 ? "Autostart task created" : "Autostart task failed: " + o);
            }
            else
            {
                Proc.Run("schtasks", "/Delete /TN " + TaskName + " /F", out o);
                Log.Info("Autostart task removed");
            }
        }
    }
}