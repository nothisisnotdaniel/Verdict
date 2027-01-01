using Verdict.Core.Identity;

namespace Verdict.Core.Outputs;

/// <summary>The display-name lookup for <see cref="AdrDocument.Render"/>: who a participant id is in the peer
/// book. Names are untrusted peer text, returned as stored; the ADR cleans them.</summary>
public static class ParticipantNames
{
    /// <summary>
    /// A lookup that gives <paramref name="ownName"/> (null when it is null or blank) for the own id
    /// (<see cref="ParticipantId.FromSigningKey"/> of <see cref="PeerBook.Own"/>), a peer's
    /// <see cref="PublicIdentity.Name"/> for that peer's id, the kept name for a removed peer's
    /// (<see cref="PeerBook.Removed"/>) and null for any other id. It reads the book on each call, so a renamed peer
    /// gives its new name.
    /// </summary>
    public static Func<ParticipantId, string?> From(PeerBook book, string? ownName)
    {
        ArgumentNullException.ThrowIfNull(book);
        ParticipantId own = ParticipantId.FromSigningKey(book.Own.SigningKey);
        string? ownShown = string.IsNullOrWhiteSpace(ownName) ? null : ownName;
        return id =>
        {
            ArgumentNullException.ThrowIfNull(id);
            if (id == own)
            {
                return ownShown;
            }

            foreach (PublicIdentity peer in book.Peers)
            {
                if (ParticipantId.FromSigningKey(peer.SigningKey) == id)
                {
                    return peer.Name;
                }
            }

            foreach (RemovedPeer removed in book.Removed)
            {
                if (ParticipantId.FromSigningKey(removed.SigningKey) == id)
                {
                    return removed.Name;
                }
            }

            return null;
        };
    }
}
