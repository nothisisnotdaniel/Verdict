using Verdict.Core.Outputs;
using Verdict.Outputs;

namespace Verdict.Core.Tests.Outputs;

/// <summary>AC-9: the JSON file store keeps items and their records across instances.</summary>
public sealed class JsonOutputStoreTests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("verdict-store-");

    public void Dispose()
    {
        temp.Delete(recursive: true);
    }

    [Fact]
    public async Task ItemsAndRecordsSurviveANewInstance()
    {
        string file = Path.Combine(temp.FullName, "state", "outputs-queue.json");
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRecord record = Records.With(context: "Line one\nLine two", reason: "cheaper");
        ScriptedChannel channel = new("adr", () => PublishResult.RetryLater("Down."));
        OutputQueue queue = new([channel], new JsonOutputStore(file), clock);
        queue.Enqueue(record);
        await queue.RunDueAsync(CancellationToken.None);

        JsonOutputStore reloaded = new(file);

        OutputItem item = Assert.Single(reloaded.All());
        Assert.Equal("adr", item.ChannelName);
        Assert.Equal(OutputState.Pending, item.State);
        Assert.Equal(1, item.Attempts);
        Assert.Equal("Down.", item.LastError);
        Assert.Equal(Requests.Start.AddSeconds(30), item.NextAttemptAt);
        Assert.Equal(Requests.Start, item.CreatedAt);
        Assert.Equal(AdrDocument.Render(record, 1), AdrDocument.Render(item.Record, 1));
        Assert.Equal(record.Asker, item.Record.Asker);
        Assert.Equal(record.Recommendation, item.Record.Recommendation);
        Assert.Equal(["outputs-queue.json"], Directory.GetFiles(Path.GetDirectoryName(file)!).Select(Path.GetFileName));
    }

    [Fact]
    public async Task AQueueOnTheReloadedStoreRetriesThePendingItem()
    {
        string file = Path.Combine(temp.FullName, "outputs-queue.json");
        FakeTimeProvider clock = new(Requests.Start);
        ScriptedChannel down = new("adr", () => PublishResult.RetryLater("Down."));
        OutputQueue first = new([down], new JsonOutputStore(file), clock);
        first.Enqueue(Records.Decided());
        await first.RunDueAsync(CancellationToken.None);

        ScriptedChannel up = new("adr", () => PublishResult.Published);
        JsonOutputStore store = new(file);
        OutputQueue second = new([up], store, clock);
        await second.RunDueAsync(CancellationToken.None);
        Assert.Equal(0, up.Calls);

        clock.Advance(TimeSpan.FromSeconds(30));
        await second.RunDueAsync(CancellationToken.None);

        Assert.Equal(1, up.Calls);
        Assert.Empty(second.Failures);
        Assert.Equal(OutputState.Published, Assert.Single(new JsonOutputStore(file).All()).State);
    }

    [Fact]
    public void AnUnreadableFileIsRefusedWithAFixedText()
    {
        string file = Path.Combine(temp.FullName, "outputs-queue.json");
        File.WriteAllText(file, "{broken");

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => new JsonOutputStore(file));

        Assert.Equal(JsonOutputStore.Unreadable, error.Message);
    }
}
