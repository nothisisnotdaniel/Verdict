using System.Diagnostics;
using System.Globalization;
using System.Text;
using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Core.Intake;
using Verdict.Core.Relay;
using Verdict.Identity;

namespace Verdict.Desktop;

/// <summary>What a <see cref="VerdictApp"/> runs on: the data folder, the clock, random bytes, relay nonces, the
/// curve and the HTTP client for the relay. Tests pass fakes and the in-memory relay's client.</summary>
internal sealed class VerdictAppOptions
{
    public required string Folder { get; init; }

    public required TimeProvider Time { get; init; }

    public required IRandomSource Random { get; init; }

    public required INonceSource Nonces { get; init; }

    public required ICurve25519 Curve { get; init; }

    public required HttpClient Http { get; init; }

    public TimeSpan PollInterval { get; init; } = RequestServiceOptions.DefaultPollInterval;

    /// <summary>How often the deadline loop runs <see cref="RequestService.CheckDeadlines"/>.</summary>
    public TimeSpan DeadlineInterval { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How often the intake loop runs <see cref="RequestService.TakeIntake"/>.</summary>
    public TimeSpan IntakeInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How often the app looks for what another program saved in the data folder.</summary>
    public TimeSpan SyncInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Makes the update source of a channel (docs/update.md); null: no update loop runs.</summary>
    public Func<UpdateChannel, IUpdateSource>? UpdateSources { get; init; }

    /// <summary>The running version: the build's channel and the version the pages and the update log show.</summary>
    public string Version { get; init; } = UpdateChannels.CurrentVersion;

    /// <summary>How many stored requests one proposer may have open here; a further request from them is dropped
    /// (<see cref="RequestService.AskerFull"/>).</summary>
    public int InboundOpenPerAsker { get; init; } = RequestServiceOptions.DefaultInboundOpenPerAsker;

    /// <summary>How many open stored requests other proposers may have here in total; a further request is dropped
    /// (<see cref="RequestService.InboxFull"/>).</summary>
    public int InboundOpenTotal { get; init; } = RequestServiceOptions.DefaultInboundOpenTotal;

    /// <summary>The size <c>requests.json</c> may reach through received messages (48 MiB); a received change that
    /// would make it larger is dropped (<see cref="RequestService.StoreFull"/>), so the rest of the 64 MiB file cap
    /// stays free for the user's own actions.</summary>
    public long InboundStoreBytes { get; init; } = RequestServiceOptions.DefaultInboundStoreBytes;

    /// <summary>The system's culture: the language <c>system</c> follows it (docs/desktop.md, "Language"). Tests pin
    /// it, so their results do not depend on the machine.</summary>
    public CultureInfo SystemCulture { get; init; } = CultureInfo.CurrentUICulture;

    /// <summary>The bytes the stored requests one proposer proposed may take in <c>requests.json</c>, open or closed
    /// (8 MiB); a received request, update or reminder that would make that share larger than this, and larger than
    /// it was, is dropped (<see cref="RequestService.AskerShareFull"/>), so one peer cannot fill the inbound budget for
    /// every other one.</summary>
    public long InboundBytesPerAsker { get; init; } = RequestServiceOptions.DefaultInboundBytesPerAsker;

    /// <summary>The store of <c>peers.json</c>; null: one on <see cref="Folder"/>. Tests pass one whose wait for
    /// the identity lock is zero.</summary>
    public PeerStore? PeerStore { get; init; }

    /// <summary>The intake folder; null: one on <see cref="Folder"/>. Tests pass one whose test hooks hold a scan
    /// or a delete (job 753).</summary>
    public IntakeFolder? Intake { get; init; }

    /// <summary>A test seam (job 825): the NFKC normalisation of the invite-reply name key; null, the default and
    /// the only value the app uses, means <see cref="string.Normalize(NormalizationForm)"/> with
    /// <see cref="NormalizationForm.FormKC"/>. Tests pass one that throws, to reach the no-key branch.</summary>
    internal Func<string, string>? NameNormalizer { get; init; }

    /// <summary>A test seam (job 965): how long the poller waits for the identity lock for an <c>invite-reply</c>
    /// after its first try found it busy; <see cref="RequestService.InviteReplyLockWait"/>, the default, is the only
    /// value the app uses. Tests pass a longer one, so a wait never ends by timing out during the test.</summary>
    internal TimeSpan InviteReplyLockWait { get; init; } = RequestService.InviteReplyLockWait;
}

/// <summary>
/// The desktop app's thin layer over <see cref="RequestService"/> (docs/desktop.md, docs/requests.md): the service
/// keeps keys, peers, requests, the outbox and every rule for received messages, and the pages' actions go straight to
/// it; this class adds the themes, the language, the update settings and the update loop. Thread-safe.
/// </summary>
internal sealed partial class VerdictApp : IDisposable
{
    public const string LanguageRefused = "The language is not known.";
    /// <summary>The answer was already given in another program on the data folder.</summary>
    public const string AnsweredElsewhere = RequestService.AnsweredElsewhere;

