using System.Text.RegularExpressions;

namespace Verdict.Core.Tests;

/// <summary>Job 684: the release workflow, checked as plain text (no YAML package), as CiWorkflowTests does.</summary>
public sealed class ReleaseWorkflowTests
{
    private const string SkipCheck = "    if: needs.version.outputs.skip == 'false'\n";

    private static readonly Regex UsesLine = new(@"^\s*(-\s+)?uses:", RegexOptions.Multiline);
    private static readonly Regex RunLine = new(@"^(\s*)(-\s+)?run:(.*)$");

    private static readonly string[] JobNames =
    [
        "changes", "version", "tests-macos", "tests-windows", "tests-linux",
        "build-macos", "build-windows", "build-linux", "release",
        "publish-package", "check-package",
    ];

    /// <summary>The published packages, each after the ones it depends on (job 1155).</summary>
    private static readonly string[] Packages =
        ["Verdict.Core", "Verdict.Native", "Verdict.Identity", "Verdict.Requests", "Verdict.DecisionUi"];

    private static readonly string[] ReleaseFiles =
    [
        "verdict-$RELEASE_VERSION-osx-arm64.tar.gz",
        "verdict-relay-$RELEASE_VERSION-osx-arm64.tar.gz",
        "verdict-$RELEASE_VERSION-win-x64.zip",
        "verdict-relay-$RELEASE_VERSION-win-x64.zip",
        "verdict-relay-$RELEASE_VERSION-linux-x64.tar.gz",
        "verdict-relay-$RELEASE_VERSION-linux-arm64.tar.gz",
        "verdict-relay-docker-$RELEASE_VERSION.tar.gz",
    ];

    [Fact]
    public void TriggersArePushToDevelopAndClosedPullRequestIntoMain()
    {
        string text = Text();

        Assert.Equal(
            "  push:\n    branches: [\"develop\"]\n  pull_request:\n    types: [\"closed\"]\n    branches: [\"main\"]",
            Section(text, "on:"));
        Has("\npermissions: {}\n", text);
        foreach (string forbidden in new[] { "pull_request_target", "paths", "workflow_run", "schedule" })
        {
            HasNot(forbidden, text);
        }
    }

    [Fact]
    public void JobsAreTheElevenInOrder()
    {
        Assert.Equal(JobNames, Jobs(Text()).Keys.ToArray());
    }

    [Fact]
    public void ChangesDecidesAndVersionRunsOnlyForATestedPushOrAMergedReleasePullRequest()
    {
        Dictionary<string, string> jobs = Jobs(Text());

        string changes = jobs["changes"];
        Has("      tests: ${{ steps.changes.outputs.tests }}\n", changes);
        Has("          fetch-depth: 0\n", changes);
        Has("        run: python3 .github/scripts/ci_changes.py\n", changes);
        HasNot("\n    needs:", changes);
        HasNot("\n    if:", changes);

        string version = jobs["version"];
        Has("\n    needs: changes\n", version);
        Has(
            "\n    if: (github.event_name == 'push' && needs.changes.outputs.tests == 'true') || "
            + "(github.event_name == 'pull_request' && github.event.pull_request.merged == true && "
            + "github.event.pull_request.head.ref == 'develop' && "
            + "github.event.pull_request.head.repo.full_name == github.repository && "
            + "startsWith(github.event.pull_request.title, 'release v'))\n",
            version);
    }

    [Fact]
    public void VersionChecksTheEventAsBefore()
    {
        string check = Step(Jobs(Text())["version"], "Check the event");

        foreach (string part in new[]
        {
            "[ \"$GITHUB_REF\" = \"refs/heads/develop\" ]",
            "is_sha \"$GITHUB_SHA\"",
            "[ \"$head\" = \"$GITHUB_SHA\" ]",
            "[ \"$PR_MERGED\" = \"true\" ]",
            "[ \"$PR_HEAD_REF\" = \"develop\" ]",
            "[ \"$PR_HEAD_REPO\" = \"$GITHUB_REPOSITORY\" ]",
            "is_sha \"$MERGE_SHA\"",
            "[ \"$head\" = \"$MERGE_SHA\" ]",
            "git merge-base --is-ancestor \"$MERGE_SHA\" refs/remotes/origin/main",
            "'' | *[!0-9a-f]*) return 1 ;;",
            "[ \"${#1}\" -eq 40 ]",
        })
        {
            Has(part, check);
        }
    }

    [Fact]
    public void AnExistingTagOnTheTargetSkipsEveryLaterJobAndOnAnotherCommitFails()
    {
        Dictionary<string, string> jobs = Jobs(Text());
        string version = jobs["version"];
        string step = Step(version, "Version");

        Has("      skip: ${{ steps.version.outputs.skip }}\n", version);
        Has("git tag --list 'v*' | sh .github/scripts/develop-version.sh \"$GITHUB_RUN_NUMBER\"", step);
        Has("sh .github/scripts/release-version.sh \"$PR_TITLE\"", step);
        Has("if tagged=$(git rev-parse -q --verify \"refs/tags/v$version^{commit}\"); then\n"
            + "            [ \"$tagged\" = \"$target\" ] || fail ",
            step);
        Has("printf 'skip=true\\n' >> \"$GITHUB_OUTPUT\"", step);
        Has("printf 'skip=false\\n' >> \"$GITHUB_OUTPUT\"", step);

        foreach (string name in JobNames.Skip(2))
        {
            Has(SkipCheck, jobs[name]);
        }
    }

