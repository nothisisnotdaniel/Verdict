using static Verdict.Relay.Tests.Kit.KitAsserts;

namespace Verdict.Relay.Tests.Kit;

/// <summary>Job 1049: updater.sh's log, failure command, secrets and cron line.</summary>
public sealed class UpdaterLogTests
{
    private const string Sum = "0000000000000000000000000000000000000000000000000000000000000000";

    // ---- Log, failure command and secrets ----

    [UnixFact]
    public void TheLog_StaysBounded()
    {
        using KitRig rig = KitRig.Installed();
        rig.Release("v0.1.0");
        Directory.CreateDirectory(rig.PathInKit("state"));
        File.WriteAllLines(rig.PathInKit("state/updater.log"), Enumerable.Repeat("a line", 2000));

        rig.Run();

        Assert.Equal(1500, rig.Log.Length);
        Assert.Equal("up-to-date v0.1.0", LastLog(rig));
    }

    [UnixTheory]
    [InlineData("")]
    [InlineData("/does/not/exist")]
    [InlineData("$(touch $FAKE/evaluated)")]
    public void AFailureCommandThatIsMissing_ChangesNothing(string command)
    {
        using KitRig rig = KitRig.Installed();
        rig.Release("v0.2.0", "unhealthy");
        string settings = string.Join('\n', rig.Env().Split('\n')
            .Select(line => line.StartsWith("UPDATE_FAILED_COMMAND=", StringComparison.Ordinal)
                ? "UPDATE_FAILED_COMMAND=" + command
                : line));
        File.WriteAllText(rig.PathInKit(".env"), settings);

        Assert.Equal(1, rig.Run().ExitCode);

        Assert.Equal("failed v0.2.0 did not become healthy; back at v0.1.0", LastLog(rig));
        AssertBackAtOld(rig);
        Assert.Equal(
            command.Length > 0,
            rig.KitText("state/last-try.log").Contains(
                "UPDATE_FAILED_COMMAND did not succeed", StringComparison.Ordinal));
        Assert.Equal("", rig.FakeText("evaluated"));
        Assert.False(File.Exists(Path.Combine(rig.Fake, "evaluated")));
    }

