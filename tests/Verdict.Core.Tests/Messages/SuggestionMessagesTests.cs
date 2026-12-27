using System.Text;
using System.Text.Json;
using Verdict.Core.Identity;
using Verdict.Core.Messages;
using Verdict.Core.Tests.Identity;
using Verdict.Identity;

namespace Verdict.Core.Tests.Messages;

/// <summary>Job 826 AC-1 and AC-8: the <c>suggestion</c> and <c>suggestion-answer</c> payloads round-trip signed
/// through the envelope and are read strictly.</summary>
public sealed class SuggestionMessagesTests
{
    private readonly FakeTimeProvider clock = new(Requests.Start);
    private readonly InstanceKeys asker = Instances.Keys(1);
    private readonly InstanceKeys ann = Instances.Keys(2);

    /// <summary>One edit of each of the nine changes.</summary>
    public static TheoryData<string> Changes => new()
    {
        nameof(SuggestionChange.AddOption),
        nameof(SuggestionChange.DropOption),
        nameof(SuggestionChange.RenameOption),
        nameof(SuggestionChange.AddPro),
        nameof(SuggestionChange.DropPro),
        nameof(SuggestionChange.ChangePro),
        nameof(SuggestionChange.AddCon),
        nameof(SuggestionChange.DropCon),
        nameof(SuggestionChange.ChangeCon),
    };

    private static SuggestionEdit EditOf(SuggestionChange change)
    {
        return change switch
        {
            SuggestionChange.AddOption => new SuggestionEdit(change, null, null, null, "Option D", ["new"], ["odd"]),
            SuggestionChange.DropOption => new SuggestionEdit(change, "a", null, "Option A", null),
            SuggestionChange.RenameOption => new SuggestionEdit(change, "a", null, "Option A", "Plan A"),
            SuggestionChange.AddPro => new SuggestionEdit(change, "a", null, null, "simple"),
            SuggestionChange.DropPro => new SuggestionEdit(change, "a", 0, "fast", null),
            SuggestionChange.ChangePro => new SuggestionEdit(change, "a", 0, "fast", "faster"),
            SuggestionChange.AddCon => new SuggestionEdit(change, "b", null, null, "noisy"),
            SuggestionChange.DropCon => new SuggestionEdit(change, "b", 0, "slow", null),
            _ => new SuggestionEdit(change, "b", 0, "slow", "slowish"),
        };
    }

    private OpenedMessage Through(InstanceKeys sender, InstanceKeys recipient, string kind, byte[] payload)
    {
        byte[] blob = Instances.Envelope.Seal(
            sender, recipient.Identity("recipient"), kind, payload, new FixedRandomSource(60));
        return Instances.Envelope.Open(recipient, Instances.Book(recipient, sender), blob);
    }

    // AC-1, AC-8: each of the nine changes, sealed by the suggester and opened by the asker, reads back field by
    // field; the payload has exactly the ten names, and the author is the signer, not a field.
    [Theory]
    [MemberData(nameof(Changes))]
    public void Suggestion_RoundTripsSigned(string name)
    {
        SuggestionChange change = Enum.Parse<SuggestionChange>(name);
        SuggestionEdit edit = EditOf(change);
        byte[] payload = SuggestionMessages.Payload("request-1", "s1", edit, "because");

        OpenedMessage opened = Through(ann, asker, SuggestionMessages.Kind, payload);
        SuggestionPayload read = SuggestionMessages.Read(opened.Payload);

        Assert.Equal(SuggestionMessages.Kind, opened.Kind);
        Assert.Equal(ann.SigningKey, opened.Sender.SigningKey);
        using (JsonDocument document = JsonDocument.Parse(payload))
        {
            Assert.Equal(
                ["requestId", "suggestionId", "change", "optionId", "index", "old", "text", "pros", "cons", "reason"],
                document.RootElement.EnumerateObject().Select(property => property.Name));
        }

        Assert.Equal(("request-1", "s1", "because"), (read.RequestId, read.SuggestionId, read.Reason));
        Assert.Equal(edit.Change, read.Edit.Change);
        Assert.Equal(edit.OptionId, read.Edit.OptionId);
        Assert.Equal(edit.Index, read.Edit.Index);
        Assert.Equal(edit.Old, read.Edit.Old);
        Assert.Equal(edit.Text, read.Edit.Text);
        Assert.Equal(edit.Pros, read.Edit.Pros);
        Assert.Equal(edit.Cons, read.Edit.Cons);
    }