    [Fact]
    public void EachOsRunsItsTestsBeforeItsOwnBuild()
    {
        Dictionary<string, string> jobs = Jobs(Text());

        Has("\n    runs-on: macos-15\n", jobs["tests-macos"]);
        Has("\n    runs-on: windows-latest\n", jobs["tests-windows"]);
        Has("\n    runs-on: ubuntu-24.04\n", jobs["tests-linux"]);

        string first = Steps(jobs["tests-macos"])[0];
        Assert.StartsWith("      - name: Check the runner is arm64\n", first);
        Has("if [ \"$(uname -m)\" != \"arm64\" ]; then", first);
        Has("exit 1", first);

        foreach (string name in new[] { "tests-macos", "tests-windows", "tests-linux" })
        {
            string job = jobs[name];
            Has("\n    needs: version\n", job);
            string[] commands =
            [
                "        run: dotnet restore --locked-mode --force\n",
                "        run: dotnet build --no-restore -warnaserror\n",
                "        run: dotnet test --no-build --blame-hang --blame-hang-timeout 120s\n",
            ];
            int position = 0;
            foreach (string command in commands)
            {
                int found = job.IndexOf(command, position);
                Assert.True(found >= 0, $"{name}: missing or out of order: {command}");
                position = found + command.Length;
            }
        }

        Has("\n    needs: [version, tests-macos]\n", jobs["build-macos"]);
        Has("\n    needs: [version, tests-windows]\n", jobs["build-windows"]);
        Has("\n    needs: [version, tests-linux]\n", jobs["build-linux"]);
        Has("\n    needs: [version, build-macos, build-windows, build-linux]\n", jobs["release"]);
    }

    [Fact]
    public void BuildJobsMakeTheNamedFilesAndReportTheirHashes()
    {
        Dictionary<string, string> jobs = Jobs(Text());
        const string Profile = "-p:PublishProfileFullPath=\"$GITHUB_WORKSPACE/deploy/relay/SingleFile.pubxml\"";
        const string Version = "-p:Version=\"$RELEASE_VERSION\"";

        string macos = jobs["build-macos"];
        Has("\n    runs-on: macos-15\n", macos);
        Has(
            "dotnet publish src/Verdict.Desktop --no-restore -c Release -r osx-arm64 --self-contained " + Version,
            macos);
        Has("NAME=\"verdict-$RELEASE_VERSION-osx-arm64\"", macos);
        Has("-o \"$RUNNER_TEMP/pack/$NAME\"", macos);
        Has("tar -czf \"dist/$NAME.tar.gz\" -C \"$RUNNER_TEMP/pack\" \"$NAME\"", macos);
        Has("dotnet publish src/Verdict.Relay --no-restore -r osx-arm64 " + Version, macos);
        Has("NAME=\"verdict-relay-$RELEASE_VERSION-osx-arm64\"", macos);
        Has(
            "cp artifacts/relay/osx-arm64/verdict-relay artifacts/relay/osx-arm64/appsettings.json "
            + "\"$RUNNER_TEMP/relay/$NAME/\"",
            macos);
        Has("tar -czf \"dist/$NAME.tar.gz\" -C \"$RUNNER_TEMP/relay\" \"$NAME\"", macos);
        Has("\n      app_sha256: ${{ steps.hash.outputs.app_sha256 }}\n", macos);
        Has("\n      relay_sha256: ${{ steps.hash.outputs.relay_sha256 }}\n", macos);

        string windows = jobs["build-windows"];
        Has("\n    runs-on: windows-latest\n", windows);
        Has(
            "dotnet publish src/Verdict.Desktop --no-restore -c Release -r win-x64 --self-contained " + Version,
            windows);
        Has("NAME=\"verdict-$RELEASE_VERSION-win-x64\"", windows);
        Has("dotnet publish src/Verdict.Relay --no-restore -r win-x64 " + Version, windows);
        Has("NAME=\"verdict-relay-$RELEASE_VERSION-win-x64\"", windows);
        Has(
            "cp artifacts/relay/win-x64/verdict-relay.exe artifacts/relay/win-x64/appsettings.json \"relay/$NAME/\"",
            windows);
        Assert.Equal(2, Regex.Matches(windows, "7z a -tzip -bd \"../dist/\\$NAME.zip\" \"\\$NAME\"").Count);
        Has("\n      app_sha256: ${{ steps.hash.outputs.app_sha256 }}\n", windows);
        Has("\n      relay_sha256: ${{ steps.hash.outputs.relay_sha256 }}\n", windows);

        string linux = jobs["build-linux"];
        Has("\n    runs-on: ubuntu-24.04\n", linux);
        Has("for RID in linux-x64 linux-arm64; do", linux);
        Has("NAME=\"verdict-relay-$RELEASE_VERSION-$RID\"", linux);
        Has("dotnet publish src/Verdict.Relay --no-restore -r \"$RID\" " + Version, linux);
        Has(
            "cp \"artifacts/relay/$RID/verdict-relay\" \"artifacts/relay/$RID/appsettings.json\" "
            + "\"$RUNNER_TEMP/relay/$NAME/\"",
            linux);
        Has("tar -czf \"dist/$NAME.tar.gz\" -C \"$RUNNER_TEMP/relay\" \"$NAME\"", linux);
        Has("\n      relay_x64_sha256: ${{ steps.hash.outputs.relay_x64_sha256 }}\n", linux);
        Has("\n      relay_arm64_sha256: ${{ steps.hash.outputs.relay_arm64_sha256 }}\n", linux);
        HasNot("Verdict.Desktop", linux);

        // Job 1049 (AC-1, AC-6): the hosting kit, for releases and develop prereleases alike.
        string kit = Step(linux, "Pack the relay hosting kit");
        Has("sh .github/scripts/relay-kit.sh \"$RELEASE_VERSION\" dist\n", kit);
        Has("VERDICT_TAG=v0.0.0 docker compose config -q\n", kit);
        HasNot("        if:", kit);
        Has("\n      relay_docker_sha256: ${{ steps.hash.outputs.relay_docker_sha256 }}\n", linux);
        Has("DOCKER=$(sha256sum \"dist/verdict-relay-docker-$RELEASE_VERSION.tar.gz\")\n", linux);

        foreach (string name in new[] { "build-macos", "build-windows", "build-linux" })
        {
            string job = jobs[name];
            int relays = Regex.Matches(job, "dotnet publish src/Verdict.Relay ").Count;
            Assert.Equal(relays, Regex.Matches(job, Regex.Escape(Profile)).Count);
            // Job 1104: build-linux uploads the NuGet packages as an artifact of their own.
            Assert.Equal(name == "build-linux" ? 2 : 1, Regex.Matches(job, "uses: actions/upload-artifact@").Count);
            Has("          name: " + name + "\n          path: dist/\n", job);
            Has("          if-no-files-found: error\n", job);
            Has("      - name: Hash the files\n        id: hash\n", job);
        }

        // The relay tarballs keep the exec bit: the build checks it before it packs.
        Has("if [ ! -x \"$RUNNER_TEMP/relay/$NAME/verdict-relay\" ]; then", macos);
        Has("if [ ! -x \"$RUNNER_TEMP/relay/$NAME/verdict-relay\" ]; then", linux);
    }

