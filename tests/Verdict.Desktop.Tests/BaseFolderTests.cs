using System.Text.Json;
using System.Text.Json.Serialization;
using Verdict.Core.Tests;
using Verdict.Core.Tests.Identity;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 1155, AC-8: a data folder written by the code before <c>Verdict.Requests</c> existed opens with
/// the same views; only its contacts are converted to format 3, with a copy (job 1168).
/// <c>Fixtures/base-folder</c> holds the four files of Alice (seed 1) as that code wrote them, with decided, reopened,
/// received and undelivered requests, comments, suggestions and a draft from Context, and <c>views.json</c>, what
/// that code showed for them. The keys are not committed: the test makes them again from the seed.</summary>
public sealed class BaseFolderTests : IDisposable
{
    private static readonly string[] Files = ["settings.json", "peers.json", "requests.json", "outbox.json"];

    private readonly TempFolder root = new();
    private readonly CountingHandler handler = new();

    public void Dispose()
    {
        handler.Dispose();
        root.Dispose();
    }

    [Fact]
    public void AFolderOfTheBaseCommitOpensWithTheSameViewsAndConvertedContacts()
    {
        string folder = Path.Combine(root.Path, "data");
        new KeyStore(Instances.Curve, new FixedRandomSource(1)).LoadOrCreate(folder);
        foreach (string file in Files)
        {
            string target = Path.Combine(folder, file);
            File.WriteAllBytes(target, Fixture(file));
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(target, Solo.OwnerFile);
            }
        }

        FakeTimeProvider clock = new(Network.Start.AddMinutes(10));
        clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        using HttpClient http = new(handler, disposeHandler: false);
        using VerdictApp app = new(new VerdictAppOptions
        {
            Folder = folder,
            Time = clock,
            Random = new FixedRandomSource(1),
            Nonces = new Verdict.Core.Tests.Relay.FakeNonceSource(),
            Curve = Instances.Curve,
            Http = http,
            SystemCulture = TestCulture.English,
        });

        string expected = File.ReadAllText(PathOf("views.json"));
        Assert.Equal(expected, ViewsOf(app));
        Assert.All(
            Files.Where(file => file != PeerStore.FileName),
            file => Assert.Equal(Fixture(file), File.ReadAllBytes(Path.Combine(folder, file))));
        Assert.Equal(
            Fixture(PeerStore.FileName), File.ReadAllBytes(Path.Combine(folder, PeerStore.Version2FileName)));
        Assert.Equal(3, ContactsFolder.VersionOf(folder));
        Assert.Equal(0, handler.Calls);
    }

    private static string ViewsOf(VerdictApp app)
    {
        JsonSerializerOptions options = new() { WriteIndented = true, NewLine = "\n" };
        options.Converters.Add(new JsonStringEnumConverter());
        return JsonSerializer.Serialize(
            new
            {
                app.OwnName,
                app.OwnId,
                app.OwnCard,
                app.RelayUrl,
                app.StoredTheme,
                app.Language,
                app.Updates,
                app.Undelivered,
                app.Peers,
                app.Inbox,
                app.Sent,
                app.Drafts,
            },
            options) + "\n";
    }

    private static byte[] Fixture(string file)
    {
        return File.ReadAllBytes(PathOf(file));
    }

    private static string PathOf(string file)
    {
        return RepoFiles.PathOf("tests", "Verdict.Desktop.Tests", "Fixtures", "base-folder", file);
    }
}
