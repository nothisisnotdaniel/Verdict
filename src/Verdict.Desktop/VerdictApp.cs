using System.Buffers.Text;
using System.Globalization;
using System.Text;
using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Core.Intake;
using Verdict.Core.Messages;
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

    public TimeSpan PollInterval { get; init; } = RelayPoller.DefaultInterval;

    /// <summary>How often the deadline loop runs <see cref="VerdictApp.CheckDeadlines"/>.</summary>
    public TimeSpan DeadlineInterval { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How often the intake loop runs <see cref="VerdictApp.TakeIntake"/>.</summary>
    public TimeSpan IntakeInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Makes the update source of a channel (docs/update.md); null: no update loop runs.</summary>
    public Func<UpdateChannel, IUpdateSource>? UpdateSources { get; init; }

    /// <summary>The running version: the build's channel and the version the pages and the update log show.</summary>
    public string Version { get; init; } = UpdateChannels.CurrentVersion;

    /// <summary>How many stored requests one proposer may have open here; a further request from them is dropped
    /// (<see cref="VerdictApp.AskerFull"/>).</summary>
    public int InboundOpenPerAsker { get; init; } = 50;

    /// <summary>How many open stored requests other proposers may have here in total; a further request is dropped
    /// (<see cref="VerdictApp.InboxFull"/>).</summary>
    public int InboundOpenTotal { get; init; } = 500;

    /// <summary>The size <c>requests.json</c> may reach through received messages (48 MiB); a received change that
    /// would make it larger is dropped (<see cref="VerdictApp.StoreFull"/>), so the rest of the 64 MiB file cap stays
    /// free for the user's own actions.</summary>
    public long InboundStoreBytes { get; init; } = 48L * 1024 * 1024;

    /// <summary>The system's culture: the language <c>system</c> follows it (docs/desktop.md, "Language"). Tests pin
    /// it, so their results do not depend on the machine.</summary>
    public CultureInfo SystemCulture { get; init; } = CultureInfo.CurrentUICulture;

    /// <summary>The bytes the stored requests one proposer proposed may take in <c>requests.json</c>, open or closed
    /// (8 MiB); a received request, update or reminder that would make that share larger than this, and larger than
    /// it was, is dropped (<see cref="VerdictApp.AskerShareFull"/>), so one peer cannot fill the inbound budget for
    /// every other one.</summary>
    public long InboundBytesPerAsker { get; init; } = 8L * 1024 * 1024;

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
    /// after its first try found it busy; <see cref="VerdictApp.InviteReplyLockWait"/>, the default, is the only
    /// value the app uses. Tests pass a longer one, so a wait never ends by timing out during the test.</summary>
    internal TimeSpan InviteReplyLockWait { get; init; } = VerdictApp.InviteReplyLockWait;
}

/// <summary>
/// The desktop app's service (docs/desktop.md): keys, settings, peers, requests and the outbox of one data folder;
/// the actions the pages call (settings, add peer, send, comment, verdict); and the inbound side the relay poller
/// feeds (<see cref="Receive"/>). The proposer's instance is the authority: participants send comments and verdicts to
/// the proposer, the proposer applies them and sends every participant a signed update with a higher revision
/// (docs/messages.md). The proposer's instance also keeps the deadlines (<see cref="CheckDeadlines"/>): one reminder to
/// the deciders who have not answered, then the outcome at the deadline. Questions pushed from Context into
/// <c>intake/</c> become drafts (<see cref="TakeIntake"/>, docs/intake.md). Every action returns null or a fixed
/// refusal text; peer text never appears in one. Thread-safe: one lock guards the state.
/// </summary>
internal sealed partial class VerdictApp : IDisposable
{
    public const string TooLarge = "The request is too large to send.";
    public const string NameBlank = "The name is blank.";
    public const string NameTooLong = "The name is longer than 100 bytes.";
    public const string RelayRefused = "The relay URL must use https://, or http:// to this computer.";
    public const string SaveFailed = "The change could not be saved.";

    /// <summary>A peer change found the identity lock held by another program past the wait (equal to the
    /// store's own text, so the pages translate it as one).</summary>
    public const string FolderInUse = "The data folder is in use by another program.";
    public const string CopyFailed =
        "The backup copy of the request file could not be written, so the change was not saved.";
    public const string LanguageRefused = "The language is not known.";
    public const string PeerUnknown = "The peer is not known.";

    /// <summary>Marking Verified found a saved card with another name or fingerprint than the one compared.</summary>
    public const string PeerCardChanged =
        "The peer's card changed while you compared. Compare the fingerprints again.";
    public const string ConsultPending =
        "The owner can decide only after every consulted person has commented or the deadline has passed.";
    public const string VerdictGiven = "Your verdict is already given.";
    public const string VerdictSent = "Your verdict is sent; the proposer has not taken it yet.";
    public const string VerdictKnown = "The decider has already given a verdict.";

    public const string ReopenNotAsker = "Only the proposer can reopen a request.";
    public const string WithdrawNotAsker = "Only the proposer can withdraw a request.";

    public const string SupersededChanged = "The superseded decision has changed; choose it again.";
    public const string ReminderUnknown = "The reminder is for an unknown request.";
    public const string ReminderNotDecider = "The reminder is for a request this instance does not decide.";
    public const string ReminderNotOpen = "The reminder is for a request that is not open.";
    public const string ReminderAfterVerdict =
        "The reminder is for a request this instance already gave a verdict on.";
    public const string ReminderTaken = "The reminder was already taken.";
    public const string DraftUnknown = "The draft is not known.";
    public const string ParticipantNotPeer = "Every participant must be a peer or this instance.";
    public const string DraftGone =
        "This draft is gone: it was sent or discarded. The form below starts a new request, not linked to Context.";
    public const string DraftGoneWhileOpen =
        "This draft was sent or discarded after you opened it. Sending now starts a new request, not linked to "
        + "Context.";
    public const string UpdateIntervalRefused = "The update interval must be between 1 hour and 7 days.";
    public const string AskerFull = "The proposer has too many open requests here.";
    public const string InboxFull = "Too many open requests are waiting here.";
    public const string StoreFull = "The request file has no room for received messages.";
    public const string AskerShareFull = "The proposer has no room left here for more requests.";

    /// <summary>The most pending suggestions one participant may have on one request (job 996): the proposer drops a
    /// received one over it, and the participant's app refuses to send one past it.</summary>
    public const int MaxPendingSuggestions = 20;

    /// <summary>The most comments one participant may have on one request, all rounds (job 996); the proposer's own
    /// comments are never capped.</summary>
    public const int MaxComments = 200;

    /// <summary>The most <c>cap-refusal</c> notices the proposer sends per (sender, request, item) since start (job
    /// 996): a further over-cap blob for it is dropped and counted with no notice, so a participant posting fresh ids
    /// cannot fill the proposer's outbox.</summary>
    public const int MaxCapNotices = 20;

    public const string SuggestionCapSender = "You already have 20 pending suggestions on this request.";
    public const string CommentCapSender = "You already have 200 comments on this request.";
    public const string SuggestionCapReceived =
        "The participant already has 20 pending suggestions on this request.";
    public const string CommentCapReceived = "The participant already has 200 comments on this request.";
    public const string CapRefusalUnknown = "The cap refusal is for an unknown request.";
    public const string CapRefusalItemUnknown = "The cap refusal names an unknown item.";

    /// <summary>The name used for the own key in the peer book until the user sets one.</summary>
    private const string UnsetName = "Verdict";

    /// <summary>How long <see cref="Receive"/> waits for the identity lock for an <c>invite-reply</c> when the
    /// first try under the state lock found it busy (job 965): the wait runs with the state lock released, and when
    /// it runs out the blob stays on the relay for the next poll (docs/desktop.md, "Inbound rules").</summary>
    public static readonly TimeSpan InviteReplyLockWait = TimeSpan.FromSeconds(2);

    /// <summary>How long <see cref="Stop"/> waits for a deadline check in progress.</summary>
    private static readonly TimeSpan StopLimit = TimeSpan.FromSeconds(10);

    // Returned by ReceiveVerdict for an identical repeat of a verdict already held: dropped without counting it as
    // refused (it counts in RepeatedVerdictCount instead). Its own instance, compared by reference, so no refusal
    // text can be mistaken for it.
    private static readonly string QuietRepeat = new(['r', 'e', 'p', 'e', 'a', 't']);

    private readonly Lock gate = new();

    // The cap-refusal notices sent since start: per (sender, request, item) the ids noticed, at most MaxCapNotices,
    // so a replayed over-cap blob is never answered twice and fresh ids past the limit get none. Read and written
    // under gate.
    private readonly Dictionary<string, HashSet<string>> capNotices = new(StringComparer.Ordinal);

    // Held over one whole TakeIntake (scan, save, deletes), so two calls never scan the same file. Always taken
    // before gate, never while gate is held; Changed is raised after both are released.
    private readonly Lock intakeGate = new();
    private readonly TimeProvider time;
    private readonly IRandomSource random;
    private readonly INonceSource nonces;
    private readonly HttpClient http;
    private readonly TimeSpan pollInterval;
    private readonly TimeSpan deadlineInterval;
    private readonly TimeSpan intakeInterval;
    private readonly TimeSpan inviteReplyLockWait;
    private readonly int inboundOpenPerAsker;
    private readonly int inboundOpenTotal;
    private readonly long inboundStoreBytes;
    private readonly long inboundBytesPerAsker;
    private readonly Envelope envelope;
    private readonly InstanceKeys keys;
    private readonly ParticipantId own;
    private readonly SettingsStore settingsStore;
    private readonly PeerStore peerStore;
    private readonly RequestStore requestStore;
    private readonly FileOutboxStore outbox;
    private readonly IntakeFolder intake;
    private readonly string version;
    private readonly UpdateStatus updateStatus = new();
    private readonly StartupUpdate? updater;
    private readonly CultureInfo systemCulture;
    private readonly Func<string, string>? nameNormalizer;
    private VerdictSettings settings;
    private PeerBook book;
    private List<StoredRequest> requests;
    private RelayPoller? poller;
    private string? pollerUrl;
    private RelayState relayState = RelayState.Checking;
    private DateTimeOffset? lastContact;
    private CancellationTokenSource? running;
    private CancellationTokenSource? loops;
    private Task? deadlineLoop;
    private Task? intakeLoop;
    private Task? updateLoop;
    private bool started;

    // Set by Dispose and read by CreateInviteAsync, both under gate: an upload that ends after Dispose keeps no key.
    private bool disposed;
    private int refusedCount;
    private string? lastRefusal;
    private int repeatedVerdictCount;
    private ParticipantId? lastRepeatPeer;

    // The sender of the verdict ReceiveVerdict last answered with QuietRepeat; set and read under gate.
    private ParticipantId? quietRepeatSender;
    private bool peerFileUnreadable;
    private int intakeRefusedCount;
    private string? lastIntakeRefusal;
    private volatile Texts texts;

