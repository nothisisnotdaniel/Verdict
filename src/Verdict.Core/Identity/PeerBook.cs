namespace Verdict.Core.Identity;

/// <summary>The peers this instance knows, in the order added. A signing key or sealing key appears at most once,
/// and never the instance's own. Each peer has a Verified flag (advisory: <see cref="Envelope"/> does not read it); a
/// new peer is Unverified. A refused add leaves the book unchanged. The book also keeps the signing key and last name
/// of every peer ever removed (<see cref="Removed"/>), for display only. Not thread-safe.</summary>
public sealed class PeerBook
{
    private readonly List<PublicIdentity> peers = [];
    private readonly List<bool> verified = [];
    private readonly List<RemovedPeer> removed = [];

    public PeerBook(PublicIdentity own)
    {
        ArgumentNullException.ThrowIfNull(own);
        Own = own;
    }

    public PublicIdentity Own { get; }

    public IReadOnlyList<PublicIdentity> Peers => peers.AsReadOnly();

    /// <summary>Every peer ever removed, in the order first removed, each signing key once. An entry stays when the
    /// peer is added again, so a key may be here and in <see cref="Peers"/>. Never a source of keys for
    /// <see cref="Envelope"/>.</summary>
    public IReadOnlyList<RemovedPeer> Removed => removed.AsReadOnly();

    /// <summary>Adds <paramref name="peer"/> Unverified. A peer whose name equals (ordinal) a known peer's name has
    /// other keys (same keys are refused), so every known peer of that name becomes Unverified too: the user compares
    /// again.</summary>
    public void Add(PublicIdentity peer)
    {
        ArgumentNullException.ThrowIfNull(peer);
        if (peer.HasSigningKey(Own.SigningKey) || peer.HasSealingKey(Own.SealingKey))
        {
            throw new IdentityException("A peer cannot use this instance's own key.");
        }

        if (peers.Any(known => known.HasSigningKey(peer.SigningKey)))
        {
            throw new IdentityException("A peer with this signing key is already added.");
        }

        if (peers.Any(known => known.HasSealingKey(peer.SealingKey)))
        {
            throw new IdentityException("A peer with this sealing key is already added.");
        }

        for (int index = 0; index < peers.Count; index++)
        {
            if (string.Equals(peers[index].Name, peer.Name, StringComparison.Ordinal))
            {
                verified[index] = false;
            }
        }

        peers.Add(peer);
        verified.Add(false);
    }

    /// <summary>Removes the peer with this signing key and keeps its key and name in <see cref="Removed"/> (an earlier
    /// entry gets the name of now); throws <see cref="IdentityException"/> "The peer is not known." (nothing changes)
    /// when no peer has it.</summary>
    public void Remove(ReadOnlySpan<byte> signingKey)
    {
        int index = IndexOf(signingKey);
        if (index < 0)
        {
            throw new IdentityException("The peer is not known.");
        }

        RemovedPeer entry = new(peers[index].SigningKey, peers[index].Name);
        peers.RemoveAt(index);
        verified.RemoveAt(index);
        int kept = removed.FindIndex(known => known.HasSigningKey(entry.SigningKey));
        if (kept < 0)
        {
            removed.Add(entry);
        }
        else
        {
            removed[kept] = entry;
        }
    }

    /// <summary>Puts a stored entry back into <see cref="Removed"/> (<c>peers.json</c> is loaded); throws
    /// <see cref="IdentityException"/> (nothing changes) for the own key and for a key that has an entry.</summary>
    public void RestoreRemoved(RemovedPeer entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.HasSigningKey(Own.SigningKey) || FindRemoved(entry.SigningKey) is not null)
        {
            throw new IdentityException("The peer file is not valid.");
        }

        removed.Add(entry);
    }

    /// <summary>The entry of the peer with this signing key in <see cref="Removed"/>, also when it was added again,
    /// or null.</summary>
    public RemovedPeer? FindRemoved(ReadOnlySpan<byte> signingKey)
    {
        foreach (RemovedPeer entry in removed)
        {
            if (entry.HasSigningKey(signingKey))
            {
                return entry;
            }
        }

        return null;
    }

    /// <summary>True when the peer with this signing key is known and marked Verified.</summary>
    public bool IsVerified(ReadOnlySpan<byte> signingKey)
    {
        int index = IndexOf(signingKey);
        return index >= 0 && verified[index];
    }

    /// <summary>Marks the peer with this signing key Verified or Unverified; throws <see cref="IdentityException"/>
    /// "The peer is not known." (nothing changes) when no peer has it.</summary>
    public void SetVerified(ReadOnlySpan<byte> signingKey, bool value)
    {
        int index = IndexOf(signingKey);
        if (index < 0)
        {
            throw new IdentityException("The peer is not known.");
        }

        verified[index] = value;
    }

    /// <summary>The peer with this signing key, or null; never a removed one.</summary>
    public PublicIdentity? Find(ReadOnlySpan<byte> signingKey)
    {
        foreach (PublicIdentity peer in peers)
        {
            if (peer.HasSigningKey(signingKey))
            {
                return peer;
            }
        }

        return null;
    }

    private int IndexOf(ReadOnlySpan<byte> signingKey)
    {
        for (int index = 0; index < peers.Count; index++)
        {
            if (peers[index].HasSigningKey(signingKey))
            {
                return index;
            }
        }

        return -1;
    }
}
