using Verdict.Core.Outputs;

namespace Verdict.Outputs;

/// <summary>
/// Hands each decision to Context: writes <c>&lt;folder&gt;/&lt;publication-id&gt;.json</c> (the request id for
/// round 1, <c>&lt;request-id&gt;@&lt;N&gt;</c> for round N of 2 or more; the <see cref="DecisionJson"/>
/// text) through a new temp file in the folder that is moved to that name without overwriting. A file or link
/// already at that name counts as published, so publishing again writes nothing. On macOS and Linux a missing folder
/// is created 0700 and each file 0600. Context reads the folder; Verdict never edits Context's notes. Behaviour:
/// docs/outputs.md.
/// </summary>
public sealed class ContextDropChannel : IOutputChannel
{
    public const string BadRequestId = "The request id cannot be used as a file name.";
    public const string FolderNotWritten = "The Context folder could not be written.";

    private readonly ContextChannelConfig config;

    public ContextDropChannel(ContextChannelConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        this.config = config;
    }

    public string Name => config.Name;

    public async Task<PublishResult> PublishAsync(DecisionRecord record, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (!IsUsableFileName(record.PublicationId))
        {
            return PublishResult.Failed(BadRequestId);
        }

        string folder = Path.GetFullPath(config.Folder);
        string target = Path.Combine(folder, record.PublicationId + ".json");
        if (Taken(target))
        {
            return PublishResult.Published;
        }

        string temp = Path.Combine(folder, record.PublicationId + "." + Path.GetRandomFileName() + ".tmp");
        try
        {
            FileStreamOptions options = new() { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(folder);
            }
            else
            {
                // Only the user: a missing folder is created 0700 and each decision file 0600.
                Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite
                    | UnixFileMode.UserExecute);
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            await using (FileStream stream = new(temp, options))
            {
                await stream.WriteAsync(DecisionJson.Write(record), cancel);
                await stream.FlushAsync(cancel);
            }

            File.Move(temp, target, overwrite: false);
            return PublishResult.Published;
        }
        catch (IOException) when (Taken(target))
        {
            return PublishResult.Published;
        }
        catch (IOException)
        {
            return PublishResult.RetryLater(FolderNotWritten);
        }
        catch (UnauthorizedAccessException)
        {
            return PublishResult.RetryLater(FolderNotWritten);
        }
        finally
        {
            DeleteQuietly(temp);
        }
    }

    /// <summary><see cref="AdrDocument.IsUsablePublicationId"/>, and on Windows no ':' (it names a file stream
    /// there; '@' is allowed on every system).</summary>
    private static bool IsUsableFileName(string publicationId)
    {
        return AdrDocument.IsUsablePublicationId(publicationId)
            && !(OperatingSystem.IsWindows() && publicationId.Contains(':'));
    }

    /// <summary>True when a file or a link (even a dangling one) is at the path.</summary>
    private static bool Taken(string path)
    {
        FileInfo file = new(path);
        return file.Exists || file.LinkTarget is not null;
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Nothing more to do: the folder cannot be written.
        }
        catch (UnauthorizedAccessException)
        {
            // As above.
        }
    }
}
