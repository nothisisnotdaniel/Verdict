namespace Verdict.Core.Identity;

/// <summary>The peers this instance knows, in the order added. A signing key or sealing key appears at most once,
/// and never the instance's own. A refused add leaves the book unchanged. Not thread-safe.</summary>
public sealed class PeerBook
{
    private readonly List<PublicIdentity> peers = [];

    public PeerBook(PublicIdentity own)
    {
        ArgumentNullException.ThrowIfNull(own);
        Own = own;
    }

    public PublicIdentity Own { get; }

    public IReadOnlyList<PublicIdentity> Peers => peers.AsReadOnly();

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

        peers.Add(peer);
    }

    /// <summary>The peer with this signing key, or null.</summary>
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
}