    [UnixTheory]
    [InlineData("TS_AUTHKEY=tskey-SECRETone", "tskey-SECRETone")]
    [InlineData("MAIL_PASSWORD=\"SECRET two # words\"  # my mail", "SECRET two # words")]
    [InlineData("export api_token = 'SECRET*[three]'", "SECRET*[three]")]
    [InlineData("  CLIENT_SECRET=SECRET\\four  # comment", "SECRET\\four")]
    [InlineData("OTHER_KEY=\"SECRET\\\"five\"", "SECRET\"five")]
    [InlineData("LONG_KEY=\"SECRETfirst\nSECRETsecond\"", "SECRETfirst\nSECRETsecond")]
    [InlineData("A_KEY=SECRET\nB_KEY=SECRETSECRETsix", "SECRETSECRETsix")]
    [InlineData("HASH_KEY=#SECRETseven", "#SECRETseven")]
    [InlineData("PEM_KEY=\"SECRETbegin\\nSECRETend\"  # one line", "SECRETbegin\nSECRETend")]
    public void Secrets_AreInNoLogAndNoMessage(string entry, string printed)
    {
        using KitRig rig = KitRig.Installed();
        rig.WriteEnv("v0.1.0", entry + "\nLAST=$(touch $FAKE/evaluated)\n");
        rig.SetFake("prints", $"docker says {printed} here\n");
        rig.Release("v0.2.0", "damages");

        Assert.Equal(1, rig.Run().ExitCode);

        string log = rig.KitText("state/last-try.log");
        Assert.Contains("docker says ***", log, StringComparison.Ordinal);
        foreach (string file in Directory.GetFiles(rig.PathInKit("state"), "*", SearchOption.AllDirectories))
        {
            Assert.DoesNotContain("SECRET", File.ReadAllText(file), StringComparison.Ordinal);
        }

        Assert.DoesNotContain("SECRET", string.Concat(rig.Failures), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(rig.Fake, "evaluated")));
        Assert.Contains(entry, rig.Env(), StringComparison.Ordinal);
    }

    [UnixFact]
    public void ASecretInTheMessage_IsMaskedForTheFailureCommandToo()
    {
        using KitRig rig = KitRig.Installed();
        rig.WriteEnv("v0.1.0", "ODD_KEY=healthy\n");
        rig.Release("v0.2.0", "unhealthy");

        Assert.Equal(1, rig.Run().ExitCode);

        Assert.Equal("failed v0.2.0 did not become ***; back at v0.1.0", LastLog(rig));
        Assert.Equal(["1|" + LastLog(rig)], rig.Failures);
        Assert.Contains(
            "UPDATE_FAILED_COMMAND did not succeed (exit 3)",
            rig.KitText("state/last-try.log"),
            StringComparison.Ordinal);
    }

    [UnixFact]
    public void TheFailureCommand_RunsUnderATimeLimit()
    {
        using KitRig rig = KitRig.Installed();
        rig.Release("v0.2.0", "unhealthy");

        Assert.Equal(1, rig.Run().ExitCode);

        string command = rig.Env().Split('\n')
            .Single(line => line.StartsWith("UPDATE_FAILED_COMMAND=", StringComparison.Ordinal))
            ["UPDATE_FAILED_COMMAND=".Length..];
        Assert.Contains(
            $"-k 5 60 {command} {LastLog(rig)}\n", rig.FakeText("timeouts"), StringComparison.Ordinal);
    }

    [UnixTheory]
    [InlineData("flock")]
    [InlineData("timeout")]
    public void AMissingProgram_IsNamed(string program)
    {
        using KitRig rig = KitRig.Installed();

        // The host's own programs cannot be taken away, so the updater's lookup is made to miss this one.
        RunResult result = rig.Shell(
            $"command() {{ [ \"$2\" != {program} ] && builtin command \"$@\"; }}\n"
            + "export -f command\nverdict-relay/updater.sh");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal($"state-error {program} is not installed", LastLog(rig));
        Assert.Empty(rig.Calls);
    }

    [UnixTheory]
    [InlineData("v0.1.0 v0.2.0 a';true;' start " + Sum)]
    [InlineData("v0.1.0 v0.2.0 v0.2.0-1 start abc")]
    public void AnUnfinishedUpdateWithAnOddIdOrHash_IsNotActedOn(string line)
    {
        using KitRig rig = KitRig.Installed();
        Directory.CreateDirectory(rig.PathInKit("state"));
        File.WriteAllText(rig.PathInKit("state/update"), line + "\n");

        Assert.Equal(1, rig.Run().ExitCode);

        Assert.Equal("state-error state/update cannot be read", LastLog(rig));
        Assert.Equal(["docker version"], rig.Calls);
    }

    // ---- install ----

    [UnixTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("# mine\nMAILTO=me\n5 4 * * *\techo \"100\\%\"  \n")]
    [InlineData("1 2 * * * no-line-end")]
    public void Install_AddsOneHourlyLine_AndASecondRunChangesNothing(string? before)
    {
        using KitRig rig = new();
        if (before is not null)
        {
            rig.SetFake("crontab", before);
        }

        RunResult first = rig.Run("install");

        Assert.True(first.ExitCode == 0, first.Output);
        string script = rig.Shell("cd verdict-relay && pwd -P").Output.Trim() + "/updater.sh";
        string start = before is null or "" || before.EndsWith('\n') ? before ?? "" : before + "\n";
        string after = $"{start}17 * * * * {script} >/dev/null 2>&1\n";
        Assert.Equal(after, rig.FakeText("crontab"));

        Assert.Equal(0, rig.Run("install").ExitCode);
        Assert.Equal(after, rig.FakeText("crontab"));
        Assert.Single(rig.Calls, call => call == "crontab write");
    }

    [UnixFact]
    public void Install_LeavesACrontabItCannotRead()
    {
        using KitRig rig = new();
        rig.SetFake("crontab", "1 2 * * * mine\n");
        rig.SetFake("crontab-unreadable", "");

        Assert.Equal(1, rig.Run("install").ExitCode);

        Assert.Empty(rig.Calls);
        Assert.Equal("1 2 * * * mine\n", rig.FakeText("crontab"));
    }

    [UnixTheory]
    [InlineData("a b")]
    [InlineData("a\tb")]
    [InlineData("a\nb")]
    [InlineData("a\n")]
    [InlineData("a'b")]
    [InlineData("a\"b")]
    [InlineData("a%b")]
    [InlineData("a$b")]
    [InlineData("a\\b")]
    [InlineData("\u00e4")]
    public void Install_RefusesAnOddPath(string folder)
    {
        using KitRig rig = new();
        string moved = Path.Combine(rig.Home, folder);
        rig.Tool("mv", rig.Kit, moved);
        rig.Kit = moved;

        RunResult result = rig.Run("install");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("may hold only letters", result.Output, StringComparison.Ordinal);
        Assert.Empty(rig.Calls);
    }

    [UnixFact]
    public void AnUnknownArgument_DoesNothing()
    {
        using KitRig rig = KitRig.Installed();

        Assert.Equal(2, rig.Run("instal").ExitCode);

        Assert.Empty(rig.Calls);
        Assert.Empty(rig.Log);
    }
}
