using System.Text;
using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Core.Messages;
using Verdict.Core.Relay;
using Verdict.Identity;

namespace Verdict.Requests;

/// <summary>One-time invite codes (docs/desktop.md, "Invite codes"): the inviter parks its card on the relay and
/// shares a short code; the invitee takes the card with it, gets the inviter as a Verified peer and sends its own
/// card back as a sealed <c>invite-reply</c> with a proof made from the code, so the inviter gains the invitee
/// too.</summary>
public sealed partial class RequestService
{
    public const string InviteNeedsName = "Set your name before you make an invite.";
    public const string InviteNeedsRelay = "Set a relay before you use invites.";
    public const string InviteRelayFull = "The relay takes no more invites right now.";
    public const string InviteNotOffered = "The relay does not offer invites.";
    public const string RelayUnreachable = "The relay could not be reached.";
    public const string InviteRefused = "The relay refused the invite. Try again later.";
    public const string InviteNotFound = "The invite was not found: it is used up or has expired.";
    public const string InviteMismatch = "The invite does not match its code.";
    public const string InviteAcceptNeedsName = "Set your name before you accept an invite.";
    public const string InviteReplyNotSent = "The inviter was added, but your card could not be sent back.";
    /// <summary>Shown with the accepted note when the reply's sender was added Unverified because its name reads
    /// as the own name or as a known peer's name.</summary>
    public const string InviteAcceptedUnverified =
        "This peer is not verified, because its name reads like your own or like a peer you know. "
        + "Compare fingerprints before you trust it.";

    /// <summary>As <see cref="InviteAcceptedUnverified"/>, when the reply also cleared the Verified flag of a known
    /// peer with the same name.</summary>
    public const string InviteAcceptedClearedPeer =
        "This peer is not verified, and a peer you had verified under the same name is no longer verified either. "
        + "Compare both fingerprints before you trust them.";

    public const string InviteReplyNoMatch = "The invite reply matches no open invite.";
    public const string InviteReplyInvalid = InviteReplyMessages.Error;

    /// <summary>How many unexpired invites wait for their reply at once; a further one drops the oldest.</summary>
    public const int MaxOpenInvites = 16;

    /// <summary>How long an invite works; the relay keeps the card as long (docs/relay.md, "Invites").</summary>
    public static readonly TimeSpan InviteLifetime = InviteMarkers.MaxLifetime;

    // Memory only: the codes are never written to the data folder, so a restart closes every invite. Oldest first.
    private readonly List<OpenInvite> openInvites = [];

    /// <summary>When invites.json was first found unreadable, or null while it can be read.</summary>
    private DateTimeOffset? invitesUnreadableSince;

    /// <summary>What the programs on this folder know of each other's open invites (<c>invites.json</c>).</summary>
    private readonly InviteMarkers inviteMarkers;
    private InviteView? invite;
    private OpenInvite? shownInvite;
    private string? inviteAcceptedBy;
    private byte[]? inviteAcceptedKey;
    private string? inviteAcceptedWarning;

    /// <summary>The invite made last, or null when none was made in this run, the clock reached its expiry or its
    /// reply was taken (the code is used up).</summary>
    public InviteView? Invite
    {
        get
        {
            lock (gate)
            {
                if (invite is not null && time.GetUtcNow() >= invite.ExpiresAt)
                {
                    invite = null;
                    shownInvite = null;
                }

                return invite;
            }
        }
    }

    /// <summary>Test seam: called with each code that <see cref="CreateInviteAsync"/> makes or
    /// <see cref="AcceptInviteAsync"/> parses, so a test can see when its reply key is cleared.</summary>
    internal Action<InviteCode>? InviteCodeMade { get; set; }

    /// <summary>The name of the peer whose invite reply was taken last in this run (the name the peer book holds:
    /// peer text), or null when none was, a newer invite was made since or that peer was removed.</summary>
    public string? InviteAcceptedBy
    {
        get
        {
            lock (gate)
            {
                return inviteAcceptedBy;
            }
        }
    }

