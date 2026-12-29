namespace Verdict.DecisionUi;

/// <summary>What the user has typed into the Add option form so far, exactly as typed.</summary>
public sealed record NewOption
{
    public string Title { get; init; } = "";

    /// <summary>One pro per line.</summary>
    public string Pros { get; init; } = "";

    /// <summary>One con per line.</summary>
    public string Cons { get; init; } = "";

    public string Reason { get; init; } = "";
}
