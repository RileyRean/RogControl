using System;
using System.Collections.Generic;
using System.Linq;

namespace RogControl.Services
{
    // HP: Omen and Victus (power modes and fans per board number) and other HP laptops with HP's thermal profiles.
    // Sources: the Linux driver hp-wmi (GPL-2.0-or-later; commands, mode values, board lists) and OmenMon (GPL-3.0; how
    // Windows calls the BIOS). Boards that are not in the lists get readings only.
    // Never send command type 0x10 just to read: it holds the fans in the state the user set for two minutes.
    public sealed class MakerHp : MakerLaptop
    {
        const string Cls = "hpqBIntM";
        const uint Read = 1, Write = 2, Gaming = 0x20008;
        const uint FanSpeed = 0x11, SetMode = 0x1A, FullFans = 0x27, Design = 0x28, FanLevels = 0x2D, Profile = 0x4C;
        // "SECU", the signature every call carries.
        static readonly byte[] Sign = { 0x53, 0x45, 0x43, 0x55 };

        // hp-wmi.c omen_thermal_profile_boards: version 0 or 1, told by the firmware, except for the boards forced to 0.
        static readonly string[] Omen = List("84DA 84DB 84DC 8572 8573 8574 8575 8600 8601 8602 8603 8604 8605 8606 8607 860A 8746 8747 8748 8749 874A 8786 8787 8788 878A 878B 878C 87B5 886B 886C 88C8 88CB 88D1 88F4 88F5 88F6 88F7 88FD 88FE 88FF 8900 8901 8902 8912 8917 8918 8949 894A 89EB 8A15 8A17 8A18 8A42 8A43 8BAD 8C58 8E41");
        static readonly string[] OmenVersion0 = List("8607 8746 8747 8748 8749 874A");
        // These fall back to Balanced after a while, so the mode is sent again.
        static readonly string[] Timed = List("8A15 8A17 8A42 8BAD");
        static readonly string[] Victus = List("88EE 88F8 8A25 8A26");
        // hp_wmi_feature_boards: newer boards, by the mode values they use.
        static readonly string[] VictusS = List("8B2F 8BBE 8BD4 8BD5 8C30 8C99 8C9A 8C9C 8DE1");
        static readonly string[] VictusSEc = List("8A3D");
        static readonly string[] OmenV1 = List("88D2 8902 8A44 8A4D 8BAA 8BA9 8BAB 8BB3 8BC2 8BCA 8BCD 8C76 8C77 8C78 8CC0 8D24 8D26 8D3F 8D40 8D41 8D42 8D87 8D88 8DD0 8DD6 8E35 8E41 8F06 8F1C 8F21");

        static string[] List(string s) { return s.Split(' '); }

        // Quiet, Balanced, Turbo for the gaming boards; null for a board that is not listed.
        int[] _modes;
        bool _gaming, _levels, _office;

        public MakerHp(IMakerFirmware fw, PcIds pc) : base(fw, pc) { }
        public override string Brand { get { return "HP"; } }

        public override bool Open()
        {
            if (!Fw.Has(Cls)) return false;
            string board = (Pc.Board ?? "").Trim().ToUpperInvariant();
            bool newer = VictusS.Contains(board) || VictusSEc.Contains(board) || OmenV1.Contains(board);
            bool older = !newer && (Omen.Contains(board) || Victus.Contains(board));
            _gaming = newer || older || ModelHas("OMEN", "Victus");
            // hp-wmi reads the listed newer boards by level and everything else by speed; an unlisted Omen or Victus is newer still.
            _levels = _gaming && !older;
            _modes = newer || older ? ModesOf(board, older && Omen.Contains(board) ? Version() : -1) : null;
            _office = !_gaming && ReadProfile() >= 0;
            HasModes = _modes != null || _office;
            HasFans = ReadFans().Any;
            // Newer boards need a second step to leave full speed, and on one of them it stops the fans: not offered there.
            HasFullFans = older;
            return HasModes || HasFans;
        }

