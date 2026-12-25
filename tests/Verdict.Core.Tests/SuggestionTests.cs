using Verdict.Core.Identity;
using Verdict.Core.Messages;
using Verdict.Core.Outputs;

namespace Verdict.Core.Tests;

/// <summary>Job 826 AC-1, AC-5 to AC-7: a decider or consulted person suggests a change to the options, pros or
/// cons; the asker accepts (an option change starts a new round, a pro or con change keeps the verdicts) or rejects
/// it; every refusal leaves the request as it was.</summary>
public sealed class SuggestionTests
{
    private readonly FakeTimeProvider clock = new(Requests.Start);

    /// <summary>Open, majority of Ann, Bob and Cid, Eve consulted; options a ("fast" / "costly"), b ("cheap" /
    /// "slow") and c, a recommended; Ann gave a verdict for b, so the request stays open.</summary>
    private DecisionRequest Open()
    {
        DecisionRequest request = Requests.Open(
            clock, DecisionRule.Majority, [Requests.Ann, Requests.Bob, Requests.Cid], [Requests.Eve]);
        request.GiveVerdict(Requests.Ann, "b", null);
        return request;
    }

    private static byte[] Bytes(DecisionRequest request)
    {
        return RequestRecords.ToBytes(request.ToRecord());
    }

    /// <summary>Runs an action that must be refused, checks its text and that the whole record is unchanged.</summary>
    private static void Refused(DecisionRequest request, string text, Action<DecisionRequest> action)
    {
        byte[] before = Bytes(request);
        DecisionException error = Assert.Throws<DecisionException>(() => action(request));
        Assert.Equal(text, error.Message);
        Assert.Equal(before, Bytes(request));
    }

    private static SuggestionEdit DropC => Edit(SuggestionChange.DropOption, "c", null, "Option C", null);

    private static SuggestionEdit Edit(
        SuggestionChange change, string? optionId, int? index, string? old, string? text)
    {
        return new SuggestionEdit(change, optionId, index, old, text);
    }

    // AC-5: a suggestion is stored pending, stamped with the clock, for a decider and for a consulted person.
    [Fact]
    public void Suggest_DeciderAndConsulted_StoredPending()
    {
        DecisionRequest request = Open();
        clock.Advance(TimeSpan.FromMinutes(5));

        request.Suggest(Requests.Bob, "s1", Edit(SuggestionChange.AddPro, "a", null, null, "simple"), "I used it");
        request.Suggest(Requests.Eve, "s2", Edit(SuggestionChange.DropCon, "b", 0, "slow", null), null);

        Assert.Equal(["s1", "s2"], request.Suggestions.Select(suggestion => suggestion.Id));
        Suggestion first = request.Suggestions[0];
        Assert.Equal(Requests.Bob, first.Author);
        Assert.Equal(Requests.Start.AddMinutes(5), first.At);
        Assert.Equal(SuggestionStatus.Pending, first.Status);
        Assert.Equal("I used it", first.Reason);
        Assert.Null(first.Note);
        Assert.Equal(Requests.Eve, request.Suggestions[1].Author);
        Assert.Equal(1, request.Round);
        Assert.Single(request.Verdicts);
    }

    public static TheoryData<string, string> SuggestRefusals => new()
    {
        { "draft", "The request is not open." },
        { "decided", "The request is not open." },
        { "asker", "Only a decider or a consulted person can suggest a change." },
        { "stranger", "Only a decider or a consulted person can suggest a change." },
        { "blank title", "A suggestion needs text." },
        { "blank pro of a new option", "A suggestion needs text." },
        { "blank changed con", "A suggestion needs text." },
        { "unknown option", "The suggestion names an unknown option or argument." },
        { "index past the pros", "The suggestion names an unknown option or argument." },
        { "old not the con", "The suggestion names an unknown option or argument." },
        { "same id", "The suggestion was already taken." },
        { "same id from another author", "The suggestion was already taken." },
    };

