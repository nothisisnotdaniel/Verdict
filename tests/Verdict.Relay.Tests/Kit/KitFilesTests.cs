using System.Text.Json;
using System.Text.RegularExpressions;
using Verdict.Core.Tests;

namespace Verdict.Relay.Tests.Kit;

/// <summary>Job 1049: what the kit's other files say, and the guide followed on the fake host.</summary>
public sealed class KitFilesTests
{
    [Fact]
    public void Updater_KnowsNothingAboutTheSetup()
    {
        Assert.DoesNotContain("tailscale", Read("updater.sh"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"$kit/check.sh\"", Read("updater.sh"), StringComparison.Ordinal);
    }

    [Fact]
    public void Compose_KeepsTheRelayBehindTailscale()
    {
        string compose = Read("compose.yaml");
        Assert.Contains("network_mode: \"service:tailscale\"", compose, StringComparison.Ordinal);
        Assert.Contains("image: \"localhost/verdict-relay:${VERDICT_TAG:?", compose, StringComparison.Ordinal);
        Assert.Contains("pull_policy: never", compose, StringComparison.Ordinal);
        Assert.Matches("Urls: \"?http://127\\.0\\.0\\.1:5480\"?\n", compose);
        Assert.Matches("Relay__TrustForwardedFor: \"true\"\n", compose);
        Assert.Matches("Relay__UpdatesEnabled: \"false\"\n", compose);
        Assert.Matches("Relay__HostNames__0: \"?\\$\\{RELAY_HOST:\\?[^\n]*\n", compose);
        Assert.DoesNotMatch("(?m)^\\s*(ports|build):", compose);
    }

    [Fact]
    public void ServeConfig_SendsHttpsToTheRelay()
    {
        using JsonDocument serve = JsonDocument.Parse(Read("tailscale", "serve.json"));
        Assert.True(serve.RootElement.GetProperty("TCP").GetProperty("443").GetProperty("HTTPS").GetBoolean());
        JsonProperty web = Assert.Single(serve.RootElement.GetProperty("Web").EnumerateObject());
        Assert.Equal("${TS_CERT_DOMAIN}:443", web.Name);
        Assert.Equal(
            "http://127.0.0.1:5480",
            web.Value.GetProperty("Handlers").GetProperty("/").GetProperty("Proxy").GetString());
        Assert.DoesNotContain("AllowFunnel", Read("tailscale", "serve.json"), StringComparison.Ordinal);
    }

    [Fact]
    public void Dockerfile_UsesTheReleasedProgram()
    {
        string dockerfile = Read("image", "Dockerfile");
        Assert.Contains("FROM mcr.microsoft.com/dotnet/runtime-deps:10.0\n", dockerfile, StringComparison.Ordinal);
        Assert.Contains("Relay__DataFolder=/data", dockerfile, StringComparison.Ordinal);
        Assert.Contains("Relay__BackupFolder=/data/backups", dockerfile, StringComparison.Ordinal);
        Assert.Contains("\"--health-check\"", dockerfile, StringComparison.Ordinal);
        Assert.Contains("USER $APP_UID\n", dockerfile, StringComparison.Ordinal);
        Assert.DoesNotContain("dotnet publish", dockerfile, StringComparison.Ordinal);
    }

    [Fact]
    public void Kit_HoldsNoSecretAndOnlyExampleNames()
    {
        Assert.Contains("\nTS_AUTHKEY=\n", Read(".env.example"), StringComparison.Ordinal);
        Assert.Contains("\nVERDICT_TAG=\n", Read(".env.example"), StringComparison.Ordinal);
        string folder = RepoFiles.PathOf("deploy", "relay", "kit");
        foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
        {
            string text = File.ReadAllText(file);
            Assert.DoesNotContain("tskey-", text, StringComparison.Ordinal);
            foreach (Match name in Regex.Matches(text, "([A-Za-z0-9-]+)\\.ts\\.net"))
            {
                Assert.Equal("example", name.Groups[1].Value);
            }
        }
    }

    [Fact]
    public void Updater_AsksForTheNamesTheReleaseHas()
    {
        string workflow = RepoFiles.ReadText(".github", "workflows", "release.yml");
        Assert.Contains("\"dist/verdict-relay-$RELEASE_VERSION-linux-x64.tar.gz\"", workflow, StringComparison.Ordinal);
        Assert.Contains(
            "\"dist/verdict-relay-$RELEASE_VERSION-linux-arm64.tar.gz\"", workflow, StringComparison.Ordinal);
        Assert.Contains("\"dist/verdict-relay-docker-$RELEASE_VERSION.tar.gz\"", workflow, StringComparison.Ordinal);
        Assert.Contains(
            "relay=verdict-relay-$version-$1 hosting=verdict-relay-docker-$version",
            Read("updater.sh"),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SHA256SUMS | sha256sum -c -")]
    [InlineData("**MagicDNS** and **HTTPS Certificates**")]
    [InlineData("**auth key**")]
    [InlineData("Empty `TS_AUTHKEY=` in `.env`")]
    [InlineData("chmod 600 .env")]
    [InlineData("curl https://<RELAY_HOST>/health")]
    [InlineData("It must answer `ok`")]
    [InlineData("touch state/paused")]
    [InlineData("may stay stopped until the pause ends")]
    [InlineData("state/updater.log")]
    [InlineData("UPDATE_FAILED_COMMAND")]
    [InlineData("can run code on this host")]
    [InlineData("docker compose stop relay")]
    public void Guide_Covers(string text)
    {
        Assert.Contains(text, Read("README.md"), StringComparison.Ordinal);
    }

    [Fact]
    public void Docs_DescribeTheKit()
    {
        Assert.Contains("\n## Hosting kit\n", RepoFiles.ReadText("docs", "relay.md"), StringComparison.Ordinal);
        Assert.Contains(
            "verdict-relay-docker-<version>.tar.gz",
            RepoFiles.ReadText("docs", "release.md"),
            StringComparison.Ordinal);
    }

    [UnixFact]
    public void Guide_TakesANewHostToAHealthyRelay()
    {
        using KitRig rig = new();
        rig.Release("v0.2.0");
        Directory.Delete(rig.Kit, recursive: true);
        string[] blocks = Regex.Matches(Read("README.md"), "```sh\n(.*?)```", RegexOptions.Singleline)
            .Select(block => block.Groups[1].Value)
            .ToArray();
        Assert.Equal(4, blocks.Length);
        string commands = string.Concat(blocks);
        Assert.Contains("VERSION=X.Y.Z\n", commands, StringComparison.Ordinal);
        Assert.Contains("nano .env\n", commands, StringComparison.Ordinal);
        string filled = commands
            .Replace("VERSION=X.Y.Z\n", "VERSION=0.2.0\n", StringComparison.Ordinal)
            .Replace(
                "nano .env\n",
                $"sed -i.old 's/^RELAY_HOST=.*/RELAY_HOST={KitRig.Host}/' .env\n",
                StringComparison.Ordinal);

        // macOS had no sha256sum for long; a Linux host has it.
        RunResult result = rig.Shell(
            "set -e -o pipefail\n"
            + "command -v sha256sum >/dev/null || sha256sum() { shasum -a 256 \"$@\"; }\n" + filled);

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Contains("verdict-relay-docker-0.2.0.tar.gz: OK\n", result.Output, StringComparison.Ordinal);
        Assert.Equal("v0.2.0", rig.Tag);
        Assert.Equal("v0.2.0", rig.RunningVersion);
        Assert.Equal("healthy", rig.FakeText("relay.health"));
        Assert.Contains("/verdict-relay/updater.sh >/dev/null", rig.FakeText("crontab"), StringComparison.Ordinal);
    }

    [UnixFact]
    public void Guide_UnpacksNothingWhenTheChecksumFails()
    {
        using KitRig rig = new();
        rig.Release("v0.2.0");
        rig.WriteSums("v0.2.0", sums => Regex.Replace(sums, "[0-9a-f]{64}", new string('0', 64)));
        Directory.Delete(rig.Kit, recursive: true);
        string download = Regex.Match(Read("README.md"), "```sh\n(.*?)```", RegexOptions.Singleline).Groups[1].Value
            .Replace("VERSION=X.Y.Z\n", "VERSION=0.2.0\n", StringComparison.Ordinal);

        // As pasted into a terminal: without "set -e".
        RunResult result = rig.Shell(
            "command -v sha256sum >/dev/null || sha256sum() { shasum -a 256 \"$@\"; }\n" + download);

        Assert.Contains("FAILED", result.Output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(rig.Kit));
        Assert.False(Directory.Exists(Path.Combine(rig.Home, "verdict-relay-docker-0.2.0")));
    }

    private static string Read(params string[] parts)
    {
        return RepoFiles.ReadText(["deploy", "relay", "kit", .. parts]);
    }
}
