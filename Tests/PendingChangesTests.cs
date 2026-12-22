using System.Collections.Generic;
using System.Linq;
using RogControl.Models;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    public class PendingChangesTests
    {
        static AppSettings With(System.Action<AppSettings> change)
        {
            var s = new AppSettings();
            change(s);
            return s;
        }

        [Fact]
        public void EveryListedPropertyExistsAndIsNamedOnce()
        {
            var real = new HashSet<string>(typeof(AppSettings).GetProperties().Select(p => p.Name));
            var known = PendingChanges.KnownProperties.ToList();
            Assert.All(known, k => Assert.Contains(k, real));
            Assert.Equal(known.Count, known.Distinct().Count());
        }

        [Fact]
        public void NothingChangedGivesNoChange()
        {
            Assert.Empty(PendingChanges.Diff(new AppSettings(), new AppSettings(), new AppSettings()));
        }

        [Fact]
        public void AChangeShowsTheOldAndTheNewValue()
        {
            var live = With(s => s.FanSafetyTemp = 88);
            var c = Assert.Single(PendingChanges.Diff(live, With(s => s.FanSafetyTemp = 88), With(s => s.FanSafetyTemp = 80)));
            Assert.Equal("88 °C", c.Old);
            Assert.Equal("80 °C", c.New);
        }

        // The control showed 60 because it cannot show the live 61: the user changed nothing.
        [Fact]
        public void AValueTheControlCannotShowIsNotAChange()
        {
            Assert.Empty(PendingChanges.Diff(With(s => s.FanSafetyTemp = 61), With(s => s.FanSafetyTemp = 60), With(s => s.FanSafetyTemp = 60)));
        }

        // A safety switch-off changed the live value after the window loaded: the old value in the window must not come back.
        [Fact]
        public void ASafetySwitchOffIsNeverWrittenBack()
        {
            var live = With(s => { s.FanWritesEnabled = false; s.FanSafetyTemp = 88; });
            var clean = With(s => { s.FanWritesEnabled = true; s.FanSafetyTemp = 88; });
            var now = With(s => { s.FanWritesEnabled = true; s.FanSafetyTemp = 80; });
            var changes = PendingChanges.Diff(live, clean, now);
            PendingChanges.Write(changes, now, live);
            Assert.False(live.FanWritesEnabled);
            Assert.Equal(80, live.FanSafetyTemp);
        }

        [Fact]
        public void ListsAreComparedByTheirContents()
        {
            var live = With(s => s.ManualProcesses = new List<string> { "a" });
            Assert.Empty(PendingChanges.Diff(live, new AppSettings { ManualProcesses = new List<string> { "a" } }, new AppSettings { ManualProcesses = new List<string> { "a" } }));
            Assert.Single(PendingChanges.Diff(live, new AppSettings { ManualProcesses = new List<string> { "a" } }, new AppSettings { ManualProcesses = new List<string> { "a", "b" } }));
        }

        [Fact]
        public void ACopyHasTheSameValues()
        {
            var a = With(s => { s.FanSafetyTemp = 77; s.UvOffset = -15; });
            Assert.Empty(PendingChanges.Diff(a, new AppSettings(), PendingChanges.Copy(a)));
        }
    }
}
