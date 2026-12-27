using System;
using System.Collections.Generic;
using RogControl.Models;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // Intel tuning against a simulated processor: no positive voltage, no unknown model, nothing left half written unnoticed.
    public class IntelRulesTests
    {
        sealed class FakeCpu
        {
            public ulong Power = 0x00428168_00DC8168UL, Units = 0xA0E03;    // 45 W and 45 W, 1/8 W
            public readonly Dictionary<int, uint> Planes = new Dictionary<int, uint> { { 0, 0x2A }, { 1, 0 }, { 2, 0x28 }, { 4, 0 } };
            public readonly List<string> Writes = new List<string>();
            public bool Locked, Ignores, Dead;
            ulong _answer;

            public ulong Read(uint msr)
            {
                if (msr == IntelRegisters.Mailbox) return Dead ? 1UL << 63 : _answer;
                if (msr == IntelRegisters.PowerLimit) return Power;
                if (msr == IntelRegisters.PowerUnit) return Units;
                throw new IntelException("unexpected read " + msr);
            }

            public void Write(uint msr, ulong v)
            {
                if (msr == IntelRegisters.PowerLimit) { Writes.Add("power"); if (!Ignores) Power = v; return; }
                if (msr != IntelRegisters.Mailbox) throw new IntelException("unexpected write " + msr);
                Assert.True((v >> 63) == 1);
                int plane = (int)(v >> 40 & 0xFF);
                if ((v >> 32 & 0xFF) == 0x10) { _answer = Planes[plane]; return; }
                Assert.Equal(0x11UL, v >> 32 & 0xFF);
                Writes.Add("plane " + plane);
                if (Locked) { _answer = 6UL << 32; return; }
                if (!Ignores) Planes[plane] = (uint)v;
                _answer = (uint)v;
            }

            public IntelRegisters Registers { get { return new IntelRegisters(Read, Write); } }
        }

        static readonly IntelLimits Most = new IntelLimits(55, 157);

        [Theory]
        [InlineData(0xB06A2u, 6, 0xBA)]     // i7-13700H
        [InlineData(0x906EAu, 6, 0x9E)]     // i7-8750H
        [InlineData(0xA60F12u, 0x19, 0x61)] // the 8940HX: no Intel family
        public void Identify_ReadsTheExtendedParts(uint eax, int family, int model)
        {
            int f, m;
            IntelRules.Identify(eax, out f, out m);
            Assert.Equal(new[] { family, model }, new[] { f, m });
        }

        [Fact]
        public void UnknownProcessorsGetNoTuning()
        {
            // Older than Haswell, newer than Arrow Lake, Atom, server, another family.
            foreach (int model in new[] { 0x2A, 0x3A, 0x9C, 0xBE, 0xBD, 0xCC, 0x55, 0x6A, 0x8F, 0xCF, 0x00, 0xFF })
            {
                Assert.False(IntelRules.CanLimits(6, model));
                Assert.False(IntelRules.CanUndervolt(6, model));
            }
            foreach (int family in new[] { 5, 15, 18, 19, 0x19, 0x1A })
                for (int model = 0; model < 256; model++) Assert.False(IntelRules.CanLimits(family, model) || IntelRules.CanUndervolt(family, model));
            // Never an undervolt without power limits.
            for (int model = 0; model < 256; model++) Assert.True(!IntelRules.CanUndervolt(6, model) || IntelRules.CanLimits(6, model));
            Assert.True(IntelRules.CanLimits(6, 0xC6));
            Assert.False(IntelRules.CanUndervolt(6, 0xC6));
        }

        [Fact]
        public void VoltageIsNeverPositive()
        {
            for (int mv = -3000; mv <= 3000; mv++)
            {
                bool ok = mv <= 0 && mv >= -150;
                Assert.Equal(ok, IntelRules.MvAllowed(mv));
                var cpu = new FakeCpu();
                if (!ok)
                {
                    Assert.Throws<ArgumentOutOfRangeException>(() => IntelRules.EncodeMv(mv));
                    Assert.Throws<IntelException>(() => cpu.Registers.WriteMv(IntelRegisters.Core, mv));
                    Assert.Empty(cpu.Writes);
                    continue;
                }
                uint f = IntelRules.EncodeMv(mv);
                Assert.True(IntelRules.OffsetSafe(f));
                Assert.Equal(mv != 0, (f & 0x80000000) != 0);
                Assert.Equal(mv, IntelRules.DecodeMv(f));
                cpu.Registers.WriteMv(IntelRegisters.Core, mv);
                Assert.Equal(mv, cpu.Registers.ReadMv(IntelRegisters.Core));
                Assert.Equal(0x2Au, cpu.Planes[0] & 0x1FFFFF); // the rest of the register stays
            }
            Assert.False(IntelRules.OffsetSafe(0x00200000));
            Assert.False(IntelRules.OffsetSafe(0x7FE00000));
            Assert.False(IntelRules.OffsetSafe(0x80000000)); // -1000 mV
        }

        // The register values of intel-undervolt and ThrottleStop for the same offsets.
        [Theory]
        [InlineData(-50, 0xF9A00000u)]
        [InlineData(-100, 0xF3400000u)]
        [InlineData(-125, 0xF0000000u)]
        public void Offsets_AreEncodedAsUsual(int mv, uint field) { Assert.Equal(field, IntelRules.EncodeMv(mv)); }

        [Fact]
        public void OnlyCoreAndCacheAreWritten()
        {
            var cpu = new FakeCpu();
            foreach (byte plane in new byte[] { 1, 3, 4, 5 }) Assert.Throws<IntelException>(() => cpu.Registers.WriteMv(plane, -50));
            Assert.Empty(cpu.Writes);
            cpu.Registers.WriteMv(IntelRegisters.Cache, -50);
            Assert.Equal(new[] { "plane 2" }, cpu.Writes);
        }

        [Fact]
        public void LockedUndervoltIsReported()
        {
            Assert.Contains("lock", Assert.Throws<IntelException>(() => new FakeCpu { Locked = true }.Registers.WriteMv(0, -50)).Message);
            var silent = Assert.Throws<IntelException>(() => new FakeCpu { Ignores = true }.Registers.WriteMv(0, -50));
            Assert.Contains("not kept", silent.Message);
            Assert.True(silent.MaybeChanged);
            var dead = Assert.Throws<IntelException>(() => new FakeCpu { Dead = true }.Registers.WriteMv(0, -50));
            Assert.False(dead.MaybeChanged);
        }

        [Fact]
        public void PowerLimits_KeepTheRestOfTheRegister()
        {
            var cpu = new FakeCpu();
            ulong before = cpu.Power;
            Assert.Equal(45, cpu.Registers.ReadLimits().Pl1);
            cpu.Registers.WriteLimits(40, 100, Most);
            Assert.Equal(new[] { 40, 100 }, new[] { cpu.Registers.ReadLimits().Pl1, cpu.Registers.ReadLimits().Pl2 });
            Assert.Equal(before & 0xFFFF0000FFFF0000, cpu.Power & 0xFFFF0000FFFF0000);
            Assert.Equal(0x0000800000008000UL, cpu.Power & 0x0000800000008000);
        }

        [Theory]
        [InlineData(56, 100)]    // above the range
        [InlineData(40, 158)]
        [InlineData(4, 100)]     // below it
        [InlineData(-1, null)]
        [InlineData(50, 45)]     // boost below sustained
        [InlineData(50, null)]   // ... with the PL2 of 45 W that is there
        [InlineData(null, 40)]
        public void PowerLimits_OutsideTheRulesWriteNothing(int? pl1, int? pl2)
        {
            var cpu = new FakeCpu();
            Assert.False(Assert.Throws<IntelException>(() => cpu.Registers.WriteLimits(pl1, pl2, Most)).MaybeChanged);
            Assert.Empty(cpu.Writes);
        }

        [Fact]
        public void PowerLimits_LockedOrIgnored()
        {
            var locked = new FakeCpu();
            locked.Power |= 1UL << 63;
            Assert.Throws<IntelException>(() => locked.Registers.WriteLimits(40, 100, Most));
            Assert.Empty(locked.Writes);
            Assert.True(Assert.Throws<IntelException>(() => new FakeCpu { Ignores = true }.Registers.WriteLimits(40, 100, Most)).MaybeChanged);
        }

        [Theory]
        [InlineData("13th Gen Intel(R) Core(TM) i7-13700H", 45, 115)]
        [InlineData("Intel(R) Core(TM) i7-8750H CPU @ 2.20GHz", 45, 90)]
        [InlineData("Intel(R) Core(TM) i9-14900HX", 55, 157)]
        [InlineData("Intel(R) Core(TM) i9-14900K", 125, 241)]
        [InlineData("12th Gen Intel(R) Core(TM) i5-1235U", 15, 55)]
        [InlineData("Intel(R) Core(TM) i5-9400F CPU @ 2.90GHz", 65, 95)]
        [InlineData("Intel(R) Core(TM) Ultra 7 155H", 28, 115)]
        [InlineData("Intel(R) Core(TM) Ultra 9 275HX", 55, 157)]
        [InlineData("Intel(R) Core(TM) Ultra 9 285K", 125, 241)]
        [InlineData("Intel(R) Core(TM) 5 210H", 45, 115)]
        [InlineData("Intel(R) Core(TM) 7 240H", 45, 115)]
        [InlineData("Intel(R) Core(TM) 7 150U", 15, 55)]
        [InlineData("Intel(R) Core(TM) 9 273PE", 15, 25)]
        [InlineData("Intel(R) Core(TM) 3 N355", 15, 25)]
        [InlineData("Intel(R) Something New", 15, 25)]
        [InlineData(null, 15, 25)]
        public void Presets(string name, int pl1, int pl2)
        {
            var p = IntelRules.Preset(name);
            Assert.Equal(new[] { pl1, pl2 }, new[] { p.Pl1, p.Pl2 });
        }

        [Fact]
        public void TjMax_IsReadFromBits16To23() { Assert.Equal(100, new IntelRegisters(m => m == 0x1A2 ? 0x05641400UL : 0, (m, v) => throw new IntelException("write")).ReadTjMax()); }

        [Fact]
        public void WhatTheMakerSetIsAllowedToo()
        {
            const string h = "Intel(R) Core(TM) i7-13700H";
            Func<int, int, string> most = (a, b) => { var m = IntelRules.Highest(h, new IntelLimits(a, b)); return m.Pl1 + "/" + m.Pl2; };
            Assert.Equal("100/135", most(100, 135));
            Assert.Equal("45/115", most(30, 60));
            Assert.Equal("45/115", most(4095, 4095)); // a board without limits
            Assert.Equal("150/150", most(150, 100));
            Assert.Equal(45, IntelRules.Highest(h, null).Pl1);
        }

        [Fact]
        public void SettingsNeverHoldAPositiveOffset()
        {
            var s = new AppSettings { UvIntelCoreMv = 80, UvIntelCacheMv = -900 };
            Assert.Equal(0, s.UvIntelCoreMv);
            Assert.Equal(IntelRules.MinMv, s.UvIntelCacheMv);
        }
    }
}
