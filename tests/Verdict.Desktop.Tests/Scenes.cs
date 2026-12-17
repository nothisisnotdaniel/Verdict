using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Verdict.Core;
using Verdict.Core.Intake;

namespace Verdict.Desktop.Tests;

/// <summary>Three instances (Alice, Bob, Carol) on one relay whose clock can start before
/// <see cref="Network.Start"/>, and the whole window of one of them (job 741).</summary>
internal sealed class SceneWorld : IDisposable
{
    private readonly Pages pages = new();

    public SceneWorld(DateTimeOffset start)
    {
        Net = new Network(start);
        A = Net.Open("Alice", 1);
        B = Net.Open("Bob", 2);
        C = Net.Open("Carol", 3);
        Network.Introduce(A, B, C);
    }

    public Network Net { get; }

    public VerdictApp A { get; }

    public VerdictApp B { get; }

    public VerdictApp C { get; }

    /// <summary>Moves the clock forward to <paramref name="at"/>.</summary>
    public void At(DateTimeOffset at)
    {
        Net.Clock.SetUtcNow(at);
    }

    /// <summary>Every instance takes what the others sent, twice (an answer to a message arrives too).</summary>
    public Task SyncAsync()
    {
        return Network.PollAsync(A, B, C, A, B, C);
    }

    /// <summary><paramref name="asker"/> sends a request with two options, the second one recommended.</summary>
    public string Ask(VerdictApp asker, SceneRequest request)
    {
        ProposeDraft draft = new()
        {
            Question = request.Question,
            Context = request.Context,
            Rule = request.Rule,
            Recommended = 1,
            Deadline = request.Deadline,
            Outcome = request.Outcome,
        };
        draft.Options[0].Title = request.First;
        draft.Options[0].Pros = request.FirstPros;
        draft.Options[0].Cons = request.FirstCons;
        draft.Options[1].Title = request.Second;
        draft.Options[1].Pros = request.SecondPros;
        draft.Options[1].Cons = request.SecondCons;
        draft.Deciders.AddRange(request.Deciders.Select(app => app.OwnId));
        draft.Consulted.AddRange(request.Consulted.Select(app => app.OwnId));
        (string? key, string? error) = asker.Send(draft);
        Assert.Null(error);
        return key!;
    }

    /// <summary>Alice asks "Which database?" (Bob decides, Carol is consulted) and Carol comments.</summary>
    public async Task<string> AskDatabaseAsync()
    {
        string key = Ask(A, new SceneRequest
        {
            Question = "Which database?",
            Context = "We outgrow files.\nPick one.",
            Rule = DecisionRule.ConsultThenOwner,
            First = "SQLite",
            FirstPros = "small\nno server",
            FirstCons = "one writer",
            Second = "Postgres",
            SecondPros = "many writers",
            SecondCons = "a server to run",
            Deciders = [B],
            Consulted = [C],
        });
        await SyncAsync();
        Assert.Null(C.Comment(KeyOf(C, "Which database?"), Scenes.CarolComment));
        await SyncAsync();
        return key;
    }

    /// <summary>The key under which <paramref name="app"/> holds the request with this question.</summary>
    public static string KeyOf(VerdictApp app, string question)
    {
        return Assert.Single(app.Inbox.Concat(app.Sent), view => view.Question == question).Key;
    }

    /// <summary>The whole window (<see cref="App"/>) of <paramref name="app"/>.</summary>
    public IRenderedComponent<App> Window(VerdictApp app)
    {
        BunitContext context = pages.For(app);
        context.Services.AddSingleton(new StartResult(app, null));
        return context.Render<App>();
    }

    public void Dispose()
    {
        pages.Dispose();
        Net.Dispose();
    }
}

/// <summary>What <see cref="SceneWorld.Ask"/> sends.</summary>
internal sealed class SceneRequest
{
    public required string Question { get; init; }

    public string Context { get; init; } = "";

    public DecisionRule Rule { get; init; } = DecisionRule.SingleOwner;

    public required string First { get; init; }

    public string FirstPros { get; init; } = "";

    public string FirstCons { get; init; } = "";

    public required string Second { get; init; }

    public string SecondPros { get; init; } = "";

    public string SecondCons { get; init; } = "";

    public required IReadOnlyList<VerdictApp> Deciders { get; init; }

    public IReadOnlyList<VerdictApp> Consulted { get; init; } = [];

    public DateTimeOffset? Deadline { get; init; }

    public DeadlineOutcome Outcome { get; init; } = DeadlineOutcome.CloseUndecided;
}

/// <summary>One screen of the app, filled with the sample data of docs/design/mockup.html.</summary>
internal sealed class Scene : IDisposable
{
    public Scene(SceneWorld world, IRenderedComponent<App> cut)
    {
        World = world;
        Cut = cut;
    }

