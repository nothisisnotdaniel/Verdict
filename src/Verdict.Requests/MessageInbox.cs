using Verdict.Core.Relay;

namespace Verdict.Requests;

/// <summary>Hands each fetched blob to <see cref="RequestService.Receive"/>.</summary>
internal sealed class MessageInbox : IRelayInbox
{
    private readonly RequestService service;

    public MessageInbox(RequestService service)
    {
        this.service = service;
    }

    public Task<bool> AcceptAsync(RelayMessage message, CancellationToken cancel)
    {
        return Task.FromResult(service.Receive(message));
    }
}

/// <summary>The outbox the relay poller writes delivery states to; tells the app after each change, so the Sent
/// page shows the new state.</summary>
internal sealed class NotifyingOutbox : IOutboxStore
{
    private readonly IOutboxStore inner;
    private readonly Action changed;

    public NotifyingOutbox(IOutboxStore inner, Action changed)
    {
        this.inner = inner;
        this.changed = changed;
    }

    public void Add(OutboxItem item)
    {
        inner.Add(item);
        changed();
    }

    public OutboxItem? Find(string id)
    {
        return inner.Find(id);
    }

    public IReadOnlyList<OutboxItem> Due(DateTimeOffset now)
    {
        return inner.Due(now);
    }

    public void Update(OutboxItem item)
    {
        inner.Update(item);
        changed();
    }
}
