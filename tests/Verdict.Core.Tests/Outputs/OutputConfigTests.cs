using Verdict.Core.Outputs;
using Verdict.Outputs;

namespace Verdict.Core.Tests.Outputs;

/// <summary>AC-10: the output config file format and its refusals.</summary>
public sealed class OutputConfigTests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("verdict-config-");

    public void Dispose()
    {
        temp.Delete(recursive: true);
    }

    [Fact]
    public void ParsesTheDocumentedShape()
    {
        string repository = Path.Combine(temp.FullName, "decisions");
        string json = $$"""
            {"channels":[
              {"type":"adr-git","name":"team adrs","repository":{{Quote(repository)}},"folder":"adr/team",
               "branch":"main"},
              {"type":"adr-git","name":"default folder","repository":{{Quote(repository)}}}
            ]}
            """;

        OutputConfig config = OutputConfig.Parse(json);

        Assert.Equal(2, config.Channels.Count);
        AdrGitChannelConfig first = Assert.IsType<AdrGitChannelConfig>(config.Channels[0]);
        Assert.Equal("adr-git", first.Type);
        Assert.Equal("team adrs", first.Name);
        Assert.Equal(repository, first.Repository);
        Assert.Equal("adr/team", first.Folder);
        Assert.Equal("main", first.Branch);
        AdrGitChannelConfig second = Assert.IsType<AdrGitChannelConfig>(config.Channels[1]);
        Assert.Equal("docs/adr", second.Folder);
        Assert.Null(second.Branch);
    }

    public static TheoryData<string, string> Refused()
    {
        string repository = Quote(Path.Combine(Path.GetTempPath(), "repo"));
        return new TheoryData<string, string>
        {
            { "{not json", OutputConfig.InvalidJson },
            { "", OutputConfig.InvalidJson },
            { "[]", OutputConfig.NoChannelList },
            { """{"channels":{}}""", OutputConfig.NoChannelList },
            { """{"channels":[1]}""", OutputConfig.ChannelNotObject },
            { $$"""{"channels":[{"type":"email","name":"a","repository":{{repository}}}]}""",
                OutputConfig.UnknownType },
            { $$"""{"channels":[{"name":"a","repository":{{repository}}}]}""", OutputConfig.UnknownType },
            { $$"""{"channels":[{"type":"adr-git","name":"  ","repository":{{repository}}}]}""",
                OutputConfig.BlankName },
            { $$"""{"channels":[{"type":"adr-git","repository":{{repository}}}]}""", OutputConfig.BlankName },
            {
                $$"""
                {"channels":[{"type":"adr-git","name":"a","repository":{{repository}}},
                {"type":"adr-git","name":"A","repository":{{repository}}}]}
                """,
                OutputConfig.DuplicateName
            },
            { """{"channels":[{"type":"adr-git","name":"a","repository":"relative/repo"}]}""",
                OutputConfig.RepositoryNotAbsolute },
            { """{"channels":[{"type":"adr-git","name":"a"}]}""", OutputConfig.RepositoryNotAbsolute },
            { $$"""{"channels":[{"type":"adr-git","name":"a","repository":{{repository}},"folder":"/abs"}]}""",
                OutputConfig.BadFolder },
            { $$"""{"channels":[{"type":"adr-git","name":"a","repository":{{repository}},"folder":"docs/../.."}]}""",
                OutputConfig.BadFolder },
            { $$"""{"channels":[{"type":"adr-git","name":"a","repository":{{repository}},"folder":"..\\x"}]}""",
                OutputConfig.BadFolder },
            { $$"""{"channels":[{"type":"adr-git","name":1,"repository":{{repository}}}]}""",
                OutputConfig.WrongValueType },
        };
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public void RefusesABadConfigWithAFixedText(string json, string message)
    {
        OutputConfigException error = Assert.Throws<OutputConfigException>(() => OutputConfig.Parse(json));

        Assert.Equal(message, error.Message);
    }

    [Fact]
    public void LoadOfAMissingFileGivesNoChannels()
    {
        OutputConfig config = OutputConfigFile.Load(Path.Combine(temp.FullName, "outputs.json"));

        Assert.Empty(config.Channels);
    }

    [Fact]
    public void LoadRefusesAFileOverOneMegabyte()
    {
        string file = Path.Combine(temp.FullName, "outputs.json");
        File.WriteAllText(file, "{\"channels\":[]}" + new string(' ', 1024 * 1024));

        OutputConfigException error = Assert.Throws<OutputConfigException>(() => OutputConfigFile.Load(file));

        Assert.Equal(OutputConfigFile.TooLarge, error.Message);
    }

    [Fact]
    public void LoadReadsTheFileAndCreateBuildsItsChannels()
    {
        string file = Path.Combine(temp.FullName, "outputs.json");
        string repository = Quote(Path.Combine(temp.FullName, "repo"));
        File.WriteAllText(file, $$"""{"channels":[{"type":"adr-git","name":"adr","repository":{{repository}}}]}""");

        OutputConfig config = OutputConfigFile.Load(file);
        IReadOnlyList<IOutputChannel> channels = OutputChannels.Create(config, new FakeTimeProvider(Requests.Start));

        IOutputChannel channel = Assert.Single(channels);
        Assert.IsType<GitAdrChannel>(channel);
        Assert.Equal("adr", channel.Name);
    }

    [Fact]
    public void ParsesContextAndWebhookChannels()
    {
        string folder = Path.Combine(temp.FullName, "context-inbox");
        string secret = Path.Combine(temp.FullName, "hook.secret");
        string repository = Path.Combine(temp.FullName, "repo");
        string json = $$"""
            {"channels":[
              {"type":"adr-git","name":"adr","repository":{{Quote(repository)}}},
              {"type":"context","name":"context","folder":{{Quote(folder)}}},
              {"type":"webhook","name":"hook","url":"https://hooks.example.test/v?x=1","secretFile":{{Quote(secret)}}},
              {"type":"webhook","name":"local","url":"http://localhost:8080/v","secretFile":{{Quote(secret)}}},
              {"type":"webhook","name":"v4","url":"http://127.0.0.1/v","secretFile":{{Quote(secret)}}},
              {"type":"webhook","name":"v6","url":"http://[::1]:9000/v","secretFile":{{Quote(secret)}}}
            ]}
            """;

        OutputConfig config = OutputConfig.Parse(json);

        Assert.Equal(6, config.Channels.Count);
        Assert.Equal(repository, Assert.IsType<AdrGitChannelConfig>(config.Channels[0]).Repository);
        ContextChannelConfig context = Assert.IsType<ContextChannelConfig>(config.Channels[1]);
        Assert.Equal("context", context.Type);
        Assert.Equal(folder, context.Folder);
        WebhookChannelConfig hook = Assert.IsType<WebhookChannelConfig>(config.Channels[2]);
        Assert.Equal("webhook", hook.Type);
        Assert.Equal(new Uri("https://hooks.example.test/v?x=1"), hook.Url);
        Assert.Equal(secret, hook.SecretFile);
        Assert.Equal("localhost", Assert.IsType<WebhookChannelConfig>(config.Channels[3]).Url.Host);
        Assert.Equal("[::1]", Assert.IsType<WebhookChannelConfig>(config.Channels[5]).Url.Host);
    }

    public static TheoryData<string, string> RefusedNewTypes()
    {
        string folder = Quote(Path.Combine(Path.GetTempPath(), "inbox"));
        string secret = Quote(Path.Combine(Path.GetTempPath(), "hook.secret"));
        string repository = Quote(Path.Combine(Path.GetTempPath(), "repo"));
        string Hook(string url)
        {
            return $$"""{"channels":[{"type":"webhook","name":"w","url":{{Quote(url)}},"secretFile":{{secret}}}]}""";
        }

        return new TheoryData<string, string>
        {
            { """{"channels":[{"type":"context","name":"c"}]}""", OutputConfig.ContextFolderNotAbsolute },
            { """{"channels":[{"type":"context","name":"c","folder":"relative/inbox"}]}""",
                OutputConfig.ContextFolderNotAbsolute },
            { """{"channels":[{"type":"context","name":"c","folder":"  "}]}""", OutputConfig.ContextFolderNotAbsolute },
            { $$"""{"channels":[{"type":"context","name":"  ","folder":{{folder}}}]}""", OutputConfig.BlankName },
            { $$"""{"channels":[{"type":"context","name":"c","folder":1}]}""", OutputConfig.WrongValueType },
            { $$"""{"channels":[{"type":"webhook","name":"w","secretFile":{{secret}}}]}""",
                OutputConfig.WebhookUrlNotAbsolute },
            { Hook("hooks.example.test/v"), OutputConfig.WebhookUrlNotAbsolute },
            { Hook("http://hooks.example.test/v"), OutputConfig.WebhookUrlNotHttps },
            { Hook("http://10.0.0.1/v"), OutputConfig.WebhookUrlNotHttps },
            { Hook("http://localhost.evil.test/"), OutputConfig.WebhookUrlNotHttps },
            { Hook("ftp://hooks.example.test/"), OutputConfig.WebhookUrlNotHttps },
            { Hook("file:///etc/passwd"), OutputConfig.WebhookUrlNotHttps },
            { Hook("https://me:pw@hooks.example.test/"), OutputConfig.WebhookUrlUserInfo },
            { Hook("http://me@localhost/"), OutputConfig.WebhookUrlUserInfo },
            { """{"channels":[{"type":"webhook","name":"w","url":"https://hooks.example.test/"}]}""",
                OutputConfig.WebhookSecretNotAbsolute },
            {
                """
                {"channels":[{"type":"webhook","name":"w","url":"https://hooks.example.test/",
                "secretFile":"hook.secret"}]}
                """,
                OutputConfig.WebhookSecretNotAbsolute
            },
            {
                $$"""
                {"channels":[{"type":"adr-git","name":"Same","repository":{{repository}}},
                {"type":"context","name":"same","folder":{{folder}}}]}
                """,
                OutputConfig.DuplicateName
            },
            {
                $$"""
                {"channels":[{"type":"context","name":"x","folder":{{folder}}},
                {"type":"webhook","name":"x","url":"https://hooks.example.test/","secretFile":{{secret}}}]}
                """,
                OutputConfig.DuplicateName
            },
        };
    }

    [Theory]
    [MemberData(nameof(RefusedNewTypes))]
    public void RefusesABadContextOrWebhookChannelWithAFixedText(string json, string message)
    {
        OutputConfigException error = Assert.Throws<OutputConfigException>(() => OutputConfig.Parse(json));

        Assert.Equal(message, error.Message);
    }

    // Job 756, AC-3
    [Theory]
    [InlineData("http://proxy.example.test:3128", "http://proxy.example.test:3128/")]
    [InlineData("http://proxy.example.test", "http://proxy.example.test/")]
    [InlineData("http://proxy.example.test:3128/", "http://proxy.example.test:3128/")]
    [InlineData("  http://10.0.0.1:8080  ", "http://10.0.0.1:8080/")]
    [InlineData("http://[::1]:3128", "http://[::1]:3128/")]
    [InlineData("http://localhost:3128", "http://localhost:3128/")]
    [InlineData("HTTP://Proxy.Example.Test:3128/", "http://proxy.example.test:3128/")]
    public void ParsesAWebhookProxy(string proxy, string expected)
    {
        WebhookChannelConfig hook = ParseHook("https://hooks.example.test/v", Quote(proxy));

        Assert.NotNull(hook.Proxy);
        Assert.Equal(expected, hook.Proxy.AbsoluteUri);
    }

    // Job 756, AC-3
    [Fact]
    public void AMissingOrNullWebhookProxyIsNoProxy()
    {
        Assert.Null(ParseHook("https://hooks.example.test/v", null).Proxy);
        Assert.Null(ParseHook("https://hooks.example.test/v", "null").Proxy);
        Assert.Null(ParseHook("http://localhost:8080/v", "null").Proxy);
    }

    public static TheoryData<string, string, string> RefusedProxies()
    {
        const string Https = "https://hooks.example.test/v";
        return new TheoryData<string, string, string>
        {
            { Https, "", OutputConfig.WebhookProxyNotHttp },
            { Https, "   ", OutputConfig.WebhookProxyNotHttp },
            { Https, "https://proxy.example.test:3128", OutputConfig.WebhookProxyNotHttp },
            { Https, "socks5://proxy.example.test:1080", OutputConfig.WebhookProxyNotHttp },
            { Https, "socks4://proxy.example.test:1080", OutputConfig.WebhookProxyNotHttp },
            { Https, "HTTPS://proxy.example.test", OutputConfig.WebhookProxyNotHttp },
            { Https, "proxy.example.test:3128", OutputConfig.WebhookProxyNotHttp },
            { Https, "proxy.example.test", OutputConfig.WebhookProxyNotHttp },
            { Https, "//proxy.example.test:3128", OutputConfig.WebhookProxyNotHttp },
            { Https, "http://", OutputConfig.WebhookProxyNotHttp },
            { Https, "http:///", OutputConfig.WebhookProxyNotHttp },
            { Https, "http://proxy.example.test:3128/path", OutputConfig.WebhookProxyNotHttp },
            { Https, "http://proxy.example.test:3128//", OutputConfig.WebhookProxyNotHttp },
            { Https, "http://proxy.example.test:3128/?x=1", OutputConfig.WebhookProxyNotHttp },
            { Https, "http://proxy.example.test:3128?x=1", OutputConfig.WebhookProxyNotHttp },
            { Https, "http://proxy.example.test:3128/?", OutputConfig.WebhookProxyNotHttp },
            { Https, "http://proxy.example.test:3128/#top", OutputConfig.WebhookProxyNotHttp },
            { Https, "http://proxy.example.test:3128#", OutputConfig.WebhookProxyNotHttp },
            { Https, "file:///etc/passwd", OutputConfig.WebhookProxyNotHttp },
            { Https, "http://proxy.example.test:3128/.", OutputConfig.WebhookProxyNotHttp },
            { Https, "http://proxy.example.test:3128/..", OutputConfig.WebhookProxyNotHttp },
            { Https, "http://proxy.example.test:3128/./", OutputConfig.WebhookProxyNotHttp },
            { Https, "http://proxy.example.test:3128/a/..", OutputConfig.WebhookProxyNotHttp },
            { Https, "http://proxy.example.test:3128/%2e", OutputConfig.WebhookProxyNotHttp },
            { Https, "http://proxy.example.test:3128\\", OutputConfig.WebhookProxyNotHttp },
            { Https, "http://proxy.example.test:3128\\.", OutputConfig.WebhookProxyNotHttp },
            { Https, "http:\\\\proxy.example.test:3128", OutputConfig.WebhookProxyNotHttp },
            { Https, "http:proxy.example.test:3128", OutputConfig.WebhookProxyNotHttp },
            { Https, "http://me:pw@proxy.example.test:3128", OutputConfig.WebhookProxyUserInfo },
            { Https, "http://me@proxy.example.test", OutputConfig.WebhookProxyUserInfo },
            { Https, "http://:pw@proxy.example.test", OutputConfig.WebhookProxyUserInfo },
            { "http://localhost:8080/v", "http://proxy.example.test:3128", OutputConfig.WebhookProxyNeedsHttps },
            { "http://127.0.0.1/v", "http://proxy.example.test:3128", OutputConfig.WebhookProxyNeedsHttps },
            { "http://[::1]:9000/v", "http://127.0.0.1:3128", OutputConfig.WebhookProxyNeedsHttps },
        };
    }

    // Job 756, AC-3
    [Theory]
    [MemberData(nameof(RefusedProxies))]
    public void RefusesABadWebhookProxyWithAFixedText(string url, string proxy, string message)
    {
        OutputConfigException error = Assert.Throws<OutputConfigException>(() => ParseHook(url, Quote(proxy)));

        Assert.Equal(message, error.Message);
    }

    // Job 756, AC-3
    [Theory]
    [InlineData("3128")]
    [InlineData("true")]
    [InlineData("""{"url":"http://proxy.example.test:3128"}""")]
    [InlineData("""["http://proxy.example.test:3128"]""")]
    public void RefusesAWebhookProxyThatIsNotAString(string proxyJson)
    {
        OutputConfigException error = Assert.Throws<OutputConfigException>(
            () => ParseHook("https://hooks.example.test/v", proxyJson));

        Assert.Equal(OutputConfig.WrongValueType, error.Message);
    }

    // Job 756, AC-4
    [Theory]
    [MemberData(nameof(RefusedProxies))]
    public void TheConstructorRefusesTheSameWebhookProxies(string url, string proxy, string message)
    {
        if (!Uri.TryCreate(proxy.Trim(), UriKind.RelativeOrAbsolute, out Uri? proxyUri))
        {
            // Not a URI at all: there is no Uri to hand to the constructor.
            return;
        }

        string secret = Path.Combine(Path.GetTempPath(), "hook.secret");

        ArgumentException error = Assert.Throws<ArgumentException>(
            () => new WebhookChannelConfig("w", new Uri(url), secret, proxyUri));

        Assert.Equal(message, error.Message);
    }

    // Job 756, AC-4
    [Fact]
    public void TheConstructorTakesAGoodWebhookProxyOrNone()
    {
        string secret = Path.Combine(Path.GetTempPath(), "hook.secret");
        Uri url = new("https://hooks.example.test/v");
        Uri proxy = new("http://proxy.example.test:3128");

        Assert.Same(proxy, new WebhookChannelConfig("w", url, secret, proxy).Proxy);
        Assert.Null(new WebhookChannelConfig("w", url, secret, null).Proxy);
        Assert.Null(new WebhookChannelConfig("w", url, secret).Proxy);
        Assert.Null(new WebhookChannelConfig("w", new Uri("http://localhost/v"), secret, null).Proxy);
    }

    private static WebhookChannelConfig ParseHook(string url, string? proxyJson)
    {
        string secret = Quote(Path.Combine(Path.GetTempPath(), "hook.secret"));
        string proxy = proxyJson is null ? string.Empty : ",\"proxy\":" + proxyJson;
        string json = "{\"channels\":[{\"type\":\"webhook\",\"name\":\"w\",\"url\":" + Quote(url)
            + ",\"secretFile\":" + secret + proxy + "}]}";
        return Assert.IsType<WebhookChannelConfig>(Assert.Single(OutputConfig.Parse(json).Channels));
    }

    [Fact]
    public void EveryRefusalHasItsOwnText()
    {
        string[] texts =
        [
            OutputConfig.ContextFolderNotAbsolute, OutputConfig.WebhookUrlNotAbsolute, OutputConfig.WebhookUrlNotHttps,
            OutputConfig.WebhookUrlUserInfo, OutputConfig.WebhookSecretNotAbsolute, OutputConfig.RepositoryNotAbsolute,
            OutputConfig.BadFolder, OutputConfig.UnknownType, OutputConfig.DuplicateName,
            OutputConfig.WebhookProxyNotHttp, OutputConfig.WebhookProxyUserInfo, OutputConfig.WebhookProxyNeedsHttps,
        ];

        Assert.Equal(texts.Length, texts.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void CreateBuildsEveryChannelType()
    {
        string json = $$"""
            {"channels":[
              {"type":"adr-git","name":"adr","repository":{{Quote(Path.Combine(temp.FullName, "repo"))}}},
              {"type":"context","name":"context","folder":{{Quote(Path.Combine(temp.FullName, "inbox"))}}},
              {"type":"webhook","name":"hook","url":"https://hooks.example.test/",
               "secretFile":{{Quote(Path.Combine(temp.FullName, "s"))}}}
            ]}
            """;

        IReadOnlyList<IOutputChannel> channels = OutputChannels.Create(
            OutputConfig.Parse(json), new FakeTimeProvider(Requests.Start));

        Assert.Collection(
            channels,
            channel => Assert.IsType<GitAdrChannel>(channel),
            channel => Assert.IsType<ContextDropChannel>(channel),
            channel => Assert.IsType<WebhookChannel>(channel));
        Assert.Equal(["adr", "context", "hook"], channels.Select(channel => channel.Name));
    }

    private static string Quote(string text)
    {
        return System.Text.Json.JsonSerializer.Serialize(text);
    }
}