    // AC-5: every refusal of Suggest throws DecisionException with its text and changes nothing.
    [Theory]
    [MemberData(nameof(SuggestRefusals))]
    public void Suggest_Refused_ChangesNothing(string broken, string text)
    {
        DecisionRequest request = broken switch
        {
            "draft" => Requests.Draft(clock),
            "decided" => Requests.InStatus(clock, RequestStatus.Decided),
            _ => Open(),
        };
        if (request.Status == RequestStatus.Open)
        {
            request.Suggest(Requests.Bob, "s1", Edit(SuggestionChange.AddPro, "a", null, null, "simple"), null);
        }

        ParticipantId author = broken switch
        {
            "asker" => Requests.Asker,
            "stranger" => Requests.Stranger,
            "same id from another author" => Requests.Eve,
            _ => Requests.Bob,
        };
        SuggestionEdit edit = broken switch
        {
            "blank title" => Edit(SuggestionChange.RenameOption, "a", null, "Option A", "  "),
            "blank pro of a new option" => new SuggestionEdit(
                SuggestionChange.AddOption, null, null, null, "Option D", [" "], []),
            "blank changed con" => Edit(SuggestionChange.ChangeCon, "a", 0, "costly", ""),
            "unknown option" => Edit(SuggestionChange.DropOption, "z", null, "Option Z", null),
            "index past the pros" => Edit(SuggestionChange.DropPro, "a", 1, "fast", null),
            "old not the con" => Edit(SuggestionChange.ChangeCon, "b", 0, "quick", "slower"),
            _ => Edit(SuggestionChange.AddCon, "b", null, null, "old"),
        };
        string id = broken.StartsWith("same id", StringComparison.Ordinal) ? "s1" : "s2";

        Refused(request, text, r => r.Suggest(author, id, edit, null));
    }

    // AC-1, AC-7: accepting an added option gives it the next free id o<n>, starts a new round with the verdicts
    // cleared, and keeps comments, deadline and other pending suggestions.
    [Fact]
    public void Accept_AddOption_NewRoundWithNextId()
    {
        DecisionRequest request = Open();
        request.AddComment(Requests.Eve, "Mind the cost.");
        request.Suggest(
            Requests.Bob, "s1",
            new SuggestionEdit(SuggestionChange.AddOption, null, null, null, "Option D", ["new"], ["unknown"]),
            null);
        request.Suggest(Requests.Eve, "s2", Edit(SuggestionChange.AddPro, "c", null, null, "free"), null);

        Assert.Null(request.CheckSuggestion(Requests.Asker, "s1"));
        request.AcceptSuggestion(Requests.Asker, "s1");

        DecisionOption added = request.Options[^1];
        Assert.Equal("o1", added.Id);
        Assert.Equal("Option D", added.Title);
        Assert.Equal(["new"], added.Pros);
        Assert.Equal(["unknown"], added.Cons);
        Assert.Equal(4, request.Options.Count);
        Assert.Equal(2, request.Round);
        Assert.Empty(request.Verdicts);
        Assert.Empty(request.PastRounds);
        Assert.Equal(RequestStatus.Open, request.Status);
        Assert.Single(request.Comments);
        Assert.Equal(SuggestionStatus.Accepted, request.Suggestions[0].Status);
        Assert.Equal(SuggestionStatus.Pending, request.Suggestions[1].Status);
        Assert.Null(request.ArgumentsChangedAt);

        // The next added option takes o2: the ids already used, by options and by suggestions, are skipped.
        request.Suggest(
            Requests.Cid, "s3", new SuggestionEdit(SuggestionChange.AddOption, null, null, null, "Option E"), null);
        request.AcceptSuggestion(Requests.Asker, "s3");
        Assert.Equal("o2", request.Options[^1].Id);
        Assert.Equal(3, request.Round);
    }

    // AC-1, AC-7: accepting a drop removes the option, clears its recommendation, and starts a new round.
    [Fact]
    public void Accept_DropOption_NewRoundRecommendationCleared()
    {
        DecisionRequest request = Open();
        request.Suggest(Requests.Bob, "s1", Edit(SuggestionChange.DropOption, "a", null, "Option A", null), "costly");

        request.AcceptSuggestion(Requests.Asker, "s1");

        Assert.Equal(["b", "c"], request.Options.Select(option => option.Id));
        Assert.Null(request.Recommendation);
        Assert.Equal(2, request.Round);
        Assert.Empty(request.Verdicts);
    }

