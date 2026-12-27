namespace Verdict.Core;

/// <summary>A decider's verdict: the option they chose, when, and an optional reason, stored as given.</summary>
public sealed class Verdict
{
    public Verdict(ParticipantId decider, string optionId, DateTimeOffset at, string? reason)
    {
        ArgumentNullException.ThrowIfNull(decider);
        ArgumentNullException.ThrowIfNull(optionId);
        Decider = decider;
        OptionId = optionId;
        At = at;
        Reason = reason;
    }

    public ParticipantId Decider { get; }

    public string OptionId { get; }

    public DateTimeOffset At { get; }

    public string? Reason { get; }
}
