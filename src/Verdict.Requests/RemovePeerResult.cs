namespace Verdict.Requests;

/// <summary>What <see cref="RequestService.RemovePeer"/> did: removed the peer (<see cref="Refusal"/> is null), or
/// refused.</summary>
public sealed class RemovePeerResult
{
    /// <summary>The fixed refusal text, or null when the peer was removed.</summary>
    public required string? Refusal { get; init; }

    /// <summary>The open requests of this instance that block the removal
    /// (<see cref="RequestService.PeerInOpenRequests"/>), newest first; empty for any other outcome.</summary>
    public required IReadOnlyList<BlockingRequest> Blocking { get; init; }
}

/// <summary>An open request of this instance in which a peer takes part that the user wants to remove.</summary>
public sealed class BlockingRequest
{
    /// <summary>The request's key (<see cref="RequestView.Key"/>).</summary>
    public required string Key { get; init; }

    /// <summary>The question as stored (shown through <see cref="Core.SafeText"/>).</summary>
    public required string Question { get; init; }
}
