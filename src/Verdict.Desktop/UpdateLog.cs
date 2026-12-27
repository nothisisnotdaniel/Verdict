using System.Globalization;
using Verdict.Identity;

namespace Verdict.Desktop;

/// <summary>The update log (docs/update.md): each outcome appends <c>yyyy-MM-ddTHH:mm:ssZ &lt;version&gt;
/// &lt;text&gt;</c> to <c>&lt;data&gt;/update.log</c>, owner-only, keeping the newest <see cref="MaxLines"/> lines
/// (<see cref="OwnerOnlyLog"/>). A linked or non-regular file is left alone. <see cref="Write"/> never
/// throws.</summary>
internal sealed class UpdateLog
{
    public const string FileName = "update.log";

    public const int MaxLines = 100;

    /// <summary>A longer file is started over (100 lines stay far below it).</summary>
    private const long MaxBytes = 256 * 1024;

    private readonly OwnerOnlyLog log;

    public UpdateLog(string folder)
    {
        log = new OwnerOnlyLog(folder, FileName, MaxLines, MaxBytes);
    }

    /// <summary>The line written for <paramref name="outcome"/>.</summary>
    public static string Line(UpdateOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        string at = outcome.Utc.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        return at + " " + UpdateChannels.ShownVersion(outcome.Version) + " " + outcome.Text;
    }

    public void Write(UpdateOutcome outcome)
    {
        try
        {
            log.Append(Line(outcome));
        }
        catch (Exception)
        {
            // The update log is best effort: a failed write never stops the loop or the app.
        }
    }
}
