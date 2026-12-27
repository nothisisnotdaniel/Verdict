namespace Verdict.Core.Relay;

/// <summary>One message fetched from the own mailbox: the relay's id, when the relay received it, and the sealed
/// blob as posted (opaque here).</summary>
public sealed class RelayMessage
{
    public RelayMessage(string id, DateTimeOffset receivedAt, byte[] blob)
    {
        Id = id;
        ReceivedAt = receivedAt;
        Blob = blob;
    }

    public string Id { get; }

    public DateTimeOffset ReceivedAt { get; }

    public byte[] Blob { get; }
}
