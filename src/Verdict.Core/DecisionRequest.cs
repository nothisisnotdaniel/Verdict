namespace Verdict.Core;

/// <summary>
/// A question that needs deciding, with its lifecycle draft -> open -> decided | undecided | withdrawn.
/// Every refused action throws <see cref="DecisionException"/> and leaves the request unchanged. Text (question,
/// context, options, comments, reasons) is stored as given and never interpreted. The rules, transitions and refused
/// actions are described in docs/model.md.
/// </summary>
public sealed class DecisionRequest
{
    private const string InvalidRecord = "The request record is not valid.";

    private readonly TimeProvider time;
    private readonly List<Comment> comments = [];
    private readonly List<Verdict> verdicts = [];
    private readonly List<DecisionRound> pastRounds = [];
    private IReadOnlyList<DecisionOption> options = [];
    private IReadOnlyList<ParticipantId> deciders = [];
    private IReadOnlyList<ParticipantId> consulted = [];

    public DecisionRequest(string id, ParticipantId asker, TimeProvider time)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(asker);
        ArgumentNullException.ThrowIfNull(time);
        Id = id;
        Asker = asker;
        this.time = time;
    }

    public string Id { get; }

    public ParticipantId Asker { get; }

    public RequestStatus Status { get; private set; } = RequestStatus.Draft;

    public string Question { get; private set; } = "";

    public string Context { get; private set; } = "";

    public IReadOnlyList<DecisionOption> Options => options;

    /// <summary>The id of the recommended option, or null for none.</summary>
    public string? Recommendation { get; private set; }

    public IReadOnlyList<ParticipantId> Deciders => deciders;

    public IReadOnlyList<ParticipantId> Consulted => consulted;

    public DecisionRule Rule { get; private set; } = DecisionRule.SingleOwner;

    public DateTimeOffset? Deadline { get; private set; }

    public DeadlineOutcome DeadlineOutcome { get; private set; } = DeadlineOutcome.CloseUndecided;

    public IReadOnlyList<Comment> Comments => comments.AsReadOnly();

    /// <summary>The current verdict of each decider who gave one (a later verdict replaces an earlier one).</summary>
    public IReadOnlyList<Verdict> Verdicts => verdicts.AsReadOnly();

    /// <summary>The chosen option once <see cref="RequestStatus.Decided"/>, otherwise null.</summary>
    public DecisionOption? DecidedOption { get; private set; }

    /// <summary>When the request was decided (from the <see cref="TimeProvider"/>), otherwise null.</summary>
    public DateTimeOffset? DecidedAt { get; private set; }

    /// <summary>When <see cref="CheckDeadline"/> found an <see cref="DeadlineOutcome.Escalate"/> deadline passed
    /// (the request stays open and the asker may decide), otherwise null.</summary>
    public DateTimeOffset? EscalatedAt { get; private set; }

    /// <summary>True when the asker decided the escalated request (<see cref="DecideAsAsker"/>).</summary>
    public bool DecidedByAsker { get; private set; }

    /// <summary>The Context note and <c>?d</c> question this request came from, or null when it did not come from
    /// Context.</summary>
    public ContextSource? ContextSource { get; private set; }

    /// <summary>The current decision round: 1 for a new request, raised by each <see cref="Reopen"/>.</summary>
    public int Round { get; private set; } = 1;

    /// <summary>The decided rounds before <see cref="Round"/>, oldest first.</summary>
    public IReadOnlyList<DecisionRound> PastRounds => pastRounds.AsReadOnly();

    /// <summary>The earlier decision (request id and round) this request supersedes, or null.</summary>
    public DecisionRef? Supersedes { get; private set; }

    public void SetQuestion(string question)
    {
        ArgumentNullException.ThrowIfNull(question);
        RequireDraft();
        Question = question;
    }

    public void SetContext(string context)
    {
        ArgumentNullException.ThrowIfNull(context);
        RequireDraft();
        Context = context;
    }

    /// <summary>
    /// Replaces the options. Option ids must be unique (ordinal); titles are checked by <see cref="Open"/>.
    /// </summary>
    public void SetOptions(IEnumerable<DecisionOption> newOptions)
    {
        ArgumentNullException.ThrowIfNull(newOptions);
        DecisionOption[] copy = newOptions.ToArray();
        if (copy.Any(option => option is null))
        {
            throw new ArgumentException("An option is null.", nameof(newOptions));
        }

        RequireDraft();
        if (copy.Select(option => option.Id).Distinct(StringComparer.Ordinal).Count() != copy.Length)
        {
            throw new DecisionException("Option ids must be unique.");
        }

        options = Array.AsReadOnly(copy);
    }

    /// <summary>
    /// Sets the recommended option id, or clears it with null. <see cref="Open"/> checks that it exists.
    /// </summary>
    public void SetRecommendation(string? optionId)
    {
        RequireDraft();
        Recommendation = optionId;
    }

    public void SetDeciders(IEnumerable<ParticipantId> newDeciders)
    {
        ParticipantId[] copy = CopyParticipants(newDeciders, nameof(newDeciders));
        RequireDraft();
        deciders = Array.AsReadOnly(copy);
    }

    public void SetConsulted(IEnumerable<ParticipantId> newConsulted)
    {
        ParticipantId[] copy = CopyParticipants(newConsulted, nameof(newConsulted));
        RequireDraft();
        consulted = Array.AsReadOnly(copy);
    }

    public void SetRule(DecisionRule rule)
    {
        if (!Enum.IsDefined(rule))
        {
            throw new ArgumentOutOfRangeException(nameof(rule));
        }

        RequireDraft();
        Rule = rule;
    }

    /// <summary>
    /// Sets the deadline, or clears it with null. <see cref="Open"/> checks that it lies in the future.
    /// </summary>
    public void SetDeadline(DateTimeOffset? deadline)
    {
        RequireDraft();
        Deadline = deadline;
    }

    /// <summary>Sets where in Context the question came from, or clears it with null (set on intake from
    /// Context).</summary>
    public void SetContextSource(ContextSource? source)
    {
        RequireDraft();
        ContextSource = source;
    }

    /// <summary>Sets the earlier decision this request supersedes, or clears it with null. A request cannot
    /// supersede itself.</summary>
    public void SetSupersedes(DecisionRef? supersedes)
    {
        RequireDraft();
        if (supersedes is not null && string.Equals(supersedes.RequestId, Id, StringComparison.Ordinal))
        {
            throw new DecisionException("A request cannot supersede itself.");
        }

        Supersedes = supersedes;
    }

    public void SetDeadlineOutcome(DeadlineOutcome outcome)
    {
        if (!Enum.IsDefined(outcome))
        {
            throw new ArgumentOutOfRangeException(nameof(outcome));
        }

        RequireDraft();
        DeadlineOutcome = outcome;
    }

    /// <summary>
    /// Moves a valid draft to <see cref="RequestStatus.Open"/>; throws naming the first failed condition.
    /// </summary>
    public void Open(DateTimeOffset now)
    {
        RequireDraft();
        string? failure = FindOpenFailure(now);
        if (failure is not null)
        {
            throw new DecisionException(failure);
        }

        Status = RequestStatus.Open;
    }

    /// <summary>Moves a draft or open request to <see cref="RequestStatus.Withdrawn"/>.</summary>
    public void Withdraw()
    {
        if (Status != RequestStatus.Draft && Status != RequestStatus.Open)
        {
            throw new DecisionException("Only a draft or open request can be withdrawn.");
        }

        Status = RequestStatus.Withdrawn;
    }

    /// <summary>Adds a comment from the asker, a decider or a consulted person while the request is open.</summary>
    public void AddComment(ParticipantId author, string text)
    {
        ArgumentNullException.ThrowIfNull(author);
        RequireOpen();
        if (!IsParticipant(author))
        {
            throw new DecisionException("Only the asker, a decider or a consulted person can comment.");
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            throw new DecisionException("A comment needs text.");
        }

        comments.Add(new Comment(author, time.GetUtcNow(), text));
    }

    /// <summary>
    /// Records a decider's verdict (replacing their earlier one) while the request is open, then applies the rule.
    /// </summary>
    public void GiveVerdict(ParticipantId decider, string optionId, string? reason = null)
    {
        ArgumentNullException.ThrowIfNull(decider);
        ArgumentNullException.ThrowIfNull(optionId);
        RequireOpen();
        if (!deciders.Contains(decider))
        {
            throw new DecisionException("Only a decider can give a verdict.");
        }

        DecisionOption? option = FindOption(optionId);
        if (option is null)
        {
            throw new DecisionException("The verdict names an unknown option.");
        }

        DateTimeOffset now = time.GetUtcNow();
        if (Rule == DecisionRule.ConsultThenOwner && !ConsultRoundDone(now))
        {
            throw new DecisionException(
                "The owner can decide only after every consulted person has commented or the deadline has passed.");
        }

        verdicts.RemoveAll(verdict => verdict.Decider == decider);
        verdicts.Add(new Verdict(decider, optionId, now, reason));
        DecisionOption? chosen = ChosenOption();
        if (chosen is not null)
        {
            Status = RequestStatus.Decided;
            DecidedOption = chosen;
            DecidedAt = now;
        }
    }

    /// <summary>
    /// Applies a deadline at or before <paramref name="now"/>: <see cref="DeadlineOutcome.CloseUndecided"/> closes the
    /// open request as <see cref="RequestStatus.Undecided"/>; <see cref="DeadlineOutcome.Escalate"/> keeps it open and
    /// sets <see cref="EscalatedAt"/> to <paramref name="now"/> once (a later call keeps the first time). Without a
    /// deadline, or before it, nothing changes.
    /// </summary>
    public void CheckDeadline(DateTimeOffset now)
    {
        RequireOpen();
        if (Deadline is not { } deadline || deadline > now)
        {
            return;
        }

        if (DeadlineOutcome == DeadlineOutcome.CloseUndecided)
        {
            Status = RequestStatus.Undecided;
        }
        else if (EscalatedAt is null)
        {
            EscalatedAt = now;
        }
    }

    /// <summary>
    /// The asker decides an escalated open request: it becomes <see cref="RequestStatus.Decided"/> with
    /// <paramref name="optionId"/>, decided now (from the <see cref="TimeProvider"/>) and
    /// <see cref="DecidedByAsker"/>. Refused when the request is not open, the caller is not the asker, the request is
    /// not escalated or the option is unknown.
    /// </summary>
    public void DecideAsAsker(ParticipantId asker, string optionId)
    {
        ArgumentNullException.ThrowIfNull(asker);
        ArgumentNullException.ThrowIfNull(optionId);
        RequireOpen();
        if (asker != Asker)
        {
            throw new DecisionException("Only the asker can decide after escalation.");
        }

        if (EscalatedAt is null)
        {
            throw new DecisionException("The request is not escalated.");
        }

        DecisionOption? option = FindOption(optionId);
        if (option is null)
        {
            throw new DecisionException("The verdict names an unknown option.");
        }

        Status = RequestStatus.Decided;
        DecidedOption = option;
        DecidedAt = time.GetUtcNow();
        DecidedByAsker = true;
    }

    /// <summary>
    /// Reopens a <see cref="RequestStatus.Decided"/> request for a new round: the decided round goes to
    /// <see cref="PastRounds"/>, <see cref="Round"/> rises by 1, the verdicts, decision and escalation are cleared and
    /// the deadline becomes <paramref name="deadline"/> (null for none, else after <paramref name="now"/>). Comments,
    /// options, participants and rule stay.
    /// </summary>
    public void Reopen(DateTimeOffset now, DateTimeOffset? deadline)
    {
        if (Status != RequestStatus.Decided || DecidedOption is null || DecidedAt is null)
        {
            throw new DecisionException("Only a decided request can be reopened.");
        }

        if (deadline is { } due && due <= now)
        {
            throw new DecisionException("The deadline must be in the future.");
        }

        pastRounds.Add(new DecisionRound(Round, DecidedOption.Id, DecidedAt.Value, verdicts));
        Round++;
        verdicts.Clear();
        DecidedOption = null;
        DecidedAt = null;
        EscalatedAt = null;
        DecidedByAsker = false;
        Deadline = deadline;
        Status = RequestStatus.Open;
    }

    /// <summary>Everything this request holds, as plain data (copies of the lists).</summary>
    public RequestRecord ToRecord()
    {
        return new RequestRecord
        {
            Id = Id,
            Asker = Asker,
            Status = Status,
            Question = Question,
            Context = Context,
            Options = options.ToArray(),
            Recommendation = Recommendation,
            Deciders = deciders.ToArray(),
            Consulted = consulted.ToArray(),
            Rule = Rule,
            Deadline = Deadline,
            DeadlineOutcome = DeadlineOutcome,
            Comments = comments.ToArray(),
            Verdicts = verdicts.ToArray(),
            DecidedOptionId = DecidedOption?.Id,
            DecidedAt = DecidedAt,
            EscalatedAt = EscalatedAt,
            DecidedByAsker = DecidedByAsker,
            Round = Round,
            PastRounds = pastRounds.ToArray(),
            Supersedes = Supersedes,
            ContextSource = ContextSource,
        };
    }

    /// <summary>
    /// The request a record describes, in the record's status. A draft record may hold any draft; any other record
    /// must pass every check of <see cref="Open"/> except the deadline (which may have passed since), its comments
    /// must come from participants, its verdicts from deciders naming known options, and only a decided record names
    /// a decided option (a known one). <see cref="EscalatedAt"/> needs an <see cref="DeadlineOutcome.Escalate"/>
    /// deadline at or before it, and <see cref="DecidedByAsker"/> a decided, escalated record; a draft holds neither.
    /// The round is 1 or more (1 for a draft), <see cref="PastRounds"/> are numbered 1 to Round - 1 in order and name
    /// known options and deciders, and <see cref="Supersedes"/> never names the request itself.
    /// A refused record throws <see cref="DecisionException"/> with a fixed text.
    /// </summary>
    public static DecisionRequest FromRecord(RequestRecord record, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(time);
        if (string.IsNullOrWhiteSpace(record.Id)
            || record.Asker is null
            || record.Question is null
            || record.Context is null
            || record.Options is null
            || record.Deciders is null
            || record.Consulted is null
            || record.Comments is null
            || record.Verdicts is null
            || record.PastRounds is null
            || record.Round < 1
            || !Enum.IsDefined(record.Status)
            || !Enum.IsDefined(record.Rule)
            || !Enum.IsDefined(record.DeadlineOutcome))
        {
            throw new DecisionException(InvalidRecord);
        }

        DecisionRequest request = new(record.Id, record.Asker, time);
        try
        {
            request.SetQuestion(record.Question);
            request.SetContext(record.Context);
            request.SetOptions(record.Options);
            request.SetRecommendation(record.Recommendation);
            request.SetDeciders(record.Deciders);
            request.SetConsulted(record.Consulted);
            request.SetRule(record.Rule);
            request.SetDeadline(record.Deadline);
            request.SetDeadlineOutcome(record.DeadlineOutcome);
            request.SetContextSource(record.ContextSource);
        }
        catch (ArgumentException)
        {
            throw new DecisionException(InvalidRecord);
        }

        if (record.Supersedes is not null
            && string.Equals(record.Supersedes.RequestId, record.Id, StringComparison.Ordinal))
        {
            throw new DecisionException(InvalidRecord);
        }

        request.Supersedes = record.Supersedes;

        bool decided = record.Status == RequestStatus.Decided;
        if (record.Status == RequestStatus.Draft)
        {
            if (record.Comments.Count > 0 || record.Verdicts.Count > 0
                || record.DecidedOptionId is not null || record.DecidedAt is not null
                || record.EscalatedAt is not null || record.DecidedByAsker
                || record.Round != 1 || record.PastRounds.Count > 0)
            {
                throw new DecisionException(InvalidRecord);
            }

            return request;
        }

        string? failure = request.FindOpenFailure(null);
        if (failure is not null)
        {
            throw new DecisionException(failure);
        }

        if (record.Comments.Any(comment => comment is null || !request.IsParticipant(comment.Author))
            || record.Verdicts.Any(verdict => verdict is null
                || !request.deciders.Contains(verdict.Decider)
                || request.FindOption(verdict.OptionId) is null)
            || record.Verdicts.Select(verdict => verdict.Decider).Distinct().Count() != record.Verdicts.Count
            || decided != (record.DecidedOptionId is not null)
            || (record.DecidedOptionId is not null && request.FindOption(record.DecidedOptionId) is null)
            || (!decided && record.DecidedAt is not null)
            || (record.EscalatedAt is { } escalated
                && (record.DeadlineOutcome != DeadlineOutcome.Escalate
                    || record.Deadline is not { } deadline
                    || escalated < deadline))
            || (record.DecidedByAsker && (!decided || record.EscalatedAt is null))
            || !request.ValidPastRounds(record.Round, record.PastRounds))
        {
            throw new DecisionException(InvalidRecord);
        }

        request.comments.AddRange(record.Comments);
        request.verdicts.AddRange(record.Verdicts);
        request.Status = record.Status;
        request.DecidedOption = record.DecidedOptionId is null ? null : request.FindOption(record.DecidedOptionId);
        request.DecidedAt = record.DecidedAt;
        request.EscalatedAt = record.EscalatedAt;
        request.DecidedByAsker = record.DecidedByAsker;
        request.Round = record.Round;
        request.pastRounds.AddRange(record.PastRounds);
        return request;
    }

    /// <summary>True when the consult round of a consult-then-owner request is done at <paramref name="now"/>
    /// (every consulted person has commented, or the deadline has passed); always true for the other rules.</summary>
    public bool ConsultDone(DateTimeOffset now)
    {
        return Rule != DecisionRule.ConsultThenOwner || ConsultRoundDone(now);
    }

    private static ParticipantId[] CopyParticipants(IEnumerable<ParticipantId> participants, string name)
    {
        ArgumentNullException.ThrowIfNull(participants, name);
        ParticipantId[] copy = participants.ToArray();
        if (copy.Any(participant => participant is null))
        {
            throw new ArgumentException("A participant is null.", name);
        }

        return copy;
    }

    private void RequireDraft()
    {
        if (Status != RequestStatus.Draft)
        {
            throw new DecisionException("The request can be changed only while it is a draft.");
        }
    }

    private void RequireOpen()
    {
        if (Status != RequestStatus.Open)
        {
            throw new DecisionException("The request is not open.");
        }
    }

    private string? FindOpenFailure(DateTimeOffset? now)
    {
        if (string.IsNullOrWhiteSpace(Question))
        {
            return "The question is blank.";
        }

        if (options.Count < 2)
        {
            return "A request needs at least two options.";
        }

        if (options.Any(option => string.IsNullOrWhiteSpace(option.Title)))
        {
            return "Every option needs a title.";
        }

        int uniqueTitles = options
            .Select(option => option.Title.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        if (uniqueTitles != options.Count)
        {
            return "Option titles must be unique.";
        }

        if (Recommendation is not null && FindOption(Recommendation) is null)
        {
            return "The recommendation is not one of the options.";
        }

        if (deciders.Count == 0)
        {
            return "A request needs at least one decider.";
        }

        if (deciders.Distinct().Count() != deciders.Count)
        {
            return "Deciders must be unique.";
        }

        if (deciders.Any(decider => consulted.Contains(decider)))
        {
            return "No one can be both decider and consulted.";
        }

        if ((Rule == DecisionRule.SingleOwner || Rule == DecisionRule.ConsultThenOwner) && deciders.Count != 1)
        {
            return "This rule needs exactly one decider.";
        }

        if (Rule == DecisionRule.ConsultThenOwner && consulted.Count == 0)
        {
            return "Consult-then-owner needs at least one consulted person.";
        }

        if (now is { } at && Deadline is { } deadline && deadline <= at)
        {
            return "The deadline must be in the future.";
        }

        return null;
    }

    /// <summary>True when the past rounds are numbered 1 to <paramref name="round"/> - 1 in order, each names a
    /// known option, and each verdict comes from a decider (one per decider) naming a known option.</summary>
    private bool ValidPastRounds(int round, IReadOnlyList<DecisionRound> rounds)
    {
        if (rounds.Count != round - 1)
        {
            return false;
        }

        for (int index = 0; index < rounds.Count; index++)
        {
            DecisionRound past = rounds[index];
            if (past is null
                || past.Round != index + 1
                || FindOption(past.DecidedOptionId) is null
                || past.Verdicts.Any(verdict => !deciders.Contains(verdict.Decider)
                    || FindOption(verdict.OptionId) is null)
                || past.Verdicts.Select(verdict => verdict.Decider).Distinct().Count() != past.Verdicts.Count)
            {
                return false;
            }
        }

        return true;
    }

    private bool IsParticipant(ParticipantId participant)
    {
        return participant == Asker || deciders.Contains(participant) || consulted.Contains(participant);
    }

    private DecisionOption? FindOption(string optionId)
    {
        return options.FirstOrDefault(option => string.Equals(option.Id, optionId, StringComparison.Ordinal));
    }

    private bool ConsultRoundDone(DateTimeOffset now)
    {
        if (Deadline is { } deadline && deadline <= now)
        {
            return true;
        }

        return consulted.All(person => comments.Any(comment => comment.Author == person));
    }

    private DecisionOption? ChosenOption()
    {
        switch (Rule)
        {
            case DecisionRule.SingleOwner:
            case DecisionRule.ConsultThenOwner:
                return FindOption(verdicts[^1].OptionId);
            case DecisionRule.AllAgree:
                if (verdicts.Count == deciders.Count
                    && verdicts.Select(verdict => verdict.OptionId).Distinct(StringComparer.Ordinal).Count() == 1)
                {
                    return FindOption(verdicts[0].OptionId);
                }

                return null;
            case DecisionRule.Majority:
                IGrouping<string, Verdict>? leader = verdicts
                    .GroupBy(verdict => verdict.OptionId, StringComparer.Ordinal)
                    .FirstOrDefault(group => group.Count() * 2 > deciders.Count);
                return leader is null ? null : FindOption(leader.Key);
            default:
                throw new InvalidOperationException("Unknown decision rule.");
        }
    }
}