    // AC-1, AC-8: the asker's answer, sealed by the asker, opens on the suggester with accepted and the note.
    [Theory]
    [InlineData(false, "We keep a.")]
    [InlineData(false, null)]
    [InlineData(true, null)]
    public void Answer_RoundTripsSigned(bool accepted, string? note)
    {
        byte[] payload = SuggestionAnswerMessages.Payload("request-1", "s1", accepted, note);

        OpenedMessage opened = Through(asker, ann, SuggestionAnswerMessages.Kind, payload);
        SuggestionAnswerPayload read = SuggestionAnswerMessages.Read(opened.Payload);

        Assert.Equal(asker.SigningKey, opened.Sender.SigningKey);
        using (JsonDocument document = JsonDocument.Parse(payload))
        {
            Assert.Equal(
                ["requestId", "suggestionId", "accepted", "note"],
                document.RootElement.EnumerateObject().Select(property => property.Name));
        }

        Assert.Equal(
            ("request-1", "s1", accepted, note), (read.RequestId, read.SuggestionId, read.Accepted, read.Note));
    }

    // AC-1: a reject on the asker's request, answered through the envelope, is recorded on the suggester's copy.
    [Fact]
    public void Reject_NotifiesTheSuggester()
    {
        DecisionRequest request = Requests.Open(clock, DecisionRule.Majority, [Requests.Ann, Requests.Bob], []);
        DecisionRequest copy = RequestMessages.Read(Requests.Asker, RequestMessages.Payload(request), clock);
        SuggestionEdit edit = EditOf(SuggestionChange.DropCon);
        copy.Suggest(Requests.Ann, "s1", edit, null);
        request.Suggest(Requests.Ann, "s1", SuggestionMessages.Read(
            Through(ann, asker, SuggestionMessages.Kind, SuggestionMessages.Payload(request.Id, "s1", edit, null))
                .Payload).Edit, null);

        request.RejectSuggestion(Requests.Asker, "s1", "Slow is fine.");
        Suggestion answered = request.Suggestions[0];
        byte[] payload = SuggestionAnswerMessages.Payload(
            request.Id, answered.Id, answered.Status == SuggestionStatus.Accepted, answered.Note);
        SuggestionAnswerPayload read = SuggestionAnswerMessages.Read(
            Through(asker, ann, SuggestionAnswerMessages.Kind, payload).Payload);
        copy.RecordAnswer(read.SuggestionId, read.Accepted, read.Note);

        Assert.False(read.Accepted);
        Assert.Equal(SuggestionStatus.Rejected, copy.Suggestions[0].Status);
        Assert.Equal("Slow is fine.", copy.Suggestions[0].Note);
    }

    public static TheoryData<string, string> BrokenSuggestions => new()
    {
        { "\"optionId\":null", "\"optionId\":\"a\"" },
        { "\"text\":\"Option D\"", "\"text\":null" },
        { "\"change\":\"AddOption\"", "\"change\":\"AddArgument\"" },
        { "\"change\":\"AddOption\"", "\"change\":3" },
        { "\"index\":null", "\"index\":0" },
        { "\"index\":null", "\"index\":\"0\"" },
        { "\"pros\":[\"new\"]", "\"pros\":[null]" },
        { "\"pros\":[\"new\"]", "\"pros\":\"new\"" },
        { "\"reason\":\"because\"", "\"reason\":\"because\",\"author\":\"x\"" },
        { "\"reason\":\"because\"", "\"reason\":\"because\",\"reason\":\"twice\"" },
        { ",\"reason\":\"because\"", "" },
        { "\"suggestionId\":\"s1\"", "\"suggestionId\":\" \"" },
        { "\"requestId\":\"request-1\"", "\"requestId\":null" },
    };

