using Scarlett.Services;
using System;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class ProcessFamilyTests
    {
        private static readonly DateTime Launch = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

        private static ProcessEntry P(uint pid, uint parent, string name, double secondsAfterLaunch) =>
            new(pid, parent, name, Launch.AddSeconds(secondsAfterLaunch));

        private static bool Any(ProcessEntry _) => true;

        [Fact]
        public void GameStartedByALauncherThatExitsIsFollowed()
        {
            var family = new ProcessFamily();
            family.Add(100, null); // what Scarlett started; its start time isn't known

            // The launcher starts the game...
            Assert.True(family.Grow(new[] { P(100, 1, "Launcher", 0), P(200, 100, "thing", 3) }, Launch, Any));
            Assert.True(family.Contains(200));
            // ...and exits. The game stays, and so does what the game starts later.
            Assert.True(family.Grow(new[] { P(200, 100, "thing", 3), P(300, 200, "thing-render", 9) }, Launch, Any));
            Assert.True(family.Contains(300));
        }

        [Fact]
        public void GrandchildrenAreFoundInOnePassWhateverTheOrder()
        {
            var family = new ProcessFamily();
            family.Add(100, Launch);
            family.Grow(new[] { P(300, 200, "thing", 4), P(200, 100, "cmd", 2), P(100, 1, "start", 0) }, Launch, Any);
            Assert.True(family.Contains(200));
            Assert.True(family.Contains(300));
        }

        [Fact]
        public void UnrelatedAndOlderProcessesAreLeftOut()
        {
            var family = new ProcessFamily();
            family.Add(100, Launch);
            var grew = family.Grow(new[]
            {
                P(100, 1, "thing", 0),
                P(400, 50, "notepad", 5),      // started by something else
                P(500, 100, "old", -600),      // an id the game's process number once belonged to: older than the launch
            }, Launch, Any);
            Assert.False(grew);
            Assert.False(family.Contains(400));
            Assert.False(family.Contains(500));
        }

        [Fact]
        public void ProcessesWithoutAStartTimeAreNotFollowed()
        {
            var family = new ProcessFamily();
            family.Add(100, Launch);
            Assert.False(family.Grow(new[] { new ProcessEntry(200, 100, "protected", null) }, Launch, Any));
        }

        [Fact]
        public void ProgramsThatAreNeverTheGameStopTheChain()
        {
            var family = new ProcessFamily();
            family.Add(100, Launch);
            family.Grow(new[] { P(200, 100, "msedge", 2), P(300, 200, "msedge", 3), P(400, 100, "thing", 4) }, Launch,
                process => process.Name != "msedge");
            Assert.False(family.Contains(200));
            Assert.False(family.Contains(300));
            Assert.True(family.Contains(400));
        }

        [Fact]
        public void ReusedProcessIdDoesNotPullInAStranger()
        {
            var family = new ProcessFamily();
            family.Add(100, Launch);
            family.Grow(new[] { P(100, 1, "Launcher", 0), P(200, 100, "thing", 2) }, Launch, Any);

            // The launcher exited; much later Windows gives its id to an unrelated program, which starts something.
            family.Grow(new[] { P(200, 100, "thing", 2), P(100, 1, "updater", 500), P(600, 100, "helper", 501) }, Launch, Any);
            Assert.False(family.Contains(100));
            Assert.False(family.Contains(600));
            Assert.True(family.Contains(200));
        }

        [Fact]
        public void ChildOlderThanItsParentIsNotItsChild()
        {
            var family = new ProcessFamily();
            family.Add(100, Launch.AddSeconds(30));
            // Started after the launch but before the member it names as parent: that id belonged to another process then.
            Assert.False(family.Grow(new[] { P(100, 1, "thing", 30), P(200, 100, "stale", 10) }, Launch, Any));
        }

        [Fact]
        public void NewChildrenOfAStoreClientCountWhenAsked()
        {
            var family = new ProcessFamily();
            var steam = new Dictionary<uint, DateTime?> { [50] = Launch.AddHours(-2) };
            var processes = new[] { P(50, 1, "steam", -7200), P(700, 50, "thing", 6), P(710, 50, "before", -60), P(800, 700, "thing-child", 8) };

            Assert.False(new ProcessFamily().Grow(processes, Launch, Any));
            Assert.True(family.Grow(processes, Launch, Any, steam));
            Assert.False(family.Contains(50));   // the client itself is not the game
            Assert.True(family.Contains(700));
            Assert.False(family.Contains(710));  // already running before the launch
            Assert.True(family.Contains(800));
        }
    }
}
