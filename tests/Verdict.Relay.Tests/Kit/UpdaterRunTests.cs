using static Verdict.Relay.Tests.Kit.KitAsserts;

namespace Verdict.Relay.Tests.Kit;

/// <summary>Job 1049: which release updater.sh takes, its first run, and what replaces the script.</summary>
public sealed class UpdaterRunTests
{
    // ---- Which version, and what is downloaded ----

    [UnixTheory]
    [InlineData("v0.9.0", "v0.10.0", true)]
    [InlineData("v0.9.9", "v1.0.0", true)]
    [InlineData("v0.10.0", "v0.9.0", false)]
    [InlineData("v0.2.0", "v0.1.9", false)]
    [InlineData("v0.1.0", "v0.2.0-develop.5", false)]
    [InlineData("v0.1.0", "0.2.0", false)]
    [InlineData("v0.1.0", "v0.2", false)]
    [InlineData("v0.1.0", "v0.02.0", false)]
    [InlineData("v0.1.0", "v0.2.0/../v0.3.0", false)]
    [InlineData("v0.1.0", "v99999999999999999999.0.0", false)]
    public void OnlyANewerFullRelease_IsInstalled(string current, string latest, bool installed)
    {
        using KitRig rig = KitRig.Installed(current);
        if (installed)
        {
            rig.Release(latest);
        }

        rig.SetFake("latest", latest);

        rig.Run();

        Assert.Equal(installed ? latest : current, rig.Tag);
        Assert.Equal(installed ? latest : current, rig.RunningVersion);
        Assert.Equal(installed, rig.Calls.Any(call => call.Contains("/releases/download/", StringComparison.Ordinal)));
    }

    [UnixFact]
    public void FailedLookup_IsOnlyLogged()
    {
        using KitRig rig = KitRig.Installed();

        Assert.Equal(1, rig.Run().ExitCode);

        Assert.StartsWith("lookup-error ", LastLog(rig), StringComparison.Ordinal);
        AssertUntouched(rig);
        Assert.Empty(rig.Failures);
    }

    [UnixTheory]
    [InlineData("amd64", "linux-x64")]
    [InlineData("arm64", "linux-arm64")]
    [InlineData("riscv64", "")]
    public void TheServersProcessor_ChoosesTheArchive(string arch, string runtime)
    {
        using KitRig rig = KitRig.Installed();
        rig.Release("v0.2.0");
        rig.SetFake("arch", arch + "\n");

        rig.Run();

        string[] archives = rig.Calls
            .Where(call => call.Contains("/verdict-relay-0.2.0-", StringComparison.Ordinal))
            .Select(call => call[(call.LastIndexOf('/') + 1)..])
            .ToArray();
        Assert.Equal(runtime == "" ? [] : new[] { $"verdict-relay-0.2.0-{runtime}.tar.gz" }, archives);
        Assert.Equal(runtime == "" ? "v0.1.0" : "v0.2.0", rig.RunningVersion);
    }

    [UnixFact]
    public void AnUpdate_NeedsTheKitOfTheRelease()
    {
        using KitRig rig = KitRig.Installed();
        rig.Release("v0.2.0", kit: false);

        Assert.Equal(1, rig.Run().ExitCode);

        Assert.StartsWith(
            "not-installed v0.2.0 verdict-relay-docker-0.2.0.tar.gz could not be downloaded",
            LastLog(rig),
            StringComparison.Ordinal);
        AssertUntouched(rig);
    }

    // ---- The first run ----

    [UnixFact]
    public void FirstRun_InstallsTheLatestReleaseWithoutAKit()
    {
        using KitRig rig = new();
        rig.WriteEnv("");
        rig.Release("v0.1.0", kit: false);
        string updater = rig.KitText("updater.sh");

        RunResult result = rig.Run();

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Equal("installed v0.1.0", LastLog(rig));
        Assert.Equal("v0.1.0", rig.Tag);
        Assert.Equal("v0.1.0", rig.RunningVersion);
        Assert.Equal(updater, rig.KitText("updater.sh"));
        Assert.DoesNotContain(rig.Calls, call => call.Contains("verdict-relay-docker", StringComparison.Ordinal));
    }

    [UnixFact]
    public void FirstRun_CanBeRepeatedUntilTheSettingsAreRight()
    {
        using KitRig rig = new();
        rig.WriteEnv("");
        rig.Release("v0.1.0", kit: false);
        rig.SetFake("tailnet-down", "");
        for (int run = 1; run <= 6; run++)
        {
            Assert.Equal(1, rig.Run().ExitCode);
            Assert.StartsWith("not-installed v0.1.0 did not become healthy", LastLog(rig), StringComparison.Ordinal);
            Assert.Equal("", rig.Tag);
        }

        Assert.Equal(6, rig.Failures.Length);
        Assert.Contains("Tailscale is not connected", rig.KitText("state/last-try.log"), StringComparison.Ordinal);

        rig.ClearFake("tailnet-down");
        Assert.Equal(0, rig.Run().ExitCode);
        Assert.Equal("v0.1.0", rig.Tag);
    }

    [UnixTheory]
    [InlineData("*docker build*")]
    [InlineData("*up -d*")]
    public void FirstRun_CutOff_IsTriedAgain(string call)
    {
        using KitRig rig = new();
        rig.WriteEnv("");
        rig.Release("v0.1.0", kit: false);
        rig.SetFake("kill-after", call);
        Assert.NotEqual(0, rig.Run().ExitCode);
        Assert.Equal("", rig.Tag);

        Assert.Equal(0, rig.Run().ExitCode);
        Assert.Equal("installed v0.1.0", LastLog(rig));
    }

    [UnixFact]
    public void FirstRun_ChecksTheChecksumToo()
    {
        using KitRig rig = new();
        rig.WriteEnv("");
        rig.Release("v0.1.0", kit: false);
        rig.WriteSums("v0.1.0", _ => "");

        Assert.Equal(1, rig.Run().ExitCode);

        Assert.Equal("", rig.Tag);
        AssertNoChangingCalls(rig);
    }

    // ---- The script itself ----

    [UnixFact]
    public void AnUpdaterThatIsNoValidScript_IsNotTaken()
    {
        using KitRig rig = KitRig.Installed();
        rig.Release("v0.2.0");
        rig.KitArchive("v0.2.0", "#!/bin/bash\nif true; then\n");
        rig.WriteSums("v0.2.0");
        string updater = rig.KitText("updater.sh");

        Assert.Equal(0, rig.Run().ExitCode);

        Assert.Equal(
            "updated v0.2.0 from v0.1.0, but its updater.sh could not be used, so the old one stays", LastLog(rig));
        Assert.Equal(updater, rig.KitText("updater.sh"));
        Assert.Equal("v0.2.0", rig.RunningVersion);
        Assert.False(File.Exists(rig.PathInKit(".updater.sh.new")));
    }

    [UnixFact]
    public void AnotherSetup_NeedsOnlyItsOwnCheck()
    {
        using KitRig rig = KitRig.Installed();
        rig.Release("v0.2.0");
        rig.Program(
            rig.PathInKit("check.sh"), "#!/bin/bash\necho \"asked for $RELAY_HOST $VERDICT_TAG\" >>\"$FAKE/asked\"\n");

        Assert.Equal(0, rig.Run().ExitCode);

        Assert.Equal($"asked for {KitRig.Host} v0.2.0\n", rig.FakeText("asked"));
        Assert.DoesNotContain(rig.Calls, call => call.Contains("tailscale", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("v0.2.0", rig.RunningVersion);
    }
}
