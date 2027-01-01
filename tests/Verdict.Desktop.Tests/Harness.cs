using System.Globalization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Verdict.Core.Identity;
using Verdict.Core.Relay;
using Verdict.Core.Tests.Identity;
using Verdict.Core.Tests.Relay;
using Verdict.Identity;
using Verdict.Native;
using Verdict.Tests.Shared;

namespace Verdict.Desktop.Tests;

/// <summary>The one bounded wait of the page tests: a <c>WaitForAssertion</c> gives up after it.</summary>
internal static class Wait
{
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
}

/// <summary>Marks a peer Verified the way the Peers page does: with the card the app shows for it now.</summary>
internal static class PeerMarks
{
    /// <summary><see cref="VerdictApp.MarkPeerVerified"/> with the shown card of <paramref name="id"/>, or, for an
    /// id the app does not list (unknown, the own id), a card with that id and nothing else.</summary>
    public static string? MarkVerified(this VerdictApp app, string id)
    {
        return app.MarkPeerVerified(Shown(app, id));
    }

    /// <summary>As <see cref="MarkVerified"/>, with <see cref="VerdictApp.MarkPeerVerifiedAsync"/>.</summary>
    public static Task<string?> MarkVerifiedAsync(this VerdictApp app, string id)
    {
        return app.MarkPeerVerifiedAsync(Shown(app, id));
    }

    public static PeerView Shown(VerdictApp app, string id)
    {
        return app.Peers.FirstOrDefault(peer => peer.Id == id)
            ?? new PeerView { Id = id, Name = "", Fingerprint = "", Verified = false };
    }
}

/// <summary>A random source that records the 16-byte draws (the ids <see cref="VerdictApp"/> makes).</summary>
internal sealed class RecordingRandomSource : IRandomSource
{
    private readonly FixedRandomSource inner;
    private readonly List<byte[]> draws = [];
    private readonly Lock gate = new();

    public RecordingRandomSource(byte seed)
    {
        inner = new FixedRandomSource(seed);
    }

    public IReadOnlyList<byte[]> Draws16
    {
        get
        {
            lock (gate)
            {
                return draws.Where(draw => draw.Length == 16).ToList();
            }
        }
    }

    public byte[] GetBytes(int count)
    {
        lock (gate)
        {
            byte[] bytes = inner.GetBytes(count);
            draws.Add(bytes.ToArray());
            return bytes;
        }
    }
}

/// <summary>Nonces for the test's own relay clients: a running number from 2^30 up, so they never meet the
/// instances' nonces (from 1 up) in one mailbox.</summary>
internal sealed class HighNonceSource : INonceSource
{
    private int next = 1 << 30;

    public byte[] Next()
    {
        byte[] nonce = new byte[16];
        BitConverter.GetBytes(Interlocked.Increment(ref next)).CopyTo(nonce, 0);
        return nonce;
    }
}