    public SceneWorld World { get; }

    public IRenderedComponent<App> Cut { get; }

    public void Dispose()
    {
        World.Dispose();
    }
}

/// <summary>The screens of docs/design/mockup.html, built in the app (job 741; docs/desktop.md, "Screenshots"):
/// the same people, questions, options and times. Each scene has its own instances, relay and temp folder.</summary>
internal static class Scenes
{
    public const string CarolComment = "Postgres if we ever run two writers; SQLite is fine today.";

    public const string BobReason =
        "We will add a background worker next quarter, so multi-writer support avoids a migration later.";

    /// <summary>The names of the screens that have a mockup pair, in the mockup's order.</summary>
    public static readonly IReadOnlyList<string> Paired =
        ["inbox", "request-open", "request-decided", "sent", "drafts", "propose", "peers", "settings"];

    /// <summary>The app-only screens.</summary>
    public static readonly IReadOnlyList<string> Extras = ["extra-drafts", "extra-peers"];

    private static readonly DateTimeOffset Now = Network.Start;

    /// <summary>Bob's window: five requests from the others, one in each Inbox state, and one open request of his
    /// own.</summary>
    public static async Task<Scene> InboxAsync()
    {
        SceneWorld world = new(new DateTimeOffset(2026, 2, 20, 8, 5, 0, TimeSpan.Zero));
        try
        {
            Assert.Null(world.B.SetPeerVerified(world.A.OwnId, true));
            world.Ask(world.C, new SceneRequest
            {
                Question = "Fallback relay host when primary fails",
                First = "Second region",
                Second = "Peer relay",
                Deciders = [world.A],
                Consulted = [world.B],
                Deadline = new DateTimeOffset(2026, 2, 21, 8, 5, 0, TimeSpan.Zero),
                Outcome = DeadlineOutcome.Escalate,
            });
            await world.SyncAsync();

            world.At(new DateTimeOffset(2026, 2, 25, 14, 20, 0, TimeSpan.Zero));
            world.C.CheckDeadlines();
            await world.SyncAsync();
            world.Ask(world.A, new SceneRequest
            {
                Question = "ADR-004: ADR format and layout",
                First = "Markdown in repo",
                Second = "Wiki",
                Deciders = [world.B],
            });
            await world.SyncAsync();
            RequestView adr = world.B.Find(SceneWorld.KeyOf(world.B, "ADR-004: ADR format and layout"))!;
            Assert.Null(world.B.GiveVerdict(adr.Key, adr.Options[0].Id, null));
            await world.SyncAsync();

            world.At(new DateTimeOffset(2026, 2, 28, 11, 15, 0, TimeSpan.Zero));
            world.Ask(world.A, new SceneRequest
            {
                Question = "Key rotation interval for relay peer cards",
                Rule = DecisionRule.AllAgree,
                First = "90 days",
                Second = "1 year",
                Deciders = [world.B, world.C],
            });
            await world.SyncAsync();
            RequestView keys = world.B.Find(SceneWorld.KeyOf(world.B, "Key rotation interval for relay peer cards"))!;
            Assert.Null(world.B.GiveVerdict(keys.Key, keys.Options[0].Id, null));
            await world.SyncAsync();

            world.At(new DateTimeOffset(2026, 3, 1, 16, 40, 0, TimeSpan.Zero));
            world.Ask(world.C, new SceneRequest
            {
                Question = "Should we adopt end-to-end encrypted relay sync for mobile clients in Q3?",
                Rule = DecisionRule.Majority,
                First = "Yes",
                Second = "Not yet",
                Deciders = [world.B, world.A],
                Deadline = new DateTimeOffset(2026, 3, 2, 12, 0, 0, TimeSpan.Zero),
            });
            await world.SyncAsync();

            world.At(Now);
            world.C.CheckDeadlines();
            await world.SyncAsync();
            world.Ask(world.B, new SceneRequest
            {
                Question = "ADR-003: Local relay transport",
                First = "HTTP",
                Second = "WebSocket",
                Deciders = [world.C],
            });
            await world.AskDatabaseAsync();

            IRenderedComponent<App> cut = world.Window(world.B);
            cut.WaitForAssertion(() => Assert.Equal(5, cut.FindAll(".inbox-row").Count), Wait.Limit);
            return new Scene(world, cut);
        }
        catch
        {
            world.Dispose();
            throw;
        }
    }

