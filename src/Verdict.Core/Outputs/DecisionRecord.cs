namespace Verdict.Core.Outputs;

/// <summary>
/// An immutable snapshot of a decided request, which output channels publish. Its lists are copies, so later changes to
/// the request (or to lists given to it) never change the record. Text is stored as given (untrusted); each channel
/// cleans it where it writes it.
/// </summary>
public sealed class DecisionRecord
{
    public DecisionRecord(
        string id,
        ParticipantId asker,
        string question,
        string context,
        IEnumerable<DecisionOption> options,
        string? recommendation,
        IEnumerable<ParticipantId> deciders,
        IEnumerable<ParticipantId> consulted,
        DecisionRule rule,
        IEnumerable<Verdict> verdicts,
        string decidedOptionId,
        DateTimeOffset decidedAt,
        ContextSource? contextSource = null,
        int round = 1,
        DecisionRef? supersedes = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(asker);
        ArgumentNullException.ThrowIfNull(question);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(deciders);
        ArgumentNullException.ThrowIfNull(consulted);
        ArgumentNullException.ThrowIfNull(verdicts);
        ArgumentNullException.ThrowIfNull(decidedOptionId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(round);
        Id = id;
        Asker = asker;
        Question = question;
        Context = context;
        Options = Copy(options, nameof(options));
        Recommendation = recommendation;
        Deciders = Copy(deciders, nameof(deciders));
        Consulted = Copy(consulted, nameof(consulted));
        Rule = rule;
        Verdicts = Copy(verdicts, nameof(verdicts));
        DecidedOption = Options.FirstOrDefault(
                option => string.Equals(option.Id, decidedOptionId, StringComparison.Ordinal))
            ?? throw new ArgumentException("The decided option is not one of the options.", nameof(decidedOptionId));
        DecidedAt = decidedAt;
        ContextSource = contextSource;
        Round = round;
        Supersedes = supersedes;
    }

    public string Id { get; }

    public ParticipantId Asker { get; }

    public string Question { get; }

    public string Context { get; }

    public IReadOnlyList<DecisionOption> Options { get; }

    /// <summary>The id of the recommended option, or null for none.</summary>
    public string? Recommendation { get; }

    public IReadOnlyList<ParticipantId> Deciders { get; }

    public IReadOnlyList<ParticipantId> Consulted { get; }

    public DecisionRule Rule { get; }

    /// <summary>The current verdict of each decider who gave one, when the request was decided.</summary>
    public IReadOnlyList<Verdict> Verdicts { get; }

    public DecisionOption DecidedOption { get; }

    public DateTimeOffset DecidedAt { get; }

    /// <summary>The Context note and <c>?d</c> question the request came from, or null. Not to be confused with
    /// <see cref="Context"/>, the request's context text.</summary>
    public ContextSource? ContextSource { get; }

    /// <summary>The decision round of the request this record publishes (1 unless the request was reopened).</summary>
    public int Round { get; }

    /// <summary>The decision this one supersedes: for round 2 or more the request's own last past round (a round
    /// that ended without a decision has none), else the request's <see cref="DecisionRequest.Supersedes"/>; null for
    /// none.</summary>
    public DecisionRef? Supersedes { get; }

    /// <summary>The id this round is published under: <see cref="Id"/> for round 1, <c>&lt;id&gt;@&lt;N&gt;</c> for
    /// round N of 2 or more ('@' is never part of a request id, so it never collides with another request).</summary>
    public string PublicationId => Round == 1
        ? Id
        : Id + "@" + Round.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Copies a <see cref="RequestStatus.Decided"/> request; any other status is refused.</summary>
    public static DecisionRecord From(DecisionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Status != RequestStatus.Decided || request.DecidedOption is null || request.DecidedAt is null)
        {
            throw new DecisionException("Only a decided request can be published.");
        }

        return new DecisionRecord(
            request.Id,
            request.Asker,
            request.Question,
            request.Context,
            request.Options,
            request.Recommendation,
            request.Deciders,
            request.Consulted,
            request.Rule,
            request.Verdicts,
            request.DecidedOption.Id,
            request.DecidedAt.Value,
            request.ContextSource,
            request.Round,
            request.Round >= 2 && request.PastRounds.Count > 0
                ? new DecisionRef(request.Id, request.PastRounds[^1].Round)
                : request.Supersedes);
    }

    private static IReadOnlyList<T> Copy<T>(IEnumerable<T> items, string name)
    {
        T[] copy = items.ToArray();
        if (copy.Any(item => item is null))
        {
            throw new ArgumentException("A list holds a null entry.", name);
        }

        return Array.AsReadOnly(copy);
    }
}
