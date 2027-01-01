using System.Text;
using Verdict.Core.Identity;
using Verdict.Core.Intake;
using Verdict.Core.Relay;
using Verdict.Identity;

namespace Verdict.Requests;

/// <summary>What a <see cref="RequestService"/> runs on: the data folder, the clock, random bytes, relay nonces, the
/// curve, the HTTP client for the relay and the host's words (docs/requests.md, "Options"). The inbound limits are
/// not public, so a host cannot loosen them.</summary>
public sealed class RequestServiceOptions
{
    internal const int DefaultInboundOpenPerAsker = 50;
    internal const int DefaultInboundOpenTotal = 500;
    internal const long DefaultInboundStoreBytes = 48L * 1024 * 1024;
    internal const long DefaultInboundBytesPerAsker = 8L * 1024 * 1024;

    internal static readonly TimeSpan DefaultPollInterval = RelayPoller.DefaultInterval;

    public required string Folder { get; init; }

    public required TimeProvider Time { get; init; }

    public required IRandomSource Random { get; init; }

    public required INonceSource Nonces { get; init; }

    public required ICurve25519 Curve { get; init; }

    public required HttpClient Http { get; init; }

    /// <summary>The words the views hold, in the host's language now: asked with <c>Me</c> (this instance without a
    /// name), <c>UnknownPeer</c> (a participant who is no peer), <c>Waiting</c> (a decider without a verdict) and
    /// <c>Answered</c>. Called on any thread while the service holds its lock, so it only looks a word up.</summary>
    public required Func<string, string> Words { get; init; }

    public TimeSpan PollInterval { get; init; } = DefaultPollInterval;

    /// <summary>How often the deadline loop runs <see cref="RequestService.CheckDeadlines"/>.</summary>
    public TimeSpan DeadlineInterval { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How often the intake loop runs <see cref="RequestService.TakeIntake"/>.</summary>
    public TimeSpan IntakeInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How often the service looks for what another program saved in the data folder, and so how long a
    /// change made there takes to show here (docs/requests.md, "Two programs, one folder").</summary>
    public TimeSpan SyncInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Whether <see cref="RequestService.Start"/> starts the deadline loop.</summary>
    public bool DeadlinesOn { get; init; } = true;

    /// <summary>Whether questions are taken from <c>intake/</c>; off, the folder is neither read nor made.</summary>
    public bool IntakeOn { get; init; } = true;

    /// <summary>Whether the status files for Context are kept (docs/context-status.md); off, their folder is neither
    /// read nor made.</summary>
    public bool ContextStatusOn { get; init; } = true;

    /// <summary>Whether the service converts a contacts file of an older format at its start (docs/requests.md, "Check
    /// the folder first"). Only Verdict itself does: any other program leaves this off, and the service then refuses
    /// a folder that an older Verdict wrote before anything in it changes.</summary>
    public bool ConvertOlderContacts { get; init; }

    /// <summary>The store of <c>peers.json</c>; null: one on <see cref="Folder"/>. Tests pass one whose wait for
    /// the identity lock is zero. A store passed in keeps its own setting for older formats
    /// (<see cref="Verdict.Identity.PeerStore.ConvertsOlder"/>), whatever <see cref="ConvertOlderContacts"/>
    /// says.</summary>
    public PeerStore? PeerStore { get; init; }

    /// <summary>The intake folder; null: one on <see cref="Folder"/>. Tests pass one whose test hooks hold a scan
    /// or a delete (job 753).</summary>
    public IntakeFolder? Intake { get; init; }

    /// <summary>How many stored requests one proposer may have open here; a further request from them is dropped
    /// (<see cref="RequestService.AskerFull"/>).</summary>
    internal int InboundOpenPerAsker { get; init; } = DefaultInboundOpenPerAsker;

    /// <summary>How many open stored requests other proposers may have here in total; a further request is dropped
    /// (<see cref="RequestService.InboxFull"/>).</summary>
    internal int InboundOpenTotal { get; init; } = DefaultInboundOpenTotal;

    /// <summary>The size <c>requests.json</c> may reach through received messages (48 MiB); a received change that
    /// would make it larger is dropped (<see cref="RequestService.StoreFull"/>), so the rest of the 64 MiB file cap
    /// stays free for the user's own actions.</summary>
    internal long InboundStoreBytes { get; init; } = DefaultInboundStoreBytes;

    /// <summary>The bytes the stored requests one proposer proposed may take in <c>requests.json</c>, open or closed
    /// (8 MiB); a received request, update or reminder that would make that share larger than this, and larger than
    /// it was, is dropped (<see cref="RequestService.AskerShareFull"/>), so one peer cannot fill the inbound budget
    /// for every other one.</summary>
    internal long InboundBytesPerAsker { get; init; } = DefaultInboundBytesPerAsker;

    /// <summary>A test seam (job 825): the NFKC normalisation of the invite-reply name key; null, the default and
    /// the only value the app uses, means <see cref="string.Normalize(NormalizationForm)"/> with
    /// <see cref="NormalizationForm.FormKC"/>. Tests pass one that throws, to reach the no-key branch.</summary>
    internal Func<string, string>? NameNormalizer { get; init; }

    /// <summary>A test seam (job 965): how long the poller waits for the identity lock for an <c>invite-reply</c>
    /// after its first try found it busy; <see cref="RequestService.InviteReplyLockWait"/>, the default, is the only
    /// value the app uses. Tests pass a longer one, so a wait never ends by timing out during the test.</summary>
    internal TimeSpan InviteReplyLockWait { get; init; } = RequestService.InviteReplyLockWait;
}
