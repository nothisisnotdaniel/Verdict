namespace Verdict.Core.Relay;

/// <summary>Takes fetched messages. The poller deletes a message from the relay only after this accepted it.</summary>
public interface IRelayInbox
{
    /// <summary>True when the message is kept (or deliberately dropped) and may be deleted from the relay. False or
    /// an exception only for a passing local problem (for example a full disk): the message stays on the relay and
    /// is fetched first again. A blob that fails to unseal or verify must return true (dropped), or 100 such blobs
    /// would hide every newer message, since a fetch returns only the oldest 100.</summary>
    public Task<bool> AcceptAsync(RelayMessage message, CancellationToken cancel);
}
