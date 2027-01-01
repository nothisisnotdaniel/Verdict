using System.Reflection;
using System.Xml.Linq;
using Verdict.Core;
using Verdict.Core.Relay;
using Verdict.Core.Tests;
using Verdict.Core.Tests.Identity;
using Verdict.Core.Tests.Relay;
using Verdict.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 1155: <see cref="RequestService"/> as a host other than the app uses it (docs/requests.md): the save
/// before the delete (AC-7), the split of the settings (AC-9), its switches (AC-10), what it references (AC-11), and
/// that the app holds no second copy of its rules (AC-2).</summary>
public sealed class RequestServiceTests : IDisposable
{
    private readonly Network net = new();
    private readonly RelaySwitch relay = new();
    private readonly List<RequestService> services = [];

    private string Folder => net.FolderOf("Dora");

    private string IntakePath => Path.Combine(Folder, "intake");

    private string StatusPath => Path.Combine(Folder, "context-status");

    public void Dispose()
    {
        foreach (RequestService service in services)
        {
            service.Dispose();
        }

        net.Dispose();
    }

    // AC-2: the rules live in Verdict.Requests only; the app names none of the classes they are made of.
    [Fact]
    public void TheDesktopSourcesHoldNoSecondCopyOfTheRules()
    {
        string[] names =
        [
            "Envelope", "SignedVerdicts", "RequestStore", "SettingsStore", "FileOutboxStore", "RelayClient",
            "RelayPoller", "InviteCode.",
        ];
        string[] files = Sources("src", "Verdict.Desktop");

        Assert.Contains(files, file => Path.GetFileName(file) == "VerdictApp.cs");
        foreach (string file in files)
        {
            string text = File.ReadAllText(file);
            Assert.All(names, name => Assert.False(
                text.Contains(name, StringComparison.Ordinal), Path.GetFileName(file) + ": " + name));
        }

        string only = Assert.Single(Sources("src"), file => Path.GetFileName(file) == "SafeText.cs");
        Assert.Equal(RepoFiles.PathOf("src", "Verdict.Core", "SafeText.cs"), only);
    }

    // AC-7
    [Fact]
    public async Task AMessageWhoseSaveFailsStaysOnTheRelayUntilALaterPoll()
    {
        VerdictApp alice = net.Open("Alice", 1);
        RequestService dora = Open(net.ServiceOptions("Dora", 4, relay));
        Assert.Null(dora.SaveSettings("Dora", net.RelayUrl.AbsoluteUri));
        Assert.Null(dora.AddPeer(alice.OwnCard!));
        Assert.Null(alice.AddPeer(dora.OwnCard!));
        RelayClient mailbox = net.ClientFor(
            new KeyStore(Instances.Curve, new FixedRandomSource(99)).LoadOrCreate(Folder));
        Assert.Empty(await mailbox.FetchAsync(CancellationToken.None));
        Assert.Null(alice.Send(Draft(dora.OwnId)).Error);
        await Network.PollAsync(alice);
        BlockedWrites.Block(dora.Store);

        await dora.PollOnceAsync(CancellationToken.None);

        Assert.Single(await mailbox.FetchAsync(CancellationToken.None));
        Assert.Empty(dora.Inbox);
        Assert.Equal(0, dora.RefusedCount);

        dora.Store.BeforeWrite = null;
        await dora.PollOnceAsync(CancellationToken.None);

        Assert.Empty(await mailbox.FetchAsync(CancellationToken.None));
        Assert.Equal("Which database?", Assert.Single(dora.Inbox).Question);
        Assert.Single(new RequestStore(Folder).Load());
    }

    // AC-9
    [Fact]
    public void NameAndRelayAndTheHostsSettingsAreSavedWithoutTouchingEachOther()
    {
        RequestService dora = Open(net.ServiceOptions("Dora", 4, relay));
        UpdateSettings updates = new(false, "develop", 12);

        Assert.Null(dora.SaveSettings("Dora", "https://relay.example/"));
        Assert.Null(dora.SaveHostSettings(host => new HostSettings(updates, host.Theme, host.Language)));
        ExpectSettings(dora, "Dora", "https://relay.example/", updates, dora.Host.Theme, "system");
        Assert.Null(dora.SaveHostSettings(host => new HostSettings(host.Updates, "cream", host.Language)));
        ExpectSettings(dora, "Dora", "https://relay.example/", updates, "cream", "system");
        Assert.Null(dora.SaveHostSettings(host => new HostSettings(host.Updates, host.Theme, "de")));
        ExpectSettings(dora, "Dora", "https://relay.example/", updates, "cream", "de");
        Assert.Null(dora.SaveSettings("Dora B", "https://other.example/"));
        ExpectSettings(dora, "Dora B", "https://other.example/", updates, "cream", "de");
    }

