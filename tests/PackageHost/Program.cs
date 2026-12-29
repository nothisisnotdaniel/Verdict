using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Verdict.DecisionUi;

namespace PackageHost;

/// <summary>Renders the package's <see cref="DecisionScreen"/> once and checks every part of its HTML.</summary>
internal static class Program
{
    private static async Task<int> Main()
    {
        await using ServiceProvider services = new ServiceCollection().BuildServiceProvider();
        await using HtmlRenderer renderer = new(services, NullLoggerFactory.Instance);
        string html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<DecisionScreen>(ParameterView.FromDictionary(Parameters())))
                .ToHtmlString());
        string shown = WebUtility.HtmlDecode(html);

        string[] missing = Parts().Where(part => !shown.Contains(part, StringComparison.Ordinal)).ToArray();
        foreach (string part in missing)
        {
            Console.Error.WriteLine("Missing: " + part);
        }

        Console.WriteLine(missing.Length == 0 ? "The decision screen shows every part." : "Parts are missing.");
        return missing.Length == 0 ? 0 : 1;
    }

    private static Dictionary<string, object?> Parameters()
    {
        ScreenOption[] options =
        [
            new ScreenOption
            {
                Id = "a",
                Title = "SQLite",
                Pros = ["One file"],
                Cons = ["One writer"],
                Recommended = true,
            },
            new ScreenOption { Id = "b", Title = "PostgreSQL" },
        ];
        RenderFragment action = builder =>
        {
            builder.OpenElement(0, "button");
            builder.AddAttribute(1, "class", "host-action");
            builder.AddContent(2, "Host action");
            builder.CloseElement();
        };
        return new Dictionary<string, object?>
        {
            [nameof(DecisionScreen.Question)] = "Which database?",
            [nameof(DecisionScreen.Options)] = options,
            [nameof(DecisionScreen.Texts)] = Texts(),
            [nameof(DecisionScreen.ChosenId)] = "a",
            [nameof(DecisionScreen.DecideActions)] = action,
        };
    }

    private static DecisionTexts Texts()
    {
        return new DecisionTexts
        {
            Options = "Options",
            ChooseOption = "Choose {0}",
            Recommended = "Recommended",
            Chosen = "Chosen",
            Pro = "Pro",
            Con = "Con",
            AddOption = "Add option",
            OptionTitle = "Title",
            OptionPros = "Pros",
            OptionCons = "Cons",
            OptionReason = "Why",
            SendOption = "Send",
            CancelOption = "Cancel",
            DecideHeading = "Your decision",
            Reason = "Reason (optional)",
            Decide = "Decide",
        };
    }

    // Each part of the screen, by its class, and each text the host gave it.
    private static string[] Parts()
    {
        return
        [
            "decision-screen", "option-card", "option-radio", "suggest-add-option", "verdict-reason", "give-verdict",
            "host-action", "Which database?", "SQLite", "One file", "One writer", "PostgreSQL", "Choose SQLite",
            "Recommended", "Add option", "Your decision", "Reason (optional)", "Decide", "Host action",
        ];
    }
}
