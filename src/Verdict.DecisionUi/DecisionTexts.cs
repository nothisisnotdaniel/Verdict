namespace Verdict.DecisionUi;

/// <summary>Every fixed text of a <see cref="DecisionScreen"/>, in the host's language: the library has none of its
/// own.</summary>
public sealed class DecisionTexts
{
    /// <summary>The accessible name of the group of option cards.</summary>
    public required string Options { get; init; }

    /// <summary>The accessible name of a card's radio; <c>{0}</c> is the option's title.</summary>
    public required string ChooseOption { get; init; }

    public required string Recommended { get; init; }

    /// <summary>The mark of the option that was decided.</summary>
    public required string Chosen { get; init; }

    /// <summary>What a screen reader says for the + marker.</summary>
    public required string Pro { get; init; }

    /// <summary>What a screen reader says for the − marker.</summary>
    public required string Con { get; init; }

    /// <summary>The Add option button, and the accessible name of its form.</summary>
    public required string AddOption { get; init; }

    public required string OptionTitle { get; init; }

    public required string OptionPros { get; init; }

    public required string OptionCons { get; init; }

    public required string OptionReason { get; init; }

    public required string SendOption { get; init; }

    public required string CancelOption { get; init; }

    /// <summary>The heading of the decide box; the chosen title follows it.</summary>
    public required string DecideHeading { get; init; }

    public required string Reason { get; init; }

    /// <summary>The decide button.</summary>
    public required string Decide { get; init; }
}