/// <summary>One real relay in <c>WebApplicationFactory</c> on its own data folder and the fake clock, and the
/// Verdict instances that use it (each with its own data folder, fixed random seed and nonces).</summary>
internal sealed class Network : IDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 3, 2, 9, 0, 0, TimeSpan.Zero);

    private readonly TempFolder root = new();
    private readonly WebApplicationFactory<global::Verdict.Relay.Program> relay;
    private readonly List<HttpClient> clients = [];
    private readonly List<VerdictApp> apps = [];
    private readonly HighNonceSource testNonces = new();
    private readonly Dictionary<string, FakeNonceSource> nonces = [];

    public Network()
        : this(Start)
    {
    }

    /// <summary>A network whose clock starts at <paramref name="start"/> (job 741: scenes with older
    /// requests).</summary>
    public Network(DateTimeOffset start)
    {
        Clock = new FakeTimeProvider(start);
        Clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        string relayFolder = Path.Combine(root.Path, "relay");
        Directory.CreateDirectory(relayFolder);
        relay = new WebApplicationFactory<global::Verdict.Relay.Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Relay:DataFolder", relayFolder);
            builder.UseSetting("Relay:RequestsPerMinute", "100000");
            builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(Clock));
        });
    }

    public FakeTimeProvider Clock { get; }

    public Uri RelayUrl => relay.Server.BaseAddress;

    public string FolderOf(string name)
    {
        return Path.Combine(root.Path, name);
    }

    /// <summary>A new instance on the data folder <paramref name="name"/> (created on first use), named
    /// <paramref name="name"/> with the relay URL set; <paramref name="nameNormalizer"/> is the app's
    /// <see cref="VerdictAppOptions.NameNormalizer"/> (job 825); <paramref name="inviteReplyLockWait"/> is its
    /// <see cref="VerdictAppOptions.InviteReplyLockWait"/> (job 965; null: the app's own).</summary>
    public VerdictApp Open(
        string name,
        byte seed,
        IRandomSource? random = null,
        TimeProvider? time = null,
        RelaySwitch? relaySwitch = null,
        InboundCaps? caps = null,
        PeerStore? peerStore = null,
        Func<string, string>? nameNormalizer = null,
        TimeSpan? inviteReplyLockWait = null)
    {
        VerdictApp app = Create(
            name, seed, random, time, relaySwitch, caps, peerStore, nameNormalizer, inviteReplyLockWait);
        Assert.Null(app.SaveSettings(name, RelayUrl.AbsoluteUri));
        return app;
    }

    /// <summary>A new instance on the data folder <paramref name="name"/> with the relay URL set and no name yet
    /// (job 749): the app cannot save that itself, so the settings file is written before the instance
    /// starts.</summary>
    public VerdictApp OpenUnnamed(string name, byte seed, RelaySwitch? relaySwitch = null)
    {
        // The first instance creates the data folder and the keys, as a first start does.
        VerdictApp first = Create(name, seed, null, null, relaySwitch, null, null, null, null);
        apps.Remove(first);
        first.Dispose();
        new SettingsStore(FolderOf(name)).Save(new VerdictSettings("", RelayUrl.AbsoluteUri));
        return Create(name, seed, null, null, relaySwitch, null, null, null, null);
    }

    private VerdictApp Create(
        string name,
        byte seed,
        IRandomSource? random,
        TimeProvider? time,
        RelaySwitch? relaySwitch,
        InboundCaps? caps,
        PeerStore? peerStore,
        Func<string, string>? nameNormalizer,
        TimeSpan? inviteReplyLockWait)
    {
        HttpClient http = relaySwitch is null ? relay.CreateClient() : relay.CreateDefaultClient(relaySwitch);
        clients.Add(http);
        // One nonce source per data folder, so an instance reopened on it (Reopen) never repeats a nonce.
        if (!nonces.TryGetValue(name, out FakeNonceSource? nonceSource))
        {
            nonceSource = new FakeNonceSource();
            nonces[name] = nonceSource;
        }

        VerdictAppOptions defaults = new()
        {
            Folder = FolderOf(name),
            Time = time ?? Clock,
            Random = random ?? new FixedRandomSource(seed),
            Nonces = nonceSource,
            Curve = Instances.Curve,
            Http = http,
        };
        VerdictApp app = new(new VerdictAppOptions
        {
            Folder = defaults.Folder,
            Time = defaults.Time,
            Random = defaults.Random,
            Nonces = defaults.Nonces,
            Curve = defaults.Curve,
            Http = defaults.Http,
            InboundOpenPerAsker = caps?.OpenPerAsker ?? defaults.InboundOpenPerAsker,
            InboundOpenTotal = caps?.OpenTotal ?? defaults.InboundOpenTotal,
            InboundStoreBytes = caps?.StoreBytes ?? defaults.InboundStoreBytes,
            SystemCulture = TestCulture.English,
            InboundBytesPerAsker = caps?.BytesPerAsker ?? defaults.InboundBytesPerAsker,
            PeerStore = peerStore,
            NameNormalizer = nameNormalizer,
            InviteReplyLockWait = inviteReplyLockWait ?? RequestService.InviteReplyLockWait,
        });
        apps.Add(app);
        return app;
    }

    /// <summary>A peer store on the data folder <paramref name="name"/> that never waits for the identity lock
    /// (job 745): with the lock held by the test, a change fails at once.</summary>
    public PeerStore ImpatientPeers(string name)
    {
        return new PeerStore(
            FolderOf(name), NativeFile.EffectiveUser(), NativePlatform.Current, TimeSpan.Zero, convertOlder: true);
    }

    /// <summary>A peer store on the data folder <paramref name="name"/> that waits 60 s for the identity lock (job
    /// 814), far longer than <see cref="Wait.Limit"/>: with the lock held by the test, a change stays pending until
    /// the test releases it and never ends by timing out during the test.</summary>
    public PeerStore PatientPeers(string name)
    {
        return new PeerStore(
            FolderOf(name), NativeFile.EffectiveUser(), NativePlatform.Current, TimeSpan.FromSeconds(60),
            convertOlder: true);
    }

    /// <summary>Takes the identity lock of the data folder <paramref name="name"/>, as another program on it that
    /// is writing would (job 745).</summary>
    public IdentityLock HoldLock(string name)
    {
        return IdentityLock.Acquire(
            FolderOf(name), NativeFile.EffectiveUser(), NativePlatform.Current, TimeSpan.Zero, null);
    }

    /// <summary>Disposes <paramref name="app"/> and opens a new instance on its data folder with
    /// <paramref name="caps"/> (job 725: a byte budget set from the file's current size).</summary>
    public VerdictApp Reopen(VerdictApp app, byte seed, InboundCaps? caps)
    {
        string name = app.OwnName;
        apps.Remove(app);
        app.Dispose();
        return Open(name, seed, null, null, null, caps);
    }

    /// <summary>A relay client signing as <paramref name="keys"/> (to post forged blobs straight to the relay).</summary>
    public RelayClient ClientFor(InstanceKeys keys)
    {
        HttpClient http = relay.CreateClient();
        clients.Add(http);
        return new RelayClient(http, RelayUrl, keys, Clock, testNonces);
    }

    /// <summary>A plain HTTP client to the relay (job 743: to plant or take an invite's card directly).</summary>
    public HttpClient RelayHttp()
    {
        HttpClient http = relay.CreateClient();
        clients.Add(http);
        return http;
    }

    /// <summary>The options of a <see cref="RequestService"/> on the data folder <paramref name="name"/> that reaches
    /// the relay through <paramref name="relaySwitch"/> (job 1155); every switch of the service is on.</summary>
    public RequestServiceOptions ServiceOptions(string name, byte seed, RelaySwitch relaySwitch)
    {
        HttpClient http = relay.CreateDefaultClient(relaySwitch);
        clients.Add(http);
        return new RequestServiceOptions
        {
            Folder = FolderOf(name),
            Time = Clock,
            Random = new FixedRandomSource(seed),
            Nonces = new FakeNonceSource(),
            Curve = Instances.Curve,
            Http = http,
            Words = word => word,
        };
    }

    /// <summary>Every instance knows every other one.</summary>
    public static void Introduce(params VerdictApp[] instances)
    {
        foreach (VerdictApp app in instances)
        {
            foreach (VerdictApp other in instances.Where(other => !ReferenceEquals(other, app)))
            {
                Assert.Null(app.AddPeer(other.OwnCard!));
            }
        }
    }

    /// <summary>Polls each instance once, in order.</summary>
    public static async Task PollAsync(params VerdictApp[] instances)
    {
        foreach (VerdictApp app in instances)
        {
            await app.PollOnceAsync(CancellationToken.None);
        }
    }

    public void Dispose()
    {
        foreach (VerdictApp app in apps)
        {
            app.Dispose();
        }

        foreach (HttpClient client in clients)
        {
            client.Dispose();
        }

        // The relay host is disposed first, so its store has closed relay.db; clearing the SQLite pools drops any
        // pooled handle as well. Windows can still hold the file for a moment after that, so the folder goes through
        // the shared delete, which retries a locked file until its named limit (as the relay tests do).
        relay.Dispose();
        SqliteConnection.ClearAllPools();
        TempFolders.Delete(root.Path);
    }
}

