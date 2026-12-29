namespace Verdict.DecisionUi.Tests;

/// <summary>Texts and data that a test tells apart from any text of the library: each is in square brackets.</summary>
internal static class Markers
{
    public static DecisionTexts Texts { get; } = new()
    {
        Options = "[options]",
        ChooseOption = "[choose {0}]",
        Recommended = "[recommended]",
        Chosen = "[chosen]",
        Pro = "[pro]",
        Con = "[con]",
        AddOption = "[add option]",
        OptionTitle = "[option title]",
        OptionPros = "[option pros]",
        OptionCons = "[option cons]",
        OptionReason = "[option reason]",
        SendOption = "[send]",
        CancelOption = "[cancel]",
        DecideHeading = "[your decision]",
        Reason = "[reason]",
        Decide = "[decide]",
    };

    public static ScreenOption[] Options { get; } =
    [
        new ScreenOption
        {
            Id = "a",
            Title = "[title a]",
            Pros = ["[pro a1]", "[pro a2]"],
            Cons = ["[con a]"],
            Recommended = true,
        },
        new ScreenOption { Id = "b", Title = "[title b]", Cons = ["[con b]"], Chosen = true },
    ];
}
