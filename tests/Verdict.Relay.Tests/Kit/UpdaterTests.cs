using static Verdict.Relay.Tests.Kit.KitAsserts;

namespace Verdict.Relay.Tests.Kit;

/// <summary>Job 1049: the hosting kit's updater.sh on a fake Docker host (<see cref="KitRig"/>): the
/// story's nine cases.</summary>
public sealed class UpdaterTests
{
    [UnixFact]
    public void Update_InstallsTheNewVersionAndKeepsTheData()
    {
        using KitRig rig = KitRig.Installed();
        rig.SetFake("images/v0.0.9", "good");
        rig.Release("v0.2.0");
        string compose = rig.KitText("compose.yaml");
        string check = rig.KitText("check.sh");
        string settings = rig.Env();

        RunResult result = rig.Run();

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Equal("updated v0.2.0 from v0.1.0, updater.sh too", LastLog(rig));
        Assert.Equal("v0.2.0", rig.RunningVersion);
        Assert.Equal(settings.Replace("VERDICT_TAG=v0.1.0", "VERDICT_TAG=v0.2.0", StringComparison.Ordinal), rig.Env());
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, Mode(rig, ".env"));
        Assert.Equal(KitRig.Data, rig.Database);
        Assert.Equal(["v0.1.0", "v0.2.0"], rig.Images);
        Assert.Equal(compose, rig.KitText("compose.yaml"));
        Assert.Equal(check, rig.KitText("check.sh"));
        Assert.Empty(rig.Failures);
        Assert.False(File.Exists(rig.PathInKit("state/update")));
        Assert.False(Directory.Exists(rig.PathInKit("state/work")));