/// <summary>Inbound caps for <see cref="Network.Open"/> (jobs 725 and 738); null keeps the app's default.</summary>
internal sealed class InboundCaps
{
    public int? OpenPerAsker { get; init; }

    public int? OpenTotal { get; init; }

    public long? StoreBytes { get; init; }

    /// <summary>Job 738: the share of <c>requests.json</c> one asker's requests may take.</summary>
    public long? BytesPerAsker { get; init; }
}

/// <summary>Three instances: A asks, B decides, C is consulted (consult, then owner), all on one relay.</summary>
internal sealed class Trio : IDisposable
{
    public Trio()
    {
        Net = new Network();
        A = Net.Open("Alice", 1);
        B = Net.Open("Bob", 2);
        C = Net.Open("Carol", 3);
        Network.Introduce(A, B, C);
    }

    public Network Net { get; }

    public VerdictApp A { get; }

    public VerdictApp B { get; }

    public VerdictApp C { get; }

    /// <summary>The Propose form of A: B decides, C is consulted, consult then owner, option 2 recommended.</summary>
    public ProposeDraft Draft()
    {
        ProposeDraft draft = new()
        {
            Question = "Which database?",
            Context = "We outgrow files.\nPick one.",
            Rule = Verdict.Core.DecisionRule.ConsultThenOwner,
            Recommended = 1,
        };
        draft.Options[0].Title = "SQLite";
        draft.Options[0].Pros = "small\nno server";
        draft.Options[0].Cons = "one writer";
        draft.Options[1].Title = "Postgres";
        draft.Options[1].Pros = "many writers";
        draft.Options[1].Cons = "a server to run";
        draft.Deciders.Add(B.OwnId);
        draft.Consulted.Add(C.OwnId);
        return draft;
    }