    /// <summary>The fixed line that goes with <see cref="InviteAcceptedBy"/> when that peer was added Unverified
    /// for its name (<see cref="InviteAcceptedUnverified"/>, or <see cref="InviteAcceptedClearedPeer"/> when a
    /// known peer of the same name lost its Verified flag by it); null otherwise.</summary>
    public string? InviteAcceptedWarning
    {
        get
        {
            lock (gate)
            {
                return inviteAcceptedWarning;
            }
        }
    }

    /// <summary>Uploads the own card under the id of a new code and sets <see cref="Invite"/>; the code stays open
    /// for its one reply until it expires (at most <see cref="MaxOpenInvites"/> at once). Returns null, or the
    /// refusal: <see cref="InviteNeedsName"/> and <see cref="InviteNeedsRelay"/> (nothing is uploaded),
    /// <see cref="InviteRelayFull"/>, <see cref="InviteNotOffered"/> or <see cref="RelayUnreachable"/>. The request
    /// runs outside the state lock. A code that is not stored as open has its reply key cleared before this
    /// returns or throws. When the upload ends after <see cref="Dispose"/>, this returns null with nothing
    /// changed and no <see cref="Changed"/> event, and the code's reply key is cleared.</summary>
    public async Task<string?> CreateInviteAsync()
    {
        RelayClient client;
        InviteCode code;
        byte[] card;
        DateTimeOffset expiresAt;
        lock (gate)
        {
            if (string.IsNullOrWhiteSpace(settings.Name))
            {
                return InviteNeedsName;
            }

            if (settings.RelayUrl is null)
            {
                return InviteNeedsRelay;
            }

            card = Encoding.UTF8.GetBytes(PeerCard.Format(keys.Identity(settings.Name)));
            code = InviteCode.Create(random, card);
            client = new RelayClient(http, new Uri(settings.RelayUrl), keys, time, nonces);
            expiresAt = time.GetUtcNow() + InviteLifetime;
        }

        InviteCodeMade?.Invoke(code);
        bool opened = false;
        string marker = "";
        List<string> closed = [];
        try
        {
            string? refusal = ListInvite(expiresAt, out marker);
            if (refusal is not null)
            {
                return refusal;
            }

            RelayInviteOutcome outcome = await client.PutInviteAsync(code.Id, card, CancellationToken.None);
            if (outcome != RelayInviteOutcome.Stored)
            {
                return outcome switch
                {
                    RelayInviteOutcome.Full => InviteRelayFull,
                    RelayInviteOutcome.NotOffered => InviteNotOffered,
                    _ => RelayUnreachable,
                };
            }

            lock (gate)
            {
                // Dispose ran during the upload: the code is never opened, so the finally clears its reply key,
                // and nothing changes.
                if (disposed)
                {
                    return null;
                }

                DropExpiredInvites();
                if (openInvites.Count >= MaxOpenInvites)
                {
                    // The oldest takes no more replies: its reply key goes with it.
                    OpenInvite evicted = openInvites[0];
                    openInvites.RemoveAt(0);
                    closed.Add(evicted.Id);
                    evicted.Code.Clear();
                }

                shownInvite = new OpenInvite(marker, code, expiresAt);
                openInvites.Add(shownInvite);
                opened = true;
                invite = new InviteView { Code = code.Text, ExpiresAt = expiresAt };
                ClearInviteAccepted();
            }
        }
        finally
        {
            // Never stored as open (refused, failed upload, an exception): no reply can use it.
            if (!opened)
            {
                code.Clear();
                if (marker.Length > 0)
                {
                    closed.Add(marker);
                }
            }

            UnlistInvites(closed);
        }

        RaiseChanged();
        return null;
    }

