namespace Verdict.Core;

/// <summary>How the deciders' verdicts decide a request (exact meaning in docs/model.md).</summary>
public enum DecisionRule
{
    /// <summary>One decider; their verdict decides at once.</summary>
    SingleOwner,

    /// <summary>Decided when every decider's current verdict names the same option.</summary>
    AllAgree,

    /// <summary>Decided when one option has the current verdicts of more than half of all deciders.</summary>
    Majority,

    /// <summary>
    /// One decider (the owner) and at least one consulted person; the owner's verdict is accepted once every
    /// consulted person has commented or the deadline has passed, and then decides at once.
    /// </summary>
    ConsultThenOwner,
}