    public const string DraftGone =
        "This draft is gone: it was sent or discarded. The form below starts a new request, not linked to Context.";
    public const string DraftGoneWhileOpen =
        "This draft was sent or discarded after you opened it. Sending now starts a new request, not linked to "
        + "Context.";
    public const string UpdateIntervalRefused = "The update interval must be between 1 hour and 7 days.";

    /// <summary>How long <see cref="Stop"/> waits for the loops in progress.</summary>
    private static readonly TimeSpan StopLimit = TimeSpan.FromSeconds(10);

    // Held over one change of the host's settings and what goes with it (the texts), and over the update loop's
    // start and stop. Always taken before the service's own lock; Changed is raised after it is released.
    private readonly Lock gate = new();
    private readonly RequestService service;
    private readonly string version;
    private readonly UpdateStatus updateStatus = new();
    private readonly StartupUpdate? updater;
    private readonly CultureInfo systemCulture;
    private CancellationTokenSource? updating;
    private Task? updateLoop;
    private volatile Texts texts;

    /// <summary>Opens the data folder: creates an empty contacts file and the keys on first start, converts a contacts
    /// file of an older format, and loads settings, peers, requests and the outbox. Throws
    /// <see cref="IdentityException"/> (a fixed text) when a file is refused.</summary>
    public VerdictApp(VerdictAppOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        systemCulture = options.SystemCulture;
        texts = TextsFor(VerdictSettings.LanguageSystem);
        service = new RequestService(new RequestServiceOptions
        {
            Folder = options.Folder,
            Time = options.Time,
            Random = options.Random,
            Nonces = options.Nonces,
            Curve = options.Curve,
            Http = options.Http,
            Words = word => texts.Get(word),
            PollInterval = options.PollInterval,
            DeadlineInterval = options.DeadlineInterval,
            IntakeInterval = options.IntakeInterval,
            SyncInterval = options.SyncInterval,
            ConvertOlderContacts = true,
            PeerStore = options.PeerStore,
            Intake = options.Intake,
            InboundOpenPerAsker = options.InboundOpenPerAsker,
            InboundOpenTotal = options.InboundOpenTotal,
            InboundStoreBytes = options.InboundStoreBytes,
            InboundBytesPerAsker = options.InboundBytesPerAsker,
            NameNormalizer = options.NameNormalizer,
            InviteReplyLockWait = options.InviteReplyLockWait,
        });
        texts = TextsFor(service.Host.Language);
        themeStore = new ThemeStore(options.Folder, ThemeTokens.BaseColours);
        version = options.Version;
        if (options.UpdateSources is { } sources)
        {
            UpdateLog log = new(options.Folder);
            updater = new StartupUpdate(sources, () => Updates, updateStatus, log.Write, options.Time, version);
        }

        service.Changed += RaiseChanged;
    }

    /// <summary>Raised after any change of state (on any thread).</summary>
    public event Action? Changed;

    /// <summary>The service that holds the state and the rules; the tests reach its internals through it.</summary>
    internal RequestService Service => service;

    /// <summary>The clock (the pages show times in its local time zone).</summary>
    public TimeProvider Time => service.Time;

