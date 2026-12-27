using System;

namespace RogControl.Services
{
    // Acer Predator and Nitro, and the fan speeds of some Aspire models. Source: the Linux driver acer-wmi
    // (GPL-2.0-or-later; calls, sensor ids, mode values and the models each part was confirmed on).
    public sealed class MakerAcer : MakerLaptop
    {
        const string Cls = "AcerGamingFunction";
        public const int Quiet = 0, Balanced = 1, Performance = 4, Turbo = 5, Eco = 6;
        const uint ModeSetting = 0x0B;
        const uint CpuFanSensor = 0x02, GpuFanSensor = 0x06;
        const uint FanAuto = 1, FanMax = 2;

        // Models whose power modes acer-wmi switches, and those whose fans it also sets to full speed.
        static readonly string[] ModeModels = { "Nitro AN16-41", "Nitro AN16-51", "Nitro AN515-58", "Nitro ANV15-51", "Nitro ANV16-71", "Predator PHN16-71", "Predator PHN16-72", "Predator PHN16-73", "Predator PH16-71", "Predator PH16-72", "Predator PH18-71", "Predator PT14-51" };
        static readonly string[] FanModels = { "Nitro AN16-41", "Nitro AN16-51", "Nitro AN515-58", "Nitro ANV15-51", "Nitro ANV16-71", "Predator PHN16-72", "Predator PHN16-73", "Predator PH16-72", "Predator PT14-51", "Predator PH315-53" };

        public MakerAcer(IMakerFirmware fw, PcIds pc) : base(fw, pc) { }
        public override string Brand { get { return "Acer"; } }

        public override bool Open()
        {
            if (!Fw.Has(Cls)) return false;
            HasFans = ReadFans().Any;
            HasModes = ModelHas(ModeModels) && ReadMode() >= 0;
            HasFullFans = ModelHas(FanModels);
            return HasFans || HasModes || HasFullFans;
        }

        // The lowest byte of the answer is 0 when it worked.
        ulong? Ask(string method, object input)
        {
            var v = Number(Fw.Call(Cls, method, ("gmInput", input)), "gmOutput");
            if (!v.HasValue) return null;
            ulong u = unchecked((ulong)v.Value);
            return (u & 0xFF) == 0 ? u : (ulong?)null;
        }

        public override MakerFans ReadFans() { return new MakerFans { Cpu = Speed(CpuFanSensor), Gpu = Speed(GpuFanSensor) }; }

        // Command 0 lists the sensors as bits from bit 24, command 1 reads one of them.
        int Speed(uint sensor)
        {
            var list = Ask("GetGamingSysInfo", 0u);
            if (!list.HasValue || (list.Value >> 24 & 1ul << (int)sensor - 1) == 0) return -1;
            var v = Ask("GetGamingSysInfo", 1u | sensor << 8);
            return v.HasValue ? Rpm((long)(v.Value >> 8 & 0xFFFF)) : -1;
        }

        public override int ReadMode()
        {
            var v = Ask("GetGamingMiscSetting", ModeSetting);
            return v.HasValue ? (int)(v.Value >> 8 & 0xFF) : -1;
        }

        public override int ModeFor(MakerMode m) { return !HasModes ? -1 : m == MakerMode.Quiet ? Quiet : m == MakerMode.Turbo ? Turbo : Balanced; }

        public override bool CanRestore(int mode) { return HasModes && (mode == Performance || base.CanRestore(mode)); }

        public override bool WriteMode(int mode)
        {
            if (!HasModes || mode != Quiet && mode != Balanced && mode != Performance && mode != Turbo) return false;
            if (Send(mode)) return true;
            // Not every model has the Turbo mode; the next one down is Performance.
            return mode == Turbo && Send(Performance);
        }

        bool Send(int mode) { return Ask("SetGamingMiscSetting", (ulong)ModeSetting | (ulong)mode << 8).HasValue && ReadMode() == mode; }

        // Bits 0 and 3 name the CPU and GPU fan; their modes sit in bits 16-17 and 22-23.
        public override bool WriteFullFans(bool on)
        {
            ulong mode = on ? FanMax : FanAuto;
            return HasFullFans && Ask("SetGamingFanBehavior", 1ul | 1ul << 3 | mode << 16 | mode << 22).HasValue;
        }
    }
}
