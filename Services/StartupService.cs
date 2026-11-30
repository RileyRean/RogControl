using System;
using System.IO;
using System.Security;
using System.Text;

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
                string exe = SecurityElement.Escape(Environment.ProcessPath ?? "");
                string xml = "<?xml version='1.0' encoding='UTF-16'?>"
                    + "<Task version='1.2' xmlns='http://schemas.microsoft.com/windows/2004/02/mit/task'>"
                    + "<Triggers><LogonTrigger><Enabled>true</Enabled></LogonTrigger></Triggers>"
                    + "<Principals><Principal id='Author'><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>"
                    + "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>"
                    + "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>"
                    + "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit><AllowStartOnDemand>true</AllowStartOnDemand><Enabled>true</Enabled></Settings>"
                    + "<Actions Context='Author'><Exec><Command>" + exe + "</Command></Exec></Actions></Task>";
                string tmp = Path.Combine(Path.GetTempPath(), "rogcontrol_task.xml");
                try
                {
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