    /// <summary>The own participant id (the base64url signing key).</summary>
    public string OwnId => service.OwnId;

    public string OwnName => service.OwnName;

    public string? RelayUrl => service.RelayUrl;

    public RelayState RelayState => service.RelayState;

    public string? RelayHost => service.RelayHost;

    public DateTimeOffset? LastContact => service.LastContact;

    public string? OwnCard => service.OwnCard;

    public string OwnFingerprint => service.OwnFingerprint;

    public IReadOnlyList<PeerView> Peers => service.Peers;

    public bool PeerFileUnreadable => service.PeerFileUnreadable;

    /// <summary>True while requests.json cannot be read or is gone (<see cref="RequestService"/>).</summary>
    public bool RequestFileUnreadable => service.RequestFileUnreadable;

    /// <summary>True while outbox.json cannot be read or is gone (<see cref="RequestService"/>).</summary>
    public bool OutboxFileUnreadable => service.OutboxFileUnreadable;

    /// <summary>True while a commit.json another program left cannot be read (<see cref="RequestService"/>).</summary>
    public bool CommitFileUnreadable => service.CommitFileUnreadable;

    public int RefusedCount => service.RefusedCount;

    public string? LastRefusal => service.LastRefusal;

    public int RepeatedVerdictCount => service.RepeatedVerdictCount;

    /// <summary>Peer text: shown only through <see cref="SafeText"/>.</summary>
    public string? LastRepeatPeer => service.LastRepeatPeer;

    public int IntakeRefusedCount => service.IntakeRefusedCount;

    public string? LastIntakeRefusal => service.LastIntakeRefusal;

    public IReadOnlyList<RequestView> Inbox => service.Inbox;

    public IReadOnlyList<RequestView> Ended => service.Ended;

    public IReadOnlyList<RequestView> Sent => service.Sent;

    public IReadOnlyList<RequestView> Drafts => service.Drafts;

    public int Undelivered => service.Undelivered;

    public InviteView? Invite => service.Invite;

    public string? InviteAcceptedBy => service.InviteAcceptedBy;

    public string? InviteAcceptedWarning => service.InviteAcceptedWarning;

    /// <summary>The update settings (docs/update.md).</summary>
    public UpdateSettings Updates => service.Host.Updates;

    /// <summary>The last update outcome of this run; raises its own <see cref="UpdateStatus.Changed"/>.</summary>
    public UpdateStatus UpdateStatus => updateStatus;

    /// <summary>The update loop, or null when the options gave no update source.</summary>
    internal StartupUpdate? Updater => updater;

    /// <summary>The running version as the pages show it.</summary>
    public string ShownVersion => UpdateChannels.ShownVersion(version);

    /// <summary>The channel of the running build (what a null channel setting follows).</summary>
    public UpdateChannel BuildChannel => UpdateChannels.OfBuild(version);

    public RequestView? Find(string key)
    {
        return service.Find(key);
    }

    public RequestView? FindDraft(string key)
    {
        return service.FindDraft(key);
    }

    public string? SaveSettings(string name, string relayUrl)
    {
        return service.SaveSettings(name, relayUrl);
    }

    public string? MarkPeerVerified(PeerView compared)
    {
        return service.MarkPeerVerified(compared);
    }

    public Task<string?> MarkPeerVerifiedAsync(PeerView compared)
    {
        return service.MarkPeerVerifiedAsync(compared);
    }

    public string? RemovePeerVerification(string id)
    {
        return service.RemovePeerVerification(id);
    }

    public Task<string?> RemovePeerVerificationAsync(string id)
    {
        return service.RemovePeerVerificationAsync(id);
    }

    public RemovePeerResult RemovePeer(string id)
    {
        return service.RemovePeer(id);
    }

    public Task<RemovePeerResult> RemovePeerAsync(string id)
    {
        return service.RemovePeerAsync(id);
    }

    public string? AddPeer(string card)
    {
        return service.AddPeer(card);
    }

    public Task<string?> AddPeerAsync(string card)
    {
        return service.AddPeerAsync(card);
    }

    public Task<string?> CreateInviteAsync()
    {
        return service.CreateInviteAsync();
    }

