using Verdict.Core.Outputs;

namespace Verdict.Core.Tests.Outputs;

/// <summary>AC-1: a decision record copies a decided request and refuses every other status.</summary>
public sealed class DecisionRecordTests
{
    [Fact]
    public void CopiesEveryFieldOfADecidedRequest()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.InStatus(clock, RequestStatus.Decided);

        DecisionRecord record = DecisionRecord.From(request);

        Assert.Equal("request-1", record.Id);
        Assert.Equal(Requests.Asker, record.Asker);
        Assert.Equal("Which database?", record.Question);
        Assert.Equal("We need one by Q1.", record.Context);
        Assert.Equal(["a", "b", "c"], record.Options.Select(option => option.Id));
        Assert.Equal(["fast"], record.Options[0].Pros);
        Assert.Equal(["costly"], record.Options[0].Cons);
        Assert.Equal("a", record.Recommendation);
        Assert.Equal([Requests.Ann], record.Deciders);
        Assert.Equal([Requests.Eve], record.Consulted);
        Assert.Equal(DecisionRule.SingleOwner, record.Rule);
        Verdict verdict = Assert.Single(record.Verdicts);
        Assert.Equal(Requests.Ann, verdict.Decider);
        Assert.Equal("cheaper", verdict.Reason);
        Assert.Equal("b", record.DecidedOption.Id);
        Assert.Equal(Requests.Start, record.DecidedAt);
    }

    [Fact]
    public void LaterChangesToGivenListsDoNotChangeTheRecord()
    {
        FakeTimeProvider clock = new(Requests.Start);
        List<DecisionOption> options = [Requests.OptionA, Requests.OptionB];
        List<ParticipantId> deciders = [Requests.Ann, Requests.Bob];
        List<ParticipantId> consulted = [Requests.Eve];
        DecisionRequest request = new("request-2", Requests.Asker, clock);
        request.SetQuestion("Which queue?");
        request.SetOptions(options);
        request.SetDeciders(deciders);
        request.SetConsulted(consulted);
        request.SetRule(DecisionRule.AllAgree);
        request.Open(Requests.Start);
        request.GiveVerdict(Requests.Ann, "a");
        request.GiveVerdict(Requests.Bob, "a", "agreed");

        DecisionRecord record = DecisionRecord.From(request);
        options.Add(Requests.OptionC);
        deciders.Add(Requests.Cid);
        consulted.Clear();

        Assert.Equal(["a", "b"], record.Options.Select(option => option.Id));
        Assert.Equal([Requests.Ann, Requests.Bob], record.Deciders);
        Assert.Equal([Requests.Eve], record.Consulted);
        Assert.Equal(2, record.Verdicts.Count);
        Assert.NotSame(request.Verdicts, record.Verdicts);
        Assert.NotSame(request.Options, record.Options);
    }

    [Theory]
    [InlineData(RequestStatus.Draft)]
    [InlineData(RequestStatus.Open)]
    [InlineData(RequestStatus.Undecided)]
    [InlineData(RequestStatus.Withdrawn)]
    public void RefusesARequestThatIsNotDecided(RequestStatus status)
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.InStatus(clock, status);

        DecisionException error = Requests.Refused(request, r => DecisionRecord.From(r));

        Assert.Equal("Only a decided request can be published.", error.Message);
    }

    [Fact]
    public void CarriesTheContextSourceOrNull()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Draft(clock);
        request.SetContextSource(new ContextSource("Projects/Queue.md", "q-12"));
        request.Open(Requests.Start);
        request.GiveVerdict(Requests.Ann, "b");

        DecisionRecord record = DecisionRecord.From(request);
        DecisionRecord plain = Records.Decided();

        Assert.Equal("Projects/Queue.md", record.ContextSource?.Note);
        Assert.Equal("q-12", record.ContextSource?.QuestionKey);
        Assert.Null(plain.ContextSource);
    }

    public static TheoryData<string, string> BadSources()
    {
        return new TheoryData<string, string>
        {
            { "", "q-1" },
            { "   ", "q-1" },
            { new string('n', 256), "q-1" },
            { "Note\nwith a break", "q-1" },
            { "Note\u0007", "q-1" },
            { "Note.md", "" },
            { "Note.md", "q 1" },
            { "Note.md", "q/1" },
            { "Note.md", "q\n1" },
            { "Note.md", new string('k', 101) },
        };
    }

    [Theory]
    [MemberData(nameof(BadSources))]
    public void ContextSourceRefusesABadNoteOrKey(string note, string key)
    {
        Assert.ThrowsAny<ArgumentException>(() => new ContextSource(note, key));
    }

    [Fact]
    public void ContextSourceTakesTheLongestNoteAndKey()
    {
        ContextSource source = new(new string('n', 255), new string('k', 100));

        Assert.Equal(255, source.Note.Length);
        Assert.Equal(100, source.QuestionKey.Length);
        Assert.Equal("A.b_c:d-9", new ContextSource("Projekte/Ü note.md", "A.b_c:d-9").QuestionKey);
    }
}
