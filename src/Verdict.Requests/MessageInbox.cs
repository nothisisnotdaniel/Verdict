using Verdict.Core.Relay;
using Verdict.Identity;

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

/// <summary>The outbox the relay poller works on: what is due is read from disk, and a new delivery state is saved
/// under the identity lock and told to the app, so the Sent page shows it.</summary>
internal sealed class ServiceOutbox : IOutboxStore
{
    private readonly RequestService service;
    private readonly FileOutboxStore store;

    public ServiceOutbox(RequestService service, FileOutboxStore store)
    {
        this.service = service;
        this.store = store;
    }

    public void Add(OutboxItem item)
    {
        store.Add(item);
    }

    public OutboxItem? Find(string id)
    {
        return store.Find(id);
    }

    public IReadOnlyList<OutboxItem> Due(DateTimeOffset now)
    {
        return service.DueItems(now);
    }

    public void Update(OutboxItem item)
    {
        service.UpdateItem(item);
    }
}
