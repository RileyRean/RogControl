using System;
using System.Collections.Generic;
using RogControl.Models;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // A mode the laptop does not take back at once stays owed: it is tried again, not forgotten.
    public class MakerUndoTests
    {
        sealed class Legion : IMakerFirmware
        {
            public int Mode = 2, Writes;
            public bool Refuse;

            public bool Has(string cls) { return cls == "LENOVO_GAMEZONE_DATA"; }

            public IDictionary<string, object> Call(string cls, string method, params (string Name, object Value)[] args)
            {
                switch (method)
                {
                    case "IsSupportSmartFan": return new Dictionary<string, object> { { "Data", 1u } };
                    case "GetSmartFanMode": return new Dictionary<string, object> { { "Data", (uint)Mode } };
                    case "SetSmartFanMode":
                        Writes++;
                        if (!Refuse) Mode = Convert.ToInt32(args[0].Value);
                        return new Dictionary<string, object>();
                    default: return null;
                }
            }

            public IDictionary<string, object> Find(string cls, string key, uint value) { return null; }
            public string Failed { get { return ""; } }
            public uint? Energy(uint value) { return null; }
            public void Wait(int ms) { }
        }

        [Fact]
        public void ARefusedUndoIsTriedAgainAfterAWhileAndAtExit()
        {
            var now = new DateTime(2026, 12, 24, 12, 0, 0);
            var fw = new Legion();
            var c = new MakerControl(() => now);
            c.Open(new PcIds { Maker = "LENOVO", Model = "82JU", Bios = "GKCN65WW" }, fw);
            var s = new AppSettings { MakerControl = true, MakerModeFollow = true };
            c.Tick(MakerMode.Quiet, true, true, s, false);
            Assert.Equal(1, fw.Mode);

            fw.Refuse = true;
            s.MakerModeFollow = false;
            fw.Writes = 0;
            for (int i = 0; i < 5; i++) c.Tick(MakerMode.Quiet, true, true, s, false);
            Assert.Equal(1, fw.Writes);      // not every few seconds
            Assert.NotEqual("", c.ModeStatus);
            Assert.False(c.Undo());          // at exit without waiting

            fw.Refuse = false;
            now = now.AddMinutes(6);
            c.Tick(MakerMode.Quiet, true, true, s, true);   // also in dry run
            Assert.Equal(2, fw.Mode);
            Assert.Equal("", c.ModeStatus);
            int writes = fw.Writes;
            Assert.True(c.Undo());
            Assert.Equal(writes, fw.Writes); // nothing left to put back
        }
    }
}
