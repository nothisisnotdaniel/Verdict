using static Verdict.Relay.Tests.Kit.KitAsserts;

namespace Verdict.Relay.Tests.Kit;

/// <summary>Job 1049: how updater.sh goes back, retries and recovers a cut-off update.</summary>
public sealed class UpdaterRecoveryTests
{
    // ---- Going back ----

    [UnixFact]
    public void AVersionThatFailsItsTestStart_NeverTouchesTheRelayAndIsNotTriedAgain()
    {
        using KitRig rig = KitRig.Installed();
        rig.Release("v0.2.0", "no-start");

        Assert.Equal(1, rig.Run().ExitCode);
        Assert.Equal("failed v0.2.0 does not start; still at v0.1.0", LastLog(rig));
        Assert.DoesNotContain(rig.Calls, call => call.EndsWith(" stop relay", StringComparison.Ordinal));
        Assert.Equal("v0.1.0", rig.RunningVersion);

        Assert.Equal(0, rig.Run().ExitCode);
        Assert.Equal("failed-before v0.2.0; still at v0.1.0", LastLog(rig));

        rig.Release("v0.3.0");
        Assert.Equal(0, rig.Run().ExitCode);
        Assert.Equal("v0.3.0", rig.RunningVersion);
    }

    [UnixFact]
    public void AVersionThatDoesNotAnswerPublicly_IsNotHealthy()
    {
        using KitRig rig = KitRig.Installed();
        rig.Release("v0.2.0");
        rig.Program(rig.PathInKit("check.sh"), "#!/bin/bash\n[ \"$VERDICT_TAG\" = v0.1.0 ]\n");

        Assert.Equal(1, rig.Run().ExitCode);

        Assert.Equal("failed v0.2.0 did not become healthy; back at v0.1.0", LastLog(rig));
        AssertBackAtOld(rig);
    }

    [UnixFact]
    public void ACopyOfAnEarlierUpdate_IsNeverPutBack()
    {
        using KitRig rig = KitRig.Installed();
        Directory.CreateDirectory(Path.Combine(rig.Fake, "data", "pre-update"));
        rig.SetFake("data/pre-update/relay.db", "old messages");
        rig.SetFake("data/pre-update/complete", "v0.0.9-20260101T000000Z-1\n");
        rig.Release("v0.2.0");
        rig.SetFake("kill-before", "*run --rm*");
        rig.Run();
        rig.SetFake("relay-sick", "");

        Assert.Equal(1, rig.Run().ExitCode);

        Assert.Contains("v0.1.0 is NOT healthy either", LastLog(rig), StringComparison.Ordinal);
        Assert.Equal(KitRig.Data, rig.Database);

        rig.ClearFake("relay-sick");
        Assert.Equal(1, rig.Run().ExitCode);
        AssertBackAtOld(rig);
    }

    [UnixTheory]
    [InlineData("v0.2.0-20260101T000000Z-1\n")]
    [InlineData("")]
    public void ACopyWithoutThisUpdatesId_IsNeverPutBack(string complete)
    {
        using KitRig rig = KitRig.Installed();
        rig.Release("v0.2.0");
        rig.SetFake("kill-after", "*up -d*");
        rig.Run();
        rig.SetFake("data/pre-update/complete", complete);
        rig.SetFake("data/pre-update/relay.db", "old messages");
        rig.SetFake("data/relay.db", "damaged");

        Assert.Equal(1, rig.Run().ExitCode);

        Assert.Contains("v0.1.0 is NOT healthy either", LastLog(rig), StringComparison.Ordinal);
        Assert.Equal("damaged", rig.Database);
    }

    [UnixFact]
    public void ARelayThatIsStillNotHealthy_IsRecoveredByTheNextRun()
    {
        using KitRig rig = KitRig.Installed();
        rig.Release("v0.2.0", "damages");
        rig.SetFake("relay-sick", "");

        Assert.Equal(1, rig.Run().ExitCode);
        Assert.Contains("v0.1.0 is NOT healthy either", LastLog(rig), StringComparison.Ordinal);
        Assert.True(File.Exists(rig.PathInKit("state/update")));

        rig.ClearFake("relay-sick");
        rig.Run();
        AssertBackAtOld(rig);
        Assert.False(File.Exists(rig.PathInKit("state/update")));

        rig.Run();
        Assert.Equal("failed-before v0.2.0; still at v0.1.0", LastLog(rig));
    }

