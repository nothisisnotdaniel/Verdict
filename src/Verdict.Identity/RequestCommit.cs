using System.Security.Cryptography;
using System.Text.Json;
using Verdict.Core.Identity;
using Verdict.Core.Messages;
using Verdict.Core.Relay;
using Verdict.Native;

namespace Verdict.Identity;

/// <summary>Saves requests and the messages they send as one step (docs/identity.md, "Two apps, one folder"). Under
/// the identity lock it writes <c>commit.json</c> (the new outbox items and the SHA-256 of the new
/// <c>requests.json</c>), saves <c>requests.json</c>, adds the items to <c>outbox.json</c> and deletes
/// <c>commit.json</c>. A program that ends in between leaves <c>commit.json</c>, and whoever takes the lock next calls
/// <see cref="Finish"/>.</summary>
public sealed class RequestCommit
{
    public const string FileName = "commit.json";

    /// <summary>Room for the items of one change, each with a full-size blob.</summary>
    private const long MaxFileBytes = 96L * 1024 * 1024;

    private readonly JsonFile file;
    private readonly string path;
    private readonly RequestStore requests;
    private readonly FileOutboxStore outbox;

    public RequestCommit(string folder, RequestStore requests, FileOutboxStore outbox)
        : this(folder, requests, outbox, NativeFile.EffectiveUser(), NativePlatform.Current)
    {
    }

    internal RequestCommit(
        string folder, RequestStore requests, FileOutboxStore outbox, uint? owner, NativePlatform platform)
    {
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(outbox);
        file = new JsonFile(folder, FileName, "The commit file", MaxFileBytes, owner, platform);
        path = Path.Combine(folder, FileName);
        this.requests = requests;
        this.outbox = outbox;
    }

    /// <summary>What a test does after each step, for example throw to stop there as a crash would.</summary>
    internal Action<CommitStep>? AfterStep { get; set; }

    /// <summary>True when a commit is under way or was left by a program that ended.</summary>
    public bool Pending => OwnerOnlyFile.Exists(path);

    /// <summary>Saves <paramref name="next"/> and adds <paramref name="items"/> to the outbox, or neither. Throws as
    /// <see cref="RequestStore.Save(IReadOnlyList{StoredRequest}, long)"/> does; <paramref name="maxBytes"/> null
    /// means the file cap alone.</summary>
    public void Save(
        PeerStore.PeerLock held, IReadOnlyList<StoredRequest> next, IReadOnlyList<OutboxItem> items, long? maxBytes)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(items);
        IdentityLock taken = file.LockOf(held);
        byte[] bytes = RequestStore.Serialize(next, maxBytes);
        if (items.Count == 0)
        {
            requests.Write(taken, bytes);
            return;
        }

        byte[]? before = requests.CurrentBytes();
        file.Write(taken, Write(SHA256.HashData(bytes), items));
        AfterStep?.Invoke(CommitStep.JournalWritten);
        try
        {
            requests.Write(taken, bytes);
        }
        catch
        {
            file.Delete();
            throw;
        }

        AfterStep?.Invoke(CommitStep.RequestsSaved);
        try
        {
            outbox.AddRange(held, items);
        }
        catch
        {
            // This program goes on, so it takes the change back; should that fail too, Finish completes it.
            requests.Restore(taken, before);
            file.Delete();
            throw;
        }

        AfterStep?.Invoke(CommitStep.OutboxSaved);
        DeleteQuietly();
    }

    /// <summary>Finishes the commit another program left, if any: when <c>requests.json</c> is the one it was saving,
    /// the items that are not in <c>outbox.json</c> are added; otherwise nothing of it was saved and it is dropped.
    /// Throws <see cref="IdentityException"/> for a <c>commit.json</c> that is not valid or not a regular owner-only
    /// file.</summary>
    public void Finish(PeerStore.PeerLock held)
    {
        IdentityLock taken = file.LockOf(held);
        byte[]? bytes = file.ReadOrNull();
        if (bytes is null)
        {
            return;
        }

        (byte[] hash, List<OutboxItem> items) = Parse(bytes);
        byte[]? saved = requests.CurrentBytes();
        if (saved is not null && SHA256.HashData(saved).AsSpan().SequenceEqual(hash))
        {
            outbox.AddMissing(taken, items);
        }

        file.Delete();
    }

    private void DeleteQuietly()
    {
        try
        {
            file.Delete();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Both files are saved; the next holder finds every item there and deletes it.
        }
    }

    private static byte[] Write(byte[] hash, IReadOnlyList<OutboxItem> items)
    {
        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteString("requests", Convert.ToHexStringLower(hash));
            FileOutboxStore.WriteItems(writer, items);
            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }

    private (byte[] Hash, List<OutboxItem> Items) Parse(byte[] bytes)
    {
        string error = file.Invalid;
        try
        {
            return StrictJson.Parse(bytes, error, root =>
            {
                StrictJson json = StrictJson.Object(root, error, "version", "requests", "items");
                string hash = json.String("requests");
                if (json.Long("version") != 1 || hash.Length != SHA256.HashSizeInBytes * 2)
                {
                    throw new IdentityException(error);
                }

                return (Convert.FromHexString(hash), FileOutboxStore.ReadItems(json, error));
            });
        }
        catch (Exception refused) when (refused is IdentityException or FormatException)
        {
            throw new IdentityException(error);
        }
    }
}

/// <summary>The steps of <see cref="RequestCommit.Save"/>, in order.</summary>
internal enum CommitStep
{
    JournalWritten,
    RequestsSaved,
    OutboxSaved,
}