        // The new version ran alone before the relay was stopped, and the build got the modes the image needs.
        int alone = Array.FindIndex(rig.Calls, call => call.StartsWith("docker run -d", StringComparison.Ordinal));
        int stop = Array.FindIndex(rig.Calls, call => call.EndsWith(" stop relay", StringComparison.Ordinal));
        Assert.True(alone >= 0 && alone < stop);
        Assert.Matches("-rwxr-xr-x.* verdict-relay\n", rig.FakeText("context"));
        Assert.Matches("-rw-r--r--.* appsettings.json\n", rig.FakeText("context"));
    }

    [UnixFact]
    public void NothingNew_ChangesNothing()
    {
        using KitRig rig = KitRig.Installed();
        rig.Release("v0.1.0");

        Assert.Equal(0, rig.Run().ExitCode);

        Assert.Equal("up-to-date v0.1.0", LastLog(rig));
        AssertUntouched(rig);
    }

    [UnixFact]
    public void Paused_ChangesNothing()
    {
        using KitRig rig = KitRig.Installed();
        rig.Release("v0.2.0");
        Pause(rig);

        Assert.Equal(0, rig.Run().ExitCode);

        Assert.Equal("paused remove state/paused to go on", LastLog(rig));
        Assert.Empty(rig.Calls);
        AssertUntouched(rig);
    }

    [UnixFact]
    public void StoppedByHand_StaysStopped()
    {
        using KitRig rig = KitRig.Installed();
        rig.Release("v0.2.0");
        rig.SetFake("relay.run", "exited");

        Assert.Equal(0, rig.Run().ExitCode);

        Assert.StartsWith("not-running ", LastLog(rig), StringComparison.Ordinal);
        Assert.Equal("", rig.RunningVersion);
        Assert.Equal("v0.1.0", rig.Tag);
        AssertNoChangingCalls(rig);
    }

    [UnixTheory]
    [InlineData("verdict-relay-0.2.0-linux-arm64.tar.gz", "wrong")]
    [InlineData("verdict-relay-0.2.0-linux-arm64.tar.gz", "missing")]
    [InlineData("verdict-relay-0.2.0-linux-arm64.tar.gz", "double")]
    [InlineData("verdict-relay-0.2.0-linux-arm64.tar.gz", "upper")]
    [InlineData("verdict-relay-docker-0.2.0.tar.gz", "wrong")]
    [InlineData("verdict-relay-docker-0.2.0.tar.gz", "missing")]
    [InlineData("verdict-relay-docker-0.2.0.tar.gz", "double")]
    [InlineData("verdict-relay-docker-0.2.0.tar.gz", "upper")]
    public void WrongChecksum_InstallsNothing(string file, string change)
    {
        using KitRig rig = KitRig.Installed();
        rig.Release("v0.2.0");
        rig.WriteSums("v0.2.0", sums => string.Concat(sums.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.EndsWith("  " + file, StringComparison.Ordinal)
                ? Changed(line, file, change)
                : line + "\n")));

        RunResult result = rig.Run();

        Assert.Equal(1, result.ExitCode);
        Assert.StartsWith("not-installed v0.2.0 ", LastLog(rig), StringComparison.Ordinal);
        Assert.Contains(file, LastLog(rig), StringComparison.Ordinal);
        Assert.Contains("(try 1 of 5); still at v0.1.0", LastLog(rig), StringComparison.Ordinal);
        Assert.Equal(["1|" + LastLog(rig)], rig.Failures);
        AssertUntouched(rig);
    }

    [UnixFact]
    public void FailedStart_GoesBackToTheOldVersion()
    {
        using KitRig rig = KitRig.Installed();
        rig.Release("v0.2.0", "unhealthy");
        string updater = rig.KitText("updater.sh");

        Assert.Equal(1, rig.Run().ExitCode);

        Assert.Equal("failed v0.2.0 did not become healthy; back at v0.1.0", LastLog(rig));
        Assert.Equal(["1|" + LastLog(rig)], rig.Failures);
        AssertBackAtOld(rig);
        Assert.Equal(updater, rig.KitText("updater.sh"));
        Assert.Equal(["v0.1.0"], rig.Images);

        Assert.Equal(0, rig.Run().ExitCode);
        Assert.Equal("failed-before v0.2.0; still at v0.1.0", LastLog(rig));
        Assert.Single(rig.Failures);
    }

    [UnixFact]
    public void DamagedDatabase_IsRestoredFromTheCopy()
    {
        using KitRig rig = KitRig.Installed();
        rig.Release("v0.2.0", "damages");

        Assert.Equal(1, rig.Run().ExitCode);

        Assert.Equal(
            "failed v0.2.0 did not become healthy; back at v0.1.0, with the database from before the update",
            LastLog(rig));
        AssertBackAtOld(rig);
    }

    [UnixTheory]
    [InlineData("before", "*stop relay*")]
    [InlineData("before", "*run --rm*")]
    [InlineData("after", "*run --rm*")]
    [InlineData("before", "*up -d*")]
    [InlineData("after", "*up -d*")]
    public void InterruptedUpdate_GoesBackAndIsRetried(string when, string call)
    {
        using KitRig rig = KitRig.Installed();
        rig.Release("v0.2.0");
        rig.SetFake("kill-" + when, call);

        Assert.NotEqual(0, rig.Run().ExitCode);
        Assert.False(File.Exists(Path.Combine(rig.Fake, "kill-" + when)));
        Assert.Equal("v0.1.0", rig.Tag);
        Assert.Empty(rig.Log);

        Assert.Equal(1, rig.Run().ExitCode);
        Assert.Equal("interrupted v0.2.0 was cut off; back at v0.1.0 (try 1 of 5)", LastLog(rig));
        AssertBackAtOld(rig);

        Assert.Equal(0, rig.Run().ExitCode);
        Assert.Equal("updated v0.2.0 from v0.1.0, updater.sh too", LastLog(rig));
        Assert.Equal("v0.2.0", rig.RunningVersion);
        Assert.Equal(KitRig.Data, rig.Database);
    }

    [UnixFact]
    public void ScriptReplaced_AfterAHealthyUpdate_AndTheNewOneWorks()
    {
        using KitRig rig = KitRig.Installed();
        rig.Release("v0.2.0");

        Assert.Equal(0, rig.Run().ExitCode);

        Assert.Equal(rig.UpdaterOf("v0.2.0"), rig.KitText("updater.sh"));
        Assert.True(Mode(rig, "updater.sh").HasFlag(UnixFileMode.UserExecute));

        rig.Release("v0.3.0");
        Assert.Equal(0, rig.Run().ExitCode);
        Assert.Equal(rig.UpdaterOf("v0.3.0"), rig.KitText("updater.sh"));
        Assert.Equal("v0.3.0", rig.RunningVersion);
        Assert.Equal(["v0.2.0", "v0.3.0"], rig.Images);
    }

    private static string Changed(string line, string file, string change)
    {
        string wrong = new string('0', 64) + "  " + file + "\n";
        return change switch
        {
            "wrong" => wrong,
            "missing" => "",
            "double" => line + "\n" + line + "\n",
            "upper" => line[..64].ToUpperInvariant() + line[64..] + "\n",
            _ => throw new ArgumentOutOfRangeException(nameof(change)),
        };
    }
}
