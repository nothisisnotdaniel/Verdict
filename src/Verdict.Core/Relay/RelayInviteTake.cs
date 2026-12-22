namespace Verdict.Core.Relay;

/// <summary>The result of <see cref="RelayClient.TakeInviteAsync"/>: the outcome and, for
/// <see cref="RelayTakeOutcome.Taken"/> only, the card bytes.</summary>
public sealed class RelayInviteTake
{
    /// <summary>Makes a result.</summary>
    public RelayInviteTake(RelayTakeOutcome outcome, byte[]? card)
    {
        Outcome = outcome;
        Card = card;
    }

    /// <summary>What the relay answered.</summary>
    public RelayTakeOutcome Outcome { get; }

    /// <summary>The card bytes; null unless <see cref="Outcome"/> is <see cref="RelayTakeOutcome.Taken"/>.</summary>
    public byte[]? Card { get; }
}
