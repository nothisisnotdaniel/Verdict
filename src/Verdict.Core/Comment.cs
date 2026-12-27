namespace Verdict.Core;

/// <summary>A comment on an open request: its author, the time it was added and its text, stored as given.</summary>
public sealed class Comment
{
    public Comment(ParticipantId author, DateTimeOffset at, string text)
    {
        ArgumentNullException.ThrowIfNull(author);
        ArgumentNullException.ThrowIfNull(text);
        Author = author;
        At = at;
        Text = text;
    }

    public ParticipantId Author { get; }

    public DateTimeOffset At { get; }

    public string Text { get; }
}
