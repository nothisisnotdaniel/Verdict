namespace Verdict.Core;

/// <summary>One decision round of a request: the request id and the round (1 or more). Equal when both are equal
/// (the id compared ordinally).</summary>
public sealed record DecisionRef
{
    public DecisionRef(string requestId, int round)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(round);
        RequestId = requestId;
        Round = round;
    }

    public string RequestId { get; }

    public int Round { get; }
}