    // AC-9: a save that fails, and a change that changes nothing, leave memory and file as they were.
    [Fact]
    public void AFailedOrEmptyChangeOfTheHostsSettingsChangesNothing()
    {
        RequestService dora = Open(net.ServiceOptions("Dora", 4, relay));
        Assert.Null(dora.SaveSettings("Dora", "https://relay.example/"));
        string theme = dora.Host.Theme;
        string file = Path.Combine(Folder, "settings.json");
        byte[] before = File.ReadAllBytes(file);
        BlockedWrites.Block(dora.SettingsFile);

        Assert.Null(dora.SaveHostSettings(host => host));
        Assert.Equal(
            RequestService.SaveFailed,
            dora.SaveHostSettings(host => new HostSettings(host.Updates, "cream", "de")));

        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.Equal(theme, dora.Host.Theme);
        Assert.Equal("system", dora.Host.Language);
    }

    // AC-10: the relay is set, so a loop or a request would show.
    [Fact]
    public void CreatingTheServiceSendsNothingAndStartsNoLoop()
    {
        net.OpenUnnamed("Dora", 4);
        CountingTime time = new(net.Clock);

        RequestService dora = Open(With(net.ServiceOptions("Dora", 4, relay), time, on: true));
        net.Clock.Advance(TimeSpan.FromHours(1));

        Assert.NotNull(dora.RelayUrl);
        Assert.Equal(0, relay.Calls);
        Assert.Equal(0, time.Timers);
    }

    // AC-10: with everything off and no relay, Start runs only the loop that looks for another program's changes
    // (job 1159), which leaves these folders alone.
    [Fact]
    public void WithTheSwitchesOffStartingRunsOnlyTheSyncLoopAndLeavesTheFoldersAlone()
    {
        CountingTime time = new(net.Clock);

        using (RequestService off = new(With(net.ServiceOptions("Dora", 4, relay), time, on: false)))
        {
            off.Start();
            Assert.Equal(1, time.Timers);
            net.Clock.Advance(TimeSpan.FromHours(1));

            Assert.Equal(0, off.TakeIntake());
            Assert.False(Directory.Exists(IntakePath));
            Assert.False(Directory.Exists(StatusPath));
        }
    }

    // AC-10: folders that are there, with a question to take and a status to write, stay as they are.
    [Fact]
    public void WithTheSwitchesOffFilledFoldersAreNeitherReadNorWritten()
    {
        string draft;
        using (RequestService on = new(net.ServiceOptions("Dora", 4, relay)))
        {
            Drop("a1.json", "Which queue?");
            Assert.Equal(1, on.TakeIntake());
            draft = Assert.Single(on.Drafts).Key;
        }

        Drop("a2.json", "Which cloud?");
        string status = Assert.Single(Directory.GetFiles(StatusPath));
        File.WriteAllText(status, "not a status");
        CountingTime time = new(net.Clock);

        using (RequestService off = new(With(net.ServiceOptions("Dora", 5, relay), time, on: false)))
        {
            off.Start();
            Assert.Equal(0, off.TakeIntake());
            Assert.Null(off.DiscardDraft(draft));
            Assert.Equal(0, off.IntakeRefusedCount);
            Assert.Null(off.LastIntakeRefusal);
        }

        Assert.Equal("not a status", File.ReadAllText(status));
        Assert.Single(Directory.GetFiles(StatusPath));
        Assert.Equal("a2.json", Path.GetFileName(Assert.Single(Directory.GetFiles(IntakePath))));
    }

    // AC-10: the app keeps the deadline loop, the intake loop and the status files.
    [Fact]
    public void TheAppStartsBothLoopsAndWritesTheStatusFiles()
    {
        CountingTime time = new(net.Clock);
        using HttpClient http = new(relay, disposeHandler: false);
        using VerdictApp app = new(new VerdictAppOptions
        {
            Folder = Folder,
            Time = time,
            Random = new FixedRandomSource(4),
            Nonces = new FakeNonceSource(),
            Curve = Instances.Curve,
            Http = http,
            SystemCulture = TestCulture.English,
        });
        Drop("a1.json", "Which queue?");

        Assert.Equal(1, app.TakeIntake());
        app.Start();

        Assert.Equal(3, time.Timers);
        Assert.Single(Directory.GetFiles(StatusPath));
    }