    /// <summary>Bob's window on the open "Which database?" request, with Postgres selected.</summary>
    public static async Task<Scene> RequestOpenAsync()
    {
        Scene scene = await InboxAsync();
        try
        {
            IRenderedComponent<App> cut = scene.Cut;
            cut.FindAll(".inbox-row button.open")[0].Click();
            cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("label.option-card").Count), Wait.Limit);
            cut.FindAll("input.option-radio")[1].Change(true);
            cut.WaitForAssertion(
                () => Assert.Contains("selected", cut.FindAll("label.option-card")[1].ClassList),
                Wait.Limit);
            return scene;
        }
        catch
        {
            scene.Dispose();
            throw;
        }
    }

    /// <summary>Alice's window: her "Which database?" request is open, two requests wait for her verdict.</summary>
    public static async Task<Scene> AliceAsync(bool decided)
    {
        SceneWorld world = new(Now);
        try
        {
            Assert.Null(world.A.SetPeerVerified(world.B.OwnId, true));
            string key = await world.AskDatabaseAsync();
            world.Ask(world.B, new SceneRequest
            {
                Question = "ADR-003: Local relay transport",
                First = "HTTP",
                Second = "WebSocket",
                Deciders = [world.A],
            });
            world.Ask(world.C, new SceneRequest
            {
                Question = "Fallback relay host when primary fails",
                First = "Second region",
                Second = "Peer relay",
                Deciders = [world.A],
            });
            await world.SyncAsync();
            if (decided)
            {
                world.At(new DateTimeOffset(2026, 3, 2, 14, 15, 0, TimeSpan.Zero));
                RequestView atBob = world.B.Find(SceneWorld.KeyOf(world.B, "Which database?"))!;
                Assert.Null(world.B.GiveVerdict(atBob.Key, atBob.Options[1].Id, BobReason));
                await world.SyncAsync();
                Assert.Equal(RequestStatus.Decided, world.A.Find(key)!.Status);
                world.Ask(world.A, new SceneRequest
                {
                    Question = "Key rotation interval for relay peer cards",
                    First = "90 days",
                    Second = "1 year",
                    Deciders = [world.B],
                });
                await world.SyncAsync();
            }

            IRenderedComponent<App> cut = world.Window(world.A);
            cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".inbox-row").Count), Wait.Limit);
            return new Scene(world, cut);
        }
        catch
        {
            world.Dispose();
            throw;
        }
    }

    /// <summary>Shows the page behind the sidebar button at <paramref name="index"/> and waits for
    /// <paramref name="selector"/>.</summary>
    public static void Show(IRenderedComponent<App> cut, int index, string selector)
    {
        cut.FindAll("button.nav-item")[index].Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(selector)), Wait.Limit);
    }

    /// <summary>Alice's window on Sent.</summary>
    public static async Task<Scene> SentAsync()
    {
        Scene scene = await AliceAsync(decided: false);
        Show(scene.Cut, 1, "article.sent-item");
        return scene;
    }

    /// <summary>Alice's window on the decided "Which database?" request, opened from Sent.</summary>
    public static async Task<Scene> RequestDecidedAsync()
    {
        Scene scene = await AliceAsync(decided: true);
        IRenderedComponent<App> cut = scene.Cut;
        Show(cut, 1, "article.sent-item");
        IElement row = Assert.Single(
            cut.FindAll("article.sent-item"),
            item => item.QuerySelector("button.open")!.TextContent.Trim() == "Which database?");
        row.QuerySelector("button.open")!.Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".decided-banner")), Wait.Limit);
        return scene;
    }

    /// <summary>Bob's window on Drafts, without a draft.</summary>
    public static async Task<Scene> DraftsAsync()
    {
        Scene scene = await InboxAsync();
        Show(scene.Cut, 2, ".empty-state");
        return scene;
    }

    /// <summary>Bob's window on Drafts with two questions pushed from Context.</summary>
    public static async Task<Scene> TwoDraftsAsync()
    {
        Scene scene = await InboxAsync();
        string folder = scene.World.Net.FolderOf("Bob");
        Push(folder, "a1.json", "Which database?", "Notes/Storage.md");
        Push(folder, "a2.json", "Key rotation interval for relay peer cards", "Notes/Relay keys.md");
        Assert.Equal(2, scene.World.B.TakeIntake());
        scene.Cut.FindAll("button.nav-item")[2].Click();
        scene.Cut.WaitForAssertion(() => Assert.Equal(2, scene.Cut.FindAll(".draft-row").Count), Wait.Limit);
        return scene;
    }

    /// <summary>Alice's window on Propose, with the two options of the mockup typed in.</summary>
    public static async Task<Scene> ProposeAsync()
    {
        Scene scene = await AliceAsync(decided: false);
        IRenderedComponent<App> cut = scene.Cut;
        Show(cut, 3, "input.question");
        cut.Find("input.question").Input("Which database should we use for local storage?");
        cut.FindAll("input.option-title")[0].Input("SQLite");
        cut.FindAll("textarea.option-pros")[0].Input("small\nno server");
        cut.FindAll("textarea.option-cons")[0].Input("one writer");
        cut.FindAll("input.option-title")[1].Input("Postgres");
        cut.FindAll("textarea.option-pros")[1].Input("many writers");
        cut.FindAll("textarea.option-cons")[1].Input("a server to run");
        cut.FindAll("input.recommend")[1].Change(true);
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".preview-option-item").Count), Wait.Limit);
        return scene;
    }

    /// <summary>Alice's window on Peers: Bob is verified, Carol is not.</summary>
    public static async Task<Scene> PeersAsync(bool comparing)
    {
        Scene scene = await AliceAsync(decided: false);
        IRenderedComponent<App> cut = scene.Cut;
        Show(cut, 4, "li.peer-list-item");
        if (comparing)
        {
            cut.Find("button.verify").Click();
            cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".compare .fingerprint-box")), Wait.Limit);
        }

        return scene;
    }

    /// <summary>Bob's window on Settings.</summary>
    public static async Task<Scene> SettingsAsync()
    {
        Scene scene = await InboxAsync();
        Show(scene.Cut, 5, "section.updates");
        return scene;
    }

    /// <summary>The scene named <paramref name="name"/> (<see cref="Paired"/> and <see cref="Extras"/>).</summary>
    public static Task<Scene> BuildAsync(string name)
    {
        return name switch
        {
            "inbox" => InboxAsync(),
            "request-open" => RequestOpenAsync(),
            "request-decided" => RequestDecidedAsync(),
            "sent" => SentAsync(),
            "drafts" => DraftsAsync(),
            "propose" => ProposeAsync(),
            "peers" => PeersAsync(comparing: false),
            "settings" => SettingsAsync(),
            "extra-drafts" => TwoDraftsAsync(),
            "extra-peers" => PeersAsync(comparing: true),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "No such scene."),
        };
    }

    private static void Push(string folder, string name, string question, string note)
    {
        byte[] bytes = PushedQuestions.Write(new PushedQuestion(
            question,
            new ContextSource(note, "q-" + name),
            [new PushedOption("SQLite", ["small"], []), new PushedOption("Postgres", [], [])]));
        string intake = Path.Combine(folder, "intake");
        if (!Directory.Exists(intake))
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(intake);
            }
            else
            {
                Directory.CreateDirectory(intake, Solo.OwnerFolder);
            }
        }

        // Written and made owner-only outside the intake folder, then moved in (as Solo.Drop does).
        string staged = Path.Combine(folder, "drop-" + name);
        File.WriteAllBytes(staged, bytes);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(staged, Solo.OwnerFile);
        }

        File.Move(staged, Path.Combine(intake, name), overwrite: true);
    }
}