    // AC-1, AC-7: accepting a rename changes the title and starts a new round; the recommendation stays.
    [Fact]
    public void Accept_RenameOption_NewRound()
    {
        DecisionRequest request = Open();
        request.Suggest(Requests.Bob, "s1", Edit(SuggestionChange.RenameOption, "b", null, "Option B", "Plan B"), null);

        request.AcceptSuggestion(Requests.Asker, "s1");

        Assert.Equal("Plan B", request.Options[1].Title);
        Assert.Equal("a", request.Recommendation);
        Assert.Equal(2, request.Round);
        Assert.Empty(request.Verdicts);
    }

    // AC-1, AC-7: a pro change and a con change keep the round and the verdicts and set ArgumentsChangedAt to now;
    // a new round clears it.
    [Fact]
    public void Accept_ProAndConChange_KeepVerdictsSetArgumentsChanged()
    {
        DecisionRequest request = Open();
        request.Suggest(Requests.Bob, "s1", Edit(SuggestionChange.ChangePro, "b", 0, "cheap", "very cheap"), null);
        request.Suggest(Requests.Eve, "s2", Edit(SuggestionChange.AddCon, "a", null, null, "heavy"), null);
        request.Suggest(Requests.Eve, "s3", Edit(SuggestionChange.DropPro, "a", 0, "fast", null), null);
        request.Suggest(Requests.Cid, "s4", Edit(SuggestionChange.RenameOption, "c", null, "Option C", "Plan C"), null);
        clock.Advance(TimeSpan.FromMinutes(30));

        request.AcceptSuggestion(Requests.Asker, "s1");
        Assert.Equal(["very cheap"], request.Options[1].Pros);
        Assert.Equal(1, request.Round);
        Assert.Single(request.Verdicts);
        Assert.Equal(Requests.Start.AddMinutes(30), request.ArgumentsChangedAt);

        clock.Advance(TimeSpan.FromMinutes(1));
        request.AcceptSuggestion(Requests.Asker, "s2");
        request.AcceptSuggestion(Requests.Asker, "s3");
        Assert.Empty(request.Options[0].Pros);
        Assert.Equal(["costly", "heavy"], request.Options[0].Cons);
        Assert.Single(request.Verdicts);
        Assert.Equal(Requests.Start.AddMinutes(31), request.ArgumentsChangedAt);

        request.AcceptSuggestion(Requests.Asker, "s4");
        Assert.Equal(2, request.Round);
        Assert.Null(request.ArgumentsChangedAt);
    }

    public static TheoryData<string, string> AcceptRefusals => new()
    {
        { "drop to one option", "A request needs at least two options." },
        { "rename clashing trimmed and case-insensitively", "Option titles must be unique." },
        { "add with a clashing title", "Option titles must be unique." },
        { "stale old text", "The suggestion no longer matches the request." },
        { "dropped since", "The suggestion no longer matches the request." },
        { "not the asker", "Only the asker can answer a suggestion." },
        { "answered", "The suggestion was already answered." },
        { "unknown", "The suggestion is not known." },
        { "closed", "The request is not open." },
        { "decided in an earlier round", "The option was decided in an earlier round." },
    };