    // AC-11: only the framework itself and Verdict's two libraries; no package and no framework reference.
    [Fact]
    public void TheLibraryReferencesOnlyTheFrameworkCoreAndIdentity()
    {
        AssemblyName[] references = typeof(RequestService).Assembly.GetReferencedAssemblies();
        XDocument project = XDocument.Load(
            RepoFiles.PathOf("src", "Verdict.Requests", "Verdict.Requests.csproj"));

        Assert.NotEmpty(references);
        Assert.All(references, reference => Assert.Matches(
            @"^(System(\..+)?|netstandard|Verdict\.Core|Verdict\.Identity)$", reference.Name));
        Assert.Equal(
            ["Verdict.Core.csproj", "Verdict.Identity.csproj"],
            project.Descendants("ProjectReference")
                .Select(reference => ((string)reference.Attribute("Include")!).Split('\\')[^1]));
        Assert.All(
            new[] { "PackageReference", "FrameworkReference", "Reference" },
            other => Assert.Empty(project.Descendants(other)));
    }

    // AC-11: a new public option must be added here on purpose; none of them is an inbound limit or a test seam.
    [Fact]
    public void ThePublicOptionsHaveNoInboundLimit()
    {
        string[] names = typeof(RequestServiceOptions)
            .GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(member => member is PropertyInfo or FieldInfo)
            .Select(member => member.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            [
                "ContextStatusOn", "ConvertOlderContacts", "Curve", "DeadlineInterval", "DeadlinesOn", "Folder", "Http",
                "Intake", "IntakeInterval", "IntakeOn", "Nonces", "PeerStore", "PollInterval", "Random", "SyncInterval",
                "Time", "Words",
            ],
            names);
    }

    private static string[] Sources(params string[] folder)
    {
        string separator = Path.DirectorySeparatorChar.ToString();
        return Directory.GetFiles(RepoFiles.PathOf(folder), "*.*", SearchOption.AllDirectories)
            .Where(file => Path.GetExtension(file) is ".cs" or ".razor")
            .Where(file => !file.Contains(separator + "obj" + separator, StringComparison.Ordinal)
                && !file.Contains(separator + "bin" + separator, StringComparison.Ordinal))
            .ToArray();
    }

    private static ProposeDraft Draft(string decider)
    {
        ProposeDraft draft = new() { Question = "Which database?", Rule = DecisionRule.SingleOwner };
        draft.Options[0].Title = "SQLite";
        draft.Options[1].Title = "Postgres";
        draft.Deciders.Add(decider);
        return draft;
    }

    private static RequestServiceOptions With(RequestServiceOptions options, TimeProvider time, bool on)
    {
        return new RequestServiceOptions
        {
            Folder = options.Folder,
            Time = time,
            Random = options.Random,
            Nonces = options.Nonces,
            Curve = options.Curve,
            Http = options.Http,
            Words = options.Words,
            DeadlinesOn = on,
            IntakeOn = on,
            ContextStatusOn = on,
        };
    }

    private RequestService Open(RequestServiceOptions options)
    {
        RequestService service = new(options);
        services.Add(service);
        return service;
    }

    private void ExpectSettings(
        RequestService service, string name, string relayUrl, UpdateSettings updates, string theme, string language)
    {
        VerdictSettings stored = new SettingsStore(Folder).Load();
        Assert.Equal((name, relayUrl), (service.OwnName, service.RelayUrl));
        Assert.Equal((theme, language), (service.Host.Theme, service.Host.Language));
        Assert.True(service.Host.Updates.SameAs(updates));
        Assert.Equal((name, relayUrl), (stored.Name, stored.RelayUrl));
        Assert.Equal((theme, language), (stored.Theme, stored.Language));
        Assert.True(stored.Updates.SameAs(updates));
    }

    // Owner-only, as Context writes it.
    private void Drop(string name, string question)
    {
        string path = Path.Combine(IntakePath, name);
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(IntakePath);
            File.WriteAllBytes(path, IntakeTests.Pushed(question, "One", "Two"));
            return;
        }

        Directory.CreateDirectory(IntakePath, Solo.OwnerFolder);
        File.WriteAllBytes(path, IntakeTests.Pushed(question, "One", "Two"));
        File.SetUnixFileMode(path, Solo.OwnerFile);
    }

    /// <summary>The fake clock, counting the timers made on it: every loop and every timed wait makes one.</summary>
    private sealed class CountingTime : TimeProvider
    {
        private readonly TimeProvider inner;
        private int timers;

        public CountingTime(TimeProvider inner)
        {
            this.inner = inner;
        }

        public int Timers => Volatile.Read(ref timers);

        public override TimeZoneInfo LocalTimeZone => inner.LocalTimeZone;

        public override long TimestampFrequency => inner.TimestampFrequency;

        public override DateTimeOffset GetUtcNow()
        {
            return inner.GetUtcNow();
        }

        public override long GetTimestamp()
        {
            return inner.GetTimestamp();
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Interlocked.Increment(ref timers);
            return inner.CreateTimer(callback, state, dueTime, period);
        }
    }
}
