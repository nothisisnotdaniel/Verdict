using System.Diagnostics;
using System.Net;
using System.Runtime.Versioning;
using System.Text;
using Verdict.Core.Outputs;
using Verdict.Core.Tests.Relay;
using Verdict.Outputs;
using Verdict.Tests.Shared;

namespace Verdict.Core.Tests.Outputs;

/// <summary>AC-6 to AC-8: the signed POST, the secret file checks and the response classes. The network is a fake
/// handler; no socket is opened.</summary>
public sealed class WebhookChannelTests : IDisposable
{
    private const string Secret = "s3cret-s3cret-s3cret-s3cret-0042";
    private const string Host = "hooks.example.test";
    private static readonly Uri Url = new("https://" + Host + "/verdict?token=abc");

    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("verdict-webhook-");
    private readonly FakeTimeProvider clock = new(Requests.Start);

    public WebhookChannelTests()
    {
        SecretFile = Path.Combine(temp.FullName, "webhook.secret");
        WriteSecret(Secret + "\n");
    }

    private string SecretFile { get; }

    public void Dispose()
    {
        TempFolders.Delete(temp.FullName);
    }

    [Fact]
    public async Task PostsTheSignedDecisionJson()
    {
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.OK));
        DecisionRecord record = Records.Rich();

        PublishResult result = await Channel(handler).PublishAsync(record, CancellationToken.None);

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(Url, request.Uri);
        Assert.Equal("application/json", request.ContentType);
        Assert.Equal(DecisionJson.Write(record), request.Body);
        Assert.Equal("request-9", request.Headers[WebhookChannel.DeliveryHeader]);
        long timestamp = Requests.Start.ToUnixTimeSeconds();
        Assert.Equal(timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture),
            request.Headers[WebhookChannel.TimestampHeader]);
        string signature = request.Headers[WebhookChannel.SignatureHeader];
        Assert.Matches("^sha256=[0-9a-f]{64}$", signature);
        Assert.True(WebhookSignature.Verify(Encoding.UTF8.GetBytes(Secret), timestamp, request.Body, signature));
    }

    [Fact]
    public async Task TheTimestampComesFromTheClock()
    {
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.NoContent));
        clock.Advance(TimeSpan.FromSeconds(4321));

        await Channel(handler).PublishAsync(Records.Decided(), CancellationToken.None);

        long expected = Requests.Start.ToUnixTimeSeconds() + 4321;
        Assert.Equal(expected.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Assert.Single(handler.Requests).Headers[WebhookChannel.TimestampHeader]);
    }

    [Fact]
    public async Task AMissingSecretFileIsRetryLaterAndSendsNothing()
    {
        File.Delete(SecretFile);
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.OK));

        PublishResult result = await Channel(handler).PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(PublishOutcome.RetryLater, result.Outcome);
        Assert.Equal(WebhookChannel.SecretUnreadable, result.Error);
        Assert.Equal(0, handler.Count);
    }

    [Fact]
    public async Task AFolderAtTheSecretPathIsUnreadable()
    {
        File.Delete(SecretFile);
        Directory.CreateDirectory(SecretFile);
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.OK));

        PublishResult result = await Channel(handler).PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(WebhookChannel.SecretUnreadable, result.Error);
        Assert.Equal(0, handler.Count);
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public async Task AFifoAtTheSecretPathIsUnreadableWithoutBlocking()
    {
        File.Delete(SecretFile);
        using (Process mkfifo = Process.Start("mkfifo", [SecretFile]))
        {
            await mkfifo.WaitForExitAsync().WaitAsync(Waits.BackgroundWorkLimit);
            Assert.Equal(0, mkfifo.ExitCode);
        }

        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.OK));

        // The open runs before the first await, so a blocking open would hold this thread: run it on another.
        PublishResult result = await Task.Run(
                () => Channel(handler).PublishAsync(Records.Decided(), CancellationToken.None))
            .WaitAsync(Waits.BackgroundWorkLimit);

        Assert.Equal(PublishOutcome.RetryLater, result.Outcome);
        Assert.Equal(WebhookChannel.SecretUnreadable, result.Error);
        Assert.Equal(0, handler.Count);
    }

    [UnixFact]
    public async Task ADeviceAtTheSecretPathIsUnreadable()
    {
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.OK));
        WebhookChannelConfig config = new("hook", Url, "/dev/null");
        WebhookChannel channel = new(config, clock, new HttpClient(handler));

        PublishResult result = await Task.Run(() => channel.PublishAsync(Records.Decided(), CancellationToken.None))
            .WaitAsync(Waits.BackgroundWorkLimit);

        Assert.Equal(WebhookChannel.SecretUnreadable, result.Error);
        Assert.Equal(0, handler.Count);
    }

    public static TheoryData<string> BadLengths()
    {
        return new TheoryData<string>
        {
            "",
            new string('x', 31),
            "  " + new string('x', 31) + " \n\n",
            new string('x', 4097),
        };
    }

    [Theory]
    [MemberData(nameof(BadLengths))]
    public async Task ASecretTooShortOrTooLongIsRetryLaterAndSendsNothing(string secret)
    {
        WriteSecret(secret);
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.OK));

        PublishResult result = await Channel(handler).PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(PublishOutcome.RetryLater, result.Outcome);
        Assert.Equal(WebhookChannel.SecretLength, result.Error);
        Assert.Equal(0, handler.Count);
    }

    [Fact]
    public async Task ASecretOfExactly32CharactersAndA4KbFileAreTaken()
    {
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.OK));
        WriteSecret(new string('y', 32));
        PublishResult shortest = await Channel(handler).PublishAsync(Records.Decided(), CancellationToken.None);
        WriteSecret(new string('z', 4096));
        PublishResult longest = await Channel(handler).PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(PublishOutcome.Published, shortest.Outcome);
        Assert.Equal(PublishOutcome.Published, longest.Outcome);
        Assert.Equal(2, handler.Count);
    }

    [UnixTheory]
    [UnsupportedOSPlatform("windows")]
    [InlineData(UnixFileMode.GroupRead)]
    [InlineData(UnixFileMode.GroupWrite)]
    [InlineData(UnixFileMode.OtherRead)]
    [InlineData(UnixFileMode.OtherWrite)]
    public async Task ASecretFileOthersCanUseIsRetryLaterAndSendsNothing(UnixFileMode extra)
    {
        File.SetUnixFileMode(SecretFile, UnixFileMode.UserRead | UnixFileMode.UserWrite | extra);
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.OK));

        PublishResult result = await Channel(handler).PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(PublishOutcome.RetryLater, result.Outcome);
        Assert.Equal(WebhookChannel.SecretShared, result.Error);
        Assert.Equal(0, handler.Count);
    }

    // Job 709 AC-11: the delivery id of round N >= 2 is "<id>@<N>".
    [Fact]
    public async Task TheDeliveryIdNamesTheRound()
    {
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.OK));
        DecisionRecord record = Records.With(round: 2, supersedes: new DecisionRef("request-1", 1));

        PublishResult result = await Channel(handler).PublishAsync(record, CancellationToken.None);

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal("request-1@2", request.Headers[WebhookChannel.DeliveryHeader]);
        Assert.Equal(DecisionJson.Write(record), request.Body);
    }

    [Fact]
    public async Task AnUnusableRequestIdFailsAndSendsNothing()
    {
        FakeHttpHandler handler = new(_ => FakeHttpHandler.Status(HttpStatusCode.OK));

        PublishResult result = await Channel(handler)
            .PublishAsync(Records.With(id: "bad\r\nX-Injected: 1"), CancellationToken.None);

        Assert.Equal(PublishOutcome.Failed, result.Outcome);
        Assert.Equal(WebhookChannel.BadRequestId, result.Error);
        Assert.Equal(0, handler.Count);
    }

    public static TheoryData<HttpStatusCode, PublishOutcome, string?> Statuses()
    {
        return new TheoryData<HttpStatusCode, PublishOutcome, string?>
        {
            { HttpStatusCode.OK, PublishOutcome.Published, null },
            { HttpStatusCode.Created, PublishOutcome.Published, null },
            { HttpStatusCode.NoContent, PublishOutcome.Published, null },
            { HttpStatusCode.RequestTimeout, PublishOutcome.RetryLater, WebhookChannel.RetryStatus },
            { HttpStatusCode.TooManyRequests, PublishOutcome.RetryLater, WebhookChannel.RetryStatus },
            { HttpStatusCode.InternalServerError, PublishOutcome.RetryLater, WebhookChannel.ServerError },
            { HttpStatusCode.BadGateway, PublishOutcome.RetryLater, WebhookChannel.ServerError },
            { HttpStatusCode.ServiceUnavailable, PublishOutcome.RetryLater, WebhookChannel.ServerError },
            { HttpStatusCode.MovedPermanently, PublishOutcome.Failed, WebhookChannel.Redirected },
            { HttpStatusCode.Found, PublishOutcome.Failed, WebhookChannel.Redirected },
            { HttpStatusCode.TemporaryRedirect, PublishOutcome.Failed, WebhookChannel.Redirected },
            { HttpStatusCode.NotModified, PublishOutcome.Failed, WebhookChannel.Redirected },
            { HttpStatusCode.BadRequest, PublishOutcome.Failed, WebhookChannel.Refused },
            { HttpStatusCode.Unauthorized, PublishOutcome.Failed, WebhookChannel.Refused },
            { HttpStatusCode.NotFound, PublishOutcome.Failed, WebhookChannel.Refused },
            { HttpStatusCode.Gone, PublishOutcome.Failed, WebhookChannel.Refused },
        };
    }

    [Theory]
    [MemberData(nameof(Statuses))]
    public async Task EachStatusClassHasItsOutcomeAndAFixedText(
        HttpStatusCode status, PublishOutcome outcome, string? error)
    {
        string body = "body says " + Secret + " at " + Url;
        FakeHttpHandler handler = new(_ =>
        {
            HttpResponseMessage response = FakeHttpHandler.Status(status, body);
            response.Headers.Location = new Uri("https://elsewhere.example.test/");
            return response;
        });

        PublishResult result = await Channel(handler).PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(error, result.Error);
        Assert.Equal(1, handler.Count);
        AssertClean(result.Error);
    }

    [Fact]
    public void StatusesOutsideTheKnownClassesFail()
    {
        Assert.Equal(PublishOutcome.Failed, WebhookChannel.Classify((HttpStatusCode)199).Outcome);
        Assert.Equal(WebhookChannel.UnexpectedStatus, WebhookChannel.Classify((HttpStatusCode)600).Error);
    }

    [Fact]
    public async Task AConnectionErrorIsRetryLaterWithAFixedText()
    {
        FakeHttpHandler handler = new(_ => throw new HttpRequestException("No such host " + Host + " " + Secret));

        PublishResult result = await Channel(handler).PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(PublishOutcome.RetryLater, result.Outcome);
        Assert.Equal(WebhookChannel.Unreachable, result.Error);
        AssertClean(result.Error);
    }

    [Fact]
    public async Task ATimedOutRequestIsRetryLaterWithAFixedText()
    {
        FakeHttpHandler handler = new(_ => throw new TaskCanceledException("Timed out on " + Url));

        PublishResult result = await Channel(handler).PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(PublishOutcome.RetryLater, result.Outcome);
        Assert.Equal(WebhookChannel.NoAnswer, result.Error);
        AssertClean(result.Error);
    }

    [Fact]
    public async Task NoAnswerWithin30SecondsOfTheClockIsRetryLater()
    {
        HangingHandler handler = new();
        Task<PublishResult> publish = Channel(handler).PublishAsync(Records.Decided(), CancellationToken.None);
        await handler.Entered.WaitAsync(Waits.BackgroundWorkLimit);

        clock.Advance(TimeSpan.FromSeconds(29));
        Assert.False(publish.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(1));
        PublishResult result = await publish.WaitAsync(Waits.BackgroundWorkLimit);

        Assert.Equal(PublishOutcome.RetryLater, result.Outcome);
        Assert.Equal(WebhookChannel.NoAnswer, result.Error);
    }

    [Fact]
    public async Task TheCallersCancellationIsPassedOn()
    {
        HangingHandler handler = new();
        using CancellationTokenSource cancel = new();
        Task<PublishResult> publish = Channel(handler).PublishAsync(Records.Decided(), cancel.Token);
        await handler.Entered.WaitAsync(Waits.BackgroundWorkLimit);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publish.WaitAsync(Waits.BackgroundWorkLimit));
    }

    [Fact]
    public async Task AnAnswerFromAnotherUrlIsAFollowedRedirectAndFails()
    {
        FakeHttpHandler handler = new(_ =>
        {
            HttpResponseMessage response = FakeHttpHandler.Status(HttpStatusCode.OK);
            response.RequestMessage = new HttpRequestMessage(HttpMethod.Post, "https://elsewhere.test/hook");
            return response;
        });

        PublishResult result = await Channel(handler).PublishAsync(Records.Decided(), CancellationToken.None);

        Assert.Equal(PublishOutcome.Failed, result.Outcome);
        Assert.Equal(WebhookChannel.Redirected, result.Error);
    }

    [Fact]
    public void TheWebhookClientFollowsNoRedirects()
    {
        using SocketsHttpHandler handler = WebhookChannel.CreateHandler();
        using HttpClient client = WebhookChannel.CreateHttpClient();

        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        Assert.Null(handler.Credentials);
    }

    private static void AssertClean(string? error)
    {
        string text = error ?? "";
        Assert.DoesNotContain(Host, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Secret, text, StringComparison.Ordinal);
        Assert.DoesNotContain("body says", text, StringComparison.Ordinal);
    }

    private WebhookChannel Channel(HttpMessageHandler handler)
    {
        WebhookChannelConfig config = new("hook", Url, SecretFile);
        return new WebhookChannel(config, clock, new HttpClient(handler));
    }

    private void WriteSecret(string text)
    {
        File.WriteAllText(SecretFile, text);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(SecretFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    /// <summary>A handler that never answers until its request is cancelled.</summary>
    private sealed class HangingHandler : HttpMessageHandler
    {
        private readonly TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Entered => entered.Task;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancel)
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancel);
            throw new InvalidOperationException("Unreachable.");
        }
    }
}