    // AC-1, AC-6: Accept is refused with its text, CheckSuggestion returns that text, and neither changes anything.
    [Theory]
    [MemberData(nameof(AcceptRefusals))]
    public void Accept_Refused_ChangesNothing(string broken, string text)
    {
        DecisionRequest request = Open();
        string id = "s1";
        ParticipantId asker = Requests.Asker;
        switch (broken)
        {
            case "drop to one option":
                request.Suggest(Requests.Bob, "s0", DropC, null);
                request.AcceptSuggestion(asker, "s0");
                request.Suggest(Requests.Bob, id, Edit(SuggestionChange.DropOption, "b", null, "Option B", null), null);
                break;
            case "rename clashing trimmed and case-insensitively":
                request.Suggest(
                    Requests.Bob, id, Edit(SuggestionChange.RenameOption, "a", null, "Option A", " option b "), null);
                break;
            case "add with a clashing title":
                request.Suggest(
                    Requests.Bob,
                    id,
                    new SuggestionEdit(SuggestionChange.AddOption, null, null, null, "OPTION C"),
                    null);
                break;
            case "stale old text":
                request.Suggest(Requests.Bob, "s0", Edit(SuggestionChange.ChangePro, "a", 0, "fast", "faster"), null);
                request.Suggest(Requests.Eve, id, Edit(SuggestionChange.DropPro, "a", 0, "fast", null), null);
                request.AcceptSuggestion(asker, "s0");
                break;
            case "dropped since":
                request.Suggest(Requests.Bob, "s0", DropC, null);
                request.Suggest(
                    Requests.Eve, id, Edit(SuggestionChange.RenameOption, "c", null, "Option C", "C2"), null);
                request.AcceptSuggestion(asker, "s0");
                break;
            case "not the asker":
                request.Suggest(Requests.Bob, id, Edit(SuggestionChange.AddPro, "a", null, null, "simple"), null);
                asker = Requests.Ann;
                break;
            case "answered":
                request.Suggest(Requests.Bob, id, Edit(SuggestionChange.AddPro, "a", null, null, "simple"), null);
                request.RejectSuggestion(asker, id, null);
                break;
            case "unknown":
                break;
            case "closed":
                request.Suggest(Requests.Bob, id, Edit(SuggestionChange.AddPro, "a", null, null, "simple"), null);
                request.Withdraw();
                break;
            default:
                request = DecidedThenReopened();
                request.Suggest(Requests.Ann, id, Edit(SuggestionChange.DropOption, "b", null, "Option B", null), null);
                break;
        }

        Assert.Equal(text, request.CheckSuggestion(asker, id));
        Refused(request, text, r => r.AcceptSuggestion(asker, id));
    }

    /// <summary>Single owner Ann chose b, then the asker reopened the request (round 2, past round 1 names
    /// b).</summary>
    private DecisionRequest DecidedThenReopened()
    {
        DecisionRequest request = Requests.InStatus(clock, RequestStatus.Decided);
        clock.Advance(TimeSpan.FromHours(2));
        request.Reopen(clock.GetUtcNow(), null);
        return request;
    }

    // AC-6: CheckSuggestion returns null for an acceptable suggestion and changes nothing.
    [Fact]
    public void CheckSuggestion_Acceptable_NullAndUnchanged()
    {
        DecisionRequest request = Open();
        request.Suggest(Requests.Bob, "s1", DropC, null);
        byte[] before = Bytes(request);

        Assert.Null(request.CheckSuggestion(Requests.Asker, "s1"));

        Assert.Equal(before, Bytes(request));
    }

    // AC-1, AC-6: Reject records the note and keeps the options, round and verdicts; it is refused for anyone but
    // the asker, a second time, and on a closed request.
    [Fact]
    public void Reject_RecordsTheNote()
    {
        DecisionRequest request = Open();
        request.Suggest(Requests.Bob, "s1", DropC, null);
        request.Suggest(Requests.Eve, "s2", Edit(SuggestionChange.AddPro, "c", null, null, "free"), null);

        Refused(request, "Only the asker can answer a suggestion.", r => r.RejectSuggestion(Requests.Bob, "s1", null));
        request.RejectSuggestion(Requests.Asker, "s1", "We need c.");

        Suggestion rejected = request.Suggestions[0];
        Assert.Equal(SuggestionStatus.Rejected, rejected.Status);
        Assert.Equal("We need c.", rejected.Note);
        Assert.Equal(3, request.Options.Count);
        Assert.Equal(1, request.Round);
        Assert.Single(request.Verdicts);
        Refused(request, "The suggestion was already answered.", r => r.RejectSuggestion(Requests.Asker, "s1", null));
        request.Withdraw();
        Refused(request, "The request is not open.", r => r.RejectSuggestion(Requests.Asker, "s2", null));
    }

