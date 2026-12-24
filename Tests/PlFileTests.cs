using System.Text.Json;
using Xunit;

namespace RogControl.Tests
{
    // The two switches of the power limits, and files from before there were two.
    public class PlFileTests
    {
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void An_older_file_gives_both_sides_its_one_switch(bool on)
        {
            var f = JsonSerializer.Deserialize<PlFile>("{\"Enabled\":" + (on ? "true" : "false") + ",\"Entries\":{\"A3\":{\"Use\":true,\"Value\":80}}}");
            Assert.Equal(on, f.On(false));
            Assert.Equal(on, f.On(true));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Switching_one_side_leaves_the_other_alone(bool gpu)
        {
            var f = new PlFile { Enabled = true };
            f.Switch(gpu, false);
            Assert.False(f.On(gpu));
            Assert.True(f.On(!gpu));
            var again = JsonSerializer.Deserialize<PlFile>(JsonSerializer.Serialize(f));
            Assert.False(again.On(gpu));
            Assert.True(again.On(!gpu));
        }

        [Fact]
        public void Switching_off_covers_both_sides()
        {
            var f = new PlFile { Enabled = true, GpuEnabled = true };
            f.SwitchOff();
            Assert.False(f.AnyOn);
        }

        [Fact]
        public void Copying_an_older_file_over_a_new_one_takes_its_switch_for_both()
        {
            var old = new PlFile { Enabled = false };
            old.Entries["NV_Core"] = new PlEntry { Use = true, Value = 100 };
            var cur = new PlFile { Enabled = true, GpuEnabled = true };
            var row = cur.Entries["NV_Core"] = new PlEntry();
            cur.Entries["A3"] = new PlEntry { Use = true, Value = 90 };
            old.CopyTo(cur);
            Assert.False(cur.AnyOn);
            Assert.False(cur.Entries["A3"].Use);
            Assert.Same(row, cur.Entries["NV_Core"]);
            Assert.Equal(100, row.Value);
        }

        [Theory]
        [InlineData("98", true)]
        [InlineData("C0", true)]
        [InlineData("C2", true)]
        [InlineData("NV_Mem", true)]
        [InlineData("A3", false)]
        [InlineData("9C", false)]
        [InlineData("9F", false)]
        [InlineData("SMU_Tctl", false)]
        public void Every_row_belongs_to_one_side(string key, bool gpu) { Assert.Equal(gpu, PlFile.IsGpu(key)); }

        [Fact]
        public void Sending_one_side_keeps_the_other_in_the_crash_text()
        {
            const string both = "CPU slow boost (sPPT / PL2) 80 W, NVIDIA core clock offset 100 MHz";
            Assert.Equal("CPU slow boost (sPPT / PL2) 80 W, NVIDIA core clock offset 50 MHz", PlFile.Merge(both, "NVIDIA core clock offset 50 MHz", false, true));
            Assert.Equal("NVIDIA core clock offset 100 MHz, CPU slow boost (sPPT / PL2) 70 W", PlFile.Merge(both, "CPU slow boost (sPPT / PL2) 70 W", true, false));
            Assert.Equal("X 1 W", PlFile.Merge(both, "X 1 W", true, true));
        }
    }
}
