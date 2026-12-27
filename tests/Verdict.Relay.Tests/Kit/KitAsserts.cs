namespace Verdict.Relay.Tests.Kit;

/// <summary>Job 1049: what the updater tests check on a <see cref="KitRig"/>.</summary>
internal static class KitAsserts
{
    public static string LastLog(KitRig rig)
    {
        string line = rig.Log[^1];
        Assert.Matches("^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z ", line);
        return line[21..];
    }

    public static void Pause(KitRig rig)
    {
        Directory.CreateDirectory(rig.PathInKit("state"));
        File.WriteAllText(rig.PathInKit("state/paused"), "");
    }

    public static UnixFileMode Mode(KitRig rig, string file)
    {
        // Only called from tests that are skipped on Windows.
#pragma warning disable CA1416
        return File.GetUnixFileMode(rig.PathInKit(file));
#pragma warning restore CA1416
    }

    public static void AssertBackAtOld(KitRig rig)
    {
        Assert.Equal("v0.1.0", rig.RunningVersion);
        Assert.Equal("v0.1.0", rig.Tag);
        Assert.Equal("healthy", rig.FakeText("relay.health"));
        Assert.Equal(KitRig.Data, rig.Database);
    }

    public static void AssertUntouched(KitRig rig)
    {
        AssertBackAtOld(rig);
        AssertNoChangingCalls(rig);
        Assert.DoesNotContain("# from ", rig.KitText("updater.sh"), StringComparison.Ordinal);
        Assert.Equal(["v0.1.0"], rig.Images);
    }

    public static void AssertNoChangingCalls(KitRig rig)
    {
        Assert.DoesNotContain(
            rig.Calls,
            call => call.Contains(" build ", StringComparison.Ordinal)
                || call.Contains(" run ", StringComparison.Ordinal)
                || call.Contains(" up ", StringComparison.Ordinal)
                || call.Contains(" stop ", StringComparison.Ordinal));
    }
}
