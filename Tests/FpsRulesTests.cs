using System;
using System.Collections.Generic;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // The FPS counter's arithmetic (Services/FpsRules.cs).
    public class FpsRulesTests
    {
        static byte[] Present(ulong chain, uint flags)
        {
            var d = new byte[16];
            BitConverter.GetBytes(chain).CopyTo(d, 0);
            BitConverter.GetBytes(flags).CopyTo(d, 8);
            return d;
        }

        [Fact]
        public void SteadyFrames_GiveTheirRate()
        {
            var f = new FrameTimes();
            for (int i = 0; i <= 400; i++) f.Add(i * 10, 1, true);
            var r = f.Read(4000);
            Assert.True(r.Ok);
            Assert.Equal(100, r.Fps, 3);
            Assert.Equal(10, r.FrameMs, 3);
            Assert.Equal(100, r.Low1, 3);
        }

        [Fact]
        public void LowOnePercent_IsTheAverageOfTheSlowestFrames()
        {
            var f = new FrameTimes();
            double t = 0;
            f.Add(t, 1, true);
            // 200 frames: 198 of 10 ms, one of 40 and one of 60 ms. The slowest 1% are those two: 50 ms, 20 FPS.
            for (int i = 0; i < 200; i++) f.Add(t += i == 20 ? 40 : i == 40 ? 60 : 10, 1, true);
            var r = f.Read(t);
            Assert.Equal(20, r.Low1, 3);
            Assert.Equal(100, r.Fps, 3);
        }

        [Fact]
        public void KernelEvents_AreNotCountedOnTopOfDxgi()
        {
            var f = new FrameTimes();
            for (int i = 0; i <= 200; i++)
            {
                f.Add(i * 10, 7, true);
                f.Add(i * 10 + 1, 0, false);
            }
            Assert.Equal(100, f.Read(2000).Fps, 3);
        }

        [Fact]
        public void KernelEvents_CountForGamesWithoutDxgi()
        {
            var f = new FrameTimes();
            for (int i = 0; i <= 100; i++) f.Add(i * 20, 0, false);
            Assert.Equal(50, f.Read(2000).Fps, 3);
        }

        [Fact]
        public void TheBusiestSwapChain_IsTheGame()
        {
            var f = new FrameTimes();
            for (int i = 0; i <= 200; i++)
            {
                f.Add(i * 10, 1, true);
                if (i % 3 == 0) f.Add(i * 10 + 2, 2, true);
            }
            Assert.Equal(100, f.Read(2001).Fps, 3);
        }

        [Fact]
        public void NoFramesOrAPause_GivesNoReading()
        {
            var f = new FrameTimes();
            Assert.False(f.Read(100).Ok);
            for (int i = 0; i <= 100; i++) f.Add(i * 10, 1, true);
            Assert.True(f.Read(1500).Ok);
            Assert.False(f.Read(5000).Ok);
        }

        [Fact]
        public void ALoadingScreen_IsNotAFrame()
        {
            var f = new FrameTimes();
            for (int i = 0; i <= 100; i++) f.Add(i * 10, 1, true);
            for (int i = 0; i <= 200; i++) f.Add(9000 + i * 10, 1, true);
            Assert.Equal(100, f.Read(11000).Low1, 3);
        }

        [Fact]
        public void MoreFramesThanTheBufferHolds_StillCount()
        {
            var f = new FrameTimes();
            for (int i = 0; i <= 80000; i++) f.Add(i * 0.5, 1, true);
            Assert.Equal(2000, f.Read(40000).Fps, 2);
        }

        [Fact]
        public void DxgiPayload_GivesTheSwapChainAndSkipsTestPresents()
        {
            ulong chain;
            Assert.True(FpsRules.DxgiFrame(Present(0x1234567890, 0), 8, out chain));
            Assert.Equal(0x1234567890UL, chain);
            Assert.False(FpsRules.DxgiFrame(Present(1, 1), 8, out chain));
            var small = new byte[8];
            BitConverter.GetBytes(0xABCDu).CopyTo(small, 0);
            Assert.True(FpsRules.DxgiFrame(small, 4, out chain));
            Assert.Equal(0xABCDUL, chain);
            Assert.False(FpsRules.DxgiFrame(small, 8, out chain));
            Assert.False(FpsRules.DxgiFrame(null, 8, out chain));
            Assert.False(FpsRules.DxgiFrame(small, 0, out chain));
        }

        [Fact]
        public void Target_PrefersTheGameInFront()
        {
            var games = new List<int> { 10, 20, 30 };
            Assert.Equal(20, FpsRules.Target(games, 20, 30));
            Assert.Equal(30, FpsRules.Target(games, 99, 30));
            Assert.Equal(10, FpsRules.Target(games, 99, 0));
            Assert.Equal(0, FpsRules.Target(new List<int>(), 99, 30));
            Assert.Equal(0, FpsRules.Target(null, 99, 30));
        }
    }

    // Limits of the power plan per power mode and games on one CCD (Services/ExtraRules.cs).
    public class PlanLimitAndCcdTests
    {
        [Theory]
        [InlineData(-5, 0)]
        [InlineData(0, 0)]
        [InlineData(1, 1000)]
        [InlineData(4200, 4200)]
        [InlineData(9999, 6000)]
        public void Clock_StaysInRangeAndZeroMeansUnchanged(int asked, int expected) { Assert.Equal(expected, PlanLimitRules.Mhz(asked)); }

        [Theory]
        [InlineData(-1, 0)]
        [InlineData(0, 0)]
        [InlineData(1, 25)]
        [InlineData(37, 25)]
        [InlineData(38, 50)]
        [InlineData(50, 50)]
        [InlineData(75, 75)]
        [InlineData(500, 100)]
        public void Cores_AreNeverFewerThanAQuarter(int asked, int expected) { Assert.Equal(expected, PlanLimitRules.Cores(asked)); }

        [Fact]
        public void AtLeast_NeverAsksForMoreThanAtMost()
        {
            Assert.Equal(50, PlanLimitRules.AtLeast(100, 50));
            Assert.Equal(25, PlanLimitRules.AtLeast(25, 50));
            Assert.Equal(100, PlanLimitRules.AtLeast(100, 0));
            Assert.Equal(0, PlanLimitRules.AtLeast(0, 50));
        }

        [Fact]
        public void NewSettings_AreOffByDefault()
        {
            var s = new Models.AppSettings();
            s.Normalize();
            Assert.Equal(0, s.SaverMaxMhz + s.BalancedMaxMhz + s.PerformanceMaxMhz + s.SaverMinCores + s.BalancedMinCores + s.PerformanceMinCores
                + s.SaverMaxCores + s.BalancedMaxCores + s.PerformanceMaxCores + s.GameCcd);
            Assert.False(s.FpsCounter || s.FpsOverlay);
        }

        [Fact]
        public void Ccd_IsOfferedOnlyWithSeveral()
        {
            Assert.True(CcdRules.Valid(2, 2));
            Assert.False(CcdRules.Valid(3, 2));
            Assert.False(CcdRules.Valid(1, 1));
            Assert.False(CcdRules.Valid(-1, 2));
        }

        [Fact]
        public void PreferredCcd_IsTheOneWithTheHigherRanks()
        {
            Assert.Equal(1, CcdRules.Preferred(new List<List<int>> { new List<int> { 1, 2 }, new List<int> { 3, 4 } }));
            Assert.Equal(-1, CcdRules.Preferred(new List<List<int>> { new List<int> { 1, 2 }, new List<int> { 2, 1 } }));
            Assert.Equal(-1, CcdRules.Preferred(new List<List<int>> { new List<int> { 1 }, new List<int>() }));
            Assert.Equal(-1, CcdRules.Preferred(null));
        }
    }
}