    /// <summary>Takes the card an invite code names from the relay and adds its owner as a Verified peer: the code's
    /// check covers the whole card, so the relay cannot swap a key or the name. A peer already known with the same
    /// keys is marked Verified and keeps its stored name. Then it queues the own card for the inviter as a sealed
    /// <c>invite-reply</c> with <see cref="InviteCode.ReplyProof"/>, so the inviter gains this instance as a peer.
    /// Returns null, or the refusal with the peer book and <c>peers.json</c> unchanged: "The invite code is not
    /// valid.", <see cref="InviteAcceptNeedsName"/>, <see cref="InviteNeedsRelay"/> (no request is sent for these
    /// three), <see cref="InviteNotFound"/>, <see cref="InviteRefused"/> (any other status of the take),
    /// <see cref="InviteMismatch"/>, the <see cref="PeerBook.Add"/> refusal, <see cref="RelayUnreachable"/> (network
    /// error or timeout only), <see cref="FolderInUse"/> or <see cref="SaveFailed"/>.
    /// <see cref="InviteReplyNotSent"/> means the inviter was added and saved but the reply could not be queued. The
    /// request runs outside the state lock, and so does the wait for the identity lock (on the thread pool while
    /// another program holds it); the reply is queued under it afterwards. On every return and exception after
    /// the code parsed, its reply key is cleared.</summary>
    public async Task<string?> AcceptInviteAsync(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        InviteCode parsed;
        try
        {
            parsed = InviteCode.Parse(code);
        }
        catch (IdentityException error)
        {
            return error.Message;
        }

        InviteCodeMade?.Invoke(parsed);
        try
        {
            return await AcceptParsedAsync(parsed);
        }
        finally
        {
            parsed.Clear();
        }
    }

    /// <summary>The rest of <see cref="AcceptInviteAsync"/> once <paramref name="parsed"/> is read; the caller clears
    /// the code in a <c>finally</c>.</summary>
    private async Task<string?> AcceptParsedAsync(InviteCode parsed)
    {
        RelayClient client;
        lock (gate)
        {
            // Checked before the take: the reply carries the own card, and a card needs a name.
            if (string.IsNullOrWhiteSpace(settings.Name))
            {
                return InviteAcceptNeedsName;
            }

            if (settings.RelayUrl is null)
            {
                return InviteNeedsRelay;
            }

            client = new RelayClient(http, new Uri(settings.RelayUrl), keys, time, nonces);
        }

        // Before the take, which uses the invite up.
        if (FolderRefusal() is { } folderRefusal)
        {
            return folderRefusal;
        }

        RelayInviteTake taken;
        try
        {
            taken = await client.TakeInviteAsync(parsed.Id, CancellationToken.None);
        }
        catch (RelayException)
        {
            return RelayUnreachable;
        }

        if (taken.Outcome == RelayTakeOutcome.Refused)
        {
            return InviteRefused;
        }

        if (taken.Outcome == RelayTakeOutcome.NotFound || taken.Card is null)
        {
            return InviteNotFound;
        }

        byte[] card = taken.Card;

        if (!parsed.Matches(card))
        {
            return InviteMismatch;
        }

        PublicIdentity peer;
        try
        {
            peer = PeerCard.Parse(Encoding.UTF8.GetString(card));
        }
        catch (IdentityException)
        {
            return InviteMismatch;
        }

        // Outside the state lock: while another program holds the identity lock, the wait runs on the thread pool.
        string? refusal = await AddVerifiedAsync(peer);
        if (refusal is not null)
        {
            return refusal;
        }

        bool queued;
        using (FolderChange change = BeginChange())
        {
            queued = change.Refusal is null && QueueInviteReply(parsed, peer);
        }

        RaiseChanged();
        return queued ? null : InviteReplyNotSent;
    }

    /// <summary>Queues the own card and its proof for <paramref name="inviter"/> (now a peer); false when the name
    /// was cleared meanwhile, the message could not be sealed or the outbox could not be saved.</summary>
    private bool QueueInviteReply(InviteCode code, PublicIdentity inviter)
    {
        if (string.IsNullOrWhiteSpace(settings.Name))
        {
            return false;
        }

        string card = PeerCard.Format(keys.Identity(settings.Name));
        byte[] payload = InviteReplyMessages.Payload(card, code.ReplyProof(Encoding.UTF8.GetBytes(card)));
        OutboxItem? item = Seal(
            ParticipantId.FromSigningKey(inviter.SigningKey), InviteReplyMessages.Kind, payload, time.GetUtcNow());
        if (item is null)
        {
            return false;
        }

        try
        {
            outbox.AddRange(held!, [item]);
            return true;
        }
        catch (Exception error) when (IsStoreError(error))
        {
            return false;
        }
    }

    /// <summary>True while at least one invite made in this run is unexpired and unused: only then is a blob from
    /// an unknown sender looked at (<see cref="UnknownInviteReply"/>). Called under the state lock.</summary>
    private bool HasOpenInvite()
    {
        DropExpiredInvites();
        return openInvites.Count > 0;
    }

