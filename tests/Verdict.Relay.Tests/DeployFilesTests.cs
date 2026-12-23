using System.Text.Json;
using System.Text.RegularExpressions;
using Verdict.Core.Tests;

namespace Verdict.Relay.Tests;

/// <summary>
/// Job 830: the committed Docker files work as written. The image's relay listens beyond its container and can
/// write its data folder, and deploy/relay/work/ puts it behind Caddy with the company certificate on 443. Docker is
/// not on the build machine, so these tests parse the files.
/// </summary>
public sealed class DeployFilesTests
{
    [Fact]
    public void ImageSetsTheUnprefixedUrlsAndAppSettingsKeepsLoopback()
    {
        string[] stage = FinalStage();

        Assert.Contains(stage, line => Regex.IsMatch(line, @"^ENV\s+Urls=http://0\.0\.0\.0:5480(\s|$)"));
        Assert.DoesNotContain(
            Lines(RepoFiles.ReadText("deploy", "relay", "Dockerfile")),
            line => line.Contains("ASPNETCORE_URLS", StringComparison.Ordinal));

        using JsonDocument settings = JsonDocument.Parse(
            RepoFiles.ReadText("src", "Verdict.Relay", "appsettings.json"));
        Assert.Equal("http://127.0.0.1:5480", settings.RootElement.GetProperty("Urls").GetString());
    }

    [Fact]
    public void ImageCreatesTheDataFolderForTheAppUserBeforeVolumeAndUser()
    {
        string[] stage = FinalStage();

        int run = Array.FindIndex(
            stage,
            line => line.StartsWith("RUN ", StringComparison.Ordinal)
                && Regex.IsMatch(line, @"mkdir -p /data(\s|$)")
                && line.Contains("chown $APP_UID:$APP_UID /data", StringComparison.Ordinal));
        int volume = Array.IndexOf(stage, "VOLUME [\"/data\"]");
        int user = Array.IndexOf(stage, "USER $APP_UID");

        Assert.True(run >= 0, "no RUN mkdir -p /data && chown $APP_UID:$APP_UID /data in the final stage");
        Assert.True(volume >= 0, "no VOLUME [\"/data\"] in the final stage");
        Assert.True(user >= 0, "no USER $APP_UID in the final stage");
        Assert.True(run < volume, "the data folder RUN comes after VOLUME");
        Assert.True(run < user, "the data folder RUN comes after USER");
    }

    [Fact]
    public void WorkRelayServiceListensOnLoopbackAndPublishesOnly443()
    {
        string text = WorkFile("compose.yaml");
        Dictionary<string, string[]> services = Services(text);

        Assert.Equal(["relay", "https"], services.Keys.ToArray());
        string[] relay = services["relay"];
        foreach (string expected in new[]
        {
            "      context: ../../..",
            "      dockerfile: deploy/relay/Dockerfile",
            "      Urls: \"http://127.0.0.1:5480\"",
            "      Relay__TrustForwardedFor: \"true\"",
            "      Relay__UpdatesEnabled: \"false\"",
            "      - ./data:/data",
        })
        {
            Assert.Contains(expected, relay);
        }

        Assert.Equal(["      - \"443:443\""], Block(relay, "    ports:"));
        Assert.DoesNotContain(Lines(text), line => line.Contains("5480:", StringComparison.Ordinal));
    }

    [Fact]
    public void WorkHttpsServiceIsCaddyInTheRelaysNetworkWithReadOnlyMounts()
    {
        Dictionary<string, string[]> services = Services(WorkFile("compose.yaml"));

        string[] https = services["https"];
        foreach (string expected in new[]
        {
            "    image: caddy:2",
            "    network_mode: \"service:relay\"",
            "      RELAY_HOST: ${RELAY_HOST}",
            "      - ./Caddyfile:/etc/caddy/Caddyfile:ro",
            "      - ./certs:/certs:ro",
        })
        {
            Assert.Contains(expected, https);
        }

        Assert.DoesNotContain(https, line => line.TrimStart().StartsWith("ports:", StringComparison.Ordinal));
        Assert.Single(
            services.Values,
            lines => lines.Any(line => line.TrimStart().StartsWith("ports:", StringComparison.Ordinal)));
    }

