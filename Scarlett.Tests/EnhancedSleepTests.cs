using System.Collections.Generic;
using System.Text.Json;
using Scarlett.Models;
using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests;

public sealed class EnhancedSleepTests
{
    [Fact]
    public void ExplicitRequestCapturesOnceAndRestoresOnce()
    {
        var cycle = new EnhancedSleepCycle();
        Assert.True(cycle.Begin());
        Assert.False(cycle.Begin());
        Assert.False(cycle.ScreenOff());
        Assert.False(cycle.ScreenOff());
        Assert.False(cycle.TryRestore());

        cycle.ScreenOn();
        cycle.ScreenOn();
        Assert.True(cycle.TryRestore());
        Assert.False(cycle.TryRestore());
        Assert.False(cycle.Begin());
        cycle.Finish();
        Assert.True(cycle.Begin());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExternalScreenOffWaitsForBothDisplayOnAndUnlock(bool unlockFirst)
    {
        var cycle = new EnhancedSleepCycle();
        cycle.SetLocked(true);
        Assert.True(cycle.ScreenOff());
        Assert.False(cycle.ScreenOff());
        if (unlockFirst) cycle.SetLocked(false);
        else cycle.ScreenOn();
        Assert.False(cycle.TryRestore());

        if (unlockFirst) cycle.ScreenOn();
        else cycle.SetLocked(false);
        Assert.True(cycle.TryRestore());
    }

    [Fact]
    public void WatchdogRollsBackOnlyAnUnconfirmedSleepRequest()
    {
        var cycle = new EnhancedSleepCycle();
        cycle.ExpireRequest();
        Assert.False(cycle.TryRestore());
        Assert.True(cycle.Begin());
        cycle.ExpireRequest();
        Assert.True(cycle.TryRestore());
        cycle.Finish();

        Assert.True(cycle.Begin());
        cycle.ScreenOff();
        cycle.ExpireRequest();
        Assert.False(cycle.TryRestore());
        cycle.ScreenOn();
        Assert.True(cycle.TryRestore());
    }

    [Fact]
    public void DisplayTurningOffAgainDefersAReadyRestore()
    {
        var cycle = new EnhancedSleepCycle();
        Assert.True(cycle.ScreenOff());
        cycle.ScreenOn();
        Assert.False(cycle.ScreenOff());
        Assert.False(cycle.TryRestore());
        cycle.ScreenOn();
        Assert.True(cycle.TryRestore());
    }

    [Fact]
    public void PartialResumePersistsProgressAndRetriesOnlyUnreleasedProcesses()
    {
        var session = new SuspendedGame { Pids = new() { 101, 102 }, Starts = new() { 10, 20 } };
        Assert.False(session.TryResumeProcesses((_, _) => true, pid => pid == 101));
        Assert.Equal(new[] { 101 }, session.ResumedPids);

        var restored = JsonSerializer.Deserialize<SuspendedGame>(JsonSerializer.Serialize(session))!;
        var calls = new List<int>();
        Assert.True(restored.TryResumeProcesses((_, _) => true, pid => { calls.Add(pid); return true; }));
        Assert.Equal(new[] { 102 }, calls);
        Assert.Equal(new[] { 101, 102 }, restored.ResumedPids);
    }

    [Fact]
    public void OldSessionsLoadAndReusedProcessIdsAreSkipped()
    {
        var session = JsonSerializer.Deserialize<SuspendedGame>("""{"Pids":[101,102],"Starts":[10,20]}""")!;
        Assert.Empty(session.ResumedPids);
        var calls = new List<int>();
        Assert.True(session.TryResumeProcesses((pid, start) => pid == 101 && start == 10,
            pid => { calls.Add(pid); return true; }));
        Assert.Equal(new[] { 101 }, calls);
        Assert.Empty(session.ResumedProcessIds((_, _) => false));
    }
}
