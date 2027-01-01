namespace Verdict.Identity;

/// <summary>Size and write time of a file; the default value when there is none.</summary>
internal readonly record struct FileStamp(bool Exists, long Size, DateTime Written)
{
    public static FileStamp Of(string path)
    {
        try
        {
            FileInfo file = new(path);
            return file.Exists ? new FileStamp(true, file.Length, file.LastWriteTimeUtc) : default;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return default;
        }
    }
}
