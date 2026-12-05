using System;
using System.Collections.Generic;
using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests;

public sealed class WakeSignInPolicyTests
{
    [Fact]
    public void RoundTripPreservesDifferentBatteryAndPluggedInSettings()
    {
        var original = new WakeSignInPolicy(Guid.NewGuid(), 1, 0);
        var values = new Dictionary<bool, uint> { [true] = 1, [false] = 0 };
        var writes = new List<bool>();

        Assert.True(original.Apply(Write));
        Assert.Equal(0u, values[true]);
        Assert.True(original.Restore(source => values[source], Write));
        Assert.Equal(1u, values[true]);
        Assert.Equal(0u, values[false]);
        Assert.Equal(new[] { true, true }, writes);

        bool Write(bool source, uint value)
        {
            writes.Add(source);
            values[source] = value;
            return true;
        }
    }

    [Fact]
    public void PartialApplyCanBeRolledBackWithoutRewritingUnchangedSource()
    {
        var original = new WakeSignInPolicy(Guid.NewGuid(), 1, 1);
        var values = new Dictionary<bool, uint> { [true] = 1, [false] = 1 };
        Assert.False(original.Apply((source, value) => source && Write(source, value)));
        Assert.True(original.Restore(source => values[source], (source, value) => source && Write(source, value)));
        Assert.Equal(1u, values[true]);
        Assert.Equal(1u, values[false]);

        bool Write(bool source, uint value)
        {
            values[source] = value;
            return true;
        }
    }

    [Fact]
    public void FailedRestoreTriesBothSourcesAndCanBeRetried()
    {
        var original = new WakeSignInPolicy(Guid.NewGuid(), 1, 1);
        var values = new Dictionary<bool, uint> { [true] = 0, [false] = 0 };
        Assert.False(original.Restore(source => values[source], (source, value) => !source && Write(source, value)));
        Assert.Equal(0u, values[true]);
        Assert.Equal(1u, values[false]);
        Assert.True(original.Restore(source => values[source], Write));
        Assert.Equal(1u, values[true]);

        bool Write(bool source, uint value)
        {
            values[source] = value;
            return true;
        }
    }

    [Fact]
    public void RejectsACorruptBackup()
    {
        Assert.False(new WakeSignInPolicy(Guid.Empty, 1, 1).IsValid);
        Assert.False(new WakeSignInPolicy(Guid.NewGuid(), 2, 0).IsValid);
    }
}