    // AC-8: any other shape of an AddOption suggestion, or a field that does not fit it, is refused.
    [Theory]
    [MemberData(nameof(BrokenSuggestions))]
    public void Suggestion_Broken_Refused(string valid, string broken)
    {
        string json = Encoding.UTF8.GetString(SuggestionMessages.Payload(
            "request-1", "s1", EditOf(SuggestionChange.AddOption), "because"));

        AssertRefused(SuggestionMessages.Error, json, valid, broken, SuggestionMessages.Read);
    }

    public static TheoryData<string, string> BrokenDrops => new()
    {
        { "\"index\":0", "\"index\":null" },
        { ",\"index\":0", "" },
        { "\"index\":0", "\"index\":-1" },
        { "\"old\":\"fast\"", "\"old\":null" },
        { "\"text\":null", "\"text\":\"faster\"" },
        { "\"optionId\":\"a\"", "\"optionId\":null" },
        { "\"pros\":[]", "\"pros\":[\"x\"]" },
    };

    // AC-8: a DropPro without its index, with a negative index, without old, with text, without its option or
    // with pros of a new option is refused.
    [Theory]
    [MemberData(nameof(BrokenDrops))]
    public void DropPro_Broken_Refused(string valid, string broken)
    {
        string json = Encoding.UTF8.GetString(SuggestionMessages.Payload(
            "request-1", "s1", EditOf(SuggestionChange.DropPro), null));

        AssertRefused(SuggestionMessages.Error, json, valid, broken, SuggestionMessages.Read);
    }

    public static TheoryData<string, string> BrokenAnswers => new()
    {
        { "\"accepted\":false", "\"accepted\":\"no\"" },
        { "\"accepted\":false", "\"accepted\":true" },
        { "\"note\":\"No.\"", "\"note\":3" },
        { ",\"note\":\"No.\"", "" },
        { "\"note\":\"No.\"", "\"note\":\"No.\",\"extra\":1" },
        { "\"suggestionId\":\"s1\"", "\"suggestionId\":\"\"" },
    };

    // AC-8: any other answer shape, or a note on an accepted answer, is refused.
    [Theory]
    [MemberData(nameof(BrokenAnswers))]
    public void Answer_Broken_Refused(string valid, string broken)
    {
        string json = Encoding.UTF8.GetString(SuggestionAnswerMessages.Payload("request-1", "s1", false, "No."));

        AssertRefused(SuggestionAnswerMessages.Error, json, valid, broken, SuggestionAnswerMessages.Read);
    }

    // AC-8: neither reader takes something that is not a JSON object.
    [Theory]
    [InlineData("[]")]
    [InlineData("{")]
    [InlineData("")]
    public void NotAnObject_Refused(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);

        Assert.Equal(
            SuggestionMessages.Error,
            Assert.Throws<IdentityException>(() => SuggestionMessages.Read(bytes)).Message);
        Assert.Equal(
            SuggestionAnswerMessages.Error,
            Assert.Throws<IdentityException>(() => SuggestionAnswerMessages.Read(bytes)).Message);
    }

    private static void AssertRefused<T>(
        string error, string json, string valid, string broken, Func<byte[], T> read)
    {
        Assert.Contains(valid, json, StringComparison.Ordinal);
        int at = json.IndexOf(valid, StringComparison.Ordinal);
        byte[] bytes = Encoding.UTF8.GetBytes(json[..at] + broken + json[(at + valid.Length)..]);

        IdentityException refused = Assert.Throws<IdentityException>(() => read(bytes));

        Assert.Equal(error, refused.Message);
    }
}