    [Fact]
    public void WorkCaddyfileUsesTheCompanyCertificateAndForwardsUnchanged()
    {
        string[] lines = Lines(WorkFile("Caddyfile"))
            .Where(line => line.Trim().Length > 0 && !line.TrimStart().StartsWith('#'))
            .ToArray();

        int global = Array.IndexOf(lines, "{");
        int site = Array.IndexOf(lines, "{$RELAY_HOST} {");
        Assert.Equal(0, global);
        Assert.True(site > global, "no site {$RELAY_HOST} after the global block");

        string[] globalBlock = lines[1..Array.IndexOf(lines, "}")];
        Assert.Contains("\tauto_https disable_redirects", globalBlock);
        Assert.Contains("\tadmin off", globalBlock);

        string[] siteBlock = lines[(site + 1)..];
        Assert.Contains("\ttls /certs/relay.crt /certs/relay.key", siteBlock);
        Assert.Contains("\treverse_proxy 127.0.0.1:5480", siteBlock);
        Assert.DoesNotContain(
            lines,
            line => Regex.IsMatch(line, @"^\s*(rewrite|uri|handle_path|strip_prefix)\b")
                || Regex.IsMatch(line, @"reverse_proxy\s+\S+/"));
    }

    [Fact]
    public void WorkEnvExampleHoldsOneRelayHost()
    {
        string[] hosts = Lines(WorkFile(".env.example"))
            .Where(line => line.StartsWith("RELAY_HOST=", StringComparison.Ordinal))
            .ToArray();

        string host = Assert.Single(hosts);
        Assert.Matches(@"^RELAY_HOST=[a-z0-9-]+(\.[a-z0-9-]+)+$", host);
    }

    [Fact]
    public void WorkDocSaysUntestedExplainsTheSharedNetworkAndIsLinked()
    {
        string doc = RepoFiles.ReadText("docs", "relay-work.md");

        Assert.Contains("untested", doc, StringComparison.Ordinal);
        Assert.Contains("network_mode", doc, StringComparison.Ordinal);
        Assert.Contains("loopback", doc, StringComparison.Ordinal);
        Assert.Contains("(relay-work.md)", RepoFiles.ReadText("docs", "relay.md"), StringComparison.Ordinal);
        Assert.Contains("(docs/relay-work.md)", RepoFiles.ReadText("CLAUDE.md"), StringComparison.Ordinal);
    }

    private static string WorkFile(string name)
    {
        return RepoFiles.ReadText("deploy", "relay", "work", name);
    }

    private static string[] Lines(string text)
    {
        return text.Split('\n');
    }

    /// <summary>The Dockerfile's lines from its last FROM on, with continuation lines joined.</summary>
    private static string[] FinalStage()
    {
        List<string> joined = [];
        string pending = "";
        foreach (string line in Lines(RepoFiles.ReadText("deploy", "relay", "Dockerfile")))
        {
            string trimmed = line.Trim();
            if (pending.Length == 0 && (trimmed.Length == 0 || trimmed.StartsWith('#')))
            {
                continue;
            }

            if (trimmed.EndsWith('\\'))
            {
                pending += trimmed[..^1].TrimEnd() + " ";
                continue;
            }

            joined.Add(pending + trimmed);
            pending = "";
        }

        int last = joined.FindLastIndex(line => line.StartsWith("FROM ", StringComparison.Ordinal));
        Assert.True(last >= 0, "no FROM in the Dockerfile");
        return joined.Skip(last).ToArray();
    }

    /// <summary>The services of a compose file by name, each its lines without comments.</summary>
    private static Dictionary<string, string[]> Services(string text)
    {
        string[] lines = Lines(text);
        int start = Array.IndexOf(lines, "services:");
        Assert.True(start >= 0, "no services:");
        Dictionary<string, string[]> services = [];
        string? name = null;
        List<string> body = [];
        foreach (string line in lines.Skip(start + 1))
        {
            if (line.Length > 0 && !char.IsWhiteSpace(line[0]))
            {
                break;
            }

            Match header = Regex.Match(line, @"^  ([A-Za-z0-9_-]+):$");
            if (header.Success)
            {
                if (name is not null)
                {
                    services.Add(name, [.. body]);
                }

                name = header.Groups[1].Value;
                body = [];
            }
            else if (name is not null && line.Trim().Length > 0 && !line.TrimStart().StartsWith('#'))
            {
                body.Add(line);
            }
        }

        if (name is not null)
        {
            services.Add(name, [.. body]);
        }

        return services;
    }

    /// <summary>The lines under a key, up to the next line that is indented no deeper than the key.</summary>
    private static string[] Block(string[] lines, string key)
    {
        int start = Array.IndexOf(lines, key);
        Assert.True(start >= 0, $"no {key.Trim()}");
        int indent = key.Length - key.TrimStart().Length;
        return lines.Skip(start + 1)
            .TakeWhile(line => line.Length - line.TrimStart().Length > indent)
            .ToArray();
    }
}
