using Bunit;

namespace Verdict.DecisionUi.Tests;

/// <summary>The HTML of <see cref="DecisionScreen"/> alone, with its default classes, in every state it has.</summary>
internal static class States
{
    public static IEnumerable<string> Html()
    {
        foreach (bool selectable in new[] { true, false })
        {
            foreach (bool can in new[] { true, false })
            {
                foreach (bool open in new[] { true, false })
                {
                    yield return Render(selectable, can, open);
                }
            }
        }
    }

    private static string Render(bool selectable, bool can, bool open)
    {
        using BunitContext context = new();
        context.JSInterop.SetupVoid("Blazor._internal.domWrapper.focus", _ => true).SetVoidResult();
        return context.Render<DecisionScreen>(parameters => parameters
            .Add(screen => screen.Question, "[question]")
            .Add(screen => screen.Options, Markers.Options)
            .Add(screen => screen.Texts, Markers.Texts)
            .Add(screen => screen.Selectable, selectable)
            .Add(screen => screen.CanChoose, can)
            .Add(screen => screen.ChosenId, "a")
            .Add(screen => screen.AddOptionOpen, open)
            .Add(screen => screen.AddOptionMessage, "[add error]")
            .Add(screen => screen.DecideHint, "[hint]")
            .Add(screen => screen.DecideBlocked, !can)
            .Add(screen => screen.BlockedNote, "[blocked]")
            .Add(screen => screen.DecideMessage, "[error]")
            .Add(screen => screen.UnderOption, _ => "")).Markup;
    }
}
