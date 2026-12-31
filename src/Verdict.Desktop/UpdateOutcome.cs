using System.Text.RegularExpressions;
using Verdict.Core;

namespace Verdict.Desktop;

/// <summary>What one update check ended with (docs/update.md).</summary>
internal enum UpdateResultKind
{
    /// <summary>This copy was not installed by the installer, so nothing was checked.</summary>
    NotInstalled,

    /// <summary>The feed had no newer version.</summary>
    NoNewer,

    /// <summary>A newer version was downloaded; it is put in place once the app has closed.</summary>
    Downloaded,

    /// <summary>A step threw; the next interval tries again.</summary>
    Failed,
}

/// <summary>The outcome of one update check: when it ended (UTC), the running version, the result, the version
/// found and, for a failure, <c>&lt;short type name&gt;: &lt;message&gt;</c> on one line with at most
/// <see cref="MaxMessage"/> characters of message, never a stack trace and never a URL's query or fragment.</summary>
internal sealed class UpdateOutcome
{
    /// <summary>A failure keeps at most this many characters of the exception's message.</summary>
    public const int MaxMessage = 200;

    /// <summary>The most of a raw message <see cref="OneLine"/> looks at, so its regexes run on a bounded input.</summary>
    public const int MaxRawMessage = 4096;

    // An http(s) address up to its query or fragment, which is dropped (it may hold a token).
    private static readonly Regex UrlTail = new(
        @"(https?://[^\s?#]*)[?#]\S*",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        TimeSpan.FromSeconds(1));

    // The user name and password of an http(s) address, which are dropped as well.
    private static readonly Regex UrlUser = new(
        @"(https?://)[^/@\s]+@",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        TimeSpan.FromSeconds(1));

    public UpdateOutcome(DateTimeOffset utc, string version, UpdateResultKind kind, string? newVersion, string? error)
    {
        Utc = utc;
        Version = version;
        Kind = kind;
        NewVersion = newVersion;
        Error = error;
    }

    public DateTimeOffset Utc { get; }

    /// <summary>The running version (as built, with any <c>+&lt;commit&gt;</c>).</summary>
    public string Version { get; }

    public UpdateResultKind Kind { get; }

    public string? NewVersion { get; }

    public string? Error { get; }

    /// <summary>The outcome as a short line for the log and Settings.</summary>
    public string Text => Kind switch
    {
        UpdateResultKind.NotInstalled => "not installed",
        UpdateResultKind.NoNewer => "no newer version",
        UpdateResultKind.Downloaded =>
            "downloaded " + SafeText.OneLine(NewVersion ?? "a newer version") + ", applies on restart",
        _ => "failed: " + (Error ?? "unknown error"),
    };

    /// <summary><see cref="Text"/> in the language of <paramref name="texts"/>, for Settings; the log keeps the
    /// English <see cref="Text"/>. A failure's error (an exception's type and message) is shown as it is.</summary>
    public string Label(Texts texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        return Kind switch
        {
            UpdateResultKind.NotInstalled => texts.Get("UpdateNotInstalled"),
            UpdateResultKind.NoNewer => texts.Get("UpdateNoNewer"),
            UpdateResultKind.Downloaded => NewVersion is null
                ? texts.Get("UpdateDownloadedNewer")
                : texts.Format("UpdateDownloaded", SafeText.OneLine(NewVersion)),
            _ => texts.Format("UpdateFailed", Error ?? texts.Get("UpdateUnknownError")),
        };
    }

    /// <summary>The failed outcome for <paramref name="error"/>: its short type name and its message, one line,
    /// cleaned and cut.</summary>
    public static UpdateOutcome Failure(DateTimeOffset utc, string version, Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        string type;
        string message;
        try
        {
            type = error.GetType().Name;
            message = error.Message ?? "";
        }
        catch (Exception)
        {
            type = "Exception";
            message = "";
        }

        message = OneLine(message);
        if (message.Length > MaxMessage)
        {
            message = message[..MaxMessage];
        }

        return new UpdateOutcome(utc, version, UpdateResultKind.Failed, null, type + ": " + message);
    }

    /// <summary>The first <see cref="MaxRawMessage"/> characters of <paramref name="raw"/> on one line: line breaks
    /// and tabs become spaces, other control characters a placeholder (<see cref="SafeText.OneLine"/>), and any
    /// http(s) address loses its user name, password, query and fragment. Should a regex still time out, the text is
    /// empty rather than uncleaned.</summary>
    public static string OneLine(string raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        string bounded = raw.Length > MaxRawMessage ? raw[..MaxRawMessage] : raw;
        string line = SafeText.OneLine(bounded.Replace('\r', ' ').Replace('\t', ' '));
        try
        {
            return UrlTail.Replace(UrlUser.Replace(line, "$1"), "$1");
        }
        catch (RegexMatchTimeoutException)
        {
            return "";
        }
    }
}
