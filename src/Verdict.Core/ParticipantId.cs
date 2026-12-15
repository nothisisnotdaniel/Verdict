namespace Verdict.Core;

/// <summary>
/// Identifies a participant (asker, decider or consulted person). A plain, non-blank string compared ordinally;
/// keys replace it with a later job.
/// </summary>
public sealed record ParticipantId
{
    public ParticipantId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }

    public override string ToString()
    {
        return Value;
    }
}
