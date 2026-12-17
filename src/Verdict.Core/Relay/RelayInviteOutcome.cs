namespace Verdict.Core.Relay;

/// <summary>What <see cref="RelayClient.PutInviteAsync"/> did (docs/relay.md, "Invites").</summary>
public enum RelayInviteOutcome
{
    /// <summary>The relay stored the card (201).</summary>
    Stored,

    /// <summary>The relay or this client holds as many invites as it may, or the client is over its rate (429,
    /// 507).</summary>
    Full,

    /// <summary>The relay has no invite endpoint (404, 405): an older relay.</summary>
    NotOffered,

    /// <summary>Any other answer (400, 409, 413, 415, 5xx, …), a network error or a timeout.</summary>
    Failed,
}
