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
            { $$"""{"channels":[{"type":"webhook","name":"a","repository":{{repository}}}]}""",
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

    private static string Quote(string text)
    {
        return System.Text.Json.JsonSerializer.Serialize(text);
    }
}