        int Version()
        {
            byte[] d;
            return OmenVersion0.Contains((Pc.Board ?? "").Trim().ToUpperInvariant()) ? 0 : Send(Gaming, Design, new byte[8], 128, out d) == 0 && d.Length > 3 ? d[3] : -1;
        }

        // version: only for the boards of the Omen list. Null: do not switch.
        public static int[] ModesOf(string board, int version)
        {
            if (OmenV1.Contains(board)) return new[] { 0x30, 0x30, 0x31 };
            if (VictusS.Contains(board)) return new[] { 0, 0, 1 };
            if (VictusSEc.Contains(board) || Victus.Contains(board)) return new[] { 3, 0, 1 };
            if (!Omen.Contains(board)) return null;
            return version == 0 ? new[] { 2, 0, 1 } : version == 1 ? new[] { 0x50, 0x30, 0x31 } : null;
        }

        // Commands go in and come out through an object; the method's name says how many bytes come back.
        // The answer is HP's return code (0 = done), or -1 when the call itself failed.
        int Send(uint command, uint type, byte[] data, int size, out byte[] result)
        {
            var o = new MakerObject { Cls = "hpqBDataIn" };
            o.Values["Sign"] = Sign;
            o.Values["Command"] = command;
            o.Values["CommandType"] = type;
            o.Values["Size"] = (uint)data.Length;
            o.Values["hpqBData"] = data;
            var r = Fw.Call(Cls, "hpqBIOSInt" + size, ("InData", o));
            result = Bytes(r, "OutData", "Data") ?? new byte[0];
            object inner = null;
            if (r != null) r.TryGetValue("OutData", out inner);
            var code = Number(inner as IDictionary<string, object>, "rwReturnCode");
            return code.HasValue ? (int)code.Value : -1;
        }

        bool Send(uint command, uint type, byte[] data) { byte[] d; return Send(command, type, data, 0, out d) == 0; }

        public override MakerFans ReadFans()
        {
            var f = new MakerFans();
            byte[] d;
            if (_levels)
            {
                if (Send(Gaming, FanLevels, new byte[1], 128, out d) == 0 && d.Length > 1) { f.Cpu = Rpm(d[0] * 100L); f.Gpu = Rpm(d[1] * 100L); }
                if (f.Any) return f;
            }
            f.Cpu = Speed(0);
            f.Gpu = Speed(1);
            return f;
        }

        int Speed(byte fan)
        {
            byte[] d;
            return Send(Gaming, FanSpeed, new[] { fan }, 4, out d) == 0 && d.Length > 3 ? Rpm(d[2] << 8 | d[3]) : -1;
        }

        int ReadProfile()
        {
            byte[] d;
            return Send(Read, Profile, new byte[4], 4, out d) == 0 && d.Length > 0 && d[0] <= 3 ? d[0] : -1;
        }

        // Omen and Victus do not say which mode is on (hp-wmi reads it from the embedded controller).
        public override int ReadMode() { return _office ? ReadProfile() : -1; }

        public override int ModeFor(MakerMode m)
        {
            if (_modes != null) return _modes[(int)m];
            return !_office ? -1 : m == MakerMode.Quiet ? 3 : m == MakerMode.Turbo ? 0 : 1;
        }

        public override bool CanRestore(int mode) { return _office && mode >= 0 && mode <= 3; }

        public override bool WriteMode(int mode)
        {
            if (_modes != null) return _modes.Contains(mode) && Send(Gaming, SetMode, new byte[] { 0xFF, (byte)mode });
            if (!_office || mode < 0 || mode > 3) return false;
            return Send(Write, Profile, new byte[] { (byte)mode, 0, 0, 0 }) && ReadProfile() == mode;
        }

        public override int ModeAgainSeconds(int mode) { return _modes != null && mode == _modes[2] && Timed.Contains((Pc.Board ?? "").Trim().ToUpperInvariant()) ? 90 : 0; }

        public override bool WriteFullFans(bool on) { return HasFullFans && Send(Gaming, FullFans, new byte[] { (byte)(on ? 1 : 0), 0, 0, 0 }); }

        // The firmware ends full speed by itself after two minutes.
        public override int FullFansAgainSeconds { get { return 90; } }
    }
}
