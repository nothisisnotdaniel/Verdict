namespace Verdict.Core.Tests;

/// <summary>
/// AC-6: while Open, the asker, deciders and consulted people comment; anyone else or blank text is refused.
/// </summary>
public sealed class CommentTests
{
    public static TheoryData<string> Authors => new() { "asker", "ann", "eve" };

    [Theory]
    [MemberData(nameof(Authors))]
    public void ParticipantCommentIsKeptWithAuthorTimeAndText(string author)
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Open(clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve]);
        clock.Advance(TimeSpan.FromMinutes(5));
        string text = "  <b>keep</b> me\r\nas given  ";

        request.AddComment(new ParticipantId(author), text);

        Comment comment = Assert.Single(request.Comments);
        Assert.Equal(new ParticipantId(author), comment.Author);
        Assert.Equal(Requests.Start.AddMinutes(5), comment.At);
        Assert.Equal(text, comment.Text);
        Assert.Equal(RequestStatus.Open, request.Status);
    }

    [Fact]
    public void CommentsKeepTheirOrder()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Open(clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve]);

        request.AddComment(Requests.Eve, "first");
        request.AddComment(Requests.Eve, "second");

        Assert.Equal(["first", "second"], request.Comments.Select(comment => comment.Text));
    }

    [Fact]
    public void CommentFromSomeoneElseIsRefused()
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Open(clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve]);

        DecisionException error = Requests.Refused(request, r => r.AddComment(Requests.Stranger, "hello"));

        Assert.Equal("Only the asker, a decider or a consulted person can comment.", error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\r\n\t")]
    [InlineData(null)]
    public void BlankCommentIsRefused(string? text)
    {
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Open(clock, DecisionRule.SingleOwner, [Requests.Ann], [Requests.Eve]);

        DecisionException error = Requests.Refused(request, r => r.AddComment(Requests.Eve, text!));

        Assert.Equal("A comment needs text.", error.Message);
    }
}
