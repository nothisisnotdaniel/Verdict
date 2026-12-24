using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Verdict.Core.Outputs;
using Verdict.Outputs;
using Verdict.Tests.Shared;

namespace Verdict.Core.Tests.Outputs;

/// <summary>Job 900: at most <see cref="WebhookChannel.MaxProxyClients"/> per-proxy clients. Every test owns its
/// client set (the internal overloads the public constructor and <c>ClientFor</c> call), so the process-wide set,
/// shared by other tests, is never filled. Proxy URLs end in <c>.invalid</c>; only AC-6 sends a request, to a
/// proxy on 127.0.0.1, port 0.</summary>
public sealed class WebhookProxyLimitTests : IDisposable
{
    private const string Secret = "s3cret-s3cret-s3cret-s3cret-0900";
    private const string HookUrl = "https://webhook.invalid/hook";

    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("verdict-proxy-limit-");
    private readonly FakeTimeProvider clock = new(Requests.Start);

    public WebhookProxyLimitTests()
    {
        SecretFile = Path.Combine(temp.FullName, "webhook.secret");
        File.WriteAllText(SecretFile, Secret + "\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(SecretFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private string SecretFile { get; }

    public void Dispose()
    {
        TempFolders.Delete(temp.FullName);
    }

    // AC-1, AC-7
    [Fact]
    public void ChannelsUpToTheLimitEachGetAClientAndTheNextNewProxyIsRefused()
    {
        Dictionary<string, HttpClient> clients = new(StringComparer.Ordinal);
        List<HttpClient> taken = [];
        for (int i = 0; i < WebhookChannel.MaxProxyClients; i++)
        {
            Uri proxy = Proxy(i);
            HttpClient client = Channel(proxy, clients).Client;
            Assert.DoesNotContain(taken, other => ReferenceEquals(other, client));
            taken.Add(client);
            Assert.Same(client, clients[proxy.AbsoluteUri]);
        }

        Assert.Equal(16, WebhookChannel.MaxProxyClients);
        Assert.Equal(WebhookChannel.MaxProxyClients, clients.Count);

        ArgumentException error = Assert.Throws<ArgumentException>(
            () => Channel(Proxy(WebhookChannel.MaxProxyClients), clients));

        Assert.Equal(WebhookChannel.ProxyLimit, error.Message);
        Assert.Equal(WebhookChannel.MaxProxyClients, clients.Count);
        Assert.False(clients.ContainsKey(Proxy(WebhookChannel.MaxProxyClients).AbsoluteUri));
        Assert.Throws<ArgumentException>(
            () => WebhookChannel.ClientFor(Proxy(99), clients, WebhookChannel.MaxProxyClients));
        Assert.Equal(WebhookChannel.MaxProxyClients, clients.Count);
    }

    // AC-2, AC-7
    [Fact]
    public void AKnownProxyKeepsItsClientAndNoProxyIsNeverRefusedAtTheLimit()
    {
        Dictionary<string, HttpClient> clients = Full();
        HttpClient first = clients[Proxy(0).AbsoluteUri];

        Assert.Same(first, Channel(Proxy(0), clients).Client);
        Assert.Same(first, Channel(new Uri("HTTP://Proxy-0.INVALID:3128/"), clients).Client);
        Assert.Same(first, WebhookChannel.ClientFor(Proxy(0), clients, WebhookChannel.MaxProxyClients));
        Assert.Same(WebhookChannel.ClientFor(null), Channel(null, clients).Client);
        Assert.Same(WebhookChannel.ClientFor(null),
            WebhookChannel.ClientFor(null, clients, WebhookChannel.MaxProxyClients));
        Assert.Equal(WebhookChannel.MaxProxyClients, clients.Count);
    }

    // AC-7: a channel without a proxy never counts, even many of them.
    [Fact]
    public void ChannelsWithoutAProxyNeverCountTowardsTheLimit()
    {
        Dictionary<string, HttpClient> clients = new(StringComparer.Ordinal);
        for (int i = 0; i < WebhookChannel.MaxProxyClients * 2; i++)
        {
            Assert.Same(WebhookChannel.ClientFor(null), Channel(null, clients).Client);
        }

        Assert.Empty(clients);
        for (int i = 0; i < WebhookChannel.MaxProxyClients; i++)
        {
            Channel(Proxy(i), clients);
        }

        Assert.Equal(WebhookChannel.MaxProxyClients, clients.Count);
    }

    // AC-5
    [Fact]
    public void TheRefusalIsAFixedTextThatNamesTheLimitAndNoConfigText()
    {
        Dictionary<string, HttpClient> clients = Full();
        Uri proxy = new("http://secret-proxy.invalid:4711");
        WebhookChannelConfig config = new("my-hook-name", new Uri(HookUrl), SecretFile, proxy);

        ArgumentException error = Assert.Throws<ArgumentException>(
            () => new WebhookChannel(config, clock, clients, WebhookChannel.MaxProxyClients));

        Assert.Equal(WebhookChannel.ProxyLimit, error.Message);
        Assert.Equal("At most 16 different webhook proxies can be used.", WebhookChannel.ProxyLimit);
        Assert.Contains(
            WebhookChannel.MaxProxyClients.ToString(CultureInfo.InvariantCulture), error.Message,
            StringComparison.Ordinal);
        Assert.Null(error.ParamName);
        foreach (string hidden in new[]
        {
            proxy.AbsoluteUri, proxy.Host, "4711", "secret-proxy", HookUrl, "webhook.invalid", "my-hook-name",
            SecretFile, Secret,
        })
        {
            Assert.DoesNotContain(hidden, error.Message, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(WebhookChannel.MaxProxyClients, clients.Count);
    }

    // AC-5: the public constructor takes the same path, on the process-wide set (only proxies already in it or
    // none, so the shared set never grows here).
    [Fact]
    public void ThePublicConstructorUsesTheProcessWideSet()
    {
        WebhookChannelConfig direct = new("hook", new Uri(HookUrl), SecretFile);

        Assert.Same(WebhookChannel.ClientFor(null), new WebhookChannel(direct, clock).Client);
        string source = Regex.Replace(
            RepoFiles.ReadText("src", "Verdict.Outputs", "WebhookChannel.cs"), @"\s+", " ");
        Assert.Contains(
            "public WebhookChannel(WebhookChannelConfig config, TimeProvider time) "
            + ": this(config, time, ProxyClients, MaxProxyClients)",
            source,
            StringComparison.Ordinal);
        Assert.Contains("return ClientFor(proxy, ProxyClients, MaxProxyClients);", source, StringComparison.Ordinal);
    }

    // AC-6
    [Fact]
    public async Task NoClientIsDroppedAndAClientTakenBeforeTheLimitStillSends()
    {
        await using LoopbackConnectProxy proxy = LoopbackConnectProxy.Answering(HttpStatusCode.BadGateway);
        Dictionary<string, HttpClient> clients = new(StringComparer.Ordinal);
        WebhookChannel early = Channel(proxy.Address, clients);
        int count = clients.Count;
        for (int i = 1; i < WebhookChannel.MaxProxyClients; i++)
        {
            Channel(Proxy(i), clients);
            Assert.True(clients.Count >= count);
            count = clients.Count;
        }

        Dictionary<string, HttpClient> before = new(clients, StringComparer.Ordinal);
        Assert.Throws<ArgumentException>(() => Channel(Proxy(WebhookChannel.MaxProxyClients), clients));
        Assert.Equal(before, clients);

        PublishResult result = await early.PublishAsync(Records.Decided(), CancellationToken.None)
            .WaitAsync(Waits.BackgroundWorkLimit);

        Assert.Equal(PublishOutcome.RetryLater, result.Outcome);
        Assert.Equal(WebhookChannel.ProxyRefused, result.Error);
        Assert.Equal(1, proxy.Connections);
        foreach (HttpClient client in clients.Values)
        {
            // Throws ObjectDisposedException on a disposed client; it has no pending request to cancel.
            client.CancelPendingRequests();
        }
    }

    // AC-3
    [Fact]
    public void TheDocsAndTheDocCommentStateTheLimit()
    {
        string source = Regex.Replace(
            RepoFiles.ReadText("src", "Verdict.Outputs", "WebhookChannel.cs"), @"\s+(///\s*)?", " ");
        string docs = Regex.Replace(RepoFiles.ReadText("docs", "outputs.md"), @"\s+", " ");

        Assert.Contains("up to <see cref=\"MaxProxyClients\"/> (16)", source, StringComparison.Ordinal);
        Assert.Contains("No client is ever removed or disposed", source, StringComparison.Ordinal);
        Assert.Contains("its constructor throws <see cref=\"ArgumentException\"/> with <see cref=\"ProxyLimit\"/>",
            source, StringComparison.Ordinal);
        Assert.Contains("at most 16 of them (`WebhookChannel.MaxProxyClients`)", docs, StringComparison.Ordinal);
        Assert.Contains("\"" + WebhookChannel.ProxyLimit + "\"", docs, StringComparison.Ordinal);
        Assert.Contains("Existing clients are never dropped or disposed", docs, StringComparison.Ordinal);
        Assert.DoesNotContain("with no upper bound", docs, StringComparison.Ordinal);
    }

    private static Uri Proxy(int index)
    {
        return new Uri("http://proxy-" + index.ToString(CultureInfo.InvariantCulture) + ".invalid:3128");
    }

    private static Dictionary<string, HttpClient> Full()
    {
        Dictionary<string, HttpClient> clients = new(StringComparer.Ordinal);
        for (int i = 0; i < WebhookChannel.MaxProxyClients; i++)
        {
            WebhookChannel.ClientFor(Proxy(i), clients, WebhookChannel.MaxProxyClients);
        }

        return clients;
    }

    private WebhookChannel Channel(Uri? proxy, Dictionary<string, HttpClient> clients)
    {
        WebhookChannelConfig config = new("hook", new Uri(HookUrl), SecretFile, proxy);
        return new WebhookChannel(config, clock, clients, WebhookChannel.MaxProxyClients);
    }
}
