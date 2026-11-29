using System;
using System.Threading.Tasks;
using RogControl.Models;

namespace RogControl.Services
{
    public class Engine
    {
        public AppSettings Settings;
        public UserMode Mode = UserMode.Auto;
        public readonly SensorService Sensors = new SensorService();
        public readonly BatteryService Batt = new BatteryService();
        public readonly AsusAcpi Acpi = new AsusAcpi();
        public readonly GameDetector Games = new GameDetector();
        public readonly PowerManager Power = new PowerManager();
        public readonly ChargeManager Charge = new ChargeManager();
        public readonly FanLinkService Fans = new FanLinkService();

        public int GpuUtil;
        public bool GpuOk;
        public double GpuTemp = double.NaN, CpuTemp = double.NaN;
        public string Game;
        public BatteryInfo Battery = new BatteryInfo();
        public string ChargeStatus = "", FanStatus = "", PowerReason = "";

        public Engine()
        {
            Settings = ConfigService.Load();
            Games.Configure(Settings);
            Acpi.TryOpen();
            Log.Info("RogControl started. Dry run: " + Settings.DryRun);
        }

        public void SettingsChanged()
        {
            ConfigService.Save(Settings);
            Games.Configure(Settings);
            Charge.Reset();
        }

        public async Task TickAsync()
        {
            var s = Settings;
            bool dry = s.DryRun;
            var gpu = await Task.Run(() => Sensors.ReadGpu());
            CpuTemp = await Task.Run(() => Sensors.ReadCpuTemp());
            Battery = await Task.Run(() => Batt.Read());
            Game = s.GameDetectionEnabled ? await Task.Run(() => Games.FindRunning()) : null;
            GpuOk = gpu.Ok; GpuUtil = gpu.Ok ? gpu.Util : 0; GpuTemp = gpu.Ok ? gpu.Temp : double.NaN;

            if (s.PowerManagerEnabled)
            {
                PState target;
                if (Power.Decide(s, Mode, Battery.OnAc, Battery.Present, GpuUtil, Game, out target))
                {
                    Power.Apply(target, s, dry);
                    Power.Commit(target);
                }
                PowerReason = Power.Reason;
            }
            else PowerReason = "Power manager disabled";

            ChargeStatus = Charge.Tick(Battery, s, Acpi, dry);

            // Fan writes stay locked until the fan self-test has passed; locked means preview/dry run only.
            if (SelfTestGate.FanTestRunning) FanStatus = "Fan self-test running - linked fans paused";
            else
            {
                bool fanLocked = !SelfTestGate.FanOk();
                FanStatus = Fans.Tick(CpuTemp, GpuTemp, s, Acpi, dry || fanLocked);
                if (fanLocked && s.FanWritesEnabled && !dry) FanStatus += " [LOCKED: pass the fan self-test to enable writes]";
            }
        }

        public void FullChargeNow()
        {
            Charge.FullOverride = true;
            Charge.ForceLimit(100, Settings, Acpi, Settings.DryRun);
            Log.Info("Full charge override ON (ends when unplugged)");
        }

        public void Shutdown()
        {
            try { Fans.Restore(Acpi, Settings.DryRun); } catch { }
            Sensors.Dispose();
            Acpi.Dispose();
        }
    }
}