    // AC-11: a participant's copy records the asker's answer once, for a known pending suggestion only.
    [Fact]
    public void RecordAnswer_OnceForAKnownSuggestion()
    {
        DecisionRequest request = Open();
        request.Suggest(Requests.Bob, "s1", Edit(SuggestionChange.AddPro, "a", null, null, "simple"), null);

        Refused(request, "The suggestion is not known.", r => r.RecordAnswer("s9", true, null));
        request.RecordAnswer("s1", false, "No.");
        Assert.Equal(SuggestionStatus.Rejected, request.Suggestions[0].Status);
        Assert.Equal("No.", request.Suggestions[0].Note);
        Refused(request, "The suggestion was already answered.", r => r.RecordAnswer("s1", true, null));
    }

    // Job 996 AC-10: a participant's copy marks its own pending suggestion Dropped once, with no note; a dropped
    // suggestion is no longer pending and takes no answer, and the status survives the record and its JSON.
    [Fact]
    public void RecordDropped_OnceForAPendingSuggestion()
    {
        DecisionRequest request = Open();
        request.Suggest(Requests.Bob, "s1", Edit(SuggestionChange.AddPro, "a", null, null, "simple"), null);
        request.Suggest(Requests.Bob, "s2", Edit(SuggestionChange.AddPro, "a", null, null, "small"), null);
        request.RecordAnswer("s2", false, "No.");

        Refused(request, "The suggestion is not known.", r => r.RecordDropped("s9"));
        Refused(request, "The suggestion was already answered.", r => r.RecordDropped("s2"));
        request.RecordDropped("s1");

        Assert.Equal(SuggestionStatus.Dropped, request.Suggestions[0].Status);
        Assert.Null(request.Suggestions[0].Note);
        Refused(request, "The suggestion was already answered.", r => r.RecordDropped("s1"));
        Refused(request, "The suggestion was already answered.", r => r.RecordAnswer("s1", true, null));
        Refused(request, "The suggestion was already answered.", r => r.RejectSuggestion(Requests.Asker, "s1", null));
        Refused(request, "The suggestion was already answered.", r => r.AcceptSuggestion(Requests.Asker, "s1"));

        byte[] bytes = Bytes(request);
        string text = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.Contains("\"status\":\"Dropped\"", text, StringComparison.Ordinal);
        DecisionRequest loaded = DecisionRequest.FromRecord(RequestRecords.FromBytes(bytes), clock);
        Assert.Equal(SuggestionStatus.Dropped, loaded.Suggestions[0].Status);
        Assert.Equal(bytes, Bytes(loaded));
    }

    // Job 996 AC-10: a record with a note on a dropped suggestion is refused.
    [Fact]
    public void FromBytes_DroppedWithANote_Refused()
    {
        DecisionRequest request = Open();
        request.Suggest(Requests.Bob, "s1", Edit(SuggestionChange.AddPro, "a", null, null, "simple"), null);
        request.RecordAnswer("s1", false, "No.");
        string json = System.Text.Encoding.UTF8.GetString(Bytes(request))
            .Replace("\"status\":\"Rejected\"", "\"status\":\"Dropped\"", StringComparison.Ordinal);
        Assert.Contains("\"Dropped\"", json, StringComparison.Ordinal);

        IdentityException error = Assert.Throws<IdentityException>(
            () => RequestRecords.FromBytes(System.Text.Encoding.UTF8.GetBytes(json)));
        Assert.Equal(RequestRecords.Error, error.Message);
    }

    // Job 826 Scope: after a round that ended without a decision the published record supersedes the last decided
    // round (round 3 supersedes round 1), and with no past round the request's own Supersedes (none here).
    [Fact]
    public void DecisionRecord_AfterARoundWithoutADecision_SupersedesTheLastPastRound()
    {
        DecisionRequest reopened = DecidedThenReopened();
        reopened.Suggest(
            Requests.Ann, "s1", Edit(SuggestionChange.RenameOption, "c", null, "Option C", "Plan C"), null);
        reopened.AcceptSuggestion(Requests.Asker, "s1");
        Assert.Equal(3, reopened.Round);
        reopened.GiveVerdict(Requests.Ann, "a", null);

        DecisionRecord third = DecisionRecord.From(reopened);

        Assert.Equal(3, third.Round);
        Assert.Equal((reopened.Id, 1), (third.Supersedes!.RequestId, third.Supersedes.Round));

        DecisionRequest fresh = Requests.Open(clock, DecisionRule.SingleOwner, [Requests.Ann], []);
        fresh.Suggest(Requests.Ann, "s1", DropC, null);
        fresh.AcceptSuggestion(Requests.Asker, "s1");
        fresh.GiveVerdict(Requests.Ann, "b", null);

        DecisionRecord second = DecisionRecord.From(fresh);

        Assert.Equal(2, second.Round);
        Assert.Null(second.Supersedes);
    }

