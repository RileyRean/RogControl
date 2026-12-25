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

        // Native stub from Autostart/autostart.c, shipped in release builds next to the starter. The task runs elevated without
        // a prompt, and the starter is a .NET Framework program: started directly, the CLR would honour COR_PROFILER /
        // COR_ENABLE_PROFILING (or COMPlus_*) that an unelevated user put into HKCU\Environment and load their DLL elevated.
        // The stub removes COR_, COMPlus_, DOTNET_ and CORECLR_ variables and then starts RogControl.exe from its own folder.
        public static string AutostartStub { get { return Path.Combine(AppContext.BaseDirectory, "RogControl.Autostart.exe"); } }

        // What the task starts: the stub when it is there, else the starter (local builds have no stub).
        public static string TaskTarget
        {
            get
            {
                string stub = AutostartStub;
                return File.Exists(stub) ? stub : Starter;
            }
        }

        // An autostart task made by an older version may start the app or the starter directly (also when the stub is now
        // there), or lack the normal priority or --unattended; create it again. A task that starts RogControl.Autostart.exe
        // while that file is missing (an older version without the stub was installed over this one) would start nothing at
        // logon, so it is pointed at the starter. Automatic repair: in dry run it is only logged. The 'Start with Windows'
        // switch itself is the user's explicit choice and calls Set directly.
        public static void EnsureTarget(bool dry)
        {
            try
            {
                string o;
                if (Proc.Run("schtasks", "/Query /TN " + TaskName + " /XML", out o) != 0) return;
                string target = TaskTarget;
                // Task Scheduler may export the path escaped or not ("'" and "&" are legal in folder names).
                bool path = o.IndexOf("<Command>" + SecurityElement.Escape(target) + "</Command>", StringComparison.OrdinalIgnoreCase) >= 0
                    || o.IndexOf("<Command>" + target + "</Command>", StringComparison.OrdinalIgnoreCase) >= 0;
                bool args = o.IndexOf("<Arguments>" + Args + "</Arguments>", StringComparison.OrdinalIgnoreCase) >= 0;
                if (path && args && o.IndexOf("<Priority>4</Priority>", StringComparison.OrdinalIgnoreCase) >= 0) return;
                string stub = AutostartStub;
                bool stubGone = !File.Exists(stub) && (o.IndexOf("<Command>" + SecurityElement.Escape(stub) + "</Command>", StringComparison.OrdinalIgnoreCase) >= 0
                    || o.IndexOf("<Command>" + stub + "</Command>", StringComparison.OrdinalIgnoreCase) >= 0);
                string why = stubGone ? "Autostart task starts RogControl.Autostart.exe, which is missing; creating it again for " + target
                    : path ? "Autostart task is from an older version; creating it again"
                    : "Autostart task points to another program; creating it again for " + target;
                if (dry) { Log.Info("[DRYRUN] would recreate the autostart task (" + why + ")"); return; }
                Log.Info(why);
                Set(true);
            }
            catch (Exception ex) { Log.Debug("Autostart task check failed: " + ex.Message); }
        }

        // Whether Windows has the start task now.
        public static bool Exists()
        {
            string o;
            return Proc.Run("schtasks", "/Query /TN " + TaskName, out o) == 0;
        }

        public static void Set(bool enable)
        {
            string o;
            if (enable)
            {
                string exe = SecurityElement.Escape(TaskTarget);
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
                    Log.Info(c == 0 ? "Autostart task created for " + Path.GetFileName(TaskTarget) + " (also starts on battery)" : "Autostart task failed: " + o);
                    if (c == 0 && !File.Exists(AutostartStub)) Log.Warn("Autostart starts RogControl.exe directly: RogControl.Autostart.exe is missing (local build), so .NET variables from the user's environment are not removed first");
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
