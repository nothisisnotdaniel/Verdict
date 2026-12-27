namespace Verdict.Core;

/// <summary>An earlier, decided round of a reopened request: its number, the chosen option's id, when it was decided
/// and the verdicts it was decided with (a copy).</summary>
public sealed class DecisionRound
{
    public DecisionRound(int round, string decidedOptionId, DateTimeOffset decidedAt, IEnumerable<Verdict> verdicts)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(round);
        ArgumentException.ThrowIfNullOrWhiteSpace(decidedOptionId);
        ArgumentNullException.ThrowIfNull(verdicts);
        Verdict[] copy = verdicts.ToArray();
        if (copy.Any(verdict => verdict is null))
        {
            throw new ArgumentException("A verdict is null.", nameof(verdicts));
        }

        Round = round;
        DecidedOptionId = decidedOptionId;
        DecidedAt = decidedAt;
        Verdicts = Array.AsReadOnly(copy);
    }

    public int Round { get; }

    public string DecidedOptionId { get; }

    public DateTimeOffset DecidedAt { get; }

    public IReadOnlyList<Verdict> Verdicts { get; }
}
