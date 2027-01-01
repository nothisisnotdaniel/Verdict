using System.Net;
using System.Text;
using System.Text.Json;

namespace RequestHost;

/// <summary>A relay in memory: it keeps the posted blobs per mailbox, lists them and deletes them. It checks no
/// signature, because the services check every message themselves.</summary>
internal sealed class MemoryRelay : HttpMessageHandler
{
    private readonly Dictionary<string, List<StoredBlob>> mailboxes = [];
    private TaskCompletionSource? fetchHeld;
    private int posted;

    /// <summary>How many blobs were posted since the start.</summary>
    public int Posted => posted;

    /// <summary>How many blobs wait in the mailbox of <paramref name="id"/>.</summary>
    public int Waiting(string id)
    {
        return Mailbox(id).Count;
    }

    /// <summary>From now on no fetch is answered; the task ends when the first one waits.</summary>
    public Task HoldFetches()
    {
        fetchHeld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return fetchHeld.Task;
    }

    /// <summary>Changes one byte in the middle of the newest blob for <paramref name="id"/>.</summary>
    public void ChangeAByte(string id)
    {
        byte[] blob = Mailbox(id)[^1].Blob;
        blob[blob.Length / 2] ^= 1;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        // /mailboxes/<id> or /mailboxes/<id>/messages/<message>
        string[] path = request.RequestUri!.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (path.Length < 2 || path[0] != "mailboxes")
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        List<StoredBlob> mailbox = Mailbox(path[1]);
        if (request.Method == HttpMethod.Post)
        {
            posted++;
            StoredBlob stored = new("m" + posted, await request.Content!.ReadAsByteArrayAsync(cancel));
            mailbox.Add(stored);
            return Json(HttpStatusCode.Created, JsonSerializer.Serialize(new { id = stored.Id }));
        }

        if (request.Method == HttpMethod.Get)
        {
            if (fetchHeld is not null)
            {
                fetchHeld.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancel);
            }

            return Json(HttpStatusCode.OK, JsonSerializer.Serialize(
                mailbox.Select(stored => new
                {
                    id = stored.Id,
                    receivedAt = "2026-03-02T09:00:00Z",
                    blob = stored.Blob,
                })));
        }

        bool deleted = mailbox.RemoveAll(stored => stored.Id == path[^1]) > 0;
        return new HttpResponseMessage(deleted ? HttpStatusCode.NoContent : HttpStatusCode.NotFound);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string text)
    {
        return new HttpResponseMessage(status)
        {
            Content = new StringContent(text, Encoding.UTF8, "application/json"),
        };
    }

    private List<StoredBlob> Mailbox(string id)
    {
        if (!mailboxes.TryGetValue(id, out List<StoredBlob>? mailbox))
        {
            mailbox = [];
            mailboxes[id] = mailbox;
        }

        return mailbox;
    }

    private sealed class StoredBlob
    {
        public StoredBlob(string id, byte[] blob)
        {
            Id = id;
            Blob = blob;
        }

        public string Id { get; }

        public byte[] Blob { get; }
    }
}
