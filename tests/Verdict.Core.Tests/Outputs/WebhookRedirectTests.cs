using System.Net;
using System.Reflection;
using Verdict.Core.Outputs;
using Verdict.Outputs;
using Verdict.Tests.Shared;

namespace Verdict.Core.Tests.Outputs;

/// <summary>Job 730: the webhook channel owns its redirect-free client. AC-1 no public member takes or returns a
/// client, handler or (job 756, AC-11) <c>IWebProxy</c>; AC-2 a redirect from a real loopback server is not followed; AC-3 the server detects a client
/// that does follow one; AC-4 a 200 is published with the signed POST; AC-5 the handler's settings.</summary>
public sealed class WebhookRedirectTests : IDisposable
{
    private const string Secret = "s3cret-s3cret-s3cret-s3cret-0042";

    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("verdict-redirect-");
    private readonly FakeTimeProvider clock = new(Requests.Start);

    public WebhookRedirectTests()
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
    public void NoPublicMemberTakesOrReturnsAClientHandlerOrProxy()
    {
        MethodInfo create = Assert.Single(typeof(OutputChannels).GetMethods(BindingFlags.Public | BindingFlags.Static),
            method => method.Name == nameof(OutputChannels.Create));
        Assert.Equal([typeof(OutputConfig), typeof(TimeProvider), typeof(Func<ParticipantId, string?>)],
            create.GetParameters().Select(parameter => parameter.ParameterType));

        foreach (Type type in new[] { typeof(OutputChannels), typeof(WebhookChannel) })
        {
            BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
            List<Type> types = [];
            foreach (ConstructorInfo constructor in type.GetConstructors(flags))
            {
                types.AddRange(constructor.GetParameters().Select(parameter => parameter.ParameterType));
            }

            foreach (MethodInfo method in type.GetMethods(flags))
            {
                types.Add(method.ReturnType);
                types.AddRange(method.GetParameters().Select(parameter => parameter.ParameterType));
            }

            foreach (PropertyInfo property in type.GetProperties(flags))
            {
                types.Add(property.PropertyType);
            }

            foreach (FieldInfo field in type.GetFields(flags))
            {
                types.Add(field.FieldType);
            }

            Assert.DoesNotContain(types, IsClientOrHandler);
        }
    }

    public static TheoryData<HttpStatusCode> RedirectStatuses()
    {
        return new TheoryData<HttpStatusCode>
        {
            HttpStatusCode.MovedPermanently,
            HttpStatusCode.Found,
            HttpStatusCode.SeeOther,
            HttpStatusCode.TemporaryRedirect,
            HttpStatusCode.PermanentRedirect,
        };
    }

    // AC-2
    [Theory]
    [MemberData(nameof(RedirectStatuses))]
    public async Task ARedirectIsNotFollowedByTheChannelFromCreate(HttpStatusCode status)
    {
        await using LoopbackHttpServer target = new(HttpStatusCode.OK);
        await using LoopbackHttpServer hook = new(status, target.Url("/elsewhere"));
        IOutputChannel channel = Assert.Single(OutputChannels.Create(Config(hook.Url("/hook")), clock));

        PublishResult result = await channel.PublishAsync(Records.Decided(), CancellationToken.None)
            .WaitAsync(Waits.BackgroundWorkLimit);

        Assert.Equal(PublishOutcome.Failed, result.Outcome);
        Assert.Equal(WebhookChannel.Redirected, result.Error);
        Assert.Single(hook.Requests);
        Assert.Equal(0, target.Connections);
        Assert.Empty(target.Requests);
    }

    // AC-3
    [Theory]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.PermanentRedirect)]
    public async Task TheServerSeesAFollowedRedirectAndTheChannelStillFails(HttpStatusCode status)
    {
        await using LoopbackHttpServer target = new(HttpStatusCode.OK);
        await using LoopbackHttpServer hook = new(status, target.Url("/elsewhere"));
        using HttpClient following = new(new SocketsHttpHandler { AllowAutoRedirect = true }, disposeHandler: true);
        WebhookChannel channel = new(new WebhookChannelConfig("hook", hook.Url("/hook"), SecretFile), clock, following);

        PublishResult result = await channel.PublishAsync(Records.Decided(), CancellationToken.None)
            .WaitAsync(Waits.BackgroundWorkLimit);

        Assert.Equal(PublishOutcome.Failed, result.Outcome);
        Assert.Equal(WebhookChannel.Redirected, result.Error);
        LoopbackRequest followed = Assert.Single(target.Requests);
        Assert.Equal("POST", followed.Method);
        Assert.Equal("/elsewhere", followed.Target);
        Assert.StartsWith("sha256=", followed.Headers[WebhookChannel.SignatureHeader], StringComparison.Ordinal);
    }

    // AC-4
    [Fact]
    public async Task A200FromTheServerIsPublishedWithTheSignedPost()
    {
        await using LoopbackHttpServer hook = new(HttpStatusCode.OK);
        IOutputChannel channel = Assert.Single(OutputChannels.Create(Config(hook.Url("/hook")), clock));
        DecisionRecord record = Records.Decided();

        PublishResult result = await channel.PublishAsync(record, CancellationToken.None)
            .WaitAsync(Waits.BackgroundWorkLimit);

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        LoopbackRequest request = Assert.Single(hook.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal("/hook", request.Target);
        Assert.Equal(record.PublicationId, request.Headers[WebhookChannel.DeliveryHeader]);
        long timestamp = Requests.Start.ToUnixTimeSeconds();
        Assert.Equal(timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture),
            request.Headers[WebhookChannel.TimestampHeader]);
        Assert.True(WebhookSignature.Verify(
            System.Text.Encoding.UTF8.GetBytes(Secret), timestamp, request.Body,
            request.Headers[WebhookChannel.SignatureHeader]));
        Assert.Equal(DecisionJson.Write(record), DecisionJson.Write(DecisionJson.Read(request.Body)));
    }

    // AC-5
    [Fact]
    public void TheHandlerFollowsNoRedirectsAndRenewsConnections()
    {
        using SocketsHttpHandler handler = WebhookChannel.CreateHandler(null);

        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        Assert.Null(handler.Credentials);
        Assert.False(handler.PreAuthenticate);
        Assert.Equal(TimeSpan.FromMinutes(5), handler.PooledConnectionLifetime);
    }

    private static bool IsClientOrHandler(Type type)
    {
        Type inner = type.IsByRef || type.IsArray ? type.GetElementType()! : type;
        return typeof(HttpMessageInvoker).IsAssignableFrom(inner)
            || typeof(HttpMessageHandler).IsAssignableFrom(inner)
            || typeof(IWebProxy).IsAssignableFrom(inner);
    }

    private OutputConfig Config(Uri url)
    {
        string json = "{\"channels\":[{\"type\":\"webhook\",\"name\":\"hook\",\"url\":"
            + System.Text.Json.JsonSerializer.Serialize(url.AbsoluteUri) + ",\"secretFile\":"
            + System.Text.Json.JsonSerializer.Serialize(SecretFile) + "}]}";
        return OutputConfig.Parse(json);
    }
}
