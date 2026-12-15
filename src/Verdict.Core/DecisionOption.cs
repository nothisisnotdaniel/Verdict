namespace Verdict.Core;

/// <summary>
/// One option of a decision request: a non-blank id that verdicts name, a title, and its pros and cons.
/// Title, pros and cons are stored as given (untrusted text; cleaned where shown).
/// </summary>
public sealed class DecisionOption
{
    public DecisionOption(string id, string title, IEnumerable<string> pros, IEnumerable<string> cons)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(pros);
        ArgumentNullException.ThrowIfNull(cons);
        Id = id;
        Title = title;
        Pros = CopyTexts(pros, nameof(pros));
        Cons = CopyTexts(cons, nameof(cons));
    }

    public string Id { get; }

    public string Title { get; }

    public IReadOnlyList<string> Pros { get; }

    public IReadOnlyList<string> Cons { get; }

    private static IReadOnlyList<string> CopyTexts(IEnumerable<string> texts, string name)
    {
        string[] copy = texts.ToArray();
        if (copy.Any(text => text is null))
        {
            throw new ArgumentException("A pro or con is null.", name);
        }

        return Array.AsReadOnly(copy);
    }
}
