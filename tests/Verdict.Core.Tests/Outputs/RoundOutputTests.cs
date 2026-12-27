using System.Text;
using System.Text.Json.Nodes;
using Verdict.Core.Outputs;
using Verdict.Outputs;
using Verdict.Tests.Shared;

namespace Verdict.Core.Tests.Outputs;

/// <summary>Job 709 AC-5 to AC-7 and AC-11: each decision round of a request is published on its own, and the
/// outputs name the round and the decision it supersedes.</summary>
public sealed class RoundOutputTests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("verdict-rounds-");

    public void Dispose()
    {
        TempFolders.Delete(temp.FullName);
    }

    /// <summary>The decided request (Ann chose b), reopened and decided again (Ann chose a).</summary>
    private static DecisionRequest RoundTwo(DecisionRef? supersedes = null)
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Draft(clock);
        request.SetSupersedes(supersedes);
        request.Open(Requests.Start);
        request.GiveVerdict(Requests.Ann, "b", "cheaper");
        clock.Advance(TimeSpan.FromHours(1));
        request.Reopen(clock.GetUtcNow(), null);
        request.GiveVerdict(Requests.Ann, "a", "faster");
        return request;
    }

    // AC-5
    [Fact]
    public void From_RoundOne_CopiesTheRequestsSupersedes()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Draft(clock);
        request.SetSupersedes(new DecisionRef("old-request", 2));
        request.Open(Requests.Start);
        request.GiveVerdict(Requests.Ann, "b", null);

        DecisionRecord record = DecisionRecord.From(request);

        Assert.Equal(1, record.Round);
        Assert.Equal(new DecisionRef("old-request", 2), record.Supersedes);
        Assert.Equal("request-1", record.PublicationId);
        Assert.Null(Records.Decided().Supersedes);
        Assert.Equal("request-1", Records.Decided().PublicationId);
    }

    // AC-5: round N >= 2 supersedes round N-1 of the same request, whatever the request itself supersedes.
    [Fact]
    public void From_RoundTwo_SupersedesRoundOne()
    {
        DecisionRecord record = DecisionRecord.From(RoundTwo(new DecisionRef("old-request", 1)));

        Assert.Equal(2, record.Round);
        Assert.Equal(new DecisionRef("request-1", 1), record.Supersedes);
        Assert.Equal("request-1@2", record.PublicationId);
        Assert.Equal("a", record.DecidedOption.Id);
        Assert.Equal("faster", Assert.Single(record.Verdicts).Reason);
    }

    // AC-6
    [Fact]
    public void Enqueue_RoundTwo_GetsNewItems_SameRoundKeepsOne()
    {
        FakeTimeProvider clock = new(Requests.Start);
        InMemoryOutputStore store = new();
        OutputQueue queue = new([new ScriptedChannel("adr", () => PublishResult.Published)], store, clock);

        OutputItem first = Assert.Single(queue.Enqueue(Records.Decided()));
        OutputItem second = Assert.Single(queue.Enqueue(DecisionRecord.From(RoundTwo())));
        OutputItem again = Assert.Single(queue.Enqueue(DecisionRecord.From(RoundTwo())));

        Assert.NotSame(first, second);
        Assert.Same(second, again);
        Assert.Equal(2, store.All().Count);
        Assert.Same(second, store.Find("adr", "request-1@2"));
        Assert.Same(first, store.Find("adr", "request-1"));
    }

    // AC-6
    [Fact]
    public void JsonOutputStore_KeepsRoundAndSupersedes_OlderFileReadsAsRoundOne()
    {
        string file = Path.Combine(temp.FullName, "outputs-queue.json");
        FakeTimeProvider clock = new(Requests.Start);
        OutputQueue queue = new(
            [new ScriptedChannel("adr", () => PublishResult.RetryLater("Down."))], new JsonOutputStore(file), clock);
        queue.Enqueue(Records.With(id: "r1", supersedes: new DecisionRef("r0", 3)));
        queue.Enqueue(Records.With(id: "r2", round: 2, supersedes: new DecisionRef("r2", 1)));

        List<OutputItem> items = Sorted(new JsonOutputStore(file));

        Assert.Equal((1, new DecisionRef("r0", 3)), (items[0].Record.Round, items[0].Record.Supersedes));
        Assert.Equal((2, new DecisionRef("r2", 1)), (items[1].Record.Round, items[1].Record.Supersedes));
        Assert.NotNull(new JsonOutputStore(file).Find("adr", "r2@2"));

        JsonNode root = JsonNode.Parse(File.ReadAllText(file))!;
        int removed = 0;
        foreach (JsonNode? node in Descendants(root))
        {
            if (node is JsonObject record && record.ContainsKey("supersedes"))
            {
                Assert.True(record.Remove("round"));
                Assert.True(record.Remove("supersedes"));
                removed++;
            }
        }

        Assert.Equal(2, removed);
        File.WriteAllText(file, root.ToJsonString());
        List<OutputItem> old = Sorted(new JsonOutputStore(file));

        Assert.All(old, item => Assert.Equal((1, (DecisionRef?)null), (item.Record.Round, item.Record.Supersedes)));
    }

    // AC-7
    [Fact]
    public void DecisionJson_WritesAndReadsRoundAndSupersedes()
    {
        DecisionRecord record = Records.With(round: 3, supersedes: new DecisionRef("request-1", 2));

        byte[] json = DecisionJson.Write(record);
        DecisionRecord read = DecisionJson.Read(json);

        Assert.Contains(
            "\"version\":1,", Encoding.UTF8.GetString(json), StringComparison.Ordinal);
        Assert.EndsWith(
            ",\"round\":3,\"supersedes\":{\"id\":\"request-1\",\"round\":2}}",
            Encoding.UTF8.GetString(json),
            StringComparison.Ordinal);
        Assert.Equal((3, new DecisionRef("request-1", 2)), (read.Round, read.Supersedes));
        Assert.Equal(json, DecisionJson.Write(read));
    }

    // AC-7
    [Fact]
    public void DecisionJson_WithoutRoundFields_ReadsAsRoundOne()
    {
        string json = Encoding.UTF8.GetString(DecisionJson.Write(Records.Decided()));
        string suffix = ",\"round\":1,\"supersedes\":null}";
        Assert.EndsWith(suffix, json, StringComparison.Ordinal);

        DecisionRecord read = DecisionJson.Read(Encoding.UTF8.GetBytes(json[..^suffix.Length] + "}"));

        Assert.Equal((1, (DecisionRef?)null), (read.Round, read.Supersedes));
    }

    // AC-7
    [Theory]
    [InlineData("\"round\":0,\"supersedes\":null")]
    [InlineData("\"round\":-1,\"supersedes\":null")]
    [InlineData("\"round\":\"1\",\"supersedes\":null")]
    [InlineData("\"round\":1.5,\"supersedes\":null")]
    [InlineData("\"round\":1,\"supersedes\":\"request-0\"")]
    [InlineData("\"round\":1,\"supersedes\":{\"id\":\"request-0\"}")]
    [InlineData("\"round\":1,\"supersedes\":{\"id\":\"\",\"round\":1}")]
    [InlineData("\"round\":1,\"supersedes\":{\"id\":\"request-0\",\"round\":0}")]
    [InlineData("\"round\":1,\"supersedes\":{\"id\":7,\"round\":1}")]
    public void DecisionJson_BadRoundOrRef_Refused(string broken)
    {
        string json = Encoding.UTF8.GetString(DecisionJson.Write(Records.Decided()));
        string valid = "\"round\":1,\"supersedes\":null";
        Assert.Contains(valid, json, StringComparison.Ordinal);

        DecisionJsonException error = Assert.Throws<DecisionJsonException>(
            () => DecisionJson.Read(Encoding.UTF8.GetBytes(json.Replace(valid, broken, StringComparison.Ordinal))));

        Assert.Equal("The decision JSON does not describe a valid decision.", error.Message);
    }

    // AC-11
    [Fact]
    public async Task ContextDrop_WritesOneFilePerRound()
    {
        ContextDropChannel channel = new(new ContextChannelConfig("context", temp.FullName));

        await channel.PublishAsync(Records.Decided(), CancellationToken.None);
        PublishResult result = await channel.PublishAsync(DecisionRecord.From(RoundTwo()), CancellationToken.None);

        Assert.Equal(PublishOutcome.Published, result.Outcome);
        Assert.Equal(
            ["request-1.json", "request-1@2.json"],
            Directory.GetFiles(temp.FullName).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(2, DecisionJson.Read(File.ReadAllBytes(Path.Combine(temp.FullName, "request-1@2.json"))).Round);
    }

    // AC-11
    [Fact]
    public void ContextText_RoundTwo_NamesRoundAndSupersededDecision()
    {
        string round2 = ContextDecisionText.Render(Records.With(round: 2, supersedes: new DecisionRef("request-1", 1)));
        string superseding = ContextDecisionText.Render(
            Records.With(id: "request-2", supersedes: new DecisionRef("request-1", 3)));

        string[] lines = round2.TrimEnd('\n').Split('\n');
        Assert.Equal("Verdict request request-1 (round 2), decided 2026-12-15.", lines[^2]);
        Assert.Equal("Supersedes verdict request request-1 (round 1).", lines[^1]);
        string[] others = superseding.TrimEnd('\n').Split('\n');
        Assert.Equal("Verdict request request-2, decided 2026-12-15.", others[^2]);
        Assert.Equal("Supersedes verdict request request-1 (round 3).", others[^1]);
        Assert.EndsWith(
            "Verdict request request-1, decided 2026-12-15.\n",
            ContextDecisionText.Render(Records.Decided()),
            StringComparison.Ordinal);
    }

    private static List<OutputItem> Sorted(JsonOutputStore store)
    {
        return store.All().OrderBy(item => item.Record.Id, StringComparer.Ordinal).ToList();
    }

    private static IEnumerable<JsonNode?> Descendants(JsonNode? node)
    {
        yield return node;
        IEnumerable<JsonNode?> children = node switch
        {
            JsonObject obj => obj.Select(pair => pair.Value),
            JsonArray array => array,
            _ => [],
        };
        foreach (JsonNode? child in children.ToList())
        {
            foreach (JsonNode? inner in Descendants(child))
            {
                yield return inner;
            }
        }
    }
}
