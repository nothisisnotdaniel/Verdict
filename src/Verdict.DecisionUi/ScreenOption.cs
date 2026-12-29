namespace Verdict.DecisionUi;

/// <summary>One option card of a <see cref="DecisionScreen"/>. The screen cleans the texts before it shows them; the
/// id goes back to the host unchanged.</summary>
public sealed class ScreenOption
{
    public required string Id { get; init; }

    public required string Title { get; init; }

    public IReadOnlyList<string> Pros { get; init; } = [];

    public IReadOnlyList<string> Cons { get; init; } = [];

    public bool Recommended { get; init; }

    /// <summary>True for the option that was decided; shown only while the cards are not selectable.</summary>
    public bool Chosen { get; init; }
}