    [Fact]
    public void BuildJobsRestoreInLockedModeAndPublishWithoutRestoring()
    {
        string text = Text();
        Dictionary<string, string> jobs = Jobs(text);

        // An unlocked restore anywhere would let a stale lock file through.
        HasNot("RestoreLockedMode", text);
        string[] commands = RunBlocks(text)
            .SelectMany(block => block.Split('\n'))
            .Select(line => line.Trim())
            .Select(line => line.StartsWith("until ", StringComparison.Ordinal) ? line["until ".Length..] : line)
            .Where(line => line.StartsWith("dotnet ", StringComparison.Ordinal))
            .ToArray();
        string[] restores = commands
            .Where(line => line.StartsWith("dotnet restore", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(12, restores.Length);
        Assert.Equal(12, Regex.Matches(string.Join('\n', RunBlocks(text)), "dotnet restore").Count);
        Assert.Equal(10, restores.Count(line => line.Contains(" --locked-mode", StringComparison.Ordinal)));
        // Jobs 1104 (AC-12) and 1155: the two without a lock file restore the versions that were just published.
        string[] unlocked = restores
            .Where(line => !line.Contains(" --locked-mode", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(2, unlocked.Length);
        Assert.StartsWith("dotnet restore tests/PackageHost ", unlocked[0], StringComparison.Ordinal);
        Assert.StartsWith("dotnet restore tests/RequestHost ", unlocked[1], StringComparison.Ordinal);
        Assert.All(unlocked, line => Has(line, jobs["check-package"]));
        string[] publishes = commands
            .Where(line => line.StartsWith("dotnet publish", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(5, publishes.Length);
        Assert.All(publishes, line => Assert.Contains(" --no-restore ", line, StringComparison.Ordinal));
        Assert.All(
            commands.Where(line => line.StartsWith("dotnet build", StringComparison.Ordinal)),
            line => Assert.Contains(" --no-restore", line, StringComparison.Ordinal));

        string both = "          set -eu\n"
            + "          dotnet restore src/Verdict.Desktop --locked-mode --force\n"
            + "          dotnet restore src/Verdict.Relay --locked-mode --force\n";
        Has(both, Step(jobs["build-macos"], "Restore (locked)"));
        Has(both, Step(jobs["build-windows"], "Restore (locked)"));
        Has(
            "        run: dotnet restore src/Verdict.Relay --locked-mode --force\n",
            Step(jobs["build-linux"], "Restore (locked)"));
        foreach (string name in new[] { "build-macos", "build-windows", "build-linux" })
        {
            string job = jobs[name];
            int restore = job.IndexOf("      - name: Restore (locked)\n", StringComparison.Ordinal);
            int publish = job.IndexOf("dotnet publish", StringComparison.Ordinal);
            Assert.True(restore >= 0 && restore < publish, $"{name}: the locked restore must come before any publish");
        }
    }

    [Theory]
    [InlineData("Verdict.Desktop", "osx-arm64;win-x64")]
    [InlineData("Verdict.Relay", "osx-arm64;win-x64;linux-x64;linux-arm64")]
    public void LockFilesHoldEveryReleaseRuntimeIdentifier(string project, string identifiers)
    {
        string csproj = RepoFiles.ReadText("src", project, project + ".csproj");
        Has("<RuntimeIdentifiers>" + identifiers + "</RuntimeIdentifiers>", csproj);

        string lockFile = RepoFiles.ReadText("src", project, "packages.lock.json");
        foreach (string identifier in identifiers.Split(';'))
        {
            Has("\"net10.0/" + identifier + "\": {", lockFile);
        }
    }

    [Fact]
    public void OnlyTheReleaseAndPublishPackageJobsCanWrite()
    {
        Dictionary<string, string> jobs = Jobs(Text());

        foreach (string name in JobNames)
        {
            string permissions = Section(jobs[name], "    permissions:");
            string expected = name switch
            {
                "release" => "      contents: write\n      id-token: write\n      attestations: write",
                "publish-package" => "      packages: write\n      id-token: write\n      attestations: write",
                "check-package" => "      contents: read\n      packages: read",
                _ => "      contents: read",
            };
            Assert.Equal(expected, permissions);
        }

        Assert.Equal(6, Regex.Matches(Text(), ": write").Count);
        HasNot("write-all", Text());
    }

    [Fact]
    public void ReleaseBuildsNothingAndChecksTheSevenFilesAndTheVpkFilesAgainstTheReportedHashes()
    {
        string release = Jobs(Text())["release"];

        foreach (string forbidden in new[] { "dotnet", "publish", "tar -c", "7z" })
        {
            HasNot(forbidden, release);
        }

        foreach (string run in RunBlocks(release))
        {
            Assert.DoesNotMatch(new Regex(@"(^|[\s;|&(])zip\s", RegexOptions.Multiline), run);
        }

        string check = Step(release, "Check the downloaded files");
        Has("COUNT=$(find dist -mindepth 1 | wc -l)", check);
        Has("EXPECTED=$((7 + $(wc -l < \"$VPK\")))", check);
        Has("if [ \"$COUNT\" -ne \"$EXPECTED\" ]; then", check);
        Has("'' | *[!0-9a-f]*)", check);
        Has("if [ \"${#HASH}\" -ne 64 ]; then", check);
        Has("if [ \"${ACTUAL%% *}\" != \"$HASH\" ]; then", check);
        string[] pairs =
        [
            "check \"verdict-$V-osx-arm64.tar.gz\" \"$MACOS_APP_SHA256\"",
            "check \"verdict-relay-$V-osx-arm64.tar.gz\" \"$MACOS_RELAY_SHA256\"",
            "check \"verdict-$V-win-x64.zip\" \"$WINDOWS_APP_SHA256\"",
            "check \"verdict-relay-$V-win-x64.zip\" \"$WINDOWS_RELAY_SHA256\"",
            "check \"verdict-relay-$V-linux-x64.tar.gz\" \"$LINUX_X64_SHA256\"",
            "check \"verdict-relay-$V-linux-arm64.tar.gz\" \"$LINUX_ARM64_SHA256\"",
            "check \"verdict-relay-docker-$V.tar.gz\" \"$LINUX_DOCKER_SHA256\"",
            "MACOS_APP_SHA256: ${{ needs.build-macos.outputs.app_sha256 }}",
            "MACOS_RELAY_SHA256: ${{ needs.build-macos.outputs.relay_sha256 }}",
            "WINDOWS_APP_SHA256: ${{ needs.build-windows.outputs.app_sha256 }}",
            "WINDOWS_RELAY_SHA256: ${{ needs.build-windows.outputs.relay_sha256 }}",
            "LINUX_X64_SHA256: ${{ needs.build-linux.outputs.relay_x64_sha256 }}",
            "LINUX_ARM64_SHA256: ${{ needs.build-linux.outputs.relay_arm64_sha256 }}",
            "LINUX_DOCKER_SHA256: ${{ needs.build-linux.outputs.relay_docker_sha256 }}",
        ];
        foreach (string pair in pairs)
        {
            Has(pair, check);
        }

        string sums = Step(release, "Checksums");
        foreach (string file in ReleaseFiles)
        {
            Has("\"" + file + "\"", sums);
        }

        Has("sha256sum \"$@\" > SHA256SUMS", sums);
        Has("if [ \"$(wc -l < SHA256SUMS)\" -ne \"$#\" ]; then", sums);

        string attest = Step(release, "Attest build provenance");
        Has("uses: actions/attest-build-provenance@", attest);
        Has("          subject-checksums: dist/SHA256SUMS\n", attest);
        HasNot("subject-path", attest);

        string create = Step(release, "Create the GitHub release");
        Has("gh release create \"v$RELEASE_VERSION\" \\\n", create);
        foreach (string file in ReleaseFiles)
        {
            Has("  \"dist/" + file + "\" \\\n", create);
        }

        Has("  dist/SHA256SUMS \\\n", create);
        Has("  dist/SHA256SUMS \\\n            \"$@\"\n", create);
        Has("set -- --target \"$RELEASE_TARGET\" --title \"v$RELEASE_VERSION\" --notes-file \"$NOTES\"\n", create);
        Has("*-*) set -- \"$@\" --prerelease ;;", create);
        Has("      RELEASE_TARGET: ${{ needs.version.outputs.target }}\n", release);
    }

    [Fact]
    public void ReleaseNotesGoThroughAFileAndSayTheMacBuildsAreUnsigned()
    {
        string create = Step(Jobs(Text())["release"], "Create the GitHub release");

        Has("          PR_BODY: ${{ github.event.pull_request.body }}\n", create);
        Has("NOTES=\"$RUNNER_TEMP/release-notes.md\"", create);
        Has("printf '%s\\n\\n' \"$PR_BODY\" > \"$NOTES\"", create);
        Has("\"$RELEASE_TARGET\" > \"$NOTES\"", create);
        Has("Development build of commit %s on develop", create);
        Assert.Single(Regex.Matches(create, "not signed or notarized"));
        Has("xattr -dr com.apple.quarantine", create);
        Has("Privacy & Security.' >> \"$NOTES\"", create);
        HasNot("--notes ", create);
        HasNot("--generate-notes", create);
    }

    [Fact]
    public void PruneDeletesTheOldPrereleasesAndOnlyWarnsOnFailure()
    {
        string prune = Step(Jobs(Text())["release"], "Prune old prereleases");

        Has("        continue-on-error: true\n", prune);
        Has("*-*)\n", prune);
        Has("if ! TAGS=$(gh release list --limit 1000 --json tagName,isPrerelease", prune);
        Has("echo \"::warning::Could not list the prereleases; nothing pruned.\"", prune);
        Has("| env -u GH_TOKEN sh .github/scripts/old-prereleases.sh \"$RELEASE_VERSION\"", prune);
        Has(
            "gh release delete \"$TAG\" --cleanup-tag --yes || echo \"::warning::Could not delete prerelease $TAG\"",
            prune);
        string[] steps = Steps(Jobs(Text())["release"]);
        Assert.Equal(prune, steps[^1]);
    }

    [Fact]
    public void ActionsArePinnedAndNoShellSeesAnExpressionOrTheToken()
    {
        string text = Text();
        Regex pinned = new(@"^\s*(-\s+)?uses: [A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+@[0-9a-f]{40} # v\d+\.\d+\.\d+$");

        string[] uses = Lines(text).Where(line => UsesLine.IsMatch(line)).ToArray();
        Assert.NotEmpty(uses);
        foreach (string line in uses)
        {
            Assert.Matches(pinned, line);
        }

        // ci.yml has each pin once per job (job 888), the same in each.
        string ci = RepoFiles.ReadText(".github", "workflows", "ci.yml");
        Assert.Equal(
            Shas(ci, "actions/checkout").Distinct().Single(), Shas(text, "actions/checkout").Distinct().Single());
        Assert.Equal(
            Shas(ci, "actions/setup-dotnet").Distinct().Single(),
            Shas(text, "actions/setup-dotnet").Distinct().Single());

        foreach (string step in Jobs(text).Values.SelectMany(Steps))
        {
            if (step.Contains("uses: actions/checkout@", StringComparison.Ordinal))
            {
                Has("          persist-credentials: false\n", step);
            }
        }

        string[] runs = RunBlocks(text);
        Assert.NotEmpty(runs);
        foreach (string run in runs)
        {
            HasNot("${{", run);
        }

        Assert.Equal(2, Regex.Matches(text, "GH_TOKEN:").Count);
        Assert.Equal(3, Regex.Matches(text, "GH_TOKEN").Count);
        string release = Jobs(text)["release"];
        foreach (string name in new[] { "Create the GitHub release", "Prune old prereleases" })
        {
            string step = Step(release, name);
            string env = step[step.IndexOf("        env:\n", StringComparison.Ordinal)..step.IndexOf(
                "        run: |",
                StringComparison.Ordinal)];
            Has("          GH_TOKEN: ${{ github.token }}\n", env);
        }

        HasNot("secrets.", text);
    }

    [Fact]
    public void EveryJobHasATimeLimit()
    {
        foreach (KeyValuePair<string, string> job in Jobs(Text()))
        {
            Assert.Matches(new Regex(@"\n    timeout-minutes: \d+\n"), job.Value);
        }
    }

    /// <summary>The SHA-512 nuget.org lists for vpk 1.2.161 (catalog packageHash, as hex).</summary>
    private const string VpkSha512 =
        "359f48f056f0973e1b1cf971bd67862b1dd35c21147f801d3c78541e2769a603"
        + "3708a56dd5b1801c7add0630a36344b5ba892997ad2f03cf3dc00ccedbf8b19b";

    // Job 716 (AC-11): vpk at the Velopack package's exact version, one pack per desktop build, no token, no delta.
    [Fact]
    public void VpkIsInstalledAtTheVelopackPackageVersion()
    {
        string csproj = RepoFiles.ReadText("src", "Verdict.Desktop", "Verdict.Desktop.csproj");
        Match package = Regex.Match(csproj, "<PackageReference Include=\"Velopack\" Version=\"([^\"]+)\" />");
        Assert.True(package.Success, "Verdict.Desktop.csproj has no Velopack package");
        string version = package.Groups[1].Value;
        Assert.Matches(new Regex(@"^\d+\.\d+\.\d+$"), version);

        Dictionary<string, string> jobs = Jobs(Text());
        (string Job, string Tool)[] installs = [("build-macos", "shasum -a 512"), ("build-windows", "sha512sum")];
        foreach ((string name, string tool) in installs)
        {
            string install = Step(jobs[name], "Install vpk");
            Has("          dotnet tool install vpk --version " + version + " --tool-path vpk-tool\n", install);
            Has("          VPK_SHA512: " + VpkSha512 + "\n", install);
            Has(
                "          SUM=$(" + tool + " vpk-tool/.store/vpk/" + version + "/vpk/" + version + "/vpk."
                + version + ".nupkg)\n",
                install);
            Has("          if [ \"${SUM%% *}\" != \"$VPK_SHA512\" ]; then\n", install);
            Assert.True(
                install.IndexOf("SUM=$(", StringComparison.Ordinal)
                < install.IndexOf("exit 1", StringComparison.Ordinal),
                name + ": the hash is checked in the install step, before vpk runs");
        }

        Assert.Equal(2, Regex.Matches(Text(), "dotnet tool install").Count);
        HasNot("vpk", jobs["build-linux"]);
    }

    [Theory]
    [InlineData("build-macos", "osx", "\"$RUNNER_TEMP/pack/verdict-$RELEASE_VERSION-osx-arm64\"", "Verdict.Desktop",
        "osx-arm64")]
    [InlineData("build-windows", "win", "\"pack/verdict-$RELEASE_VERSION-win-x64\"", "Verdict.Desktop.exe",
        "win-x64")]
    public void BuildJobPacksTheUpdateOnItsChannelWithoutTokenOrDelta(
        string name, string os, string packDir, string mainExe, string runtime)
    {
        string job = Jobs(Text())[name];
        string pack = Step(job, "Pack the update");

        Has("          CHANNEL=\"" + os + "\"\n", pack);
        Has("            *-*) CHANNEL=\"develop-" + os + "\" ;;\n", pack);
        Has(
            "vpk-tool/vpk pack --packId VerdictDesktop --packVersion \"$RELEASE_VERSION\" --packDir " + packDir
            + " --mainExe " + mainExe + " --packTitle Verdict --runtime " + runtime
            + " --channel \"$CHANNEL\" --delta None --outputDir vpk-out\n",
            pack);
        Assert.Single(Regex.Matches(job, "vpk-tool/vpk pack "));
        HasNot("--token", job);
        HasNot("GH_TOKEN", job);
        HasNot("github.token", job);

        // The pack comes after the publish it packs, and before the hash step that moves its files into dist/.
        int publish = job.IndexOf("dotnet publish src/Verdict.Desktop", StringComparison.Ordinal);
        int packAt = job.IndexOf("      - name: Pack the update\n", StringComparison.Ordinal);
        int hashAt = job.IndexOf("      - name: Hash the files\n", StringComparison.Ordinal);
        Assert.True(publish >= 0 && publish < packAt && packAt < hashAt, name + ": publish, pack, hash in order");

        Has("\n      vpk_sha256: ${{ steps.hash.outputs.vpk_sha256 }}\n", job);
        string hash = Step(job, "Hash the files");
        Has("VPK=$(sh .github/scripts/vpk-files.sh vpk-out dist)\n", hash);
        Has("echo \"vpk_sha256<<VPK_FILES_END\"\n", hash);
        Has("printf '%s\\n' \"$VPK\"\n", hash);
        Has("echo \"VPK_FILES_END\"\n", hash);
        Has("} >> \"$GITHUB_OUTPUT\"", hash);
    }

    [Fact]
    public void VpkFilesScriptRefusesNamesOutsideTheSafeSet()
    {
        string script = RepoFiles.ReadText(".github", "scripts", "vpk-files.sh");

        Has("export LC_ALL=C\n", script);
        Has("'' | *[!A-Za-z0-9._-]*) fail ", script);
        Has("printf '%s  %s\\n' \"$HASH\" \"$NAME\"", script);
        HasNot("GH_TOKEN", script);
    }

    // Job 716 (AC-12): the release job checks, sums, attests and uploads the vpk files with the seven.
    [Fact]
    public void ReleaseChecksSumsAttestsAndUploadsTheVpkFiles()
    {
        string release = Jobs(Text())["release"];

        string check = Step(release, "Check the downloaded files");
        Has("MACOS_VPK_SHA256: ${{ needs.build-macos.outputs.vpk_sha256 }}", check);
        Has("WINDOWS_VPK_SHA256: ${{ needs.build-windows.outputs.vpk_sha256 }}", check);
        Has("VPK=\"$RUNNER_TEMP/vpk-files\"", check);
        Has("for LIST in \"$MACOS_VPK_SHA256\" \"$WINDOWS_VPK_SHA256\"; do", check);
        Has("if [ -z \"$LIST\" ]; then", check);
        Has("if LC_ALL=C grep -Evx '[0-9a-f]{64}  [A-Za-z0-9._-]+' \"$VPK\" > /dev/null; then", check);
        Has("cut -c67- \"$VPK\"", check);
        Has("| LC_ALL=C sort | uniq -d)", check);
        Has("if [ -n \"$TWICE\" ]; then", check);
        foreach (string file in ReleaseFiles)
        {
            Has("\"" + file.Replace("$RELEASE_VERSION", "$V", StringComparison.Ordinal) + "\"", check);
        }

        Has("SHA256SUMS\n", check);
        Has(
            "while read -r HASH NAME; do\n            check \"$NAME\" \"$HASH\"\n          done < \"$VPK\"\n",
            check);
        int count = check.IndexOf("if [ \"$COUNT\" -ne \"$EXPECTED\" ]; then", StringComparison.Ordinal);
        int twice = check.IndexOf("if [ -n \"$TWICE\" ]; then", StringComparison.Ordinal);
        Assert.True(twice >= 0 && twice < count, "the name check comes before the count check");

        string sums = Step(release, "Checksums");
        Has(
            "while read -r HASH NAME; do\n            set -- \"$@\" \"$NAME\"\n"
            + "          done < \"$RUNNER_TEMP/vpk-files\"\n",
            sums);

        string create = Step(release, "Create the GitHub release");
        Has(
            "while read -r HASH NAME; do\n            set -- \"$@\" \"dist/$NAME\"\n"
            + "          done < \"$RUNNER_TEMP/vpk-files\"\n          gh release create",
            create);
    }

    // Job 1104 (AC-12), job 1155 (AC-4): build-linux packs the five packages after their locked restore, apart from
    // the release files, and reports the hash of each.
    [Fact]
    public void BuildLinuxPacksTheFivePackagesAsAnArtifactOfTheirOwn()
    {
        string linux = Jobs(Text())["build-linux"];

        Has(
            "          set -eu\n"
            + "          dotnet restore src/Verdict.Requests --locked-mode --force\n"
            + "          dotnet restore src/Verdict.DecisionUi --locked-mode --force\n",
            Step(linux, "Restore the packages (locked)"));
        string pack = Step(linux, "Pack the packages");
        Assert.Equal(Packages.Length, Regex.Matches(linux, "dotnet pack ").Count);
        Has("            SUM=$(sha256sum \"package/$2.$RELEASE_VERSION.nupkg\")\n", pack);
        Has("            echo \"$1_package_sha256=${SUM%% *}\" >> \"$GITHUB_OUTPUT\"\n", pack);
        foreach (string id in Packages)
        {
            string name = id["Verdict.".Length..].ToLowerInvariant();
            Has(
                $"          dotnet pack src/{id} --no-restore -c Release -p:Version=\"$RELEASE_VERSION\" -o package\n",
                pack);
            Has($"          report {name} {id}\n", pack);
            Has(
                $"\n      {name}_package_sha256: ${{{{ steps.packages.outputs.{name}_package_sha256 }}}}\n", linux);
        }

        string upload = Step(linux, "Upload the packages");
        Has("          name: nuget-packages\n          path: package/\n", upload);
        Has("          pattern: build-*\n", Step(Jobs(Text())["release"], "Download the build artifacts"));
    }

    // Job 1104 (AC-12), job 1155 (AC-4): publish-package runs after the release, builds nothing, and pushes only the
    // five packages whose hashes build-linux reported, each after the ones it depends on.
    [Fact]
    public void PublishPackageBuildsNothingAndPushesOnlyTheCheckedPackages()
    {
        string job = Jobs(Text())["publish-package"];

        Has("\n    needs: [version, build-linux, release]\n", job);
        Has(SkipCheck, job);
        foreach (string forbidden in new[]
        {
            "actions/checkout", "dotnet build", "dotnet pack", "dotnet restore", "dotnet run", "dotnet publish",
            ".github/scripts",
        })
        {
            HasNot(forbidden, job);
        }

        string check = Step(job, "Check the package");
        Has("COUNT=$(find package -mindepth 1 | wc -l)\n          if [ \"$COUNT\" -ne 5 ]; then", check);
        Has("            FILE=\"package/$1.$RELEASE_VERSION.nupkg\"\n", check);
        Has("            if [ ! -f \"$FILE\" ] || [ -L \"$FILE\" ]; then", check);
        Has("'' | *[!0-9a-f]*)", check);
        Has("if [ \"${#2}\" -ne 64 ]; then", check);
        Has("if [ \"${ACTUAL%% *}\" != \"$2\" ]; then", check);
        Assert.Equal(5, Regex.Matches(check, "exit 1\n").Count);
        string calls = "";
        string pushes = "";
        foreach (string id in Packages)
        {
            string name = id["Verdict.".Length..].ToLowerInvariant();
            string variable = name.ToUpperInvariant() + "_SHA256";
            Has($"          {variable}: ${{{{ needs.build-linux.outputs.{name}_package_sha256 }}}}\n", check);
            calls += $"          check {id} \"${variable}\"\n";
            pushes += $"          dotnet nuget push \"package/{id}.$RELEASE_VERSION.nupkg\" --source github "
                + "--configfile \"$CONFIG_DIR/nuget.config\" --skip-duplicate\n";
        }

        Has("          }\n" + calls, check);
        Assert.Equal(
            ["Set up .NET", "Download the package", "Check the package", "Attest build provenance",
                "Push to GitHub Packages"],
            Steps(job).Select(step => step["      - name: ".Length..step.IndexOf('\n')]));
        Has("          subject-path: package/*.nupkg\n", Step(job, "Attest build provenance"));

        string push = Step(job, "Push to GitHub Packages");
        Has("          EOF\n" + pushes, push);
        Assert.Equal(Packages.Length, Regex.Matches(job, "dotnet nuget push ").Count);
    }

    // Job 1104 (AC-12), job 1155 (AC-4): the feed may list a new version only after a moment, so the restores are
    // tried at most ten times together; then both hosts run.
    [Fact]
    public void CheckPackageRestoresThePublishedVersionWithABoundedRetryAndRunsTheHosts()
    {
        string job = Jobs(Text())["check-package"];

        Has("\n    needs: [version, publish-package]\n", job);
        Has(SkipCheck, job);
        string restore = Step(job, "Restore the package from the feed");
        Assert.Single(Regex.Matches(restore, "TRY=1\n"));
        foreach ((string host, string property) in new[]
        {
            ("tests/PackageHost", "DecisionUiVersion"), ("tests/RequestHost", "RequestsVersion"),
        })
        {
            Has(
                $"until dotnet restore {host} --no-cache --configfile \"$CONFIG_DIR/nuget.config\" "
                + $"-p:{property}=\"$RELEASE_VERSION\"; do\n            if [ \"$TRY\" -ge 10 ]; then\n",
                restore);
        }

        Has(
            "              <packageSource key=\"github\">\n"
            + string.Concat(Packages.Select(id => $"                <package pattern=\"{id}\" />\n"))
            + "              </packageSource>\n",
            restore);
        string show = Step(job, "Show the screen");
        Has("dotnet build tests/PackageHost --no-restore ", show);
        Has("dotnet run --project tests/PackageHost --no-build ", show);
        HasNot("PACKAGES_TOKEN", show);
        string answer = Step(job, "Receive and answer a request");
        Has("dotnet build tests/RequestHost --no-restore ", answer);
        Has("dotnet run --project tests/RequestHost --no-build ", answer);
        HasNot("PACKAGES_TOKEN", answer);
    }

    // Job 1104 (AC-12): the token is in the env of the two feed steps only; the config names just the variable.
    [Fact]
    public void ThePackageTokenIsOnlyInAStepsEnvAndNeverAnArgument()
    {
        string text = Text();
        Dictionary<string, string> jobs = Jobs(text);
        string[] steps =
        [
            Step(jobs["publish-package"], "Push to GitHub Packages"),
            Step(jobs["check-package"], "Restore the package from the feed"),
        ];

        foreach (string step in steps)
        {
            Has("        env:\n          PACKAGES_TOKEN: ${{ github.token }}\n        run: |\n", step);
            Has("          CONFIG_DIR=\"$RUNNER_TEMP/", step);
            Has("          cat > \"$CONFIG_DIR/nuget.config\" <<'EOF'\n", step);
            Has("<add key=\"ClearTextPassword\" value=\"%PACKAGES_TOKEN%\" />", step);
            Has("value=\"https://nuget.pkg.github.com/nothisisnotdaniel/index.json\"", step);
            Assert.Equal(2, Regex.Matches(step, "PACKAGES_TOKEN").Count);
        }

        Assert.Equal(4, Regex.Matches(text, "PACKAGES_TOKEN").Count);
        Assert.Equal(4, Regex.Matches(text, Regex.Escape("${{ github.token }}")).Count);
        HasNot("--api-key", text);
        HasNot("--password", text);
    }

    [Fact]
    public void ReleaseDocExistsAndIsLinked()
    {
        string doc = RepoFiles.ReadText("docs", "release.md");
        foreach (string topic in new[] { "not signed", "gh attestation verify", "SHA256SUMS", "-develop." })
        {
            Has(topic, doc);
        }

        string conventions = RepoFiles.ReadText("CLAUDE.md");
        Has("(docs/release.md)", Section(conventions, "## Docs"));

        string ci = RepoFiles.ReadText("docs", "ci.md");
        Has("(release.md)", ci);
        HasNot("develop prerelease", ci);
        HasNot("backlog-only", ci);
    }

    private static void Has(string expected, string text)
    {
        Assert.Contains(expected, text, StringComparison.Ordinal);
    }

    private static void HasNot(string unexpected, string text)
    {
        Assert.DoesNotContain(unexpected, text, StringComparison.Ordinal);
    }

    private static string Text()
    {
        return RepoFiles.ReadText(".github", "workflows", "release.yml");
    }

    private static string[] Shas(string text, string action)
    {
        return Regex.Matches(text, "uses: " + Regex.Escape(action) + "@([0-9a-f]{40}) ")
            .Select(match => match.Groups[1].Value)
            .ToArray();
    }

    /// <summary>Each job under jobs:, from its "  name:" line up to the next job, by name, in file order.</summary>
    private static Dictionary<string, string> Jobs(string text)
    {
        string[] lines = Lines(text);
        int start = Array.IndexOf(lines, "jobs:");
        Assert.True(start >= 0, "no jobs:");
        Dictionary<string, string> jobs = [];
        string? name = null;
        List<string> body = [];
        foreach (string line in lines.Skip(start + 1))
        {
            Match header = Regex.Match(line, @"^  ([A-Za-z0-9_-]+):$");
            if (header.Success)
            {
                if (name is not null)
                {
                    jobs.Add(name, string.Join("\n", body) + "\n");
                }

                name = header.Groups[1].Value;
                body = [line];
            }
            else if (name is not null && !line.StartsWith("  #", StringComparison.Ordinal))
            {
                body.Add(line);
            }
        }

        if (name is not null)
        {
            jobs.Add(name, string.Join("\n", body) + "\n");
        }

        return jobs;
    }

    /// <summary>The job's steps, each from its "      - name:" line up to the next step.</summary>
    private static string[] Steps(string job)
    {
        int first = job.IndexOf("\n      - name: ");
        Assert.True(first >= 0, "a job without steps");
        string[] parts = job[(first + 1)..].Split("\n      - name: ");
        return parts.Select((part, index) => index == 0 ? part : "      - name: " + part).ToArray();
    }

    private static string Step(string job, string name)
    {
        string[] matches = Steps(job)
            .Where(step => step.StartsWith("      - name: " + name + "\n", StringComparison.Ordinal))
            .ToArray();
        Assert.Single(matches);
        return matches[0];
    }

    /// <summary>The text of every run: value: the one line, or the indented lines of a block under "run: |".</summary>
    private static string[] RunBlocks(string text)
    {
        string[] lines = Lines(text);
        List<string> blocks = [];
        for (int i = 0; i < lines.Length; i++)
        {
            Match match = RunLine.Match(lines[i]);
            if (!match.Success)
            {
                continue;
            }

            string value = match.Groups[3].Value.Trim();
            if (value != "|")
            {
                blocks.Add(value);
                continue;
            }

            int indent = match.Groups[1].Value.Length;
            List<string> block = [];
            int j = i + 1;
            while (j < lines.Length && (lines[j].Trim().Length == 0 || Indent(lines[j]) > indent))
            {
                block.Add(lines[j]);
                j++;
            }

            blocks.Add(string.Join("\n", block));
        }

        return blocks.ToArray();
    }

    private static int Indent(string line)
    {
        return line.Length - line.TrimStart(' ').Length;
    }

    /// <summary>The lines under a key (or heading) up to the next line at the same or a lower indent.</summary>
    private static string Section(string text, string header)
    {
        string[] lines = Lines(text);
        int start = Array.IndexOf(lines, header);
        Assert.True(start >= 0, $"no {header}");
        int indent = Indent(header);
        string[] body = lines
            .Skip(start + 1)
            .TakeWhile(line =>
                line.Length == 0 || Indent(line) > indent || line.StartsWith("- ", StringComparison.Ordinal))
            .Where(line => line.Length > 0)
            .ToArray();
        return string.Join("\n", body);
    }

    private static string[] Lines(string text)
    {
        return text.Split('\n');
    }
}