/// <summary>Writes a scene as a static HTML file for the screenshots (job 741, AC-10): only when a folder is named,
/// which <c>VERDICT_SHOTS</c> does for the builder's <c>shots.sh</c>; tests and CI leave it unset.</summary>
internal static class ShotFiles
{
    public const string Variable = "VERDICT_SHOTS";

    /// <summary>The folder <c>VERDICT_SHOTS</c> names, or null.</summary>
    public static string? Folder()
    {
        string? folder = Environment.GetEnvironmentVariable(Variable);
        return string.IsNullOrWhiteSpace(folder) ? null : folder;
    }

    /// <summary>Writes <c>&lt;name&gt;.html</c> and a copy of app.css into <paramref name="folder"/>; nothing when
    /// it is null. Returns whether it wrote.</summary>
    public static bool Write(string? folder, string name, string markup, string css)
    {
        if (folder is null)
        {
            return false;
        }

        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "app.css"), css);
        File.WriteAllText(Path.Combine(folder, name + ".html"), Document(markup));
        return true;
    }

    /// <summary>A full document around a page's markup. A static file has no Blazor to set field values, so the
    /// value of a textarea becomes its text and the value of a select marks its option.</summary>
    public static string Document(string markup)
    {
        IHtmlDocument document = new HtmlParser().ParseDocument(
            "<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Verdict</title>"
            + "<link href=\"app.css\" rel=\"stylesheet\"></head><body>" + markup + "</body></html>");
        foreach (IElement area in document.QuerySelectorAll("textarea[value]"))
        {
            area.TextContent = area.GetAttribute("value") ?? "";
            area.RemoveAttribute("value");
        }

        foreach (IElement select in document.QuerySelectorAll("select[value]"))
        {
            string value = select.GetAttribute("value") ?? "";
            foreach (IElement option in select.QuerySelectorAll("option"))
            {
                if (option.GetAttribute("value") == value)
                {
                    option.SetAttribute("selected", "");
                }
            }
        }

        return "<!DOCTYPE html>\n" + document.DocumentElement.OuterHtml;
    }
}
