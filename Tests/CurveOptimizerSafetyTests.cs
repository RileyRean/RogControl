using RogControl.Models;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // The owner's hard rule: no positive Curve Optimizer (voltage) value is ever sent, and nothing below -100
    // (AppSettings.UvHardFloor). CurveCodec is the arithmetic RyzenSmu.SetCurveAll/SetCurveCore check before the hardware.
    public class CurveOptimizerSafetyTests
    {
        const int SweepMin = -200, SweepMax = 200;

        [Fact]
        public void Constants_AreTheOwnersRule()
        {
            Assert.Equal(0, CurveCodec.Max);
            Assert.Equal(-100, AppSettings.UvHardFloor);
        }

        [Fact]
        public void Allowed_AcceptsExactlyZeroToMinus100()
        {
            for (int c = SweepMin; c <= SweepMax; c++)
            {
                bool expected = c <= 0 && c >= -100;
                Assert.True(expected == CurveCodec.Allowed(c), "Allowed(" + c + ") should be " + expected);
            }
        }

        [Theory]
        [InlineData(1)]
        [InlineData(5)]
        [InlineData(50)]
        [InlineData(int.MaxValue)]
        [InlineData(-101)]
        [InlineData(-0x80000)]
        [InlineData(-0x100000)]
        [InlineData(int.MinValue)]
        public void Allowed_RefusesPositiveAndBelowFloor(int counts)
        {
            Assert.False(CurveCodec.Allowed(counts));
        }

        // What SetCurveAll sends: only when Allowed and the encoded value passes FieldSafe.
        static bool AllCoreWouldSend(int c, out uint v)
        {
            v = 0;
            if (!CurveCodec.Allowed(c)) return false;
            v = CurveCodec.EncodeAll(c);
            return CurveCodec.FieldSafe(v);
        }

        // What SetCurveCore sends in its value bits.
        static bool CoreWouldSend(int c, out uint field)
        {
            field = 0;
            if (!CurveCodec.Allowed(c)) return false;
            field = CurveCodec.EncodeCoreField(c);
            return CurveCodec.FieldSafe(field);
        }

        [Fact]
        public void AllCore_SendsOnlyZeroOrNegative_AndNegativesHaveBit19()
        {
            for (int c = SweepMin; c <= SweepMax; c++)
            {
                uint v;
                bool send = AllCoreWouldSend(c, out v);
                Assert.True(send == (c <= 0 && c >= -100), "all-core " + c);
                if (!send) continue;
                if (c == 0) Assert.Equal(0u, v);
                else
                {
                    Assert.True((v & CurveCodec.SignBit) != 0, "bit 19 must be set for " + c);
                    Assert.True(v <= CurveCodec.FieldMask, "20 bits only for " + c);
                    Assert.Equal((uint)(0x100000 + c), v);
                }
            }
        }

        [Fact]
        public void PerCore_SendsOnlyZeroOrNegative_AndNegativesHaveBit19()
        {
            for (int c = SweepMin; c <= SweepMax; c++)
            {
                uint f;
                bool send = CoreWouldSend(c, out f);
                Assert.True(send == (c <= 0 && c >= -100), "per-core " + c);
                if (!send) continue;
                Assert.True(f <= CurveCodec.FieldMask);
                if (c == 0) Assert.Equal(0u, f);
                else Assert.True((f & CurveCodec.SignBit) != 0, "bit 19 must be set for " + c);
            }
        }

        [Fact]
        public void Encodings_AgreeForEveryAllowedValue()
        {
            // RyzenAdj's 'all cores' form and the 20-bit per-core field are the same number for 0..-100.
            for (int c = 0; c >= -100; c--)
                Assert.Equal(CurveCodec.EncodeAll(c), CurveCodec.EncodeCoreField(c));
        }

        [Fact]
        public void FieldSafe_RefusesEveryPositive20BitValue()
        {
            // Every 20-bit field without the sign bit is a positive offset: refused (except 0).
            for (uint f = 1; f < CurveCodec.SignBit; f++)
                if (CurveCodec.FieldSafe(f)) Assert.Fail("FieldSafe accepted positive field 0x" + f.ToString("X"));
            Assert.True(CurveCodec.FieldSafe(0));
            Assert.True(CurveCodec.FieldSafe(CurveCodec.SignBit));
            Assert.True(CurveCodec.FieldSafe(CurveCodec.FieldMask));
            Assert.False(CurveCodec.FieldSafe(CurveCodec.FieldMask + 1));
            Assert.False(CurveCodec.FieldSafe(uint.MaxValue));
        }

        [Fact]
        public void PositiveValues_WouldBeRefusedEvenIfTheRangeCheckWereSkipped()
        {
            // Second line of defence: the encoded form of any positive value fails FieldSafe on its own.
            for (int c = 1; c <= 0x7FFFF; c++)
            {
                if (CurveCodec.FieldSafe(CurveCodec.EncodeCoreField(c))) Assert.Fail("per-core field of +" + c + " passed");
                if (CurveCodec.FieldSafe(CurveCodec.EncodeAll(c))) Assert.Fail("all-core value of +" + c + " passed");
            }
        }

        [Fact]
        public void Decode_RoundTripsEveryAllowedValue()
        {
            for (int c = 0; c >= -100; c--)
            {
                Assert.Equal(c, CurveCodec.Decode(CurveCodec.EncodeCoreField(c)));
                Assert.Equal(c, CurveCodec.Decode(CurveCodec.EncodeAll(c)));
                Assert.Equal(c, CurveCodec.Decode((uint)(ushort)(short)c)); // G-Helper's 16-bit form
            }
        }

        [Fact]
        public void CoreMask_NeverOverlapsTheValueBits_Raphael()
        {
            // Raphael layout (Dragon Range, Fire Range): up to 16 CCDs addressable, at most 8 cores per CCD (RyzenSmu.LayoutProblem).
            for (int ccd = 0; ccd <= 15; ccd++)
                for (int core = 0; core <= 7; core++)
                {
                    uint mask = CurveCodec.CoreMask(true, ccd, core);
                    Assert.Equal(0u, mask & CurveCodec.FieldMask);
                    Assert.Equal((uint)ccd, mask >> 28);
                    Assert.Equal((uint)core, (mask >> 20) & 0xF);
                    for (int c = 0; c >= -100; c--)
                    {
                        uint v = mask | CurveCodec.EncodeCoreField(c);
                        Assert.Equal(c, CurveCodec.Decode(v & CurveCodec.FieldMask));
                        Assert.Equal(mask, v & ~CurveCodec.FieldMask);
                    }
                }
        }

        [Fact]
        public void CoreMask_NeverOverlapsTheValueBits_OtherFamilies()
        {
            // Other families: CCD 0 only, core 0..255 (RyzenSmu.LayoutProblem).
            for (int core = 0; core <= 0xFF; core++)
            {
                uint mask = CurveCodec.CoreMask(false, 0, core);
                Assert.Equal(0u, mask & CurveCodec.FieldMask);
                Assert.Equal((uint)core, mask >> 20);
            }
        }

        [Fact]
        public void CoreMask_DistinctCoresGetDistinctMasks()
        {
            var seen = new System.Collections.Generic.HashSet<uint>();
            for (int ccd = 0; ccd <= 1; ccd++)
                for (int core = 0; core <= 7; core++)
                    Assert.True(seen.Add(CurveCodec.CoreMask(true, ccd, core)), "duplicate mask for CCD " + ccd + " core " + core);
        }
    }
}
