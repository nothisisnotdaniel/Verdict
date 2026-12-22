namespace Verdict.Core.Relay;

/// <summary>What <see cref="RelayClient.TakeInviteAsync"/> got from the relay (docs/relay.md, "Invites").</summary>
public enum RelayTakeOutcome
{
    /// <summary>The relay handed out the card (200 with at most 512 bytes).</summary>
    Taken,

    /// <summary>The relay holds no such invite: unknown, used up or expired (404).</summary>
    NotFound,

    /// <summary>The relay answered with any other status (for example 400, 429, 5xx).</summary>
    Refused,
}
