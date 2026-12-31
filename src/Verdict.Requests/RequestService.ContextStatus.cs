using Verdict.Core;
using Verdict.Core.Intake;
using Verdict.Identity;

namespace Verdict.Requests;

/// <summary>The status files Context reads (docs/context-status.md): one per request or draft of this instance that
/// came from Context, written after the request file was saved.</summary>
public sealed partial class RequestService
{
    // Null when the host switched the status files off.
    private readonly ContextStatusFolder? contextStatusFolder;

    // The drafts from Context discarded since start whose "discarded" file is not written yet, by request id.
    // Read and written under gate.
    private readonly Dictionary<string, ContextSource> discardedDrafts = new(StringComparer.Ordinal);

    // What the status files hold, by request id; null until the folder could be read. Read and written under gate.
    private Dictionary<string, QuestionStatus>? contextStatuses;

    /// <summary>Remembers the drafts from Context that <paramref name="next"/> no longer holds. Called inside the
    /// lock, before <paramref name="next"/> replaces the request list.</summary>
    private void NoteDiscardedDrafts(List<StoredRequest> next)
    {
        if (contextStatusFolder is null)
        {
            return;
        }

        foreach (StoredRequest stored in requests)
        {
            if (stored.Record.Status == RequestStatus.Draft
                && stored.Record.Asker == own
                && stored.Record.ContextSource is { } source
                && !next.Any(entry => entry.Record.Asker == own
                    && string.Equals(entry.Record.Id, stored.Record.Id, StringComparison.Ordinal)))
            {
                discardedDrafts[stored.Record.Id] = source;
            }
        }
    }

    /// <summary>Writes every status file that is missing or says something else than the request list, and turns the
    /// <c>draft</c> file of a request that is no longer stored into <c>discarded</c>. A file that cannot be written
    /// changes nothing else and is tried again on the next call. Called inside the lock (or by the
    /// constructor).</summary>
    private void UpdateContextStatus()
    {
        if (contextStatusFolder is null)
        {
            return;
        }

        if (contextStatuses is null)
        {
            if (contextStatusFolder.ReadAll() is not { } found)
            {
                return;
            }

            contextStatuses = found.ToDictionary(status => status.Request, StringComparer.Ordinal);
        }

        DateTimeOffset now = time.GetUtcNow();
        List<RequestRecord> mine = requests
            .Where(stored => stored.Record.Asker == own)
            .Select(stored => stored.Record)
            .ToList();
        foreach (RequestRecord record in mine)
        {
            if (QuestionStatuses.Of(record, mine, now) is { } status)
            {
                WriteContextStatus(contextStatusFolder, contextStatuses, status);
            }
        }

        HashSet<string> stored = mine.Select(record => record.Id).ToHashSet(StringComparer.Ordinal);
        foreach (QuestionStatus left in contextStatuses.Values.ToList())
        {
            if (left.State == QuestionState.Draft && !stored.Contains(left.Request))
            {
                discardedDrafts[left.Request] = left.Source;
            }
        }

        foreach ((string request, ContextSource source) in discardedDrafts.ToList())
        {
            if (WriteContextStatus(
                contextStatusFolder, contextStatuses, QuestionStatuses.Discarded(source, request, now)))
            {
                discardedDrafts.Remove(request);
            }
        }
    }

    /// <summary>True when the file holds <paramref name="status"/>, written now or before.</summary>
    private static bool WriteContextStatus(
        ContextStatusFolder folder, Dictionary<string, QuestionStatus> known, QuestionStatus status)
    {
        if (known.TryGetValue(status.Request, out QuestionStatus? old) && old.SaysTheSameAs(status))
        {
            return true;
        }

        if (!folder.Write(status))
        {
            return false;
        }

        known[status.Request] = status;
        return true;
    }
}