    [UnixFact]
    public void ARestoreThatIsCutOff_IsDoneAgainBeforeAnythingStarts()
    {
        using KitRig rig = KitRig.Installed();
        rig.Release("v0.2.0", "damages");
        rig.SetFake("kill-before", "*run --rm*complete*exit 3*");
        rig.Run();
        Assert.False(File.Exists(Path.Combine(rig.Fake, "data", "relay.db")));

        Assert.Equal(1, rig.Run().ExitCode);

        AssertBackAtOld(rig);
    }

    // ---- Retries and cut-off updates ----

    [UnixFact]
    public void AFailedBuild_IsTriedFiveTimes()
    {
        using KitRig rig = KitRig.Installed();
        rig.Release("v0.2.0");
        rig.SetFake("build-fails", "");
        for (int run = 1; run <= 5; run++)
        {
            Assert.Equal(1, rig.Run().ExitCode);
            Assert.Equal(
                $"not-installed v0.2.0 the image could not be built (try {run} of 5); still at v0.1.0", LastLog(rig));
        }

        rig.ClearFake("build-fails");
        Assert.Equal(0, rig.Run().ExitCode);

        Assert.Equal("failed-before v0.2.0; still at v0.1.0", LastLog(rig));
        Assert.Equal(5, rig.Failures.Length);
        Assert.Equal("v0.1.0", rig.RunningVersion);
    }

    [UnixTheory]
    [InlineData("before", "*image ls*")]
    [InlineData("after", "*image rm*")]
    public void CutOffAfterTheTagWasWritten_OnlyFinishes(string when, string call)
    {
        using KitRig rig = KitRig.Installed();
        rig.SetFake("images/v0.0.9", "good");
        rig.Release("v0.2.0");
        rig.SetFake("kill-" + when, call);
        rig.Run();
        Assert.Equal("v0.2.0", rig.Tag);
        rig.SetFake("data/relay.db", "newer messages");
        int calls = rig.Calls.Length;

        Assert.Equal(0, rig.Run().ExitCode);

        Assert.Equal("updated v0.2.0 from v0.1.0, updater.sh too", LastLog(rig));
        Assert.Equal("newer messages", rig.Database);
        Assert.Equal("v0.2.0", rig.RunningVersion);
        Assert.Equal(rig.UpdaterOf("v0.2.0"), rig.KitText("updater.sh"));
        Assert.Equal(["v0.1.0", "v0.2.0"], rig.Images);
        Assert.DoesNotContain(rig.Calls[calls..], text => text.Contains("compose", StringComparison.Ordinal));
    }

    [UnixFact]
    public void Paused_HoldsBackTheRecoveryUntilItIsRemoved()
    {
        using KitRig rig = KitRig.Installed();
        rig.Release("v0.2.0");
        rig.SetFake("kill-after", "*run --rm*");
        rig.Run();
        Assert.Equal("", rig.RunningVersion);
        Pause(rig);

        Assert.Equal(0, rig.Run().ExitCode);
        Assert.Equal("", rig.RunningVersion);

        File.Delete(rig.PathInKit("state/paused"));
        rig.Run();
        AssertBackAtOld(rig);
    }

    [UnixFact]
    public void Paused_HoldsBackAFirstRun()
    {
        using KitRig rig = new();
        rig.WriteEnv("");
        rig.Release("v0.1.0", kit: false);
        Pause(rig);

        Assert.Equal(0, rig.Run().ExitCode);

        Assert.Empty(rig.Calls);
        Assert.Equal("", rig.Tag);
    }

    [UnixFact]
    public void AnotherRunAtWork_ChangesNothing()
    {
        using KitRig rig = KitRig.Installed();
        rig.Release("v0.2.0");
        rig.SetFake("busy", "");

        Assert.Equal(0, rig.Run().ExitCode);

        Assert.Equal("busy another run is at work", LastLog(rig));
        Assert.Empty(rig.Calls);
        AssertUntouched(rig);
    }
}