    /// <summary>A sends the draft and the request reaches B and C.</summary>
    public async Task<string> AskAsync()
    {
        (string? key, string? error) = A.Send(Draft());
        Assert.Null(error);
        await Network.PollAsync(A, B, C);
        return key!;
    }

    public static string KeyAt(VerdictApp app)
    {
        return Assert.Single(app.Inbox.Concat(app.Sent)).Key;
    }

    public void Dispose()
    {
        Net.Dispose();
    }
}

/// <summary>A fake network between an instance and the relay (job 721): while <see cref="Down"/> is on, every
/// request it lets through <see cref="Fails"/> ends in a connection failure (<see cref="HttpRequestException"/>),
/// as an unreachable relay does; otherwise the request reaches the relay.</summary>
internal class RelaySwitch : DelegatingHandler
{
    private volatile bool down;
    private volatile bool getsOnly;
    private int calls;

    /// <summary>On: the relay cannot be reached.</summary>
    public bool Down
    {
        get => down;
        set => down = value;
    }

    /// <summary>On: only GET requests (the fetch) fail while <see cref="Down"/>; posts reach the relay.</summary>
    public bool GetsOnly
    {
        get => getsOnly;
        set => getsOnly = value;
    }

    /// <summary>Job 815: on, every request ends as a timed-out one does (a <see cref="TaskCanceledException"/> the
    /// caller did not ask for).</summary>
    public bool Timeout { get; set; }

    /// <summary>Job 743: when set, every request is answered with this status and never reaches the relay.</summary>
    public System.Net.HttpStatusCode? Answers { get; set; }

    /// <summary>Job 743: when set, every request waits for this task before it goes on (a test holds a request
    /// open and releases it; never a delay).</summary>
    public Task? Hold { get; set; }

    /// <summary>The requests seen, failed and answered ones included.</summary>
    public int Calls => Volatile.Read(ref calls);

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancel)
    {
        Interlocked.Increment(ref calls);
        if (Hold is { } hold)
        {
            await hold.WaitAsync(cancel);
        }

        if (Fails(request))
        {
            throw new HttpRequestException("Connection refused (fake network).");
        }

        if (Timeout)
        {
            throw new TaskCanceledException("timed out (fake network)");
        }

        if (Answers is { } status)
        {
            return new HttpResponseMessage(status);
        }

        return await base.SendAsync(request, cancel);
    }

    private bool Fails(HttpRequestMessage request)
    {
        return down && (!getsOnly || request.Method == HttpMethod.Get);
    }
}

/// <summary>An HTTP handler that counts every request and answers 500: an instance without a relay must not call
/// it.</summary>
internal sealed class CountingHandler : HttpMessageHandler
{
    private int calls;

    private volatile string? body;

    public int Calls => Volatile.Read(ref calls);

    /// <summary>A body for the 500 answers (job 721: a relay that answers with markup); none by default.</summary>
    public string? Body
    {
        get => body;
        set => body = value;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        Interlocked.Increment(ref calls);
        HttpResponseMessage response = new(System.Net.HttpStatusCode.InternalServerError);
        if (body is { } text)
        {
            response.Content = new StringContent(text, System.Text.Encoding.UTF8, "text/html");
        }

        return Task.FromResult(response);
    }
}

/// <summary>One instance on its own temp data folder without a relay URL, on the fake clock at
/// <see cref="Network.Start"/>, and the intake folder Context writes to (job 711).</summary>
internal sealed class Solo : IDisposable
{
    public const UnixFileMode OwnerFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public const UnixFileMode OwnerFolder = OwnerFile | UnixFileMode.UserExecute;

    private readonly TempFolder root = new();
    private readonly List<VerdictApp> apps = [];
    private readonly List<HttpClient> clients = [];
    private readonly Func<UpdateChannel, IUpdateSource>? updateSources;
    private readonly string? version;
    private readonly CultureInfo systemCulture;
    private readonly Func<string, IntakeFolder>? intake;

