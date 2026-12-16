using System.Text.RegularExpressions;

namespace Verdict.Core;

/// <summary>
/// Where a question came from in Context: the note that holds it and the key of its open <c>?d</c> question. The
/// <c>context</c> output channel hands it back, so Context can replace that question with the decision. The note is
/// 1 to 255 characters without control characters; the key is 1 to 100 of A-Z, a-z, 0-9, '.', '_', ':' or '-'.
/// </summary>
public sealed partial class ContextSource
{
    public const int MaxNoteLength = 255;

    public ContextSource(string note, string questionKey)
    {
        ArgumentNullException.ThrowIfNull(note);
        ArgumentNullException.ThrowIfNull(questionKey);
        if (string.IsNullOrWhiteSpace(note) || note.Length > MaxNoteLength || note.Any(char.IsControl))
        {
            throw new ArgumentException("The Context note must be 1 to 255 characters without control characters.",
                nameof(note));
        }

        if (!UsableKey().IsMatch(questionKey))
        {
            throw new ArgumentException("The Context question key has characters or a length that are not allowed.",
                nameof(questionKey));
        }

        Note = note;
        QuestionKey = questionKey;
    }

    /// <summary>The Context note the question came from.</summary>
    public string Note { get; }

    /// <summary>The key of the open <c>?d</c> question in that note.</summary>
    public string QuestionKey { get; }

    [GeneratedRegex(@"\A[A-Za-z0-9._:-]{1,100}\z", RegexOptions.CultureInvariant)]
    private static partial Regex UsableKey();
}
