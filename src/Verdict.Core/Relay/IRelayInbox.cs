namespace Verdict.Core.Relay;

/// <summary>Takes fetched messages. The poller deletes a message from the relay only after this accepted it.</summary>
public interface IRelayInbox
{
    /// <summary>True when the message is kept (or deliberately dropped) and may be deleted from the relay.</summary>
    public Task<bool> AcceptAsync(RelayMessage message, CancellationToken cancel);
}
