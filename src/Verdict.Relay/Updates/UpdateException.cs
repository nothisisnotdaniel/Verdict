namespace Verdict.Relay.Updates;

/// <summary>An update that cannot go on. The message is one of the fixed reasons below and is logged as
/// <c>Update failed: &lt;reason&gt;; keeping &lt;v&gt;.</c>; it never holds a URL, a header or server text.</summary>
internal sealed class UpdateException : Exception
{
    public const string NetworkError = "network error";
    public const string NotSuccess = "GitHub did not answer with success";
    public const string NotHttps = "a download left HTTPS";
    public const string UnreadableList = "the release list cannot be read";
    public const string ListTooLarge = "the release list is too large";
    public const string NoArchive = "the release has no relay archive for this runtime";
    public const string NoSums = "the release has no SHA256SUMS";
    public const string SumsTooLarge = "SHA256SUMS is too large";
    public const string NoSumLine = "SHA256SUMS has no line for the archive";
    public const string TwoSumLines = "SHA256SUMS has more than one line for the archive";
    public const string HashMismatch = "the archive does not match SHA256SUMS";
    public const string ArchiveTooLarge = "the archive is too large";
    public const string UnreadableArchive = "the archive cannot be read";
    public const string NoExecutable = "the archive holds no relay executable";
    public const string NotWritable = "the executable folder is not writable";
    public const string NotReplaced = "the executable cannot be replaced";

    /// <summary>The new executable could not take the old one's place and the old one could not be moved back: the
    /// relay keeps running, but the next start needs <c>verdict-relay.previous[.exe]</c> renamed by hand.</summary>
    public const string OnlyPrevious =
        "the executable cannot be replaced or put back; it is only at verdict-relay.previous, rename it by hand";

    /// <summary><see cref="OnlyPrevious"/> when the older rollback copy was kept as
    /// <c>verdict-relay.older[.exe]</c> (job 1007).</summary>
    public const string OnlyPreviousOlderKept =
        OnlyPrevious + "; the older copy is at verdict-relay.older";

    public const string NotSaved = "the update files cannot be written";
    public const string Unexpected = "an unexpected error";

    public UpdateException(string reason)
        : base(reason)
    {
    }

    public UpdateException(string reason, Exception inner)
        : base(reason, inner)
    {
    }
}
