using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Verdict.Core.Outputs;
using Verdict.Outputs;
using Verdict.Tests.Shared;

namespace Verdict.Core.Tests.Outputs;

/// <summary>Job 756: the webhook client uses no proxy unless the channel's config names one. AC-1 and AC-5 the
/// handler's settings; AC-6 the one CONNECT a configured proxy sees; AC-7 and AC-8 a proxy that answers the CONNECT
/// with a redirect, 407 or 403; AC-9 a redirect and a 200 inside the tunnel; AC-10 a proxy that never answers;
/// AC-11 one client per proxy; AC-12 no result holds the proxy URL, the webhook URL or the secret. AC-2 is
/// <see cref="WebhookDefaultProxyTests"/>; AC-3 and AC-4 are in <see cref="OutputConfigTests"/>. Every socket is
/// on 127.0.0.1, port 0; no name is looked up.</summary>
public sealed class WebhookProxyTests : IDisposable
{
    private const string Secret = "s3cret-s3cret-s3cret-s3cret-0756";
    private const string HookUrl = "https://webhook.invalid/hook";

    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("verdict-proxy-");
    private readonly FakeTimeProvider clock = new(Requests.Start);

    public WebhookProxyTests()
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

    // AC-1
    [Fact]
    public void TheHandlerWithoutAProxyUsesNoProxyAtAll()
    {
        using SocketsHttpHandler handler = WebhookChannel.CreateHandler(null);

        Assert.False(handler.UseProxy);
        Assert.Null(handler.Proxy);
        Assert.Null(handler.DefaultProxyCredentials);
        AssertKeepsJob730Settings(handler);
    }

    // AC-5 (and AC-1's settings on the handler with a proxy)
    [Fact]
    public void TheHandlerWithAProxyNamesExactlyThatProxyForEveryDestination()
    {
        Uri proxy = new("http://proxy.invalid:3128");
        using SocketsHttpHandler handler = WebhookChannel.CreateHandler(proxy);

        Assert.True(handler.UseProxy);
        Assert.Null(handler.DefaultProxyCredentials);
        AssertKeepsJob730Settings(handler);
        IWebProxy used = Assert.IsAssignableFrom<IWebProxy>(handler.Proxy);
        Assert.IsNotType<WebProxy>(used);
        foreach (string destination in new[]
        {
            HookUrl, "https://hooks.example.test:8443/v", "https://localhost/", "https://127.0.0.1:9/", "https://[::1]/",
            "http://localhost/", "http://127.0.0.1/",
        })
        {
            Assert.Equal(proxy, used.GetProxy(new Uri(destination)));
            Assert.False(used.IsBypassed(new Uri(destination)));
        }

        Assert.Null(used.Credentials);
        used.Credentials = new NetworkCredential("me", "pw");
        Assert.Null(used.Credentials);
    }

    // AC-6, AC-12
    [Fact]
    public async Task AConfiguredProxySeesOneConnectAndNothingOfTheDecision()
    {
        await using LoopbackConnectProxy proxy = LoopbackConnectProxy.Answering(HttpStatusCode.BadGateway);
        IOutputChannel channel = Assert.Single(OutputChannels.Create(Config(proxy.Address), clock));

        PublishResult result = await channel.PublishAsync(Records.Decided(), CancellationToken.None)
            .WaitAsync(Waits.BackgroundWorkLimit);

        Assert.Equal(PublishOutcome.RetryLater, result.Outcome);
        Assert.Equal(WebhookChannel.ProxyRefused, result.Error);
        AssertHoldsNoUrlOrSecret(result, proxy.Address);
        Assert.Equal(1, proxy.Connections);
        LoopbackRequest request = Assert.Single(proxy.Requests);
        Assert.Equal("CONNECT", request.Method);
        Assert.Equal("webhook.invalid:443", request.Target);
        AssertIsABareConnect(request);
    }

    public static TheoryData<HttpStatusCode> RedirectStatuses()
    {
        return WebhookRedirectTests.RedirectStatuses();
    }

