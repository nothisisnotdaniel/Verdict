using System.Text;
using Verdict.Core.Identity;
using Verdict.Core.Relay;

namespace Verdict.Desktop;

/// <summary>One-time invite codes (docs/desktop.md, "Invite codes"): the inviter parks its card on the relay and
/// shares a short code; the invitee takes the card with it and gets the inviter as a Verified peer.</summary>
internal sealed partial class VerdictApp
{
    public const string InviteNeedsName = "Set your name before you make an invite.";
    public const string InviteNeedsRelay = "Set a relay before you use invites.";
    public const string InviteRelayFull = "The relay takes no more invites right now.";
    public const string InviteNotOffered = "The relay does not offer invites.";
    public const string RelayUnreachable = "The relay could not be reached.";
    public const string InviteNotFound = "The invite was not found: it is used up or has expired.";
    public const string InviteMismatch = "The invite does not match its code.";

    /// <summary>How long an invite works; the relay keeps the card as long (docs/relay.md, "Invites").</summary>
    public static readonly TimeSpan InviteLifetime = TimeSpan.FromMinutes(60);

    // Memory only: the code is never written to the data folder.
    private InviteView? invite;

    /// <summary>The invite made last, or null when none was made in this run or the clock reached its
    /// expiry.</summary>
    public InviteView? Invite
    {
        get
        {
            lock (gate)
            {
                if (invite is not null && time.GetUtcNow() >= invite.ExpiresAt)
                {
                    invite = null;
                }

                return invite;
            }
        }
    }

    /// <summary>Uploads the own card under a new random id and sets <see cref="Invite"/>. Returns null, or the
    /// refusal: <see cref="InviteNeedsName"/> and <see cref="InviteNeedsRelay"/> (nothing is uploaded),
    /// <see cref="InviteRelayFull"/>, <see cref="InviteNotOffered"/> or <see cref="RelayUnreachable"/>. The request
    /// runs outside the state lock.</summary>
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
            invite = new InviteView { Code = code.Text, ExpiresAt = expiresAt };
        }

        RaiseChanged();
        return null;
    }

    /// <summary>Takes the card an invite code names from the relay and adds its owner as a Verified peer: the code's
    /// check covers the whole card, so the relay cannot swap a key or the name. A peer already known with the same
    /// keys is marked Verified and keeps its stored name. Returns null, or the refusal with the peer book and
    /// <c>peers.json</c> unchanged: "The invite code is not valid." (no request is sent),
    /// <see cref="InviteNeedsRelay"/>, <see cref="InviteNotFound"/>, <see cref="InviteMismatch"/>, the
    /// <see cref="PeerBook.Add"/> refusal, <see cref="RelayUnreachable"/> or <see cref="SaveFailed"/>. The request
    /// runs outside the state lock.</summary>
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

        RelayClient client;
        lock (gate)
        {
            if (settings.RelayUrl is null)
            {
                return InviteNeedsRelay;
            }

            client = new RelayClient(http, new Uri(settings.RelayUrl), keys, time, nonces);
        }

        byte[]? card;
        try
        {
            card = await client.TakeInviteAsync(parsed.Id, CancellationToken.None);
        }
        catch (RelayException)
        {
            return RelayUnreachable;
        }

        if (card is null)
        {
            return InviteNotFound;
        }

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

        string? refusal = AddVerified(peer);
        if (refusal is null)
        {
            RaiseChanged();
        }

        return refusal;
    }

    private string? AddVerified(PublicIdentity peer)
    {
        lock (gate)
        {
            PublicIdentity? known = book.Find(peer.SigningKey);
            try
            {
                if (known is null || !known.HasSealingKey(peer.SealingKey))
                {
                    // Refuses the own keys and a known signing key with another sealing key.
                    book.Add(peer);
                }

                book.SetVerified(peer.SigningKey, true);
            }
            catch (IdentityException error)
            {
                return error.Message;
            }

            try
            {
                peerStore.Save(book);
            }
            catch (Exception error) when (IsStoreError(error))
            {
                book = peerStore.Load(OwnIdentity(settings.Name));
                return SaveFailed;
            }
        }

        return null;
    }
}
