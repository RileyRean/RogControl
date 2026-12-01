using System;
using System.Threading.Tasks;
using Microsoft.Win32;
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
        public readonly ChargerService Charger = new ChargerService();

        public event Action Resumed;

        public int GpuUtil;
        public bool GpuOk;
        public double GpuTemp = double.NaN, CpuTemp = double.NaN;
        public string Game;
        public BatteryInfo Battery = new BatteryInfo();
        public ChargerInfo ChargerNow = new ChargerInfo();
        public string ChargeStatus = "", FanStatus = "", PowerReason = "";

        public Engine()
        {
            Settings = ConfigService.Load();
            Games.Configure(Settings);
            Acpi.TryOpen();
            SystemEvents.PowerModeChanged += OnPowerMode;
            Log.Info("RogControl started. Dry run: " + Settings.DryRun);
        }

        void OnPowerMode(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode != PowerModes.Resume) return;
            Log.Info("Resumed from sleep - re-applying settings");
            ReapplyAll();
            var h = Resumed;
            if (h != null) h();
        }

        public void ReapplyAll()
        {
            Charge.Reset();
            Power.Current = PState.Unknown;
        }

        public void ReapplyPower()
        {
            Power.Current = PState.Unknown;
        }

        public void SettingsChanged()
        {
            ConfigService.Save(Settings);
            Games.Configure(Settings);
            Charge.Reset();
            Power.AppliedAt = DateTime.MinValue;
        }

        public async Task TickAsync()
        {
            var s = Settings;
            bool dry = s.DryRun;
            var gpu = Power.DgpuOff ? new GpuReading() : await Task.Run(() => Sensors.ReadGpu());
            CpuTemp = await Task.Run(() => Sensors.ReadCpuTemp());
            Battery = await Task.Run(() => Batt.Read());
            Game = s.GameDetectionEnabled ? await Task.Run(() => Games.FindRunning()) : null;
            bool gaming = Game != null;
            ChargerNow = await Task.Run(() => Charger.Read(s, gaming));
            GpuOk = gpu.Ok; GpuUtil = gpu.Ok ? gpu.Util : 0; GpuTemp = gpu.Ok ? gpu.Temp : double.NaN;

            if (s.PowerManagerEnabled)
            {
                PState target;
                string lowCharger = s.SaverOnLowCharger && ChargerNow.IsLow ? ChargerNow.LowReason : null;
                if (Power.Decide(s, Mode, Battery.OnAc, Battery.Present, GpuUtil, Game, lowCharger, out target))
                {
                    Power.Apply(target, s, dry, Acpi);
                    Power.Commit(target);
                }
                else if (Power.RecheckDue(s)) Power.Apply(Power.Current, s, dry, Acpi, true);
                PowerReason = Power.Reason;
            }
            else PowerReason = "Power manager disabled";

            ChargeStatus = Charge.Tick(Battery, s, Acpi, dry);

            if (SelfTestGate.FanTestRunning) FanStatus = "Fan self-test running - linked fans paused";
            else
            {
                bool fanLocked = !SelfTestGate.FanOk();
                double gpuForFans = Power.DgpuOff ? CpuTemp : GpuTemp;
                FanStatus = Fans.Tick(CpuTemp, gpuForFans, s, Acpi, dry || fanLocked);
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
            try { SystemEvents.PowerModeChanged -= OnPowerMode; } catch { }
            try { Fans.Restore(Acpi, Settings.DryRun); } catch { }
            try { Power.RestoreEnergySaver(Settings, Settings.DryRun); } catch { }
            try { Power.RestoreGpu(Settings.DryRun, Acpi); } catch { }
            Sensors.Dispose();
            Acpi.Dispose();
        }
    }
}