    // AC-7, AC-10: the suggestions, their answers and ArgumentsChangedAt survive the record and its JSON.
    [Fact]
    public void Suggestions_SurviveTheRecordAndItsJson()
    {
        DecisionRequest request = Open();
        request.Suggest(
            Requests.Bob, "s1", new SuggestionEdit(SuggestionChange.AddOption, null, null, null, "D", ["x"], ["y"]),
            "why not");
        request.Suggest(Requests.Eve, "s2", Edit(SuggestionChange.ChangeCon, "b", 0, "slow", "slowish"), null);
        request.Suggest(Requests.Cid, "s3", Edit(SuggestionChange.DropPro, "a", 0, "fast", null), null);
        request.AcceptSuggestion(Requests.Asker, "s2");
        request.RejectSuggestion(Requests.Asker, "s3", "It is fast.");

        RequestRecord record = RequestRecords.FromBytes(Bytes(request));
        DecisionRequest loaded = DecisionRequest.FromRecord(record, clock);

        Assert.Equal(Bytes(request), Bytes(loaded));
        Assert.Equal(3, loaded.Suggestions.Count);
        Assert.Equal(["x"], loaded.Suggestions[0].Pros);
        Assert.Equal("It is fast.", loaded.Suggestions[2].Note);
        Assert.Equal(request.ArgumentsChangedAt, loaded.ArgumentsChangedAt);
    }

    // AC-10: a record with a suggestion by a non-participant, two suggestions with one id, or a draft with a
    // suggestion is refused.
    [Theory]
    [InlineData("stranger")]
    [InlineData("same id")]
    [InlineData("draft")]
    public void FromRecord_BadSuggestions_Refused(string broken)
    {
        DecisionRequest request = Open();
        request.Suggest(Requests.Bob, "s1", Edit(SuggestionChange.AddPro, "a", null, null, "simple"), null);
        RequestRecord good = request.ToRecord();
        Suggestion first = good.Suggestions[0];
        Suggestion[] suggestions = broken switch
        {
            "stranger" => [new Suggestion("s1", Requests.Stranger, first.At, first.Edit, null)],
            _ => [first, new Suggestion("s1", Requests.Eve, first.At, first.Edit, null)],
        };
        RequestRecord bad = broken == "draft"
            ? With(Requests.Draft(clock).ToRecord(), [first])
            : With(good, suggestions);

        DecisionException error = Assert.Throws<DecisionException>(() => DecisionRequest.FromRecord(bad, clock));

        Assert.Equal("The request record is not valid.", error.Message);
    }

    private static RequestRecord With(RequestRecord record, IReadOnlyList<Suggestion> suggestions)
    {
        return new RequestRecord
        {
            Id = record.Id,
            Asker = record.Asker,
            Status = record.Status,
            Question = record.Question,
            Context = record.Context,
            Options = record.Options,
            Recommendation = record.Recommendation,
            Deciders = record.Deciders,
            Consulted = record.Consulted,
            Rule = record.Rule,
            Deadline = record.Deadline,
            DeadlineOutcome = record.DeadlineOutcome,
            Comments = record.Comments,
            Verdicts = record.Verdicts,
            DecidedOptionId = record.DecidedOptionId,
            DecidedAt = record.DecidedAt,
            EscalatedAt = record.EscalatedAt,
            DecidedByAsker = record.DecidedByAsker,
            Round = record.Round,
            PastRounds = record.PastRounds,
            Supersedes = record.Supersedes,
            ContextSource = record.ContextSource,
            Suggestions = suggestions,
            ArgumentsChangedAt = record.ArgumentsChangedAt,
        };
    }
}
