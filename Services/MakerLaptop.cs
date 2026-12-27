using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RogControl.Services
{
    // Laptops of other makers than ASUS. Every maker has its own firmware interface, so each brand has its own file
    // (MakerLenovo.cs, MakerHp.cs, ...), built on the three parts here:
    //   IMakerFirmware  the calls to the firmware. MakerFirmware.cs is the Windows one (WMI); the tests use a fake.
    //   PcIds           who made the PC and which model it is.
    //   MakerLaptop     what a brand can do. MakerControl.cs decides when something is sent.
    // An ASUS PC never gets a MakerLaptop (Detect), so nothing here runs on the G614PW.
    // The brand files name the source of every command. Do not add commands or models without one (AI_README rule 5).

    public interface IMakerFirmware
    {
        // Whether the firmware has this WMI class (root\WMI) with an instance. Only looks.
        bool Has(string cls);
        // Calls a method and returns its results by name, or null when the call failed. A MakerObject is passed as an embedded
        // object and comes back as a dictionary of its own.
        IDictionary<string, object> Call(string cls, string method, params (string Name, object Value)[] args);
        // The first instance of a data class whose property 'key' has this value, as results by name. Null: none, or it failed.
        IDictionary<string, object> Find(string cls, string key, uint value);
        // The names of the calls that failed, "" = none. A class, method or driver that does not exist is an answer, not a failure.
        string Failed { get; }
        // Lenovo's energy driver (battery charge mode). Null: no driver, or it refused.
        uint? Energy(uint value);
        void Wait(int ms);
    }

    public sealed class MakerObject
    {
        public string Cls;
        public Dictionary<string, object> Values = new Dictionary<string, object>();
    }

    public sealed class PcIds
    {
        public string Maker = "", Model = "", Family = "", Sku = "", Board = "", Bios = "";
    }

    // The maker's power mode that stands for Silent, Balanced and Turbo.
    public enum MakerMode { Quiet, Balanced, Turbo }

    public sealed class MakerFans
    {
        // Revolutions per minute, -1 = not reported.
        public int Cpu = -1, Gpu = -1, Mid = -1;
        public bool Any { get { return Cpu >= 0 || Gpu >= 0 || Mid >= 0; } }
    }

    public abstract class MakerLaptop
    {
        protected readonly IMakerFirmware Fw;
        protected readonly PcIds Pc;

        protected MakerLaptop(IMakerFirmware fw, PcIds pc) { Fw = fw; Pc = pc; }

        public abstract string Brand { get; }
        // Set by Open. False: the part is hidden.
        public bool HasFans, HasModes, HasFullFans;
        // Battery limits to choose from, in percent; 100 = no limit. Empty: no limit known.
        public int[] BatteryLimits = new int[0];
        // Something can be sent at all; false: readings only.
        public bool CanControl { get { return HasModes || HasFullFans || BatteryLimits.Length > 0; } }
        // Lenovo has one fixed limit that the laptop calls conservation mode.
        public virtual bool FixedLimit { get { return false; } }

        // Finds out what this model can do. Only reads. False: the maker's interface is not there.
        public abstract bool Open();
        public virtual MakerFans ReadFans() { return new MakerFans(); }

        // Power modes as the firmware numbers them.
        public virtual int ReadMode() { return -1; }
        public virtual int ModeFor(MakerMode m) { return -1; }
        public virtual bool WriteMode(int mode) { return false; }
        // Whether WriteMode can set this mode that ReadMode found. Otherwise Balanced is set when RogControl gives the laptop back.
        public virtual bool CanRestore(int mode)
        {
            return mode >= 0 && (mode == ModeFor(MakerMode.Quiet) || mode == ModeFor(MakerMode.Balanced) || mode == ModeFor(MakerMode.Turbo));
        }
        // Some firmware falls back to its own mode after a while: then the mode is sent again this often. 0 = never.
        public virtual int ModeAgainSeconds(int mode) { return 0; }

        // All fans at full speed, or back to the firmware's own control. Only ever more cooling than the firmware wants.
        public virtual bool WriteFullFans(bool on) { return false; }
        public virtual int FullFansAgainSeconds { get { return 0; } }

        // The limit in use in percent, 100 = none, -1 = not known.
        public virtual int ReadBatteryLimit() { return -1; }
        public virtual bool WriteBatteryLimit(int percent) { return false; }

        // The brand for a maker name, or null. An ASUS PC is never one of them, whatever else the name says.
        public static MakerLaptop Detect(PcIds pc, IMakerFirmware fw)
        {
            string m = (pc.Maker ?? "").Trim();
            Func<string, bool> has = x => m.IndexOf(x, StringComparison.OrdinalIgnoreCase) >= 0;
            if (m.Length == 0 || has("ASUS")) return null;
            if (has("LENOVO")) return new MakerLenovo(fw, pc);
            if (has("Hewlett") || m.Equals("HP", StringComparison.OrdinalIgnoreCase) || m.StartsWith("HP ", StringComparison.OrdinalIgnoreCase)) return new MakerHp(fw, pc);
            if (has("Dell") || has("Alienware")) return new MakerDell(fw, pc);
            if (has("Micro-Star") || m.Equals("MSI", StringComparison.OrdinalIgnoreCase)) return new MakerMsi(fw, pc);
            if (has("GIGABYTE")) return new MakerGigabyte(fw, pc);
            if (has("Acer")) return new MakerAcer(fw, pc);
            return null;
        }

        // ---------- helpers for the brands ----------

        // A whole number among the results, or null when the call failed or the result is missing.
        protected static long? Number(IDictionary<string, object> r, string name)
        {
            object v;
            if (r == null || !r.TryGetValue(name, out v) || v == null) return null;
            try
            {
                if (v is ulong) return unchecked((long)(ulong)v);
                return Convert.ToInt64(v, CultureInfo.InvariantCulture);
            }
            catch { return null; }
        }

        protected static byte[] Bytes(IDictionary<string, object> r, string part, string name)
        {
            object v;
            if (r == null || !r.TryGetValue(part, out v)) return null;
            var inner = v as IDictionary<string, object>;
            object b;
            return inner != null && inner.TryGetValue(name, out b) ? b as byte[] : null;
        }

        // A fan speed that can be true; anything else counts as not reported.
        public static int Rpm(long? v) { return v.HasValue && v.Value >= 0 && v.Value <= 20000 ? (int)v.Value : -1; }

        protected bool ModelHas(params string[] names) { return names.Any(n => (Pc.Model ?? "").IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0); }
    }
}
