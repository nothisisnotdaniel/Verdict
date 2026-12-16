namespace Verdict.Core.Relay;

/// <summary>Keeps outbox items: <see cref="InMemoryOutboxStore"/> here, the desktop's <c>FileOutboxStore</c> on
/// disk.</summary>
public interface IOutboxStore
{
    public void Add(OutboxItem item);

    public OutboxItem? Find(string id);

    /// <summary>Items not yet delivered whose next attempt is due at <paramref name="now"/>, oldest first.</summary>
    public IReadOnlyList<OutboxItem> Due(DateTimeOffset now);

    /// <summary>Saves the item's changed state.</summary>
    public void Update(OutboxItem item);
}

/// <summary>An outbox store in memory (lost on restart).</summary>
public sealed class InMemoryOutboxStore : IOutboxStore
{
    private readonly List<OutboxItem> items = [];
    private readonly Lock gate = new();

    public void Add(OutboxItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        lock (gate)
        {
            if (items.Any(existing => existing.Id == item.Id))
            {
                throw new ArgumentException("An outbox item with this id exists.", nameof(item));
            }

            items.Add(item);
        }
    }

    public OutboxItem? Find(string id)
    {
        lock (gate)
        {
            return items.FirstOrDefault(item => item.Id == id);
        }
    }

    public IReadOnlyList<OutboxItem> Due(DateTimeOffset now)
    {
        lock (gate)
        {
            return items
                .Where(item => item.State == OutboxState.NotYetDelivered && item.NextAttemptAt <= now)
                .OrderBy(item => item.CreatedAt)
                .ToList();
        }
    }

    public void Update(OutboxItem item)
    {
        // The items are kept by reference, so a change is already saved.
    }
}
