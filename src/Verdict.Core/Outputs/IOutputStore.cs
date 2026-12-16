namespace Verdict.Core.Outputs;

/// <summary>Keeps output items. The JSON file store is in Verdict.Outputs.</summary>
public interface IOutputStore
{
    /// <summary>Adds an item; an item for the same channel and request must not exist.</summary>
    public void Add(OutputItem item);

    public OutputItem? Find(string channelName, string requestId);

    /// <summary>Pending items whose next attempt is due at <paramref name="now"/>, oldest first.</summary>
    public IReadOnlyList<OutputItem> Due(DateTimeOffset now);

    /// <summary>Every item, oldest first.</summary>
    public IReadOnlyList<OutputItem> All();

    /// <summary>Saves the item's changed state.</summary>
    public void Update(OutputItem item);
}

/// <summary>An output store in memory (lost on restart).</summary>
public sealed class InMemoryOutputStore : IOutputStore
{
    private readonly List<OutputItem> items = [];
    private readonly Lock gate = new();

    public void Add(OutputItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        lock (gate)
        {
            if (items.Any(existing => Same(existing, item.ChannelName, item.Record.Id)))
            {
                throw new ArgumentException("An output item for this channel and request exists.", nameof(item));
            }

            items.Add(item);
        }
    }

    public OutputItem? Find(string channelName, string requestId)
    {
        lock (gate)
        {
            return items.FirstOrDefault(item => Same(item, channelName, requestId));
        }
    }

    public IReadOnlyList<OutputItem> Due(DateTimeOffset now)
    {
        lock (gate)
        {
            return items
                .Where(item => item.State == OutputState.Pending && item.NextAttemptAt <= now)
                .OrderBy(item => item.CreatedAt)
                .ToList();
        }
    }

    public IReadOnlyList<OutputItem> All()
    {
        lock (gate)
        {
            return items.OrderBy(item => item.CreatedAt).ToList();
        }
    }

    public void Update(OutputItem item)
    {
        // The items are kept by reference, so a change is already saved.
    }

    /// <summary>True when the item belongs to this channel and request (both compared ordinally).</summary>
    public static bool Same(OutputItem item, string channelName, string requestId)
    {
        ArgumentNullException.ThrowIfNull(item);
        return string.Equals(item.ChannelName, channelName, StringComparison.Ordinal)
            && string.Equals(item.Record.Id, requestId, StringComparison.Ordinal);
    }
}