    /// <summary>Opens the data folder: creates the keys on first start and loads settings, peers, requests and the
    /// outbox. Throws <see cref="IdentityException"/> (a fixed text) when a file is refused.</summary>
    public VerdictApp(VerdictAppOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        time = options.Time;
        random = options.Random;
        nonces = options.Nonces;
        http = options.Http;
        pollInterval = options.PollInterval;
        deadlineInterval = options.DeadlineInterval;
        intakeInterval = options.IntakeInterval;
        inviteReplyLockWait = options.InviteReplyLockWait;
        inboundOpenPerAsker = options.InboundOpenPerAsker;
        inboundOpenTotal = options.InboundOpenTotal;
        inboundStoreBytes = options.InboundStoreBytes;
        inboundBytesPerAsker = options.InboundBytesPerAsker;
        envelope = new Envelope(options.Curve);
        keys = new KeyStore(options.Curve, options.Random).LoadOrCreate(options.Folder);
        own = ParticipantId.FromSigningKey(keys.SigningKey);
        settingsStore = new SettingsStore(options.Folder);
        peerStore = options.PeerStore ?? new PeerStore(options.Folder);
        requestStore = new RequestStore(options.Folder);
        themeStore = new ThemeStore(options.Folder, ThemeTokens.BaseColours);
        settings = settingsStore.Load();
        systemCulture = options.SystemCulture;
        nameNormalizer = options.NameNormalizer;
        texts = TextsFor(settings.Language);
        book = peerStore.Load(OwnIdentity(settings.Name));
        requests = requestStore.Load().ToList();
        foreach (StoredRequest stored in requests)
        {
            try
            {
                DecisionRequest.FromRecord(stored.Record, time);
            }
            catch (DecisionException)
            {
                throw new IdentityException("The request file is not valid.");
            }
        }

        outbox = new FileOutboxStore(options.Folder);
        intake = options.Intake ?? new IntakeFolder(options.Folder);
        version = options.Version;
        if (options.UpdateSources is { } sources)
        {
            UpdateLog log = new(options.Folder);
            updater = new StartupUpdate(sources, () => Updates, updateStatus, log.Write, time, version);
        }

        contextStatusFolder = new ContextStatusFolder(options.Folder);
        UpdateContextStatus();
    }

    /// <summary>Raised after any change of state (on any thread).</summary>
    public event Action? Changed;

    /// <summary>The clock (the pages show times in its local time zone).</summary>
    public TimeProvider Time => time;

    /// <summary>The own participant id (the base64url signing key).</summary>
    public string OwnId => own.Value;

    public string OwnName
    {
        get
        {
            lock (gate)
            {
                return settings.Name;
            }
        }
    }

    public string? RelayUrl
    {
        get
        {
            lock (gate)
            {
                return settings.RelayUrl;
            }
        }
    }

    /// <summary>Whether the app reaches its relay (docs/desktop.md, "Relay state"): <see cref="RelayState.NotSet"/>
    /// without a relay URL, <see cref="RelayState.Checking"/> until the first poll since start or since the URL
    /// changed has finished, then <see cref="RelayState.Connected"/> or <see cref="RelayState.Offline"/> after each
    /// poll.</summary>
    public RelayState RelayState
    {
        get
        {
            lock (gate)
            {
                return settings.RelayUrl is null ? RelayState.NotSet : relayState;
            }
        }
    }

    /// <summary>The host of the relay URL (<see cref="Uri.Host"/>), or null without one.</summary>
    public string? RelayHost
    {
        get
        {
            lock (gate)
            {
                return settings.RelayUrl is null ? null : new Uri(settings.RelayUrl).Host;
            }
        }
    }

    /// <summary>The clock's time at the end of the last poll that reached the relay, since start or since the URL
    /// changed; in memory only.</summary>
    public DateTimeOffset? LastContact
    {
        get
        {
            lock (gate)
            {
                return lastContact;
            }
        }
    }

    /// <summary>The update settings (docs/update.md).</summary>
    public UpdateSettings Updates
    {
        get
        {
            lock (gate)
            {
                return settings.Updates;
            }
        }
    }

    /// <summary>The last update outcome of this run; raises its own <see cref="UpdateStatus.Changed"/>.</summary>
    public UpdateStatus UpdateStatus => updateStatus;

    /// <summary>The update loop, or null when the options gave no update source.</summary>
    internal StartupUpdate? Updater => updater;

    /// <summary>The running version as the pages show it.</summary>
    public string ShownVersion => UpdateChannels.ShownVersion(version);

    /// <summary>The channel of the running build (what a null channel setting follows).</summary>
    public UpdateChannel BuildChannel => UpdateChannels.OfBuild(version);

    /// <summary>The own peer card, or null until a name is set.</summary>
    public string? OwnCard
    {
        get
        {
            lock (gate)
            {
                return string.IsNullOrWhiteSpace(settings.Name) ? null : PeerCard.Format(keys.Identity(settings.Name));
            }
        }
    }

    /// <summary>The fingerprint of the own signing and sealing key
    /// (<see cref="Fingerprint.Of(ReadOnlySpan{byte}, ReadOnlySpan{byte})"/>), also before a name is set.</summary>
    public string OwnFingerprint => Fingerprint.Of(keys.SigningKey, keys.SealingKey);

    public IReadOnlyList<PeerView> Peers
    {
        get
        {
            lock (gate)
            {
                return book.Peers
                    .Select(peer => new PeerView
                    {
                        Id = ParticipantId.FromSigningKey(peer.SigningKey).Value,
                        Name = peer.Name,
                        Fingerprint = Fingerprint.Of(peer),
                        Verified = book.IsVerified(peer.SigningKey),
                    })
                    .ToList();
            }
        }
    }

    /// <summary>True since <see cref="Receive"/> stopped because peers.json could not be read or was gone, until a
    /// read of it succeeds again (in <see cref="Receive"/> or at the end of a poll); in memory only, false at start
    /// (docs/desktop.md, "Peer file banner").</summary>
    public bool PeerFileUnreadable
    {
        get
        {
            lock (gate)
            {
                return peerFileUnreadable;
            }
        }
    }

    /// <summary>Inbound blobs dropped since start (unopenable, refused or replayed); an identical repeat of a verdict
    /// already held is dropped without counting here: it counts in <see cref="RepeatedVerdictCount"/>.</summary>
    public int RefusedCount
    {
        get
        {
            lock (gate)
            {
                return refusedCount;
            }
        }
    }

    /// <summary>The fixed reason of the last dropped blob, or null.</summary>
    public string? LastRefusal
    {
        get
        {
            lock (gate)
            {
                return lastRefusal;
            }
        }
    }

    /// <summary>Identical repeats of a verdict already held (same decider, current round, same option) dropped since
    /// start; in memory only.</summary>
    public int RepeatedVerdictCount
    {
        get
        {
            lock (gate)
            {
                return repeatedVerdictCount;
            }
        }
    }

    /// <summary>The name, as the peer book has it now, of the peer that sent the last repeated verdict; null before
    /// the first one. Peer text: shown only through <see cref="SafeText"/>.</summary>
    public string? LastRepeatPeer
    {
        get
        {
            lock (gate)
            {
                return lastRepeatPeer is { } peer ? NameOf(peer) : null;
            }
        }
    }

    /// <summary>Intake files refused since start (content, file or folder checks); a kept file or a refused
    /// folder counts once while it stays as it is.</summary>
    public int IntakeRefusedCount
    {
        get
        {
            lock (gate)
            {
                return intakeRefusedCount;
            }
        }
    }

    /// <summary>The fixed reason of the last intake refusal, or null.</summary>
    public string? LastIntakeRefusal
    {
        get
        {
            lock (gate)
            {
                return lastIntakeRefusal;
            }
        }
    }

    /// <summary>Requests sent to this instance, newest first.</summary>
    public IReadOnlyList<RequestView> Inbox => Views(mine: false, drafts: false);

    /// <summary>Requests this instance proposed (drafts not included), newest first.</summary>
    public IReadOnlyList<RequestView> Sent => Views(mine: true, drafts: false);

    /// <summary>Drafts (questions pushed from Context, not sent yet), newest first.</summary>
    public IReadOnlyList<RequestView> Drafts => Views(mine: true, drafts: true);

    /// <summary>The outbox items not yet delivered.</summary>
    public int Undelivered => outbox.Items.Count(item => item.State == OutboxState.NotYetDelivered);

    public RequestView? Find(string key)
    {
        lock (gate)
        {
            StoredRequest? stored = FindByKey(key);
            return stored is null ? null : View(stored);
        }
    }

    /// <summary>The view of the draft (a <see cref="RequestStatus.Draft"/> request this instance proposed) under
    /// <paramref name="key"/>, or null when there is none (unknown key, sent or discarded draft, received
    /// request).</summary>
    public RequestView? FindDraft(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (gate)
        {
            StoredRequest? stored = FindStoredDraft(key);
            return stored is null ? null : View(stored);
        }
    }

    /// <summary>Saves the name and relay URL (blank: none). Refuses a blank name, a name over 100 bytes and a relay
    /// URL that is not https://, or http:// to a loopback host; then (re)starts polling.</summary>
    public string? SaveSettings(string name, string relayUrl)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(relayUrl);
        if (string.IsNullOrWhiteSpace(name))
        {
            return NameBlank;
        }

        if (Encoding.UTF8.GetByteCount(name) > PublicIdentity.MaxNameBytes)
        {
            return NameTooLong;
        }

        string? url = null;
        if (relayUrl.Trim().Length > 0)
        {
            if (!TryRelayUrl(relayUrl.Trim(), out Uri? uri))
            {
                return RelayRefused;
            }

            url = uri.AbsoluteUri;
        }

        bool restart;
        lock (gate)
        {
            VerdictSettings next = new(name, url, settings.Updates, settings.Theme, settings.Language);
            try
            {
                settingsStore.Save(next);
            }
            catch (Exception error) when (IsStoreError(error))
            {
                return SaveFailed;
            }

            bool urlChanged = !string.Equals(settings.RelayUrl, url, StringComparison.Ordinal);
            restart = started && urlChanged;
            if (urlChanged)
            {
                relayState = RelayState.Checking;
                lastContact = null;
            }

            settings = next;
        }

        if (restart)
        {
            StopLoop();
            Start();
        }

