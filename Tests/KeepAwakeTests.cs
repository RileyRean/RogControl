using System;
using System.Collections.Generic;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    public class KeepAwakeTests : IDisposable
    {
        readonly List<string> _asked = new List<string>();
        readonly Func<int, bool, bool> _before = KeepAwake.Ask;
        int _refuse = -1;

        public KeepAwakeTests()
        {
            KeepAwake.Ask = (type, on) =>
            {
                _asked.Add((on ? "+" : "-") + (type == KeepAwake.System ? "system" : "screen"));
                return !on || type != _refuse;
            };
        }

        public void Dispose()
        {
            KeepAwake.Shutdown();
            KeepAwake.Tick(true);
            KeepAwake.Ask = _before;
        }

        string Asked() { var s = string.Join(" ", _asked); _asked.Clear(); return s; }

        // The real call, on the Windows build machine.
        [Fact]
        public void Windows_TakesTheRequest()
        {
            if (!OperatingSystem.IsWindows()) return;
            foreach (int type in new[] { KeepAwake.System, KeepAwake.Display })
            {
                Assert.True(_before(type, true), "set " + type);
                Assert.True(_before(type, false), "clear " + type);
            }
        }

        [Fact]
        public void On_LetsTheScreenSwitchOff()
        {
            Assert.True(KeepAwake.Set(true, false));
            Assert.Equal("+system", Asked());
            KeepAwake.Set(true, false);
            Assert.Equal("", Asked());
            KeepAwake.Set(false, false);
            Assert.Equal("-system", Asked());
        }

        [Fact]
        public void TheScreen_IsKeptOnOnlyWhileOn()
        {
            KeepAwake.Set(true, true);
            Assert.Equal("+system +screen", Asked());
            KeepAwake.Set(true, false);
            Assert.Equal("-screen", Asked());
            KeepAwake.Set(true, true);
            Asked();
            KeepAwake.Set(false, true);
            Assert.Equal("-screen -system", Asked());
            KeepAwake.Set(true, true);
            Assert.Equal("+system +screen", Asked());
        }

        [Fact]
        public void WhenWindowsRefuses_ItShowsOff()
        {
            _refuse = KeepAwake.System;
            Assert.False(KeepAwake.Set(true, false));
            Assert.False(KeepAwake.On);
            Asked();
            _refuse = KeepAwake.Display;
            Assert.False(KeepAwake.Set(true, true));
            Assert.True(KeepAwake.On);
            Assert.False(KeepAwake.Screen);
        }

        [Fact]
        public void AfterAWakeOrWithTheChargerBack_ItIsAskedForAgain()
        {
            KeepAwake.Renew();
            Assert.Equal("", Asked());
            KeepAwake.Set(true, true);
            Asked();
            KeepAwake.Renew();
            Assert.Equal("-system +system -screen +screen", Asked());
            // Not while on battery: Windows' own limit stays.
            KeepAwake.Tick(false);
            KeepAwake.Tick(false);
            Assert.Equal("", Asked());
            KeepAwake.Tick(true);
            Assert.Equal("-system +system -screen +screen", Asked());
            KeepAwake.Tick(true);
            Assert.Equal("", Asked());
        }
    }
}
