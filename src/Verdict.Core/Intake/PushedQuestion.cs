namespace Verdict.Core.Intake;

/// <summary>A question Context pushed to Verdict (docs/intake.md): its text, where in Context it came from and 0 to
/// 10 options. Text is stored as given (untrusted); <see cref="PushedQuestions.Read"/> checks it.</summary>
public sealed class PushedQuestion
{
    public PushedQuestion(string question, ContextSource source, IReadOnlyList<PushedOption> options)
    {
        ArgumentNullException.ThrowIfNull(question);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        Question = question;
        Source = source;
        Options = options;
    }

    public string Question { get; }

    /// <summary>The Context note and the key of its open <c>?d</c> question.</summary>
    public ContextSource Source { get; }

    public IReadOnlyList<PushedOption> Options { get; }
}

/// <summary>One option of a <see cref="PushedQuestion"/>: a title and its pros and cons, one line each.</summary>
public sealed class PushedOption
{
    public PushedOption(string title, IReadOnlyList<string> pros, IReadOnlyList<string> cons)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(pros);
        ArgumentNullException.ThrowIfNull(cons);
        Title = title;
        Pros = pros;
        Cons = cons;
    }

    public string Title { get; }

    public IReadOnlyList<string> Pros { get; }

    public IReadOnlyList<string> Cons { get; }
}