    // AC-7, AC-12
    [Theory]
    [MemberData(nameof(RedirectStatuses))]
    public async Task ARedirectFromTheProxyIsNotFollowed(HttpStatusCode status)
    {
        await using LoopbackHttpServer target = new(HttpStatusCode.OK);
        await using LoopbackConnectProxy proxy = LoopbackConnectProxy.Answering(
            status, "Location: " + target.Url("/elsewhere").AbsoluteUri);
        IOutputChannel channel = Assert.Single(OutputChannels.Create(Config(proxy.Address), clock));

        PublishResult result = await channel.PublishAsync(Records.Decided(), CancellationToken.None)
            .WaitAsync(Waits.BackgroundWorkLimit);

        Assert.Equal(PublishOutcome.RetryLater, result.Outcome);
        Assert.Equal(WebhookChannel.ProxyRefused, result.Error);
        AssertHoldsNoUrlOrSecret(result, proxy.Address);
        AssertIsABareConnect(Assert.Single(proxy.Requests));
        Assert.Equal(1, proxy.Connections);
        Assert.Equal(0, target.Connections);
        Assert.Empty(target.Requests);
    }

    // AC-8, AC-12
    [Theory]
    [InlineData(HttpStatusCode.ProxyAuthenticationRequired, "Proxy-Authenticate: Basic realm=\"proxy\"")]
    [InlineData(HttpStatusCode.ProxyAuthenticationRequired, "Proxy-Authenticate: Negotiate")]
    [InlineData(HttpStatusCode.ProxyAuthenticationRequired, "Proxy-Authenticate: NTLM")]
    [InlineData(HttpStatusCode.Forbidden, null)]
    public async Task AProxyThatAsksForCredentialsOrRefusesIsNeverAnswered(HttpStatusCode status, string? header)
    {
        await using LoopbackConnectProxy proxy = LoopbackConnectProxy.Answering(status, header);
        IOutputChannel channel = Assert.Single(OutputChannels.Create(Config(proxy.Address), clock));

        PublishResult result = await channel.PublishAsync(Records.Decided(), CancellationToken.None)
            .WaitAsync(Waits.BackgroundWorkLimit);

        Assert.Equal(PublishOutcome.RetryLater, result.Outcome);
        Assert.Equal(WebhookChannel.ProxyRefused, result.Error);
        AssertHoldsNoUrlOrSecret(result, proxy.Address);
        LoopbackRequest request = Assert.Single(proxy.Requests);
        Assert.Equal("CONNECT", request.Method);
        AssertIsABareConnect(request);
        Assert.Equal(1, proxy.Connections);
    }

