using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace RogControl.Services
{
    // Windows services through WMI (Win32_Service), for the two groups below.
    static class WinServices
    {
        public sealed class Info { public string Name, State, StartMode; }

        public static List<Info> Read(IEnumerable<string> names)
        {
            var list = new List<Info>();
            using (var s = new ManagementObjectSearcher("SELECT Name, State, StartMode FROM Win32_Service WHERE " + string.Join(" OR ", names.Select(n => "Name='" + n + "'"))))
                foreach (ManagementObject m in s.Get())
                    using (m) list.Add(new Info { Name = (string)m["Name"], State = (string)m["State"], StartMode = (string)m["StartMode"] });
            return list;
        }

        // 0 = accepted.
        static uint Call(string name, string method, params object[] args)
        {
            using (var m = new ManagementObject("Win32_Service.Name='" + name + "'")) return Convert.ToUInt32(m.InvokeMethod(method, args));
        }

        public static bool Stop(string name) { uint r = Call(name, "StopService"); if (r != 0 && r != 5) Log.Warn("Service " + name + " did not stop (" + r + ")"); return r == 0 || r == 5; }
        public static bool Start(string name) { uint r = Call(name, "StartService"); if (r != 0 && r != 10) Log.Warn("Service " + name + " did not start (" + r + ")"); return r == 0 || r == 10; }

        // StartMode as WMI reports it ("Auto"); ChangeStartMode wants "Automatic".
        public static bool Mode(string name, string mode)
        {
            uint r = Call(name, "ChangeStartMode", mode == "Auto" ? "Automatic" : mode);
            if (r != 0) Log.Warn("Start type of service " + name + " not changed (" + r + ")");
            return r == 0;
        }

        public static bool WaitStopped(IEnumerable<string> names, int seconds)
        {
            for (int i = 0; ; i++)
            {
                if (Read(names).All(x => x.State == "Stopped")) return true;
                if (i >= seconds * 2) return false;
                Thread.Sleep(500);
            }
        }
    }

    // ASUS background services, the list of G-Helper (Helpers/AsusService.cs) without Armoury Crate's own three. Stopping also
    // disables them, so they stay off after a restart; their start types are kept in asus-services-original.json until they
    // are started again.
    public static class AsusServices
    {
        static readonly string[] Names =
        {
            "ArmouryCrateControlInterface", "ArmouryCrateProArtService", "AsHidService", "ASUSOptimization", "AsusAppService", "ASUSLinkNear", "ASUSLinkRemote",
            "ASUSSoftwareManager", "ASUSLiveUpdateAgent", "ASUSSwitch", "ASUSSystemAnalysis", "ASUSSystemDiagnosis", "ASUSXGMobileService", "AsusCertService"
        };

        static string FilePath { get { return Path.Combine(Log.Dir, "asus-services-original.json"); } }

        // Names of the running ones and how many are installed. Throws when Windows does not answer.
        public static List<string> Running(out int installed)
        {
            var l = WinServices.Read(Names);
            installed = l.Count;
            return l.Where(x => x.State != "Stopped").Select(x => x.Name).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        }

        static Dictionary<string, string> Saved()
        {
            try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath)); }
            catch (Exception ex) { Log.Warn("Saved ASUS service start types could not be read: " + ex.Message); }
            return null;
        }

        public static void StopAll()
        {
            var on = WinServices.Read(Names).Where(x => x.State != "Stopped").ToList();
            var saved = Saved() ?? new Dictionary<string, string>();
            foreach (var s in on) if (!saved.ContainsKey(s.Name)) saved[s.Name] = s.StartMode;
            ConfigService.WriteAtomic(FilePath, JsonSerializer.Serialize(saved));
            // Disabled first, so none is started again while the others stop.
            foreach (var s in on) { WinServices.Mode(s.Name, "Disabled"); WinServices.Stop(s.Name); }
            bool all = WinServices.WaitStopped(on.Select(x => x.Name), 15);
            Log.Info("ASUS services stopped and disabled: " + string.Join(", ", on.Select(x => x.Name)) + (all ? "" : " (not all of them have stopped yet)"));
        }

        // The ones RogControl stopped get their start type back. When RogControl stopped none (G-Helper did, for example), every
        // disabled one becomes automatic, as G-Helper does it.
        public static void StartAll()
        {
            var saved = Saved();
            var todo = WinServices.Read(Names).Where(x => saved != null ? saved.ContainsKey(x.Name) : x.StartMode == "Disabled").ToList();
            bool ok = true;
            foreach (var s in todo)
            {
                string mode = saved != null ? saved[s.Name] : "Auto";
                ok &= WinServices.Mode(s.Name, mode == "Disabled" ? "Manual" : mode);
                ok &= WinServices.Start(s.Name);
            }
            if (ok && saved != null) File.Delete(FilePath);
            Log.Info("ASUS services started: " + string.Join(", ", todo.Select(x => x.Name)) + (ok ? "" : " (not all of them)"));
        }
    }

    // NVIDIA's two services, stopped while Eco keeps the NVIDIA GPU off (setting EcoStopNvServices, G-Helper NvidiaGpuControl
    // StopNVService). Their start type stays, so a Windows restart brings them back in any case. A note on the disk remembers that
    // RogControl stopped them, also after a crash of RogControl.
    public static class NvidiaServices
    {
        static readonly string[] Names = { "NvContainerLocalSystem", "NVDisplay.ContainerLocalSystem" };
        static readonly object Gate = new object();
        static int _order;

        static string FilePath { get { return Path.Combine(Log.Dir, "nvidia-services-stopped.txt"); } }

        public static void Stop()
        {
            Interlocked.Increment(ref _order);
            lock (Gate)
            {
                try
                {
                    var on = WinServices.Read(Names).Where(x => x.State == "Running").Select(x => x.Name).ToList();
                    if (on.Count == 0) return;
                    ConfigService.WriteAtomic(FilePath, string.Join(Environment.NewLine, on));
                    foreach (var n in Names.Where(on.Contains)) WinServices.Stop(n);
                    WinServices.WaitStopped(on, 8);
                    Log.Info("Eco: NVIDIA services stopped");
                }
                catch (Exception ex) { Log.Warn("Eco: NVIDIA services could not be stopped: " + ex.Message); }
            }
        }

        // Does nothing when RogControl has not stopped them.
        public static void StartAgain()
        {
            lock (Gate)
            {
                try
                {
                    if (!File.Exists(FilePath)) return;
                    var off = File.ReadAllLines(FilePath).Select(x => x.Trim()).Where(Names.Contains).ToList();
                    bool ok = true;
                    foreach (var n in Names.Reverse().Where(off.Contains)) ok &= WinServices.Start(n);
                    if (ok) { File.Delete(FilePath); Log.Info("NVIDIA services started again"); }
                }
                catch (Exception ex) { Log.Warn("NVIDIA services could not be started: " + ex.Message); }
            }
        }

        // The GPU needs a few seconds after Eco before its services find it (G-Helper waits 5 s). Not on the tick, which also
        // drives the fans.
        public static void StartAgainSoon()
        {
            int mine = Interlocked.Increment(ref _order);
            Task.Run(async () =>
            {
                await Task.Delay(5000);
                if (mine == Volatile.Read(ref _order)) StartAgain();
            });
        }
    }
}