    public Solo()
        : this(null, null)
    {
    }

    /// <summary>An instance whose intake folder is the one <paramref name="intake"/> makes for the data folder
    /// (job 753: one with test hooks, passed as <see cref="VerdictAppOptions.Intake"/>).</summary>
    public Solo(Func<string, IntakeFolder> intake)
        : this(null, null, TestCulture.English, intake)
    {
    }

    /// <summary>An instance on a system whose UI culture is <paramref name="systemCulture"/> (job 737).</summary>
    public Solo(CultureInfo systemCulture)
        : this(null, null, systemCulture, null)
    {
    }

    /// <summary>An instance whose update loop uses <paramref name="updateSources"/> and reports
    /// <paramref name="version"/> as the running version (job 716).</summary>
    public Solo(Func<UpdateChannel, IUpdateSource>? updateSources, string? version)
        : this(updateSources, version, TestCulture.English, null)
    {
    }

    private Solo(
        Func<UpdateChannel, IUpdateSource>? updateSources, string? version, CultureInfo systemCulture,
        Func<string, IntakeFolder>? intake)
    {
        this.intake = intake;
        this.updateSources = updateSources;
        this.version = version;
        this.systemCulture = systemCulture;
        Clock = new FakeTimeProvider(Network.Start);
        Clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        Folder = Path.Combine(root.Path, "data");
        App = Open();
    }

    public FakeTimeProvider Clock { get; }

    public CountingHandler Handler { get; } = new();

    public string Folder { get; }

    public string IntakePath => Path.Combine(Folder, "intake");

    public VerdictApp App { get; private set; }

    /// <summary>A new instance on the same data folder (the old one is disposed).</summary>
    public VerdictApp Reopen()
    {
        App.Dispose();
        App = Open();
        return App;
    }

    /// <summary>Creates the intake folder owner-only (0700 on macOS and Linux) when it is missing.</summary>
    public void EnsureIntake()
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(IntakePath);
        }
        else
        {
            Directory.CreateDirectory(IntakePath, OwnerFolder);
        }
    }

    /// <summary>Writes <paramref name="bytes"/> to <c>intake/&lt;name&gt;</c>, owner-only (0600 on macOS and Linux)
    /// as Context writes it. The file is written and made owner-only outside the intake folder, then moved in, so a
    /// scan of a running app never sees it half written or still open to group and others.</summary>
    public string Drop(string name, byte[] bytes)
    {
        EnsureIntake();
        string path = Path.Combine(IntakePath, name);
        string staged = Path.Combine(root.Path, "drop-" + name);
        File.WriteAllBytes(staged, bytes);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(staged, OwnerFile);
        }

        File.Move(staged, path, overwrite: true);
        return path;
    }

    public void Dispose()
    {
        foreach (VerdictApp app in apps)
        {
            app.Dispose();
        }

        foreach (HttpClient client in clients)
        {
            client.Dispose();
        }

        root.Dispose();
    }

    private VerdictApp Open()
    {
        HttpClient http = new(Handler, disposeHandler: false);
        clients.Add(http);
        VerdictApp app = new(new VerdictAppOptions
        {
            Folder = Folder,
            Time = Clock,
            Random = new FixedRandomSource((byte)(7 + apps.Count)),
            Nonces = new FakeNonceSource(),
            Curve = Instances.Curve,
            Http = http,
            UpdateSources = updateSources,
            Version = version ?? UpdateChannels.CurrentVersion,
            SystemCulture = systemCulture,
            Intake = intake?.Invoke(Folder),
        });
        apps.Add(app);
        return app;
    }
}

/// <summary>The system culture every test instance gets, so the pages show English with en-US dates whatever the
/// machine's language is (docs/desktop.md, "Language").</summary>
internal static class TestCulture
{
    public static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");

    public static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    /// <summary><paramref name="at"/> as the pages show it in <see cref="English"/> ("g", UTC clock), with the
    /// narrow no-break space some ICU versions put before AM/PM made a plain space.</summary>
    public static string Date(DateTimeOffset at)
    {
        return Plain(at.UtcDateTime.ToString("g", English));
    }

    /// <summary><paramref name="text"/> with every no-break space (U+00A0, U+202F) as a plain space.</summary>
    public static string Plain(string text)
    {
        return text.Replace('\u202F', ' ').Replace('\u00A0', ' ');
    }
}
