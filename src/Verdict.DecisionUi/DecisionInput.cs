namespace Verdict.DecisionUi;

/// <summary>What the decide button hands to the host.</summary>
public sealed record DecisionInput
{
    /// <summary>The chosen option's id; null when none is chosen.</summary>
    public string? OptionId { get; init; }

    /// <summary>The reason as typed.</summary>
    public string Reason { get; init; } = "";
}