    public Task<string?> AcceptInviteAsync(string code)
    {
        return service.AcceptInviteAsync(code);
    }

    public (string? Key, string? Error) Send(ProposeDraft draft)
    {
        return service.Send(draft);
    }

    public string? CheckDraft(ProposeDraft draft)
    {
        return service.CheckDraft(draft);
    }

    public string? DiscardDraft(string key)
    {
        return service.DiscardDraft(key);
    }

    public int TakeIntake()
    {
        return service.TakeIntake();
    }

    public string? Comment(string key, string text)
    {
        return service.Comment(key, text);
    }

    public string? GiveVerdict(string key, string optionId, string? reason)
    {
        return service.GiveVerdict(key, optionId, reason);
    }

    public string? ResendVerdict(string key)
    {
        return service.ResendVerdict(key);
    }

    public string? DecideAsAsker(string key, string optionId)
    {
        return service.DecideAsAsker(key, optionId);
    }

    public string? Withdraw(string key, string? reason)
    {
        return service.Withdraw(key, reason);
    }

    public string? Reopen(string key, DateTimeOffset? deadline)
    {
        return service.Reopen(key, deadline);
    }

    public string? Suggest(string key, SuggestionDraft draft)
    {
        return service.Suggest(key, draft);
    }

    public string? CheckSuggestion(string key, string id)
    {
        return service.CheckSuggestion(key, id);
    }

    public string? AcceptSuggestion(string key, string id)
    {
        return service.AcceptSuggestion(key, id);
    }

    public string? RejectSuggestion(string key, string id, string? note)
    {
        return service.RejectSuggestion(key, id, note);
    }

    public void CheckDeadlines()
    {
        service.CheckDeadlines();
    }

    public Task PollOnceAsync(CancellationToken cancel)
    {
        return service.PollOnceAsync(cancel);
    }

    /// <summary>Saves the update settings (docs/update.md). Refuses an interval outside 1 to 168 hours
    /// (<see cref="UpdateIntervalRefused"/>) and changes nothing then. A change ends the update loop's wait, so it
    /// reads the new values at once; the same values change nothing.</summary>
    public string? SaveUpdateSettings(bool enabled, UpdateChannel? channel, int intervalHours)
    {
        string? text = UpdateChannels.ToSetting(channel);
        if (!UpdateSettings.IsValid(text, intervalHours))
        {
            return UpdateIntervalRefused;
        }

        UpdateSettings updates = new(enabled, text, intervalHours);
        bool changed = false;
        string? error = service.SaveHostSettings(host =>
        {
            changed = !host.Updates.SameAs(updates);
            return changed ? new HostSettings(updates, host.Theme, host.Language) : host;
        });
        if (error is not null)
        {
            return error;
        }

        if (changed)
        {
            updater?.SettingsChanged();
            RaiseChanged();
        }

        return null;
    }

    /// <summary>Starts the service (<see cref="RequestService.Start"/>: the relay, the deadlines and the intake) and
    /// the update loop (<see cref="StartupUpdate"/>, when the options gave a source).</summary>
    public void Start()
    {
        service.Start();
        lock (gate)
        {
            if (updating is null && updater is not null)
            {
                updating = new CancellationTokenSource();
                updateLoop = updater.Start(updating.Token);
            }
        }
    }

    /// <summary>Stops the service and the update loop until the next <see cref="Start"/>.</summary>
    public void Stop()
    {
        CancellationTokenSource? stopping;
        Task? stopped;
        lock (gate)
        {
            stopping = updating;
            stopped = updateLoop;
            updating = null;
            updateLoop = null;
        }

        stopping?.Cancel();
        long begun = Stopwatch.GetTimestamp();
        service.Stop();
        // Both share one limit; a check still running after it finishes on its own.
        TimeSpan left = StopLimit - Stopwatch.GetElapsedTime(begun);
        stopped?.Wait(left > TimeSpan.Zero ? left : TimeSpan.Zero);
        stopping?.Dispose();
    }

    public void Dispose()
    {
        Stop();
        service.Dispose();
    }

    private void RaiseChanged()
    {
        Changed?.Invoke();
    }
}