    /// <summary>True when <paramref name="peer"/>'s name reads (<see cref="NameKey"/>) as the own name or as the
    /// name of a peer of <paramref name="current"/> with another signing key: any key of the sender's name equals
    /// any key of the other name. Also true, the safe way, when one of these names has no key (<see cref="NameKey"/>
    /// gave null), so such a reply is never marked Verified by itself.</summary>
    private bool ReadsAsAnother(PeerBook current, PublicIdentity peer)
    {
        string[]? keys = NameKey(peer.Name);
        string[]? own = NameKey(settings.Name);
        if (keys is null || own is null || SharesAKey(own, keys))
        {
            return true;
        }

        foreach (PublicIdentity other in current.Peers)
        {
            if (other.HasSigningKey(peer.SigningKey))
            {
                continue;
            }

            string[]? otherKeys = NameKey(other.Name);
            if (otherKeys is null || SharesAKey(otherKeys, keys))
            {
                return true;
            }
        }

        return false;
    }

    private static bool SharesAKey(string[] left, string[] right)
    {
        foreach (string key in left)
        {
            if (Array.Exists(right, other => string.Equals(other, key, StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The keys two names are compared by for the decision to mark an invite reply's sender Verified, and
    /// for nothing else; two names read alike when any key of one equals any key of the other. The first key
    /// (reading A): <see cref="SafeText.OneLine"/>, then without every invisible code point
    /// (<see cref="IsInvisible"/>: Cf, the variation selectors, the Mongolian free variation selectors, U+2800,
    /// the Hangul fillers, the reserved default-ignorables and the others listed there), every Unicode
    /// noncharacter (U+FFFE, U+FFFF and the others, which <see cref="string.Normalize()"/> may refuse) as U+FFFD,
    /// normalised to NFKC (through <see cref="nameNormalizer"/> when a test set one; so a composed and a
    /// decomposed letter, and a letter and its compatibility forms, are one), every Unicode white space a space,
    /// runs of spaces one space, and trimmed. A second key (reading B) only when the name holds a blank filler that
    /// can stand for a space (<see cref="IsBlankFiller"/>: U+2800, U+3164, U+FFA0): the same, but each of these
    /// becomes a space before NFKC instead of being dropped (U+115F and U+1160 stay dropped), so "Bob", U+2800,
    /// "Doe" reads as "BobDoe" and as "Bob Doe".
    /// Two names that differ only in these ways share a key; every other difference, letters of other scripts
    /// that look alike (homoglyphs) among them, gives other keys and stays with the fingerprint compare.
    /// Null when the name cannot be normalised in one of its readings (the normaliser threw
    /// <see cref="ArgumentException"/>): the caller then takes the safe side. The name is a peer's text, so this
    /// never throws.</summary>
    private string[]? NameKey(string name)
    {
        string line = SafeText.OneLine(name);
        string? dropped = NameReading(line, false);
        if (dropped is null)
        {
            return null;
        }

        bool filler = line.EnumerateRunes().Any(IsBlankFiller);

        if (!filler)
        {
            return [dropped];
        }

        string? spaced = NameReading(line, true);
        return spaced is null ? null : [dropped, spaced];
    }

    /// <summary>One reading of <see cref="NameKey"/> for <paramref name="line"/> (already
    /// <see cref="SafeText.OneLine"/>): with <paramref name="fillerAsSpace"/> each blank filler
    /// (<see cref="IsBlankFiller"/>) becomes a space, else it is dropped as every other invisible code point.
    /// Null when the normaliser threw <see cref="ArgumentException"/>.</summary>
    private string? NameReading(string line, bool fillerAsSpace)
    {
        // Invisible code points go first, so a letter and its combining mark with one of them in between still
        // compose; EnumerateRunes reads a lone surrogate as U+FFFD, so Normalize never sees one.
        StringBuilder visible = new();
        foreach (Rune rune in line.EnumerateRunes())
        {
            if (IsNoncharacter(rune))
            {
                visible.Append('\uFFFD');
            }
            else if (fillerAsSpace && IsBlankFiller(rune))
            {
                visible.Append(' ');
            }
            else if (!IsInvisible(rune))
            {
                visible.Append(rune.ToString());
            }
        }

        string normalised;
        try
        {
            string text = visible.ToString();
            normalised = nameNormalizer is null ? text.Normalize(NormalizationForm.FormKC) : nameNormalizer(text);
        }
        catch (ArgumentException)
        {
            return null;
        }

        StringBuilder builder = new();
        bool space = false;
        foreach (Rune rune in normalised.EnumerateRunes())
        {
            if (IsInvisible(rune))
            {
                continue;
            }

            if (Rune.IsWhiteSpace(rune))
            {
                space = builder.Length > 0;
                continue;
            }

            if (space)
            {
                builder.Append(' ');
                space = false;
            }

            builder.Append(rune.ToString());
        }

        return builder.ToString();
    }

    /// <summary>True for the blank fillers a page shows as a gap as wide as a letter, so they can stand for a
    /// space: the Braille pattern blank (U+2800) and the Hangul fillers U+3164 and U+FFA0. Not U+115F and U+1160,
    /// which stay dropped only.</summary>
    private static bool IsBlankFiller(Rune rune)
    {
        int value = rune.Value;
        return value == 0x2800 || value == 0x3164 || value == 0xFFA0;
    }

    /// <summary>True for the 66 Unicode noncharacters: U+FDD0 to U+FDEF and the last two code points of every
    /// plane (U+FFFE, U+FFFF, U+1FFFE and so on).</summary>
    private static bool IsNoncharacter(Rune rune)
    {
        int value = rune.Value;
        return (value >= 0xFDD0 && value <= 0xFDEF) || (value & 0xFFFE) == 0xFFFE;
    }

    /// <summary>True for a code point a page shows as nothing, or as a blank: the Unicode category Format (Cf: the
    /// soft hyphen, the zero-width joiners, U+061C, U+180E, U+2061 to U+2064, the tag characters and more), the
    /// combining grapheme joiner (U+034F), the Khmer inherent vowels (U+17B4, U+17B5), the Mongolian free
    /// variation selectors (U+180B to U+180F), the Hangul fillers (U+115F, U+1160, U+3164, U+FFA0), the Braille
    /// pattern blank (U+2800), the variation selectors (U+FE00 to U+FE0F, U+E0100 to U+E01EF), the reserved
    /// default-ignorables U+2065 and U+FFF0 to U+FFF8, and the whole range U+E0000 to U+E0FFF (the tag block, the
    /// variation selectors there and the reserved default-ignorables U+E0000, U+E0002 to U+E001F, U+E0080 to
    /// U+E00FF and U+E01F0 to U+E0FFF).</summary>
    private static bool IsInvisible(Rune rune)
    {
        int value = rune.Value;
        return Rune.GetUnicodeCategory(rune) == System.Globalization.UnicodeCategory.Format
            || value == 0x034F
            || value == 0x17B4 || value == 0x17B5
            || (value >= 0x180B && value <= 0x180F)
            || value == 0x115F || value == 0x1160 || value == 0x3164 || value == 0xFFA0
            || value == 0x2800
            || (value >= 0x2061 && value <= 0x2065)
            || (value >= 0xFE00 && value <= 0xFE0F)
            || (value >= 0xFFF0 && value <= 0xFFF8)
            || (value >= 0xE0000 && value <= 0xE0FFF);
    }

    private void DropExpiredInvites()
    {
        DateTimeOffset now = time.GetUtcNow();
        openInvites.RemoveAll(open =>
        {
            if (now < open.ExpiresAt)
            {
                return false;
            }

            // Expired: it takes no more replies, so its reply key goes with it.
            open.Code.Clear();
            return true;
        });
    }

    /// <summary>Clears the reply key of every open invite and takes them off the list (the app is closing).</summary>
    private void ClearOpenInvites()
    {
        List<string> ids;
        lock (gate)
        {
            ids = openInvites.Select(open => open.Id).ToList();
            foreach (OpenInvite open in openInvites)
            {
                open.Code.Clear();
            }
        }

        UnlistInvites(ids);
    }

    /// <summary>The <c>invite-reply</c> in a blob that <see cref="Envelope.Open"/> refused, when an invite is open
    /// and the blob is a well-formed message to this instance, signed with the key it names, from a sender that is
    /// in no peer book; else null (the caller keeps the refusal of <see cref="Envelope.Open"/>). Any other kind
    /// from an unknown sender is never acted on.</summary>
    private UnknownSenderMessage? UnknownInviteReply(byte[] blob)
    {
        if (!HasOpenInvite() && !OtherInviteListed())
        {
            return null;
        }

        UnknownSenderMessage unknown;
        try
        {
            unknown = envelope.OpenUnknown(keys, blob);
        }
        catch (IdentityException)
        {
            return null;
        }

        bool reply = string.Equals(unknown.Kind, InviteReplyMessages.Kind, StringComparison.Ordinal);
        return reply && book.Find(unknown.SenderKey) is null ? unknown : null;
    }

    /// <summary>Takes an <c>invite-reply</c> signed with <paramref name="senderKey"/> (a peer's key, or an unknown
    /// sender's while an invite is open): the card must parse and carry that signing key
    /// (<see cref="InviteReplyInvalid"/>), and the proof must be the one an open, unexpired invite gives for the
    /// card (<see cref="InviteReplyNoMatch"/>). Then the sender is added as a Verified peer; one already known with
    /// the same keys is marked Verified and keeps its stored name; a sender whose name reads as another peer's
    /// name, or as the own name, is not marked Verified: a new one is added Unverified, a known one keeps the flag
    /// it has (the lookalike rule of <see cref="PeerBook.Add"/>, here on <see cref="NameKey"/>, so a name that
    /// differs only in what the pages show alike is no way to a Verified lookalike). The
    /// invite is used up only when the peer was saved: a refused reply (also a <see cref="PeerBook.Add"/> refusal)
    /// leaves it open. Throws <see cref="StoreException"/> when <c>peers.json</c> could not be saved. A proof that
    /// matches no invite of this program throws <see cref="InviteOfAnotherProgramException"/> while another program on
    /// the folder has one open. Called under both locks.</summary>
    private string? ReceiveInviteReply(byte[] senderKey, byte[] payload)
    {
        InviteReplyPayload reply = InviteReplyMessages.Read(payload);
        PublicIdentity peer;
        try
        {
            peer = PeerCard.Parse(reply.Card);
        }
        catch (IdentityException)
        {
            return InviteReplyInvalid;
        }

        if (!peer.HasSigningKey(senderKey))
        {
            return InviteReplyInvalid;
        }

        DropExpiredInvites();
        byte[] card = Encoding.UTF8.GetBytes(reply.Card);
        byte[] proof = reply.Proof;
        OpenInvite? used = openInvites.FirstOrDefault(open => open.Code.ProvesReply(card, proof));
        if (used is null)
        {
            return OtherInviteListed() ? throw new InviteOfAnotherProgramException() : InviteReplyNoMatch;
        }

        string name = peer.Name;
        string? warning = null;
        Action<PeerBook> change = current =>
        {
            warning = null;
            PublicIdentity? known = current.Find(peer.SigningKey);
            if (known is not null && known.HasSealingKey(peer.SealingKey))
            {
                name = known.Name;
                // The stored name is the one the pages show. When it reads as the own name or another peer's, the
                // reply verifies nothing: the flag stays as it is, set or not.
                if (!ReadsAsAnother(current, known))
                {
                    current.SetVerified(peer.SigningKey, true);
                }
                else if (!current.IsVerified(peer.SigningKey))
                {
                    warning = InviteAcceptedUnverified;
                }

                return;
            }

            // Decided before Add puts the sender into the book.
            bool lookalike = ReadsAsAnother(current, peer);
            // Mirrors the lookalike rule of PeerBook.Add (exact name, ordinal), which clears the Verified flag of
            // such a peer: when that rule changes, this check changes with it.
            bool clears = current.Peers.Any(
                other => string.Equals(other.Name, peer.Name, StringComparison.Ordinal)
                    && current.IsVerified(other.SigningKey));
            // Refuses the own keys and a known signing or sealing key with another partner key.
            current.Add(peer);
            if (!lookalike)
            {
                current.SetVerified(peer.SigningKey, true);
                return;
            }

            warning = clears ? InviteAcceptedClearedPeer : InviteAcceptedUnverified;
        };
        string? refusal = ChangeHeld(held!, change);
        if (string.Equals(refusal, SaveFailed, StringComparison.Ordinal)
            || (refusal is not null && FolderRefusal() is not null))
        {
            throw new StoreException();
        }

        if (refusal is not null)
        {
            return refusal;
        }

        openInvites.Remove(used);
        try
        {
            inviteMarkers.Remove(held!, [used.Id]);
        }
        catch (Exception error) when (IsStoreError(error))
        {
            // The peer is saved; the entry ends by its expiry.
        }

        // Used up: its reply key goes with it.
        used.Code.Clear();
        if (ReferenceEquals(used, shownInvite))
        {
            invite = null;
            shownInvite = null;
        }

        inviteAcceptedBy = name;
        inviteAcceptedKey = peer.SigningKey;
        inviteAcceptedWarning = warning;
        return null;
    }

    private void ClearInviteAccepted()
    {
        inviteAcceptedBy = null;
        inviteAcceptedKey = null;
        inviteAcceptedWarning = null;
    }

    private Task<string?> AddVerifiedAsync(PublicIdentity peer)
    {
        return ChangePeersAsync(current =>
        {
            PublicIdentity? known = current.Find(peer.SigningKey);
            if (known is null || !known.HasSealingKey(peer.SealingKey))
            {
                // Refuses the own keys and a known signing key with another sealing key.
                current.Add(peer);
            }

            current.SetVerified(peer.SigningKey, true);
        });
    }

    /// <summary>Lists an invite this program is about to open in <c>invites.json</c>, so another program on the
    /// folder leaves its reply on the relay; the refusal, or null with its <paramref name="id"/>.</summary>
    private string? ListInvite(DateTimeOffset expiresAt, out string id)
    {
        id = "";
        using FolderChange change = BeginChange();
        if (change.Refusal is not null)
        {
            return change.Refusal;
        }

        try
        {
            id = inviteMarkers.Add(held!, expiresAt, time.GetUtcNow());
            return null;
        }
        catch (Exception error) when (IsStoreError(error))
        {
            return SaveFailed;
        }
    }

    /// <summary>Takes invites of this program off the list when the identity lock is free now; one that stays listed
    /// ends by its expiry.</summary>
    private void UnlistInvites(IReadOnlyCollection<string> ids)
    {
        if (ids.Count == 0)
        {
            return;
        }

        try
        {
            using PeerStore.PeerLock taken = peerStore.LockForChange(TimeSpan.Zero);
            lock (gate)
            {
                inviteMarkers.Remove(taken, ids);
            }
        }
        catch (Exception error) when (IsStoreError(error))
        {
            // Only delays the refusal of a reply nobody waits for.
        }
    }

    /// <summary>True while an unexpired invite of another program is listed, and for at most
    /// <see cref="InviteLifetime"/> while the list cannot be read: every invite open when that was first seen has
    /// expired by then. Called under the state lock.</summary>
    private bool OtherInviteListed()
    {
        DateTimeOffset now = time.GetUtcNow();
        try
        {
            bool listed = inviteMarkers.AnyOther(openInvites.Select(open => open.Id).ToList(), now);
            invitesUnreadableSince = null;
            return listed;
        }
        catch (Exception error) when (IsStoreError(error))
        {
            invitesUnreadableSince ??= now;
            return now < invitesUnreadableSince + InviteLifetime;
        }
    }

    /// <summary>Thrown by <see cref="ReceiveInviteReply"/> for a reply that proves no invite of this program while
    /// another program has one open: the blob stays on the relay for it.</summary>
    private sealed class InviteOfAnotherProgramException : Exception
    {
        public InviteOfAnotherProgramException()
            : base("The invite may be of another program.")
        {
        }
    }

    /// <summary>An invite that waits for its reply: the code (memory only) and when it stops working.</summary>
    private sealed class OpenInvite
    {
        public OpenInvite(string id, InviteCode code, DateTimeOffset expiresAt)
        {
            Id = id;
            Code = code;
            ExpiresAt = expiresAt;
        }

        /// <summary>Its random id in <c>invites.json</c>.</summary>
        public string Id { get; }

        public InviteCode Code { get; }

        public DateTimeOffset ExpiresAt { get; }
    }
}
