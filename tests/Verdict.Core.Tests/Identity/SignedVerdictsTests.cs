using System.Text.Json;
using Verdict.Core.Identity;
using Verdict.Core.Relay;
using Verdict.Identity;

namespace Verdict.Core.Tests.Identity;

/// <summary>AC-10: a verdict counts only when a named decider's key signed it.</summary>
public sealed class SignedVerdictsTests
{
    private readonly FakeTimeProvider clock = new(Requests.Start);
    private readonly InstanceKeys asker = Instances.Keys(1);
    private readonly InstanceKeys ann = Instances.Keys(2);
    private readonly InstanceKeys bob = Instances.Keys(3);
    private readonly PeerBook askersBook;

    public SignedVerdictsTests()
    {
        askersBook = Instances.Book(asker, ann, bob);
    }

    private ParticipantId AnnId => ParticipantId.FromSigningKey(ann.SigningKey);

    [Fact]
    public void ParticipantIdOfAKeyIsItsCanonicalBase64UrlLikeTheMailbox()
    {
        ParticipantId id = ParticipantId.FromSigningKey(ann.SigningKey);

        Assert.Equal(RelayClient.MailboxOf(ann.SigningKey), id.Value);
        Assert.Equal(43, id.Value.Length);
        Assert.Equal(new ParticipantId(id.Value), id);
        Assert.Throws<ArgumentException>(() => ParticipantId.FromSigningKey(new byte[31]));
    }

    [Fact]
    public void PayloadHoldsRequestIdRoundOptionIdAndReasonAndNoDecider()
    {
        byte[] payload = SignedVerdicts.Payload("request-1", 1, "b", "cheaper");

        using JsonDocument document = JsonDocument.Parse(payload);
        string[] names = document.RootElement.EnumerateObject().Select(property => property.Name).ToArray();
        Assert.Equal(new[] { "requestId", "round", "optionId", "reason" }, names);
        Assert.Equal(1, document.RootElement.GetProperty("round").GetInt32());
        Assert.Equal("request-1", document.RootElement.GetProperty("requestId").GetString());
        Assert.Equal("b", document.RootElement.GetProperty("optionId").GetString());
        Assert.Equal("cheaper", document.RootElement.GetProperty("reason").GetString());
    }

    [Fact]
    public void VerdictSignedByTheNamedDecidersKeyDecidesASingleOwnerRequest()
    {
        DecisionRequest request = Requests.Open(clock, DecisionRule.SingleOwner, [AnnId], []);
        OpenedMessage opened = Arrive(ann, SignedVerdicts.Payload("request-1", 1, "b", "cheaper"));

        SignedVerdicts.Apply(request, opened);

        Assert.Equal(RequestStatus.Decided, request.Status);
        Assert.Equal("b", request.DecidedOption?.Id);
        Verdict verdict = Assert.Single(request.Verdicts);
        Assert.Equal(AnnId, verdict.Decider);
        Assert.Equal("cheaper", verdict.Reason);
    }

    [Fact]
    public void VerdictFromAPeerWhoIsNotADeciderIsRefusedAndChangesNothing()
    {
        DecisionRequest request = Requests.Open(clock, DecisionRule.SingleOwner, [AnnId], []);
        OpenedMessage opened = Arrive(bob, SignedVerdicts.Payload("request-1", 1, "b", null));

        DecisionException error = Requests.Refused(request, r => SignedVerdicts.Apply(r, opened));

        Assert.Equal("Only a decider can give a verdict.", error.Message);
    }

    [Fact]
    public void VerdictForAnotherRequestIsRefusedAndChangesNothing()
    {
        DecisionRequest request = Requests.Open(clock, DecisionRule.SingleOwner, [AnnId], []);
        OpenedMessage opened = Arrive(ann, SignedVerdicts.Payload("request-2", 1, "b", null));

        DecisionException error = Requests.Refused(request, r => SignedVerdicts.Apply(r, opened));

        Assert.Equal("The verdict is for another request.", error.Message);
    }

