namespace Verdict.Core;

/// <summary>
/// What a <see cref="Suggestion"/> changes, with only the fields its <see cref="SuggestionChange"/> uses:
/// <list type="bullet">
/// <item><see cref="SuggestionChange.AddOption"/>: <see cref="Text"/> (the title), optional <see cref="Pros"/> and
/// <see cref="Cons"/>.</item>
/// <item><see cref="SuggestionChange.DropOption"/>: <see cref="OptionId"/> and <see cref="Old"/> (its title).</item>
/// <item><see cref="SuggestionChange.RenameOption"/>: <see cref="OptionId"/>, <see cref="Old"/> (its title) and
/// <see cref="Text"/>.</item>
/// <item><c>AddPro</c> and <c>AddCon</c>: <see cref="OptionId"/> and <see cref="Text"/>.</item>
/// <item><c>DropPro</c> and <c>DropCon</c>: <see cref="OptionId"/>, <see cref="Index"/> and <see cref="Old"/> (the
/// pro or con at that index).</item>
/// <item><c>ChangePro</c> and <c>ChangeCon</c>: <see cref="OptionId"/>, <see cref="Index"/>, <see cref="Old"/> and
/// <see cref="Text"/>.</item>
/// </list>
/// A field the change does not use is null (or empty for the lists); any other combination throws
/// <see cref="ArgumentException"/>. Text is stored as given (untrusted); whether it is blank is checked by
/// <see cref="DecisionRequest.Suggest"/>.
/// </summary>
public sealed class SuggestionEdit
{
    public SuggestionEdit(
        SuggestionChange change,
        string? optionId,
        int? index,
        string? old,
        string? text,
        IEnumerable<string>? pros = null,
        IEnumerable<string>? cons = null)
    {
        string[] proCopy = (pros ?? []).ToArray();
        string[] conCopy = (cons ?? []).ToArray();
        if (!Fits(change, optionId, index, old, text, proCopy, conCopy))
        {
            throw new ArgumentException("The fields do not fit the change.", nameof(change));
        }

        Change = change;
        OptionId = optionId;
        Index = index;
        Old = old;
        Text = text;
        Pros = Array.AsReadOnly(proCopy);
        Cons = Array.AsReadOnly(conCopy);
    }

    public SuggestionChange Change { get; }

    /// <summary>The option the change is about; null for <see cref="SuggestionChange.AddOption"/>.</summary>
    public string? OptionId { get; }

    /// <summary>The index of the pro or con a drop or change is about, otherwise null.</summary>
    public int? Index { get; }

    /// <summary>The option's title (drop, rename) or the pro or con (drop, change) the participant saw; accepting is
    /// refused once the request no longer holds it.</summary>
    public string? Old { get; }

    /// <summary>The new title, pro or con; null for a drop.</summary>
    public string? Text { get; }

    /// <summary>The pros of a new option (<see cref="SuggestionChange.AddOption"/> only).</summary>
    public IReadOnlyList<string> Pros { get; }

    /// <summary>The cons of a new option (<see cref="SuggestionChange.AddOption"/> only).</summary>
    public IReadOnlyList<string> Cons { get; }

    /// <summary>True for a change of the options themselves (add, drop, rename), which starts a new round when
    /// accepted; false for a pro or con change.</summary>
    public bool ChangesOptions => IsOptionChange(Change);

    /// <summary>True for a change of the options themselves (add, drop, rename).</summary>
    public static bool IsOptionChange(SuggestionChange change)
    {
        return change is SuggestionChange.AddOption or SuggestionChange.DropOption or SuggestionChange.RenameOption;
    }

    /// <summary>True when the fields are the ones <paramref name="change"/> uses (see the class summary).</summary>
    public static bool Fits(
        SuggestionChange change,
        string? optionId,
        int? index,
        string? old,
        string? text,
        IReadOnlyCollection<string> pros,
        IReadOnlyCollection<string> cons)
    {
        ArgumentNullException.ThrowIfNull(pros);
        ArgumentNullException.ThrowIfNull(cons);
        if (!Enum.IsDefined(change) || pros.Any(item => item is null) || cons.Any(item => item is null))
        {
            return false;
        }

        if (change != SuggestionChange.AddOption && (pros.Count > 0 || cons.Count > 0))
        {
            return false;
        }

        bool hasOption = !string.IsNullOrEmpty(optionId);
        bool hasIndex = index is >= 0;
        switch (change)
        {
            case SuggestionChange.AddOption:
                return optionId is null && index is null && old is null && text is not null;
            case SuggestionChange.DropOption:
                return hasOption && index is null && old is not null && text is null;
            case SuggestionChange.RenameOption:
                return hasOption && index is null && old is not null && text is not null;
            case SuggestionChange.AddPro:
            case SuggestionChange.AddCon:
                return hasOption && index is null && old is null && text is not null;
            case SuggestionChange.DropPro:
            case SuggestionChange.DropCon:
                return hasOption && hasIndex && old is not null && text is null;
            default:
                return hasOption && hasIndex && old is not null && text is not null;
        }
    }
}