    // AC-9, AC-12
    [Theory]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.PermanentRedirect)]
    public async Task ARedirectInsideTheTunnelIsNotFollowed(HttpStatusCode status)
    {
        using X509Certificate2 certificate = TestCertificate();
        await using LoopbackHttpServer target = new(HttpStatusCode.OK);
        await using LoopbackHttpServer hook = new(status, target.Url("/elsewhere"), certificate);
        await using LoopbackConnectProxy proxy = LoopbackConnectProxy.TunnellingTo(hook.Port);
        using HttpClient client = TunnelClient(proxy.Address, certificate);
        WebhookChannel channel = new(
            new WebhookChannelConfig("hook", new Uri(HookUrl), SecretFile, proxy.Address), clock, client);

        PublishResult result = await channel.PublishAsync(Records.Decided(), CancellationToken.None)
            .WaitAsync(Waits.BackgroundWorkLimit);

        Assert.Equal(PublishOutcome.Failed, result.Outcome);
        Assert.Equal(WebhookChannel.Redirected, result.Error);
        AssertHoldsNoUrlOrSecret(result, proxy.Address);
        Assert.Single(hook.Requests);
        Assert.Equal(0, target.Connections);
        LoopbackRequest connect = Assert.Single(proxy.Requests);
        Assert.Equal("CONNECT", connect.Method);
        Assert.Equal("webhook.invalid:443", connect.Target);
        AssertIsABareConnect(connect);
    }

    // AC-9
    [Fact]
    public async Task A200InsideTheTunnelIsPublishedWithTheSignedPost()
    {
        using X509Certificate2 certificate = TestCertificate();
        await using LoopbackHttpServer hook = new(HttpStatusCode.OK, null, certificate);
        await using LoopbackConnectProxy proxy = LoopbackConnectProxy.TunnellingTo(hook.Port);
        using HttpClient client = TunnelClient(proxy.Address, certificate);
        WebhookChannel channel = new(
            new WebhookChannelConfig("hook", new Uri(HookUrl), SecretFile, proxy.Address), clock, client);
        DecisionRecord record = Records.Decided();

        PublishResult result = await channel.PublishAsync(record, CancellationToken.None)
            .WaitAsync(Waits.BackgroundWorkLimit);

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        AssertIsABareConnect(Assert.Single(proxy.Requests));
        LoopbackRequest request = Assert.Single(hook.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal("/hook", request.Target);
        Assert.Equal(record.PublicationId, request.Headers[WebhookChannel.DeliveryHeader]);
        long timestamp = Requests.Start.ToUnixTimeSeconds();
        Assert.Equal(timestamp.ToString(CultureInfo.InvariantCulture), request.Headers[WebhookChannel.TimestampHeader]);
        Assert.True(WebhookSignature.Verify(
            Encoding.UTF8.GetBytes(Secret), timestamp, request.Body, request.Headers[WebhookChannel.SignatureHeader]));
        Assert.Equal(DecisionJson.Write(record), DecisionJson.Write(DecisionJson.Read(request.Body)));
    }

    // AC-9: the test client's callback is what accepts the hook, so another certificate is refused.
    [Fact]
    public async Task TheTunnelClientRefusesAnotherCertificate()
    {
        using X509Certificate2 certificate = TestCertificate();
        using X509Certificate2 other = TestCertificate();
        await using LoopbackHttpServer hook = new(HttpStatusCode.OK, null, other);
        await using LoopbackConnectProxy proxy = LoopbackConnectProxy.TunnellingTo(hook.Port);
        using HttpClient client = TunnelClient(proxy.Address, certificate);
        WebhookChannel channel = new(
            new WebhookChannelConfig("hook", new Uri(HookUrl), SecretFile, proxy.Address), clock, client);

        PublishResult result = await channel.PublishAsync(Records.Decided(), CancellationToken.None)
            .WaitAsync(Waits.BackgroundWorkLimit);

        Assert.Equal(PublishOutcome.RetryLater, result.Outcome);
        Assert.Equal(WebhookChannel.Unreachable, result.Error);
        AssertHoldsNoUrlOrSecret(result, proxy.Address);
        Assert.Empty(hook.Requests);
    }

    // AC-10, AC-12
    [Fact]
    public async Task AProxyThatNeverAnswersIsNoAnswerAfter30Seconds()
    {
        await using LoopbackConnectProxy proxy = LoopbackConnectProxy.Silent();
        IOutputChannel channel = Assert.Single(OutputChannels.Create(Config(proxy.Address), clock));

        Task<PublishResult> publish = channel.PublishAsync(Records.Decided(), CancellationToken.None);
        Waits.Until(() => proxy.Connections == 1, "the proxy to count 1 connection");
        Assert.False(publish.IsCompleted);
        clock.Advance(WebhookChannel.AnswerLimit);
        PublishResult result = await publish.WaitAsync(Waits.BackgroundWorkLimit);

        Assert.Equal(PublishOutcome.RetryLater, result.Outcome);
        Assert.Equal(WebhookChannel.NoAnswer, result.Error);
        AssertHoldsNoUrlOrSecret(result, proxy.Address);
        Assert.Equal(1, proxy.Connections);
    }

    // AC-11
    [Fact]
    public void ChannelsShareOneClientPerProxyAndNoneIsDisposed()
    {
        string secret = JsonSerializer.Serialize(SecretFile);
        string json = $$"""
            {"channels":[
              {"type":"webhook","name":"a","url":"https://a.invalid/","secretFile":{{secret}},
               "proxy":"http://proxy-one.invalid:3128"},
              {"type":"webhook","name":"b","url":"https://b.invalid/","secretFile":{{secret}},
               "proxy":"http://proxy-one.invalid:3128/"},
              {"type":"webhook","name":"c","url":"https://c.invalid/","secretFile":{{secret}},
               "proxy":"http://proxy-two.invalid:3128"},
              {"type":"webhook","name":"d","url":"https://d.invalid/","secretFile":{{secret}}},
              {"type":"webhook","name":"e","url":"http://localhost:9/","secretFile":{{secret}},"proxy":null}
            ]}
            """;

        HttpClient[] clients = OutputChannels.Create(OutputConfig.Parse(json), clock)
            .Select(channel => Assert.IsType<WebhookChannel>(channel).Client)
            .ToArray();

        Assert.Same(clients[0], clients[1]);
        Assert.NotSame(clients[0], clients[2]);
        Assert.Same(clients[3], clients[4]);
        Assert.NotSame(clients[0], clients[3]);
        Assert.NotSame(clients[2], clients[3]);
        Assert.Same(WebhookChannel.ClientFor(null), clients[3]);
        Assert.Same(WebhookChannel.ClientFor(new Uri("http://proxy-one.invalid:3128")), clients[0]);
        Assert.Same(WebhookChannel.ClientFor(new Uri("http://proxy-two.invalid:3128")), clients[2]);
        foreach (HttpClient client in clients)
        {
            // Throws ObjectDisposedException on a disposed client; it has no pending request to cancel.
            client.CancelPendingRequests();
        }
    }

    /// <summary>Job 730's settings, and no certificate callback: TLS validation of the webhook host stays the
    /// platform's.</summary>
    private static void AssertKeepsJob730Settings(SocketsHttpHandler handler)
    {
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        Assert.Null(handler.Credentials);
        Assert.False(handler.PreAuthenticate);
        Assert.Equal(TimeSpan.FromMinutes(5), handler.PooledConnectionLifetime);
        Assert.Null(handler.SslOptions.RemoteCertificateValidationCallback);
    }

    /// <summary>The proxy saw a CONNECT only: nothing of the decision, no credentials, no body.</summary>
    private static void AssertIsABareConnect(LoopbackRequest request)
    {
        Assert.Equal("CONNECT", request.Method);
        Assert.DoesNotContain(request.Headers.Keys,
            name => name.StartsWith("X-Verdict-", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(request.Headers.Keys,
            name => name.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Authorization", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(request.Body);
    }

    // AC-12
    private static void AssertHoldsNoUrlOrSecret(PublishResult result, Uri proxy)
    {
        string text = result.Error ?? string.Empty;
        foreach (string hidden in new[]
        {
            proxy.AbsoluteUri, proxy.Authority, proxy.Port.ToString(CultureInfo.InvariantCulture), "127.0.0.1",
            HookUrl, "webhook.invalid", Secret,
        })
        {
            Assert.DoesNotContain(hidden, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>A client on the production handler for <paramref name="proxy"/>, plus the one thing a test needs:
    /// it accepts exactly <paramref name="certificate"/> (by its SHA-256 hash) and no other.</summary>
    private static HttpClient TunnelClient(Uri proxy, X509Certificate2 certificate)
    {
        string expected = certificate.GetCertHashString(HashAlgorithmName.SHA256);
        SocketsHttpHandler handler = WebhookChannel.CreateHandler(proxy);
        handler.SslOptions.RemoteCertificateValidationCallback = (_, presented, _, _) =>
            presented is not null
            && string.Equals(presented.GetCertHashString(HashAlgorithmName.SHA256), expected, StringComparison.Ordinal);
        return new HttpClient(handler, disposeHandler: true);
    }

    /// <summary>A self-signed certificate for <c>webhook.invalid</c>, made in memory with fixed dates (the clients
    /// here pin its hash, so the dates are never compared with a clock). On Windows it is re-imported from PFX,
    /// because SChannel needs the key in a key store.</summary>
    private static X509Certificate2 TestCertificate()
    {
        using RSA key = RSA.Create(2048);
        CertificateRequest request = new(
            "CN=webhook.invalid", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        SubjectAlternativeNameBuilder names = new();
        names.AddDnsName("webhook.invalid");
        request.CertificateExtensions.Add(names.Build());
        X509Certificate2 certificate = request.CreateSelfSigned(
            new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2120, 1, 1, 0, 0, 0, TimeSpan.Zero));
        if (!OperatingSystem.IsWindows())
        {
            return certificate;
        }

        using (certificate)
        {
            return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
        }
    }

    private OutputConfig Config(Uri proxy)
    {
        string json = "{\"channels\":[{\"type\":\"webhook\",\"name\":\"hook\",\"url\":"
            + JsonSerializer.Serialize(HookUrl) + ",\"secretFile\":" + JsonSerializer.Serialize(SecretFile)
            + ",\"proxy\":" + JsonSerializer.Serialize(proxy.AbsoluteUri) + "}]}";
        return OutputConfig.Parse(json);
    }
}

/// <summary>The collection of the one test that sets the process-wide <c>HttpClient.DefaultProxy</c>: it runs
/// while no other test does.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class DefaultProxyCollection
{
    public const string Name = "HttpClient.DefaultProxy";
}

/// <summary>Job 756, AC-2: a proxy the process would use by default (as from <c>HTTPS_PROXY</c>, <c>ALL_PROXY</c> or
/// the system settings) is never asked and never reached by the webhook client.</summary>
[Collection(DefaultProxyCollection.Name)]
public sealed class WebhookDefaultProxyTests : IDisposable
{
    private const string Secret = "s3cret-s3cret-s3cret-s3cret-0756";

    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("verdict-default-proxy-");
    private readonly FakeTimeProvider clock = new(Requests.Start);

    public WebhookDefaultProxyTests()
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

    // AC-2
    [Fact]
    public async Task TheDefaultProxyIsNeverAskedOrReached()
    {
        await using LoopbackHttpServer proxyServer = new(HttpStatusCode.OK);
        await using LoopbackHttpServer hook = new(HttpStatusCode.OK);
        RecordingProxy recording = new(proxyServer.Url("/"));
        WebhookChannelConfig config = new("hook", hook.Url("/hook"), SecretFile);
        IWebProxy before = HttpClient.DefaultProxy;
        HttpClient.DefaultProxy = recording;
        try
        {
            using HttpClient direct = new(WebhookChannel.CreateHandler(null), disposeHandler: true);
            WebhookChannel channel = new(config, clock, direct);

            PublishResult result = await channel.PublishAsync(Records.Decided(), CancellationToken.None)
                .WaitAsync(Waits.BackgroundWorkLimit);

            Assert.Equal(PublishOutcome.Published, result.Outcome);
            Assert.Single(hook.Requests);
            Assert.Equal(0, recording.Calls);
            Assert.Equal(0, proxyServer.Connections);

            // The control: a client that does use the default proxy reaches the proxy server, so the asserts above
            // would catch a handler that turned the proxy back on.
            using HttpClient proxied = new(new SocketsHttpHandler { UseProxy = true }, disposeHandler: true);
            WebhookChannel control = new(config, clock, proxied);

            await control.PublishAsync(Records.Decided(), CancellationToken.None).WaitAsync(Waits.BackgroundWorkLimit);

            Assert.True(recording.Calls > 0);
            Assert.Equal(1, proxyServer.Connections);
            LoopbackRequest viaProxy = Assert.Single(proxyServer.Requests);
            Assert.Equal(hook.Url("/hook").AbsoluteUri, viaProxy.Target);
            Assert.Single(hook.Requests);
        }
        finally
        {
            HttpClient.DefaultProxy = before;
        }
    }

    /// <summary>Names one proxy for every destination and counts each time it is asked.</summary>
    private sealed class RecordingProxy : IWebProxy
    {
        private readonly Uri proxy;
        private int calls;

        public RecordingProxy(Uri proxy)
        {
            this.proxy = proxy;
        }

        public int Calls => Volatile.Read(ref calls);

        public ICredentials? Credentials { get; set; }

        public Uri GetProxy(Uri destination)
        {
            Interlocked.Increment(ref calls);
            return proxy;
        }

        public bool IsBypassed(Uri host)
        {
            Interlocked.Increment(ref calls);
            return false;
        }
    }
}