        RaiseChanged();
        return null;
    }

    /// <summary>Marks the peer of the <paramref name="compared"/> card Verified in the peers.json on disk
    /// (<see cref="PeerStore.Change(PublicIdentity, Action{PeerBook})"/>, so a peer another program added there is
    /// kept) and takes that book, but only when the card saved there under the lock still has the compared name
    /// (ordinal) and fingerprint: null, <see cref="PeerUnknown"/> (no such peer, or the own id),
    /// <see cref="PeerCardChanged"/> (the saved card differs: nothing written, and the book on disk is taken into
    /// memory, so the page can show the new card), <see cref="FolderInUse"/> when another program holds the identity
    /// lock past the wait, or <see cref="SaveFailed"/>; the file unchanged on a refusal (also when peers.json is gone
    /// since this app read or wrote it: no new file is written). The wait for the lock runs on the caller's thread
    /// but outside the state lock; the pages call <see cref="MarkPeerVerifiedAsync"/>.</summary>
    public string? MarkPeerVerified(PeerView compared)
    {
        ArgumentNullException.ThrowIfNull(compared);
        string? refusal = ChangePeers(Verify(compared), peerStore.LockWait);
        RaiseChangedAfter(refusal);
        return refusal;
    }

    /// <summary>As <see cref="MarkPeerVerified"/>, but only one try for the identity lock runs on the caller's
    /// thread: with the lock free the task is completed on return; while another program holds it, the wait runs
    /// on the thread pool and the task completes when the change ends.</summary>
    public async Task<string?> MarkPeerVerifiedAsync(PeerView compared)
    {
        ArgumentNullException.ThrowIfNull(compared);
        string? refusal = await ChangePeersAsync(Verify(compared));
        RaiseChangedAfter(refusal);
        return refusal;
    }

    /// <summary>Clears the Verified flag of the peer <paramref name="id"/> in the peers.json on disk
    /// (<see cref="PeerStore.Change(PublicIdentity, Action{PeerBook})"/>, so a peer another program added there is
    /// kept) and takes that book: null, <see cref="PeerUnknown"/>, <see cref="FolderInUse"/> when another program
    /// holds the identity lock past the wait, or <see cref="SaveFailed"/>; book and file unchanged on a refusal
    /// (also when peers.json is gone since this app read or wrote it: no new file is written). Marking Verified
    /// always needs a compared card (<see cref="MarkPeerVerified"/>). The wait for the lock runs on the caller's
    /// thread but outside the state lock; the pages call <see cref="RemovePeerVerificationAsync"/>.</summary>
    public string? RemovePeerVerification(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        string? refusal = ChangePeers(Unverify(id), peerStore.LockWait);
        if (refusal is null)
        {
            RaiseChanged();
        }

        return refusal;
    }

    /// <summary>As <see cref="RemovePeerVerification"/>, but only one try for the identity lock runs on the caller's
    /// thread: with the lock free the task is completed on return; while another program holds it, the wait runs
    /// on the thread pool and the task completes when the change ends.</summary>
    public Task<string?> RemovePeerVerificationAsync(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return RaiseChangedOnSuccess(ChangePeersAsync(Unverify(id)));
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
        bool changed;
        lock (gate)
        {
            changed = !settings.Updates.SameAs(updates);
            if (changed)
            {
                VerdictSettings next = new(settings.Name, settings.RelayUrl, updates, settings.Theme, settings.Language);
                try
                {
                    settingsStore.Save(next);
                }
                catch (Exception error) when (IsStoreError(error))
                {
                    return SaveFailed;
                }

                settings = next;
            }
        }

        if (changed)
        {
            updater?.SettingsChanged();
            RaiseChanged();
        }

        return null;
    }

    /// <summary>Adds the peer of a pasted card to the peers.json on disk
    /// (<see cref="PeerStore.Change(PublicIdentity, Action{PeerBook})"/>, so a peer another program added there is
    /// kept) and takes that book; a card <see cref="PeerCard.Parse"/> or <see cref="PeerBook.Add"/> refuses gives that
    /// fixed message and changes nothing. <see cref="FolderInUse"/> when another program holds the identity lock
    /// past the wait; <see cref="SaveFailed"/> when the file could not be read or written or is gone since this app
    /// read or wrote it (no new file is written); book and file unchanged for both. The wait for the lock runs on the
    /// caller's thread but outside the state lock; the pages call <see cref="AddPeerAsync"/>.</summary>
    public string? AddPeer(string card)
    {
        ArgumentNullException.ThrowIfNull(card);
        PublicIdentity peer;
        try
        {
            peer = PeerCard.Parse(card);
        }
        catch (IdentityException error)
        {
            return error.Message;
        }

        string? refusal = ChangePeers(current => current.Add(peer), peerStore.LockWait);
        if (refusal is null)
        {
            RaiseChanged();
        }

        return refusal;
    }

    /// <summary>As <see cref="AddPeer"/>, but only one try for the identity lock runs on the caller's thread: with
    /// the lock free the task is completed on return; while another program holds it, the wait runs on the thread
    /// pool and the task completes when the change ends.</summary>
    public Task<string?> AddPeerAsync(string card)
    {
        ArgumentNullException.ThrowIfNull(card);
        PublicIdentity peer;
        try
        {
            peer = PeerCard.Parse(card);
        }
        catch (IdentityException error)
        {
            return Task.FromResult<string?>(error.Message);
        }

        return RaiseChangedOnSuccess(ChangePeersAsync(current => current.Add(peer)));
    }

    /// <summary>The change that clears the Verified flag of the peer <paramref name="id"/>; it throws
    /// <see cref="PeerUnknown"/> for an unknown one.</summary>
    private static Action<PeerBook> Unverify(string id)
    {
        return current => current.SetVerified(Known(current, id).SigningKey, false);
    }

    /// <summary>The change that marks the peer of the <paramref name="compared"/> card Verified; it throws
    /// <see cref="PeerUnknown"/> for an unknown one and <see cref="PeerCardChanged"/> when the card in the book
    /// (read under the identity lock) has another name or fingerprint than the compared one.</summary>
    private static Action<PeerBook> Verify(PeerView compared)
    {
        return current =>
        {
            PublicIdentity peer = Known(current, compared.Id);
            if (!string.Equals(peer.Name, compared.Name, StringComparison.Ordinal)
                || !string.Equals(Fingerprint.Of(peer), compared.Fingerprint, StringComparison.Ordinal))
            {
                throw new IdentityException(PeerCardChanged);
            }

            current.SetVerified(peer.SigningKey, true);
        };
    }

    private static PublicIdentity Known(PeerBook current, string id)
    {
        PublicIdentity? peer = current.Peers.FirstOrDefault(known => string.Equals(
            ParticipantId.FromSigningKey(known.SigningKey).Value, id, StringComparison.Ordinal));
        return peer ?? throw new IdentityException(PeerUnknown);
    }

    /// <summary>Raises <see cref="Changed"/> after a mark: on success, and on <see cref="PeerCardChanged"/>, which
    /// took the book on disk into memory.</summary>
    private void RaiseChangedAfter(string? refusal)
    {
        if (refusal is null || string.Equals(refusal, PeerCardChanged, StringComparison.Ordinal))
        {
            RaiseChanged();
        }
    }

    private async Task<string?> RaiseChangedOnSuccess(Task<string?> change)
    {
        string? refusal = await change;
        if (refusal is null)
        {
            RaiseChanged();
        }

        return refusal;
    }

    /// <summary>One try for the identity lock on the caller's thread, then <see cref="ChangeHeld"/>: a completed
    /// task. When another program holds the lock and the store waits for it, the rest of the wait and the change
    /// run on the thread pool (<see cref="ChangePeers"/>), so the caller's thread and the state lock stay
    /// free.</summary>
    private Task<string?> ChangePeersAsync(Action<PeerBook> change)
    {
        PeerStore.PeerLock held;
        try
        {
            held = peerStore.LockForChange(TimeSpan.Zero);
        }
        catch (IdentityException error) when (IsInUse(error) && peerStore.LockWait > TimeSpan.Zero)
        {
            TimeSpan wait = peerStore.LockWait;
            return Task.Run(() => ChangePeers(change, wait));
        }
        catch (Exception error) when (IsStoreError(error))
        {
            return Task.FromResult<string?>(PeerRefusal(error, null));
        }

        using (held)
        {
            return Task.FromResult(ChangeHeld(held, change));
        }
    }

    /// <summary>Waits up to <paramref name="wait"/> for the identity lock (zero: one try) without the state lock,
    /// then <see cref="ChangeHeld"/>. <see cref="FolderInUse"/> when the lock stays held; another failure to take it
    /// is <see cref="SaveFailed"/>.</summary>
    private string? ChangePeers(Action<PeerBook> change, TimeSpan wait)
    {
        PeerStore.PeerLock held;
        try
        {
            held = peerStore.LockForChange(wait);
        }
        catch (Exception error) when (IsStoreError(error))
        {
            return PeerRefusal(error, null);
        }

        using (held)
        {
            return ChangeHeld(held, change);
        }
    }

    /// <summary>With the identity lock <paramref name="held"/>, applies <paramref name="change"/> to the peer book on
    /// disk and takes the saved book, under the state lock (every call of the peer store but the wait for the lock
    /// runs under it, so it never sees two at once, and the book in memory is never replaced by an older one). An
    /// <see cref="IdentityException"/> thrown by <paramref name="change"/> itself is the refusal returned (its fixed
    /// text; nothing written); any other failure is <see cref="SaveFailed"/>. Neither changes the book in
    /// memory.</summary>
    private string? ChangeHeld(PeerStore.PeerLock held, Action<PeerBook> change)
    {
        lock (gate)
        {
            string? refusal = null;
            try
            {
                book = peerStore.Change(held, OwnIdentity(settings.Name), current =>
                {
                    try
                    {
                        change(current);
                    }
                    catch (IdentityException error)
                    {
                        refusal = error.Message;
                        throw;
                    }
                });
                return null;
            }
            catch (Exception error) when (IsStoreError(error))
            {
                if (string.Equals(refusal, PeerCardChanged, StringComparison.Ordinal))
                {
                    // Nothing was written; the book on disk (with the changed card) is taken into memory, so the
                    // page shows the card the user must compare now.
                    ReloadPeers();
                }

                return PeerRefusal(error, refusal);
            }
        }
    }

    private static string PeerRefusal(Exception error, string? refusal)
    {
        return refusal ?? (IsInUse(error) ? FolderInUse : SaveFailed);
    }

    private static bool IsInUse(Exception error)
    {
        return error is IdentityException
            && string.Equals(error.Message, FolderInUse, StringComparison.Ordinal);
    }

    /// <summary>Opens a request from the Propose form, stores it and enqueues one sealed request message per
    /// participant other than this instance. With <see cref="ProposeDraft.DraftKey"/> it opens that stored draft (same
    /// id and Context source) in place of a new request. Returns the request's key, or the refusal (the model's
    /// <see cref="DecisionException"/> text, <see cref="TooLarge"/>, <see cref="DraftUnknown"/>, …) with nothing
    /// stored or enqueued and the draft unchanged.</summary>
    public (string? Key, string? Error) Send(ProposeDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        lock (gate)
        {
            DateTimeOffset now = time.GetUtcNow();
            StoredRequest? stored = null;
            if (draft.DraftKey is not null)
            {
                stored = FindStoredDraft(draft.DraftKey);
                if (stored is null)
                {
                    return (null, DraftUnknown);
                }
            }

            string? refused = Build(draft, stored, stored?.Record.Id ?? NewId(), now, out DecisionRequest request);
            if (refused is not null)
            {
                return (null, refused);
            }

            List<ParticipantId> others = Others(request);
            byte[] payload = RequestMessages.Payload(request);
            List<OutboxItem> items = [];
            List<Delivery> deliveries = [];
            foreach (ParticipantId participant in others)
            {
                OutboxItem? item = Seal(participant, RequestMessages.Kind, payload, now);
                if (item is null)
                {
                    return (null, TooLarge);
                }

                items.Add(item);
                deliveries.Add(new Delivery(participant, item.Id));
            }

            StoredRequest opened = new()
            {
                Record = request.ToRecord(),
                At = now,
                Revision = 0,
                CommentIds = [],
                Answered = [],
                OwnVerdict = null,
                Deliveries = deliveries,
                Reminded = null,
                Reopened = null,
            };
            string? failed = Commit(stored is null ? [.. requests, opened] : Replace(stored, opened), items);
            if (failed is not null)
            {
                return (null, failed);
            }

            RaiseChangedLater();
            return (KeyOf(opened), null);
        }
    }

    /// <summary>The first refusal <see cref="Send"/> would give for <paramref name="draft"/> before sealing: an
    /// unknown draft, the model's <see cref="DecisionException"/> text from <c>Open</c>, a changed superseded
    /// decision or a participant who is not a peer; null when it passes. It checks a copy (a fixed id, nothing drawn
    /// from the random source): it stores, saves and enqueues nothing. <see cref="TooLarge"/> and a failed save are
    /// known only on <see cref="Send"/>.</summary>
    public string? CheckDraft(ProposeDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        lock (gate)
        {
            StoredRequest? stored = null;
            if (draft.DraftKey is not null)
            {
                stored = FindStoredDraft(draft.DraftKey);
                if (stored is null)
                {
                    return DraftUnknown;
                }
            }

            return Build(draft, stored, "check", time.GetUtcNow(), out _);
        }
    }

    /// <summary>Removes a stored draft; <see cref="DraftUnknown"/> when <paramref name="key"/> names none.</summary>
    public string? DiscardDraft(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (gate)
        {
            StoredRequest? stored = FindStoredDraft(key);
            if (stored is null)
            {
                return DraftUnknown;
            }

            string? failed = Commit(requests.Where(entry => !ReferenceEquals(entry, stored)).ToList(), []);
            if (failed is not null)
            {
                return failed;
            }

            RaiseChangedLater();
            return null;
        }
    }

    /// <summary>One scan of <c>intake/</c> (the intake loop calls it; tests call it directly): each question taken
    /// becomes a <see cref="RequestStatus.Draft"/> request proposed by this instance (a new id, options <c>o1</c>, …,
    /// the Context source), stored before its file is deleted; nothing is sent. Refusals raise
    /// <see cref="IntakeRefusedCount"/>. Returns the number of drafts made; 0 when the save failed (the files stay
    /// for the next scan). The folder is scanned and the taken files are deleted outside the app lock, which is held
    /// only to count refusals and to add and save the drafts; the intake lock makes the whole call one unit
    /// (docs/intake.md, "Drafts").</summary>
    public int TakeIntake()
    {
        int made = 0;
        bool changed;
        lock (intakeGate)
        {
            // 1. List, read and check the files: no app lock.
            IntakeScan scan = intake.Scan();
            changed = scan.Refusals.Count > 0;
            bool saved = false;

            // 2. Count the refusals, then add and save the drafts.
            if (scan.Refusals.Count > 0 || scan.Taken.Count > 0)
            {
                lock (gate)
                {
                    if (scan.Refusals.Count > 0)
                    {
                        intakeRefusedCount += scan.Refusals.Count;
                        lastIntakeRefusal = scan.Refusals[^1];
                    }

                    if (scan.Taken.Count > 0)
                    {
                        DateTimeOffset now = time.GetUtcNow();
                        List<StoredRequest> next = [.. requests];
                        foreach (IntakeFile file in scan.Taken)
                        {
                            next.Add(DraftOf(file.Question, now));
                        }

                        saved = Commit(next, []) is null;
                    }
                }
            }

            if (saved)
            {
                // 3. Delete the taken files: no app lock.
                int kept = 0;
                foreach (IntakeFile file in scan.Taken)
                {
                    if (!intake.Delete(file.Name))
                    {
                        // Remembered by the folder, so the next scan does not make the draft again.
                        kept++;
                    }
                }

                // 4. Count the files that could not be deleted.
                if (kept > 0)
                {
                    lock (gate)
                    {
                        intakeRefusedCount += kept;
                        lastIntakeRefusal = IntakeFolder.NotDeleted;
                    }
                }

                made = scan.Taken.Count;
                changed = true;
            }
        }

        if (changed)
        {
            RaiseChanged();
        }

        return made;
    }

    /// <summary>Comments on a request: the proposer adds it at once and sends an update; a participant sends it to the
    /// proposer (it shows once the proposer's update arrives) and keeps its id in the copy. A participant whose copy
    /// already holds <see cref="MaxComments"/> of its own comments gets <see cref="CommentCapSender"/> (job
    /// 996).</summary>
    public string? Comment(string key, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        lock (gate)
        {
            StoredRequest? stored = FindByKey(key);
            if (stored is null)
            {
                return "The request is not known.";
            }

            // The participant's cap counts what its copy holds: its own comments in the latest update (job 996).
            if (stored.Record.Asker != own
                && stored.Record.Comments.Count(comment => comment.Author == own) >= MaxComments)
            {
                return CommentCapSender;
            }

            string? due = ApplyDueDeadline(stored, out StoredRequest current);
            if (due is not null)
            {
                return due;
            }

            stored = current;

            DecisionRequest request = DecisionRequest.FromRecord(stored.Record, time);
            try
            {
                request.AddComment(own, text);
            }
            catch (DecisionException error)
            {
                return error.Message;
            }

            string? failed;
            if (request.Asker == own)
            {
                failed = CommitChange(stored, request, null);
            }
            else
            {
                // The copy keeps the sent comment's id, so a cap-refusal of the proposer can name it (job 996).
                string commentId = NewId();
                byte[] payload = CommentMessages.Payload(request.Id, commentId, text);
                OutboxItem? item = Seal(request.Asker, CommentMessages.Kind, payload, time.GetUtcNow());
                StoredRequest next = With(
                    stored, stored.Record, stored.Revision, stored.Answered, stored.OwnVerdict,
                    new CommentKey(own, commentId));
                failed = item is null ? "The comment is too large to send." : Commit(Replace(stored, next), [item]);
            }

            if (failed is null)
            {
                RaiseChangedLater();
            }

            return failed;
        }
    }

    /// <summary>Gives this instance's verdict: the proposer applies it at once and sends an update; a decider who is
    /// not the proposer sends a signed verdict to the proposer. The model's refusals come back as their text.</summary>
    public string? GiveVerdict(string key, string optionId, string? reason)
    {
        ArgumentNullException.ThrowIfNull(optionId);
        string? why = string.IsNullOrWhiteSpace(reason) ? null : reason;
        lock (gate)
        {
            StoredRequest? stored = FindByKey(key);
            if (stored is null)
            {
                return "The request is not known.";
            }

            string? due = ApplyDueDeadline(stored, out StoredRequest current);
            if (due is not null)
            {
                return due;
            }

            stored = current;

            DecisionRequest request = DecisionRequest.FromRecord(stored.Record, time);
            string? ownChoice = OwnChoice(stored, request);
            if (ownChoice is not null
                && (Taken(stored, request) || !string.Equals(ownChoice, optionId, StringComparison.Ordinal)))
            {
                // A verdict is final; a decider may only send the same one again while the proposer has not taken it.
                return VerdictGiven;
            }

            try
            {
                request.GiveVerdict(own, optionId, why);
            }
            catch (DecisionException error)
            {
                return error.Message;
            }

            string? failed;
            if (request.Asker == own)
            {
                failed = CommitChange(stored, request, null);
            }
            else
            {
                byte[] payload = SignedVerdicts.Payload(request.Id, request.Round, optionId, why);
                OutboxItem? item = Seal(request.Asker, SignedVerdicts.Kind, payload, time.GetUtcNow());
                if (item is null)
                {
                    return "The verdict is too large to send.";
                }

                StoredRequest next = With(stored, stored.Record, stored.Revision, stored.Answered, optionId);
                failed = Commit(Replace(stored, next), [item]);
            }

            if (failed is null)
            {
                RaiseChangedLater();
            }

            return failed;
        }
    }

    /// <summary>The proposer decides its escalated request (<see cref="DecisionRequest.DecideAsAsker"/>) and sends the
    /// update; a deadline that is due but not yet applied is applied first. The model's refusals come back as their
    /// text.</summary>
    public string? DecideAsAsker(string key, string optionId)
    {
        ArgumentNullException.ThrowIfNull(optionId);
        lock (gate)
        {
            StoredRequest? stored = FindByKey(key);
            if (stored is null)
            {
                return "The request is not known.";
            }

            string? due = ApplyDueDeadline(stored, out StoredRequest current);
            if (due is not null)
            {
                return due;
            }

            stored = current;

            DecisionRequest request = DecisionRequest.FromRecord(stored.Record, time);
            try
            {
                request.DecideAsAsker(own, optionId);
            }
            catch (DecisionException error)
            {
                return error.Message;
            }

            string? failed = CommitChange(stored, request, null);
            if (failed is null)
            {
                RaiseChangedLater();
            }

            return failed;
        }
    }

    /// <summary>The proposer withdraws its open request (<see cref="DecisionRequest.Withdraw"/>) and sends the update;
    /// a <paramref name="reason"/> that is not blank becomes the proposer's comment just before it, in the same change.
    /// A deadline that is due but not yet applied is applied first, so a request it closes is refused. A draft is
    /// refused too: it has <see cref="DiscardDraft"/>.</summary>
    public string? Withdraw(string key, string? reason)
    {
        lock (gate)
        {
            StoredRequest? stored = FindByKey(key);
            if (stored is null)
            {
                return "The request is not known.";
            }

            if (stored.Record.Asker != own)
            {
                return WithdrawNotAsker;
            }

            string? due = ApplyDueDeadline(stored, out StoredRequest current);
            if (due is not null)
            {
                return due;
            }

            stored = current;
            if (stored.Record.Status != RequestStatus.Open)
            {
                return "The request is not open.";
            }

            DecisionRequest request = DecisionRequest.FromRecord(stored.Record, time);
            if (!string.IsNullOrWhiteSpace(reason))
            {
                request.AddComment(own, reason);
            }

            request.Withdraw();
            string? failed = CommitChange(stored, request, null);
            if (failed is null)
            {
                RaiseChangedLater();
            }

            return failed;
        }
    }

    /// <summary>The proposer reopens its decided request (<see cref="DecisionRequest.Reopen"/>) with an optional new
    /// deadline, saves it and sends the update to every participant; a reminder sent for the earlier round counts no
    /// more. The model's refusals come back as their text.</summary>
    public string? Reopen(string key, DateTimeOffset? deadline)
    {
        lock (gate)
        {
            StoredRequest? stored = FindByKey(key);
            if (stored is null)
            {
                return "The request is not known.";
            }

            if (stored.Record.Asker != own)
            {
                return ReopenNotAsker;
            }

            DecisionRequest request;
            DateTimeOffset now = time.GetUtcNow();
            try
            {
                request = DecisionRequest.FromRecord(stored.Record, time);
                request.Reopen(now, deadline);
            }
            catch (DecisionException error)
            {
                return error.Message;
            }

            string? failed = CommitChange(stored, request, null, now);
            if (failed is null)
            {
                RaiseChangedLater();
            }

            return failed;
        }
    }

    /// <summary>Keeps the deadlines of the requests this instance proposed (the deadline loop calls it; tests call it
    /// directly). Before the deadline, from <see cref="DeadlineSchedule.ReminderAt"/> on, it seals one
    /// <c>reminder</c> to every decider of an open request who has no verdict and is not this instance, once (it
    /// stores <see cref="StoredRequest.Reminded"/>). At or after the deadline it applies the outcome
    /// (<see cref="DecisionRequest.CheckDeadline"/>: undecided, or escalated) and sends the update. A change that
    /// cannot be saved is tried again on the next call, and so is a status file for Context that could not be
    /// written (docs/context-status.md).</summary>
    public void CheckDeadlines()
    {
        bool changed = false;
        lock (gate)
        {
            DateTimeOffset now = time.GetUtcNow();
            foreach (StoredRequest stored in requests.ToList())
            {
                if (stored.Record.Asker != own
                    || stored.Record.Status != RequestStatus.Open
                    || stored.Record.Deadline is not { } deadline)
                {
                    continue;
                }

                if (deadline <= now)
                {
                    changed |= ApplyDueDeadline(stored, out StoredRequest current) is null
                        && !ReferenceEquals(current, stored);
                }
                else if (stored.Reminded is null && now >= DeadlineSchedule.ReminderAt(RoundStart(stored), deadline))
                {
                    changed |= SendReminders(stored, now);
                }
            }

            UpdateContextStatus();
        }

        if (changed)
        {
            RaiseChanged();
        }
    }

    /// <summary>Takes one fetched blob (<see cref="MessageInbox"/>). Every blob that does not open, is refused or
    /// replays a known one is dropped: it changes nothing, is never answered, counts in <see cref="RefusedCount"/>
    /// and returns true, so the poller deletes it. So is a new request over the open caps (<see cref="AskerFull"/>,
    /// <see cref="InboxFull"/>), a request, update or reminder that would grow its proposer's share past the limit
    /// (<see cref="AskerShareFull"/>) and any change that would make the request file larger than the inbound byte
    /// budget (<see cref="StoreFull"/>, nothing written). The one exception is an identical repeat of a verdict already
    /// held (same decider, current round, same option, any reason): it is dropped the same way but counts in
    /// <see cref="RepeatedVerdictCount"/> instead, and its sender becomes <see cref="LastRepeatPeer"/>.
    /// An <c>invite-reply</c> with the proof of an open invite adds its sender as a peer (<see cref="Take"/>).
    /// False only when a change could not be saved or peers.json, which is read again when its bytes changed
    /// (<see cref="PeerStore.LoadIfChanged"/>), could not be read or is gone since this app read or wrote it (the
    /// blob stays on the relay, and the book in memory stays as it is but opens nothing); that also sets
    /// <see cref="PeerFileUnreadable"/>, which a later successful read clears. False too when an
    /// <c>invite-reply</c> finds the identity lock held by another program and it stays held past
    /// <see cref="InviteReplyLockWait"/>, waited for with the state lock released (nothing changed; the blob stays
    /// on the relay, the invite stays open and the next poll tries again).</summary>
    public bool Receive(RelayMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        bool? taken = ReceiveLocked(message.Blob, null);
        if (taken is null)
        {
            // An invite-reply found the identity lock busy on its one try under the state lock. The wait for it
            // runs with the state lock released (job 965), so the UI and the peer change that holds the lock go
            // on; then the same blob is taken again holding both locks, identity lock first, as every peer change
            // takes them. The state is read again under the state lock, so nothing is applied twice.
            taken = ReceiveAfterLockWait(message.Blob);
        }

        if (taken != true)
        {
            return false;
        }

        RaiseChanged();
        return true;
    }

    /// <summary>Waits up to <see cref="InviteReplyLockWait"/> for the identity lock, without the state lock, then
    /// takes <paramref name="blob"/> holding it. False when the lock stays held past the wait or cannot be taken
    /// (the blob stays on the relay and the next poll tries again), or as <see cref="ReceiveLocked"/>.</summary>
    private bool ReceiveAfterLockWait(byte[] blob)
    {
        PeerStore.PeerLock held;
        try
        {
            held = peerStore.LockForChange(inviteReplyLockWait);
        }
        catch (Exception error) when (IsStoreError(error))
        {
            return false;
        }

        using (held)
        {
            return ReceiveLocked(blob, held) == true;
        }
    }

    /// <summary>The body of <see cref="Receive"/> under the state lock, without raising <see cref="Changed"/>:
    /// true when the blob was taken or dropped, false when it stays on the relay, null when an <c>invite-reply</c>
    /// found the identity lock busy on its one try (only without <paramref name="held"/>; nothing changed). With
    /// <paramref name="held"/>, the identity lock already taken, an invite-reply changes the peer book under
    /// it.</summary>
    private bool? ReceiveLocked(byte[] blob, PeerStore.PeerLock? held)
    {
        lock (gate)
        {
            // Another program on this data folder (Context) may have added or removed a peer: the blob is opened
            // against the peers.json of now. A file that cannot be read, or is gone, never falls back to the old
            // book and is never taken as an empty one.
            if (!ReloadPeers())
            {
                return false;
            }

            string? refusal;
            quietRepeatSender = null;
            try
            {
                refusal = Take(blob, held);
            }
            catch (InviteReplyLockBusyException)
            {
                return null;
            }
            catch (IdentityException error)
            {
                refusal = error.Message;
            }
            catch (DecisionException error)
            {
                refusal = error.Message;
            }
            catch (RequestFileFullException)
            {
                // Over the inbound byte budget: nothing was written; the blob is dropped like any refused one.
                refusal = StoreFull;
            }
            catch (StoreException)
            {
                return false;
            }

            if (ReferenceEquals(refusal, QuietRepeat))
            {
                repeatedVerdictCount++;
                lastRepeatPeer = quietRepeatSender;
            }
            else if (refusal is not null)
            {
                refusedCount++;
                lastRefusal = refusal;
            }
        }

        return true;
    }

    /// <summary>Opens one blob against the peer book and applies it; the refusal, or null. A blob the book refuses
    /// is looked at once more only while an invite is open: an <c>invite-reply</c> from a sender that is not a peer
    /// yet goes to <see cref="ReceiveInviteReply"/> (docs/desktop.md, "Inbound rules"); everything else keeps the
    /// refusal of <see cref="Envelope.Open"/>. <paramref name="held"/> is the identity lock when the caller took it
    /// (<see cref="ReceiveInviteReply"/>). Called under the state lock.</summary>
    private string? Take(byte[] blob, PeerStore.PeerLock? held)
    {
        OpenedMessage opened;
        try
        {
            opened = envelope.Open(keys, book, blob);
        }
        catch (IdentityException)
        {
            // Tried after any refusal of Open, so a known sender's refused blob is decrypted and checked twice;
            // that is harmless, because UnknownInviteReply gives nothing for a sender that is in the book.
            if (UnknownInviteReply(blob) is { } reply)
            {
                return ReceiveInviteReply(reply.SenderKey, reply.Payload, held);
            }

            throw;
        }

        ParticipantId sender = ParticipantId.FromSigningKey(opened.Sender.SigningKey);
        return opened.Kind switch
        {
            RequestMessages.Kind => ReceiveRequest(sender, opened.Payload),
            UpdateMessages.Kind => ReceiveUpdate(sender, opened.Payload),
            CommentMessages.Kind => ReceiveComment(sender, opened.Payload),
            SignedVerdicts.Kind => ReceiveVerdict(sender, opened),
            ReminderMessages.Kind => ReceiveReminder(sender, opened.Payload),
            InviteReplyMessages.Kind => ReceiveInviteReply(opened.Sender.SigningKey, opened.Payload, held),
            SuggestionMessages.Kind => ReceiveSuggestion(sender, opened.Payload),
            SuggestionAnswerMessages.Kind => ReceiveSuggestionAnswer(sender, opened.Payload),
            CapRefusalMessages.Kind => ReceiveCapRefusal(sender, opened.Payload),
            _ => "The message kind is not known.",
        };
    }

    /// <summary>One poll of the relay (fetch, take, delete, send due outbox items); nothing without a relay
    /// URL.</summary>
    public async Task PollOnceAsync(CancellationToken cancel)
    {
        RelayPoller? current;
        lock (gate)
        {
            current = CurrentPoller();
        }

        if (current is not null)
        {
            await current.PollOnceAsync(cancel);
            RaiseChanged();
        }
    }

    /// <summary>Starts the deadline loop (<see cref="CheckDeadlines"/> now and every deadline interval), the
    /// intake loop (<see cref="TakeIntake"/> now and every intake interval) and the update loop
    /// (<see cref="StartupUpdate"/>, when the options gave a source), all with or without a relay, and
    /// <see cref="RelayPoller.RunAsync"/> in the background once settings name a relay URL (now, or when
    /// <see cref="SaveSettings"/> sets one later); a later relay URL change restarts the poller.</summary>
    public void Start()
    {
        lock (gate)
        {
            started = true;
            if (loops is null)
            {
                loops = new CancellationTokenSource();
                CancellationToken stop = loops.Token;
                // The first waits start here, before Start returns, so a clock moved right after Start reaches them.
                Task firstDeadline = Task.Delay(deadlineInterval, time, stop);
                Task firstIntake = Task.Delay(intakeInterval, time, stop);
                deadlineLoop = Task.Run(
                    () => RunLoopAsync(firstDeadline, deadlineInterval, CheckDeadlines, stop), CancellationToken.None);
                intakeLoop = Task.Run(
                    () => RunLoopAsync(firstIntake, intakeInterval, () => TakeIntake(), stop), CancellationToken.None);
                updateLoop = updater?.Start(stop);
            }

            if (running is not null)
            {
                return;
            }

            RelayPoller? current = CurrentPoller();
            if (current is null)
            {
                return;
            }

            running = new CancellationTokenSource();
            CancellationToken token = running.Token;
            _ = Task.Run(() => current.RunAsync(token), CancellationToken.None);
        }
    }

    /// <summary>Stops polling, the deadline, intake and update loops until the next <see cref="Start"/>.</summary>
    public void Stop()
    {
        CancellationTokenSource? stopping;
        Task[] stopped;
        lock (gate)
        {
            started = false;
            stopping = loops;
            stopped = new[] { deadlineLoop, intakeLoop, updateLoop }.OfType<Task>().ToArray();
            loops = null;
            deadlineLoop = null;
            intakeLoop = null;
            updateLoop = null;
        }

        StopLoop();
        stopping?.Cancel();
        // A check still running after the limit finishes on its own; it holds no file open.
        Task.WaitAll(stopped, StopLimit);

        stopping?.Dispose();
    }

    private void StopLoop()
    {
        CancellationTokenSource? stopping;
        lock (gate)
        {
            stopping = running;
            running = null;
        }

        stopping?.Cancel();
        stopping?.Dispose();
    }

    public void Dispose()
    {
        Stop();
        lock (gate)
        {
            disposed = true;
            ClearOpenInvites();
        }
    }

    /// <summary>The request <paramref name="draft"/> opens (id <paramref name="id"/>, the Context source of
    /// <paramref name="stored"/>), opened at <paramref name="now"/>; returns the first refusal or null. Called inside
    /// the lock; changes no state.</summary>
    private string? Build(
        ProposeDraft draft, StoredRequest? stored, string id, DateTimeOffset now, out DecisionRequest request)
    {
        request = new DecisionRequest(id, own, time);
        try
        {
            request.SetContextSource(stored?.Record.ContextSource);
            request.SetQuestion(draft.Question);
            request.SetContext(draft.Context);
            request.SetOptions(draft.Options.Select((option, index) => new DecisionOption(
                OptionId(index), option.Title, Lines(option.Pros), Lines(option.Cons))));
            request.SetRecommendation(
                draft.Recommended is { } index && index >= 0 && index < draft.Options.Count
                    ? OptionId(index)
                    : null);
            request.SetDeciders(draft.Deciders.Select(person => new ParticipantId(person)));
            request.SetConsulted(draft.Consulted.Select(person => new ParticipantId(person)));
            request.SetRule(draft.Rule);
            request.SetDeadline(draft.Deadline);
            request.SetDeadlineOutcome(draft.Outcome);
            if (draft.Supersedes is not null)
            {
                StoredRequest? old = FindByKey(draft.Supersedes);
                if (old is null
                    || old.Record.Asker != own
                    || old.Record.Status != RequestStatus.Decided
                    || old.Record.Round != draft.SupersedesRound)
                {
                    return SupersededChanged;
                }

                request.SetSupersedes(new DecisionRef(old.Record.Id, old.Record.Round));
            }

            request.Open(now);
        }
        catch (DecisionException error)
        {
            return error.Message;
        }

        if (Others(request).Any(participant => PeerOf(participant) is null))
        {
            return ParticipantNotPeer;
        }

        return null;
    }

    private static bool TryRelayUrl(string text, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Uri? uri)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out uri)
            || uri.UserInfo.Length > 0
            || uri.Host.Length == 0)
        {
            return false;
        }

        return uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback);
    }

    private static string OptionId(int index)
    {
        return "o" + (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static IEnumerable<string> Lines(string text)
    {
        return text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0);
    }

    private static bool IsStoreError(Exception error)
    {
        return error is IdentityException or IOException or UnauthorizedAccessException or RequestCopyException;
    }

    private static string KeyOf(StoredRequest stored)
    {
        return stored.Record.Asker.Value + "/" + stored.Record.Id;
    }

    /// <summary>A background loop: <paramref name="check"/> now, after <paramref name="first"/> and then every
    /// <paramref name="interval"/> on the clock until <paramref name="stop"/>.</summary>
    private async Task RunLoopAsync(Task first, TimeSpan interval, Action check, CancellationToken stop)
    {
        try
        {
            CheckOnce(check);
            await first;
            while (true)
            {
                CheckOnce(check);
                await Task.Delay(interval, time, stop);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
    }

    /// <summary>One check of a loop: a failure (a save that fails, ...) does not end the loop; the next check tries
    /// again, as the relay poller does.</summary>
    private static void CheckOnce(Action check)
    {
        try
        {
            check();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // Tried again at the next check.
        }
    }

    /// <summary>A draft proposed by this instance from a pushed question: a new id, options o1, ... and the
    /// source.</summary>
    private StoredRequest DraftOf(PushedQuestion pushed, DateTimeOffset now)
    {
        DecisionRequest request = new(NewId(), own, time);
        request.SetQuestion(pushed.Question);
        request.SetOptions(pushed.Options.Select((option, index) => new DecisionOption(
            OptionId(index), option.Title, option.Pros, option.Cons)));
        request.SetContextSource(pushed.Source);
        return new StoredRequest
        {
            Record = request.ToRecord(),
            At = now,
            Revision = 0,
            CommentIds = [],
            Answered = [],
            OwnVerdict = null,
            Deliveries = [],
            Reminded = null,
            Reopened = null,
        };
    }

    /// <summary>The stored request with a new record; a record of a later round drops the earlier round's reminder
    /// (<see cref="StoredRequest.Reminded"/>) and takes <paramref name="reopened"/> as its reopen time
    /// (<see cref="StoredRequest.Reopened"/>; null on a participant's copy).</summary>
    private static StoredRequest With(
        StoredRequest stored, RequestRecord record, long revision, IReadOnlyList<ParticipantId> answered,
        string? ownVerdict, CommentKey? newKey = null, DateTimeOffset? reopened = null)
    {
        return new StoredRequest
        {
            Record = record,
            At = stored.At,
            Revision = revision,
            CommentIds = newKey is null ? stored.CommentIds : [.. stored.CommentIds, newKey],
            Answered = answered,
            OwnVerdict = ownVerdict,
            Deliveries = stored.Deliveries,
            Reminded = record.Round > stored.Record.Round ? null : stored.Reminded,
            Reopened = record.Round > stored.Record.Round ? reopened : stored.Reopened,
            DroppedComments = stored.DroppedComments,
        };
    }

    private static StoredRequest WithReminded(StoredRequest stored, DateTimeOffset reminded)
    {
        return new StoredRequest
        {
            Record = stored.Record,
            At = stored.At,
            Revision = stored.Revision,
            CommentIds = stored.CommentIds,
            Answered = stored.Answered,
            OwnVerdict = stored.OwnVerdict,
            Deliveries = stored.Deliveries,
            Reminded = reminded,
            Reopened = stored.Reopened,
            DroppedComments = stored.DroppedComments,
        };
    }

    /// <summary>The participant's copy with the own comment <paramref name="key"/> moved from
    /// <see cref="StoredRequest.CommentIds"/> to <see cref="StoredRequest.DroppedComments"/> at
    /// <paramref name="at"/>.</summary>
    private static StoredRequest WithDroppedComment(StoredRequest stored, CommentKey key, DateTimeOffset at)
    {
        return new StoredRequest
        {
            Record = stored.Record,
            At = stored.At,
            Revision = stored.Revision,
            CommentIds = stored.CommentIds.Where(held => !ReferenceEquals(held, key)).ToList(),
            Answered = stored.Answered,
            OwnVerdict = stored.OwnVerdict,
            Deliveries = stored.Deliveries,
            Reminded = stored.Reminded,
            Reopened = stored.Reopened,
            DroppedComments = [.. stored.DroppedComments, new DroppedComment(key.CommentId, at)],
        };
    }

    private static List<ParticipantId> Others(DecisionRequest request)
    {
        return request.Deciders.Concat(request.Consulted)
            .Where(participant => participant != request.Asker)
            .Distinct()
            .ToList();
    }

    private string? ReceiveRequest(ParticipantId sender, byte[] payload)
    {
        DecisionRequest request = RequestMessages.Read(sender, payload, time);
        if (!request.Deciders.Contains(own) && !request.Consulted.Contains(own))
        {
            return "The request does not name this instance.";
        }

        if (requests.Any(stored => stored.Record.Asker == sender
            && string.Equals(stored.Record.Id, request.Id, StringComparison.Ordinal)))
        {
            return "The request is already known.";
        }

        // Counted by the proposer of the verified envelope (sender); requests this instance proposed never count.
        if (requests.Count(stored => stored.Record.Asker == sender && stored.Record.Status == RequestStatus.Open)
            >= inboundOpenPerAsker)
        {
            return AskerFull;
        }

        if (requests.Count(stored => stored.Record.Asker != own && stored.Record.Status == RequestStatus.Open)
            >= inboundOpenTotal)
        {
            return InboxFull;
        }

        StoredRequest added = new()
        {
            Record = request.ToRecord(),
            At = time.GetUtcNow(),
            Revision = 0,
            CommentIds = [],
            Answered = [],
            OwnVerdict = null,
            Deliveries = [],
            Reminded = null,
            Reopened = null,
        };
        if (ShareOf(sender) + RequestStore.EntryBytes(added) > inboundBytesPerAsker)
        {
            return AskerShareFull;
        }

        CommitOrThrow([.. requests, added], [], inboundStoreBytes);
        return null;
    }

    private string? ReceiveUpdate(ParticipantId sender, byte[] payload)
    {
        UpdatePayload update = UpdateMessages.Read(payload);
        StoredRequest? stored = Find(sender, update.RequestId);
        if (stored is null)
        {
            return "The update is for an unknown request.";
        }

        if (update.Revision <= stored.Revision)
        {
            return "The update is not newer than the one held.";
        }

        DecisionRequest next = update.ApplyTo(DecisionRequest.FromRecord(stored.Record, time), time);
        // A new round: the verdict of the earlier round counts no more (nor its reminder, see With).
        string? ownVerdict = next.Round > stored.Record.Round ? null : stored.OwnVerdict;
        StoredRequest replaced = With(stored, next.ToRecord(), update.Revision, update.Answered, ownVerdict);
        // An update that closes the open request (decided, undecided or withdrawn in the same round) is never refused
        // by the share, so a peer at its share can always close its requests (each one once per round; reopening is
        // checked). It still counts toward the share and stays under the inbound byte budget. A closing update usually
        // grows the entry (status, decision, time), so without this a peer over its share could not close its requests
        // (job 738, AC-5's purpose); the overshoot is at most one closing update per open request.
        bool closing = stored.Record.Status == RequestStatus.Open
            && next.Status != RequestStatus.Open
            && next.Round == stored.Record.Round;
        if (!closing && OverShare(sender, stored, replaced))
        {
            return AskerShareFull;
        }

        CommitOrThrow(Replace(stored, replaced), [], inboundStoreBytes);
        return null;
    }

    private string? ReceiveComment(ParticipantId sender, byte[] payload)
    {
        CommentPayload comment = CommentMessages.Read(payload);
        StoredRequest? stored = Find(own, comment.RequestId);
        if (stored is null)
        {
            return "The comment is for a request this instance did not propose.";
        }

        if (stored.CommentIds.Any(key => key.Author == sender
            && string.Equals(key.CommentId, comment.CommentId, StringComparison.Ordinal)))
        {
            return "The comment was already taken.";
        }

        // Counted by the verified sender, all rounds; the proposer's own comments never come in here (job 996).
        if (stored.Record.Comments.Count(held => held.Author == sender) >= MaxComments)
        {
            NoticeCap(sender, stored.Record.Id, CapRefusalMessages.Comment, comment.CommentId);
            return CommentCapReceived;
        }

        stored = ApplyDueDeadlineOrThrow(stored);

        DecisionRequest request = DecisionRequest.FromRecord(stored.Record, time);
        request.AddComment(sender, comment.Text);
        string? failed = CommitChange(
            stored, request, new CommentKey(sender, comment.CommentId), maxBytes: inboundStoreBytes);
        if (failed == TooLarge)
        {
            return failed;
        }

        if (failed is not null)
        {
            throw new StoreException();
        }

        return null;
    }

    /// <summary>The proposer's answer to an over-cap blob (job 996): one sealed <c>cap-refusal</c> to the verified
    /// sender, at most once per (sender, request, item, id) and at most <see cref="MaxCapNotices"/> per (sender,
    /// request, item) since start; past that the blob is dropped with no notice. The request file is not touched.
    /// Throws <see cref="StoreException"/> when the outbox cannot be saved, so the blob stays on the relay.</summary>
    private void NoticeCap(ParticipantId sender, string requestId, string item, string itemId)
    {
        string notice = string.Join('\n', sender.Value, requestId, item);
        if (!capNotices.TryGetValue(notice, out HashSet<string>? noticed))
        {
            noticed = new HashSet<string>(StringComparer.Ordinal);
        }

        if (noticed.Contains(itemId) || noticed.Count >= MaxCapNotices)
        {
            return;
        }

        byte[] payload = CapRefusalMessages.Payload(requestId, item, itemId);
        OutboxItem? sealedNotice = Seal(sender, CapRefusalMessages.Kind, payload, time.GetUtcNow());
        if (sealedNotice is null)
        {
            return;
        }

        try
        {
            outbox.AddRange([sealedNotice]);
        }
        catch (Exception error) when (IsStoreError(error))
        {
            throw new StoreException();
        }

        noticed.Add(itemId);
        capNotices[notice] = noticed;
    }

    /// <summary>The proposer's <c>cap-refusal</c> for one of this instance's items of a known request (job 996),
    /// taken once: a pending own suggestion becomes <see cref="SuggestionStatus.Dropped"/>
    /// (<see cref="DecisionRequest.RecordDropped"/>), an own comment id moves to
    /// <see cref="StoredRequest.DroppedComments"/> with the clock's time; saved within the proposer's share and the
    /// inbound byte budget.</summary>
    private string? ReceiveCapRefusal(ParticipantId sender, byte[] payload)
    {
        CapRefusalPayload notice = CapRefusalMessages.Read(payload);
        StoredRequest? stored = Find(sender, notice.RequestId);
        if (stored is null || sender == own)
        {
            return CapRefusalUnknown;
        }

        StoredRequest next;
        if (notice.IsSuggestion)
        {
            bool pending = stored.Record.Suggestions.Any(suggestion => suggestion.Author == own
                && suggestion.Status == SuggestionStatus.Pending
                && string.Equals(suggestion.Id, notice.ItemId, StringComparison.Ordinal));
            if (!pending)
            {
                return CapRefusalItemUnknown;
            }

            DecisionRequest request = DecisionRequest.FromRecord(stored.Record, time);
            request.RecordDropped(notice.ItemId);
            next = With(stored, request.ToRecord(), stored.Revision, stored.Answered, stored.OwnVerdict);
        }
        else
        {
            CommentKey? key = stored.CommentIds.FirstOrDefault(held => held.Author == own
                && string.Equals(held.CommentId, notice.ItemId, StringComparison.Ordinal));
            if (key is null)
            {
                return CapRefusalItemUnknown;
            }

            next = WithDroppedComment(stored, key, time.GetUtcNow());
        }

        if (OverShare(sender, stored, next))
        {
            return AskerShareFull;
        }

        CommitOrThrow(Replace(stored, next), [], inboundStoreBytes);
        return null;
    }

    private string? ReceiveVerdict(ParticipantId sender, OpenedMessage opened)
    {
        StoredRequest? stored = Find(own, SignedVerdicts.RequestIdOf(opened));
        if (stored is null)
        {
            return "The verdict is for a request this instance did not propose.";
        }

        if (SignedVerdicts.RoundOf(opened) != stored.Record.Round)
        {
            return SignedVerdicts.OtherRound;
        }

        // A verdict is final: the payload has no id or counter, so a relay could otherwise replay an older one. An
        // identical repeat (the decider pressed Send again, or a relay replayed the blob) changes nothing and is
        // dropped quietly; another option is a changed verdict and counts.
        Core.Verdict? held = stored.Record.Verdicts.FirstOrDefault(verdict => verdict.Decider == sender);
        if (held is not null)
        {
            if (string.Equals(held.OptionId, SignedVerdicts.OptionIdOf(opened), StringComparison.Ordinal))
            {
                quietRepeatSender = sender;
                return QuietRepeat;
            }

            return VerdictKnown;
        }

        stored = ApplyDueDeadlineOrThrow(stored);

        DecisionRequest request = DecisionRequest.FromRecord(stored.Record, time);
        SignedVerdicts.Apply(request, opened);
        string? failed = CommitChange(stored, request, null, maxBytes: inboundStoreBytes);
        if (failed == TooLarge)
        {
            return failed;
        }

        if (failed is not null)
        {
            throw new StoreException();
        }

        return null;
    }

    /// <summary>A reminder from the proposer of a known open request in which this instance decides and has sent no
    /// verdict, taken once: it only stores when it came (<see cref="StoredRequest.Reminded"/>).</summary>
    private string? ReceiveReminder(ParticipantId sender, byte[] payload)
    {
        ReminderPayload reminder = ReminderMessages.Read(payload);
        StoredRequest? stored = Find(sender, reminder.RequestId);
        if (stored is null || sender == own)
        {
            return ReminderUnknown;
        }

        if (!stored.Record.Deciders.Contains(own))
        {
            return ReminderNotDecider;
        }

        if (stored.Record.Status != RequestStatus.Open)
        {
            return ReminderNotOpen;
        }

        if (stored.OwnVerdict is not null)
        {
            return ReminderAfterVerdict;
        }

        if (stored.Reminded is not null)
        {
            return ReminderTaken;
        }

        StoredRequest reminded = WithReminded(stored, time.GetUtcNow());
        if (OverShare(sender, stored, reminded))
        {
            return AskerShareFull;
        }

        CommitOrThrow(Replace(stored, reminded), [], inboundStoreBytes);
        return null;
    }

    /// <summary>The proposer's share: the saved bytes of every stored request <paramref name="asker"/> proposed, open
    /// or closed (<see cref="RequestStore.EntryBytes"/>); 0 for this instance, whose requests never count.</summary>
    private long ShareOf(ParticipantId asker)
    {
        if (asker == own)
        {
            return 0;
        }

        return requests.Where(stored => stored.Record.Asker == asker).Sum(RequestStore.EntryBytes);
    }

    /// <summary>True when replacing <paramref name="old"/> (a request of <paramref name="asker"/>) by
    /// <paramref name="next"/> makes the proposer's share larger than the limit and larger than it was; a change that
    /// does not grow the share is taken even over the limit.</summary>
    private bool OverShare(ParticipantId asker, StoredRequest old, StoredRequest next)
    {
        if (asker == own)
        {
            return false;
        }

        long growth = RequestStore.EntryBytes(next) - RequestStore.EntryBytes(old);
        return growth > 0 && ShareOf(asker) + growth > inboundBytesPerAsker;
    }

    /// <summary>Seals one reminder per decider of the proposer's open request who has no verdict and is not this
    /// instance, and stores the time; true when saved.</summary>
    private bool SendReminders(StoredRequest stored, DateTimeOffset now)
    {
        byte[] payload = ReminderMessages.Payload(stored.Record.Id);
        List<OutboxItem> items = [];
        foreach (ParticipantId decider in stored.Record.Deciders)
        {
            if (decider == own || stored.Record.Verdicts.Any(verdict => verdict.Decider == decider))
            {
                continue;
            }

            OutboxItem? item = Seal(decider, ReminderMessages.Kind, payload, now);
            if (item is not null)
            {
                items.Add(item);
            }
        }

        return Commit(Replace(stored, WithReminded(stored, now)), items) is null;
    }

    /// <summary>When this instance proposed the open request and its deadline is due but not applied yet, applies it
    /// (<see cref="DecisionRequest.CheckDeadline"/>) and sends the update, giving the saved entry
    /// (<paramref name="current"/>). Returns null, or the fixed text when the change could not be saved.</summary>
    private string? ApplyDueDeadline(StoredRequest stored, out StoredRequest current)
    {
        current = stored;
        if (stored.Record.Asker != own
            || stored.Record.Status != RequestStatus.Open
            || stored.Record.Deadline is not { } deadline
            || deadline > time.GetUtcNow())
        {
            return null;
        }

        DecisionRequest request = DecisionRequest.FromRecord(stored.Record, time);
        RequestStatus before = request.Status;
        DateTimeOffset? escalatedBefore = request.EscalatedAt;
        request.CheckDeadline(time.GetUtcNow());
        if (request.Status == before && request.EscalatedAt == escalatedBefore)
        {
            return null;
        }

        string? failed = CommitChange(stored, request, null);
        if (failed is not null)
        {
            return failed;
        }

        current = requests.First(entry => string.Equals(KeyOf(entry), KeyOf(stored), StringComparison.Ordinal));
        RaiseChangedLater();
        return null;
    }

    private StoredRequest ApplyDueDeadlineOrThrow(StoredRequest stored)
    {
        if (ApplyDueDeadline(stored, out StoredRequest current) is not null)
        {
            throw new StoreException();
        }

        return current;
    }

    /// <summary>The proposer's change of one of its requests: the next revision, stored, plus an update to every
    /// participant other than this instance, then <paramref name="extra"/> (a suggestion answer). A received change
    /// passes the inbound byte budget as <paramref name="maxBytes"/> (see <see cref="Commit"/>).</summary>
    private string? CommitChange(
        StoredRequest stored,
        DecisionRequest request,
        CommentKey? newKey,
        DateTimeOffset? reopened = null,
        long? maxBytes = null,
        IReadOnlyList<OutboxItem>? extra = null)
    {
        long revision = stored.Revision + 1;
        byte[] payload = UpdateMessages.Payload(request, revision);
        DateTimeOffset now = time.GetUtcNow();
        List<OutboxItem> items = [];
        foreach (ParticipantId participant in Others(request))
        {
            OutboxItem? item = Seal(participant, UpdateMessages.Kind, payload, now);
            if (item is null)
            {
                return TooLarge;
            }

            items.Add(item);
        }

        items.AddRange(extra ?? []);
        StoredRequest next = With(
            stored, request.ToRecord(), revision, stored.Answered, stored.OwnVerdict, newKey, reopened);
        return Commit(Replace(stored, next), items, maxBytes);
    }

    /// <summary>Saves <paramref name="next"/> as the request list, then adds <paramref name="items"/> to the outbox;
    /// when either fails nothing changes (the request file is written back) and it returns
    /// <see cref="SaveFailed"/>, or <see cref="CopyFailed"/> when the save stopped because the copy of an older
    /// request file could not be written. With <paramref name="maxBytes"/> (a received change) a request file that
    /// would be larger throws <see cref="RequestFileFullException"/> before anything is written. After a successful
    /// save it updates the status files for Context (<see cref="UpdateContextStatus"/>), whose failure is not one of
    /// the commit.</summary>
    private string? Commit(List<StoredRequest> next, IReadOnlyList<OutboxItem> items, long? maxBytes = null)
    {
        try
        {
            if (maxBytes is long limit)
            {
                requestStore.Save(next, limit);
            }
            else
            {
                requestStore.Save(next);
            }
        }
        catch (RequestCopyException)
        {
            return CopyFailed;
        }
        catch (Exception error) when (IsStoreError(error))
        {
            return SaveFailed;
        }

        if (items.Count > 0)
        {
            try
            {
                outbox.AddRange(items);
            }
            catch (Exception error) when (IsStoreError(error))
            {
                try
                {
                    requestStore.Save(requests);
                }
                catch (Exception again) when (IsStoreError(again))
                {
                    // The in-memory list stays the authority; the next save writes it.
                }

                return SaveFailed;
            }
        }

        NoteDiscardedDrafts(next);
        requests = next;
        UpdateContextStatus();
        return null;
    }

    private void CommitOrThrow(List<StoredRequest> next, IReadOnlyList<OutboxItem> items, long maxBytes)
    {
        if (Commit(next, items, maxBytes) is not null)
        {
            throw new StoreException();
        }
    }

    private OutboxItem? Seal(ParticipantId recipient, string kind, byte[] payload, DateTimeOffset now)
    {
        PublicIdentity? peer = PeerOf(recipient);
        if (peer is null)
        {
            return null;
        }

        byte[] blob;
        try
        {
            blob = envelope.Seal(keys, peer, kind, payload, random);
        }
        catch (IdentityException)
        {
            return null;
        }

        return new OutboxItem(NewId(), peer.SigningKey, blob, now);
    }

    private List<StoredRequest> Replace(StoredRequest old, StoredRequest next)
    {
        return requests.Select(stored => ReferenceEquals(stored, old) ? next : stored).ToList();
    }

    private StoredRequest? Find(ParticipantId asker, string id)
    {
        return requests.FirstOrDefault(stored => stored.Record.Asker == asker
            && string.Equals(stored.Record.Id, id, StringComparison.Ordinal));
    }

    private StoredRequest? FindByKey(string key)
    {
        return requests.FirstOrDefault(stored => string.Equals(KeyOf(stored), key, StringComparison.Ordinal));
    }

    /// <summary>The stored draft this instance holds under <paramref name="key"/>, or null.</summary>
    private StoredRequest? FindStoredDraft(string key)
    {
        StoredRequest? stored = FindByKey(key);
        return stored is not null && stored.Record.Asker == own && stored.Record.Status == RequestStatus.Draft
            ? stored
            : null;
    }

    private PublicIdentity? PeerOf(ParticipantId participant)
    {
        return book.Peers.FirstOrDefault(peer => ParticipantId.FromSigningKey(peer.SigningKey) == participant);
    }

    private string NameOf(ParticipantId participant)
    {
        if (participant == own)
        {
            return string.IsNullOrWhiteSpace(settings.Name) ? texts.Get("Me") : settings.Name;
        }

        return PeerOf(participant)?.Name ?? texts.Get("UnknownPeer");
    }

    /// <summary>True when <paramref name="participant"/> is a peer marked Verified; never the own instance.</summary>
    private bool IsVerified(ParticipantId participant)
    {
        return participant != own && PeerOf(participant) is { } peer && book.IsVerified(peer.SigningKey);
    }

    private PublicIdentity OwnIdentity(string name)
    {
        return keys.Identity(string.IsNullOrWhiteSpace(name) ? UnsetName : name);
    }

    private string NewId()
    {
        return Base64Url.EncodeToString(random.GetBytes(16));
    }

    /// <summary>Reads peers.json again when its bytes changed (<see cref="PeerStore.LoadIfChanged"/>) and takes the
    /// new book; false, with the book in memory as it is, when the file could not be read or is gone. Sets
    /// <see cref="PeerFileUnreadable"/> to the outcome and raises <see cref="Changed"/> (later) when that flips.
    /// Called under the state lock.</summary>
    private bool ReloadPeers()
    {
        bool readable;
        try
        {
            if (peerStore.LoadIfChanged(OwnIdentity(settings.Name)) is { } current)
            {
                book = current;
            }

            readable = true;
        }
        catch (Exception error) when (IsStoreError(error))
        {
            readable = false;
        }

        if (peerFileUnreadable == readable)
        {
            peerFileUnreadable = !readable;
            RaiseChangedLater();
        }

        return readable;
    }

    private RelayPoller? CurrentPoller()
    {
        if (settings.RelayUrl is null)
        {
            return null;
        }

        if (poller is null || !string.Equals(pollerUrl, settings.RelayUrl, StringComparison.Ordinal))
        {
            RelayClient client = new(http, new Uri(settings.RelayUrl), keys, time, nonces);
            RelayOutbox relayOutbox = new(client, new NotifyingOutbox(outbox, RaiseChanged), time);
            RelayPoller created = new(client, new MessageInbox(this), relayOutbox, time, pollInterval);
            created.PollFinished += reached => OnPollFinished(created, reached);
            poller = created;
            pollerUrl = settings.RelayUrl;
        }

        return poller;
    }

    /// <summary>A poll finished: Connected (with the clock's time as the last contact) when it reached the relay,
    /// Offline otherwise; while <see cref="PeerFileUnreadable"/> is set, peers.json is read again. A poll of a poller
    /// for an earlier relay URL changes nothing.</summary>
    private void OnPollFinished(RelayPoller from, bool reached)
    {
        lock (gate)
        {
            if (!ReferenceEquals(from, poller)
                || settings.RelayUrl is null
                || !string.Equals(pollerUrl, settings.RelayUrl, StringComparison.Ordinal))
            {
                return;
            }

            relayState = reached ? RelayState.Connected : RelayState.Offline;
            if (reached)
            {
                lastContact = time.GetUtcNow();
            }

            // While the banner shows, every finished poll reads peers.json again, so the banner also goes once the
            // file is back when no mail is waiting.
            if (peerFileUnreadable)
            {
                ReloadPeers();
            }
        }

        RaiseChanged();
    }

    private List<RequestView> Views(bool mine, bool drafts)
    {
        lock (gate)
        {
            return requests
                .Where(stored => (stored.Record.Asker == own) == mine
                    && (stored.Record.Status == RequestStatus.Draft) == drafts)
                .OrderByDescending(stored => stored.At)
                .Select(View)
                .ToList();
        }
    }

    /// <summary>The option this instance chose as decider, or null.</summary>
    private string? OwnChoice(StoredRequest stored, DecisionRequest request)
    {
        return request.Asker == own
            ? request.Verdicts.FirstOrDefault(verdict => verdict.Decider == own)?.OptionId
            : stored.OwnVerdict;
    }

    /// <summary>True when the proposer has this instance's verdict: its own record (proposer) or the latest update's
    /// answered list (any other decider).</summary>
    private bool Taken(StoredRequest stored, DecisionRequest request)
    {
        return request.Asker == own
            ? request.Verdicts.Any(verdict => verdict.Decider == own)
            : stored.Answered.Contains(own);
    }

    private RequestView View(StoredRequest stored)
    {
        DecisionRequest request = DecisionRequest.FromRecord(stored.Record, time);
        bool mine = request.Asker == own;
        DateTimeOffset now = time.GetUtcNow();
        bool isDecider = request.Deciders.Contains(own);
        string? ownChoice = OwnChoice(stored, request);
        bool taken = Taken(stored, request);
        bool consultDone = request.ConsultDone(now);
        bool open = request.Status == RequestStatus.Open;
        string? blocked = null;
        if (request.Status != RequestStatus.Open)
        {
            blocked = "The request is not open.";
        }
        else if (ownChoice is not null)
        {
            blocked = taken ? VerdictGiven : VerdictSent;
        }
        else if (!consultDone)
        {
            blocked = ConsultPending;
        }

        List<ParticipantView> participants = [];
        foreach (ParticipantId decider in request.Deciders)
        {
            participants.Add(Participant(stored, request, decider, "Decider", mine));
        }

        foreach (ParticipantId person in request.Consulted)
        {
            participants.Add(Participant(stored, request, person, "Consulted", mine));
        }

        return new RequestView
        {
            Key = KeyOf(stored),
            Id = request.Id,
            IsMine = mine,
            AskerName = NameOf(request.Asker),
            AskerVerified = IsVerified(request.Asker),
            Status = request.Status,
            Question = request.Question,
            Context = request.Context,
            Rule = request.Rule,
            Deadline = request.Status == RequestStatus.Withdrawn ? null : request.Deadline,
            At = stored.At,
            Revision = stored.Revision,
            Options = request.Options
                .Select(option => new OptionView
                {
                    Id = option.Id,
                    Title = option.Title,
                    Pros = option.Pros,
                    Cons = option.Cons,
                    Recommended = string.Equals(option.Id, request.Recommendation, StringComparison.Ordinal),
                })
                .ToList(),
            Comments = request.Comments
                .Select(comment => new CommentView
                {
                    AuthorName = NameOf(comment.Author),
                    AuthorVerified = IsVerified(comment.Author),
                    At = comment.At,
                    Text = comment.Text,
                })
                .ToList(),
            Participants = participants,
            DecidedTitle = request.DecidedOption?.Title,
            DecidedId = request.DecidedOption?.Id,
            IsDecider = isDecider,
            CanComment = request.Status == RequestStatus.Open,
            VerdictBlocked = blocked,
            OwnVerdictTitle = ownChoice is null ? null : TitleOf(request, ownChoice),
            OwnVerdictId = ownChoice,
            CanResend = ownChoice is not null && !taken && consultDone && request.Status == RequestStatus.Open,
            Escalated = open && request.EscalatedAt is not null,
            ReminderDue = open && isDecider && ownChoice is null && ReminderCame(stored, request, now),
            CanDecideAsAsker = open && mine && request.EscalatedAt is not null,
            Round = request.Round,
            PastRounds = request.PastRounds
                .Select(past => new PastRoundView
                {
                    Round = past.Round,
                    Title = TitleOf(request, past.DecidedOptionId),
                    DecidedAt = past.DecidedAt,
                })
                .ToList(),
            CanReopen = mine && request.Status == RequestStatus.Decided,
            CanWithdraw = open && mine,
            DecidedAt = request.Status == RequestStatus.Decided ? request.DecidedAt : null,
            DecidedByAsker = request.Status == RequestStatus.Decided && request.DecidedByAsker,
            DecidedBy = mine ? DecidedBy(request) : [],
            ContextNote = request.ContextSource?.Note,
            ContextKey = request.ContextSource?.QuestionKey,
            Suggestions = request.Suggestions.Select(suggestion => SuggestionViewOf(request, suggestion)).ToList(),
            DroppedComments = stored.DroppedComments.Select(dropped => dropped.At).ToList(),
            CanSuggest = open && !mine && (isDecider || request.Consulted.Contains(own)),
            CanAnswerSuggestions = open && mine,
            ArgumentsChangedAt = request.ArgumentsChangedAt,
        };
    }

    /// <summary>Who decided the request (the proposer's view): the proposer when it decided as proposer, else every
    /// decider whose current verdict names the decided option, with its reason. Empty while not decided.</summary>
    private List<DecidedByView> DecidedBy(DecisionRequest request)
    {
        if (request.Status != RequestStatus.Decided || request.DecidedOption is not { } decided)
        {
            return [];
        }

        if (request.DecidedByAsker)
        {
            return [new DecidedByView { Name = NameOf(own), Verified = false, Reason = null }];
        }

        return request.Verdicts
            .Where(verdict => string.Equals(verdict.OptionId, decided.Id, StringComparison.Ordinal))
            .Select(verdict => new DecidedByView
            {
                Name = NameOf(verdict.Decider),
                Verified = IsVerified(verdict.Decider),
                Reason = string.IsNullOrWhiteSpace(verdict.Reason) ? null : verdict.Reason,
            })
            .ToList();
    }

    /// <summary>A decider's reminder: the proposer's reminder message came (participant), or, for the proposer who is
    /// itself a decider, the reminder time of the deadline has come.</summary>
    private bool ReminderCame(StoredRequest stored, DecisionRequest request, DateTimeOffset now)
    {
        if (request.Asker != own)
        {
            return stored.Reminded is not null;
        }

        return request.Deadline is { } deadline && now >= DeadlineSchedule.ReminderAt(RoundStart(stored), deadline);
    }

    /// <summary>When the current round began: the stored reopen time (<see cref="StoredRequest.Reopened"/>), else
    /// the request's send time, or the decision of the last past round (a request reopened in a file saved before
    /// version 5 has no reopen time, so its new round starts from there).</summary>
    private static DateTimeOffset RoundStart(StoredRequest stored)
    {
        if (stored.Reopened is DateTimeOffset reopened)
        {
            return reopened;
        }

        IReadOnlyList<DecisionRound> past = stored.Record.PastRounds;
        return past.Count == 0 || past[^1].DecidedAt < stored.At ? stored.At : past[^1].DecidedAt;
    }

    private ParticipantView Participant(
        StoredRequest stored, DecisionRequest request, ParticipantId participant, string role, bool mine)
    {
        DeliveryState delivery = DeliveryState.None;
        if (mine && participant != own)
        {
            Delivery? sent = stored.Deliveries.FirstOrDefault(item => item.Participant == participant);
            OutboxItem? item = sent is null ? null : outbox.Find(sent.OutboxId);
            delivery = item?.State switch
            {
                OutboxState.Delivered => DeliveryState.Delivered,
                OutboxState.Failed => DeliveryState.Failed,
                _ => DeliveryState.NotYetDelivered,
            };
        }

        string? answer = null;
        bool answered = false;
        if (role == "Decider")
        {
            if (mine)
            {
                Core.Verdict? verdict = request.Verdicts.FirstOrDefault(given => given.Decider == participant);
                answered = verdict is not null;
                answer = verdict is null ? texts.Get("Waiting") : TitleOf(request, verdict.OptionId);
            }
            else
            {
                answered = stored.Answered.Contains(participant);
                answer = texts.Get(answered ? "Answered" : "Waiting");
            }

            if (!answered && request.Status == RequestStatus.Withdrawn)
            {
                // Nobody waits for an answer to a withdrawn request.
                answer = null;
            }
        }

        return new ParticipantView
        {
            Id = participant.Value,
            Name = NameOf(participant),
            Role = role,
            IsMe = participant == own,
            Verified = IsVerified(participant),
            Delivery = delivery,
            CommentCount = request.Comments.Count(comment => comment.Author == participant),
            Answer = answer,
            HasAnswered = answered,
        };
    }

    private static string TitleOf(DecisionRequest request, string optionId)
    {
        return request.Options.FirstOrDefault(option => option.Id == optionId)?.Title ?? "";
    }

    private void RaiseChanged()
    {
        Changed?.Invoke();
    }

    /// <summary>Called inside the lock after a change: the handlers run on the thread pool, outside it.</summary>
    private void RaiseChangedLater()
    {
        _ = Task.Run(RaiseChanged);
    }

    /// <summary>A change could not be saved: the blob stays on the relay.</summary>
    private sealed class StoreException : Exception
    {
    }
}

/// <summary>Whether the app reaches its relay (<see cref="VerdictApp.RelayState"/>).</summary>
internal enum RelayState
{
    /// <summary>No relay URL in the settings.</summary>
    NotSet,

    /// <summary>A relay URL, but no poll has finished since start or since the URL changed.</summary>
    Checking,

    /// <summary>The last poll reached the relay.</summary>
    Connected,

    /// <summary>The last poll did not reach the relay; polling goes on.</summary>
    Offline,
}