    // Job 709 AC-12: a verdict for another round than the request's current one is refused.
    [Fact]
    public void VerdictForAnotherRoundIsRefusedAndChangesNothing()
    {
        DecisionRequest request = Requests.Open(clock, DecisionRule.SingleOwner, [AnnId], []);
        request.GiveVerdict(AnnId, "a", null);
        request.Reopen(Requests.Start.AddHours(1), null);
        OpenedMessage old = Arrive(ann, SignedVerdicts.Payload("request-1", 1, "b", null));

        Assert.Equal(1, SignedVerdicts.RoundOf(old));
        DecisionException error = Requests.Refused(request, r => SignedVerdicts.Apply(r, old));

        Assert.Equal(SignedVerdicts.OtherRound, error.Message);
        Assert.Equal("The verdict is for another round.", SignedVerdicts.OtherRound);
        SignedVerdicts.Apply(request, Arrive(ann, SignedVerdicts.Payload("request-1", 2, "b", null)));
        Assert.Equal("b", request.DecidedOption!.Id);
    }

    // Job 729: OptionIdOf reads the option id as given; a wrong kind or payload throws as the other readers do.
    [Fact]
    public void OptionIdOfReadsTheOptionOrRefuses()
    {
        Assert.Equal("b", SignedVerdicts.OptionIdOf(Arrive(ann, SignedVerdicts.Payload("request-1", 1, "b", "x"))));
        Assert.Throws<IdentityException>(
            () => SignedVerdicts.OptionIdOf(Arrive(ann, SignedVerdicts.Payload("request-1", 1, "b", null), "comment")));
        Assert.Throws<IdentityException>(
            () => SignedVerdicts.OptionIdOf(Arrive(ann, System.Text.Encoding.UTF8.GetBytes("not json"))));
    }

    [Theory]
    [InlineData("verdict", "{\"requestId\":\"request-1\",\"round\":0,\"optionId\":\"b\",\"reason\":null}")]
    [InlineData("verdict", "{\"requestId\":\"request-1\",\"round\":\"1\",\"optionId\":\"b\",\"reason\":null}")]
    [InlineData("verdict", "{\"requestId\":\"request-1\",\"optionId\":\"b\",\"reason\":null}")]
    [InlineData("comment", "{\"requestId\":\"request-1\",\"optionId\":\"b\",\"reason\":null}")]
    [InlineData("verdict", "not json")]
    [InlineData("verdict", "{\"requestId\":\"request-1\",\"optionId\":\"b\"}")]
    [InlineData("verdict", "{\"requestId\":\"request-1\",\"optionId\":\"b\",\"reason\":null,\"decider\":\"x\"}")]
    [InlineData("verdict", "{\"requestId\":\"request-1\",\"optionId\":1,\"reason\":null}")]
    [InlineData("verdict", "{\"requestId\":\"request-1\",\"optionId\":\"b\",\"optionId\":\"a\"}")]
    public void WrongKindOrPayloadIsRefusedAndChangesNothing(string kind, string payload)
    {
        DecisionRequest request = Requests.Open(clock, DecisionRule.SingleOwner, [AnnId], []);
        OpenedMessage opened = Arrive(ann, System.Text.Encoding.UTF8.GetBytes(payload), kind);
        string before = Requests.Snapshot(request);

        Assert.Throws<IdentityException>(() => SignedVerdicts.Apply(request, opened));

        Assert.Equal(before, Requests.Snapshot(request));
    }

    private OpenedMessage Arrive(InstanceKeys sender, byte[] payload, string kind = SignedVerdicts.Kind)
    {
        byte[] blob = Instances.Envelope.Seal(
            sender, asker.Identity("asker"), kind, payload, new FixedRandomSource(60));
        return Instances.Envelope.Open(asker, askersBook, blob);
    }
}
