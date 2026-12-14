using System;
using System.IO;
using System.Security;
using System.Text;

namespace RogControl.Services
{
    public static class StartupService
    {
        const string TaskName = "RogControl";
        // Tells the starter it was not started by hand, so it never runs a winget found only on the user's PATH.
        const string Args = "--unattended";

        // RogControl.exe (the starter) when it is there, so every start checks the prerequisites first.
        public static string Starter
        {
            get
            {
                string s = Path.Combine(AppContext.BaseDirectory, "RogControl.exe");
                return File.Exists(s) ? s : (Environment.ProcessPath ?? "");
            }
        }

        // An autostart task made by an older version may start the app directly, or lack the normal priority or --unattended; create it again.
        public static void EnsureTarget()
        {
            try
            {
                string o;
                if (Proc.Run("schtasks", "/Query /TN " + TaskName + " /XML", out o) != 0) return;
                bool path = o.IndexOf(SecurityElement.Escape(Starter), StringComparison.OrdinalIgnoreCase) >= 0;
                bool args = o.IndexOf("<Arguments>" + Args + "</Arguments>", StringComparison.OrdinalIgnoreCase) >= 0;
                if (path && args && o.IndexOf("<Priority>4</Priority>", StringComparison.OrdinalIgnoreCase) >= 0) return;
                Log.Info(path ? "Autostart task is from an older version; creating it again" : "Autostart task points to an old path; creating it again for " + Starter);
                Set(true);
            }
            catch (Exception ex) { Log.Debug("Autostart task check failed: " + ex.Message); }
        }

        public static void Set(bool enable)
        {
            string o;
            if (enable)
            {
                string exe = SecurityElement.Escape(Starter);
                string xml = "<?xml version='1.0' encoding='UTF-16'?>"
                    + "<Task version='1.2' xmlns='http://schemas.microsoft.com/windows/2004/02/mit/task'>"
                    + "<Triggers><LogonTrigger><Enabled>true</Enabled></LogonTrigger></Triggers>"
                    + "<Principals><Principal id='Author'><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>"
                    + "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>"
                    + "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>"
                    // Priority 4 = normal; without it a task runs at 7 (below normal CPU, low I/O and memory priority), and so would the app.
                    + "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>4</Priority><AllowStartOnDemand>true</AllowStartOnDemand><Enabled>true</Enabled></Settings>"
                    + "<Actions Context='Author'><Exec><Command>" + exe + "</Command><Arguments>" + Args + "</Arguments></Exec></Actions></Task>";
                // In the admin-only data folder: schtasks runs elevated and must read exactly this file (%TEMP% is writable by the user).
                string tmp = Path.Combine(Log.Dir, "rogcontrol_task.xml");
                try
                {
                    Directory.CreateDirectory(Log.Dir);
                    File.WriteAllText(tmp, xml, Encoding.Unicode);
                    int c = Proc.Run("schtasks", "/Create /TN " + TaskName + " /XML \"" + tmp + "\" /F", out o);
                    Log.Info(c == 0 ? "Autostart task created (also starts on battery)" : "Autostart task failed: " + o);
                }
                catch (Exception ex) { Log.Error("Autostart task failed: " + ex.Message); }
                finally { try { File.Delete(tmp); } catch { } }
            }
            else
            {
                Proc.Run("schtasks", "/Delete /TN " + TaskName + " /F", out o);
                Log.Info("Autostart task removed");
            }
        }
    }
}
