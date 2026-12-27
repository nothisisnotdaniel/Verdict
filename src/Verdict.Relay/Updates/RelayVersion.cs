using System.Globalization;
using System.Text.RegularExpressions;

namespace Verdict.Relay.Updates;

/// <summary>The update channel a relay follows (docs/relay.md, "Updates"), as the desktop's (docs/update.md).</summary>
internal enum UpdateChannel
{
    Release,
    Develop,
}

/// <summary>A SemVer 2.0 version (build metadata dropped), compared by SemVer precedence.</summary>
internal sealed class RelayVersion : IComparable<RelayVersion>
{
    /// <summary>The version of a local build (<c>Verdict.Relay.csproj</c>); a release build's <c>-p:Version</c>
    /// replaces it.</summary>
    public const string DevelopmentVersion = "0.0.0-local";

    // ASCII only; numbers without leading zeros, as SemVer 2.0.
    private static readonly Regex Pattern = new(
        @"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?\z",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    private readonly long major;
    private readonly long minor;
    private readonly long patch;
    private readonly string[] prerelease;

    private RelayVersion(long major, long minor, long patch, string[] prerelease, string text)
    {
        this.major = major;
        this.minor = minor;
        this.patch = patch;
        this.prerelease = prerelease;
        Text = text;
    }

    /// <summary>The version as written, without build metadata (for example <c>1.3.0-develop.5</c>).</summary>
    public string Text { get; }

    public bool IsPrerelease => prerelease.Length > 0;

    /// <summary>The version without the SDK's <c>+&lt;commit&gt;</c> part.</summary>
    public static string Core(string version)
    {
        int plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus >= 0 ? version[..plus] : version;
    }

    /// <summary>The version of <paramref name="text"/> after <see cref="Core"/>; null when it is not SemVer.</summary>
    public static RelayVersion? Parse(string? text)
    {
        if (text is null)
        {
            return null;
        }

        string core = Core(text);
        Match match = Pattern.Match(core);
        if (!match.Success
            || !long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long major)
            || !long.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long minor)
            || !long.TryParse(match.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long patch))
        {
            return null;
        }

        string[] labels = match.Groups[4].Success ? match.Groups[4].Value.Split('.') : [];
        return new RelayVersion(major, minor, patch, labels, core);
    }

    /// <summary>The build's channel: <see cref="UpdateChannel.Develop"/> for a version whose core carries a SemVer
    /// prerelease label, <see cref="UpdateChannel.Release"/> otherwise (as the desktop's
    /// <c>UpdateChannels.OfBuild</c>).</summary>
    public static UpdateChannel ChannelOf(string? version)
    {
        RelayVersion? parsed = Parse(version);
        return parsed is not null && parsed.IsPrerelease ? UpdateChannel.Develop : UpdateChannel.Release;
    }

    /// <summary>The setting's name of a channel: <c>release</c> or <c>develop</c>.</summary>
    public static string Name(UpdateChannel channel)
    {
        return channel == UpdateChannel.Develop ? "develop" : "release";
    }

    public int CompareTo(RelayVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        int numbers = major != other.major ? major.CompareTo(other.major)
            : minor != other.minor ? minor.CompareTo(other.minor)
            : patch.CompareTo(other.patch);
        if (numbers != 0)
        {
            return numbers;
        }

        // A version without a prerelease label is above every prerelease of the same numbers.
        if (prerelease.Length == 0 || other.prerelease.Length == 0)
        {
            return prerelease.Length == other.prerelease.Length ? 0 : prerelease.Length == 0 ? 1 : -1;
        }

        for (int i = 0; i < Math.Min(prerelease.Length, other.prerelease.Length); i++)
        {
            int label = CompareLabel(prerelease[i], other.prerelease[i]);
            if (label != 0)
            {
                return label;
            }
        }

        return prerelease.Length.CompareTo(other.prerelease.Length);
    }

    public override string ToString()
    {
        return Text;
    }

    private static int CompareLabel(string left, string right)
    {
        bool leftNumber = left.All(char.IsAsciiDigit);
        bool rightNumber = right.All(char.IsAsciiDigit);
        if (leftNumber && rightNumber)
        {
            // Longer digit strings are larger (no leading zeros in SemVer), so no number type can overflow.
            return left.Length != right.Length
                ? left.Length.CompareTo(right.Length)
                : string.CompareOrdinal(left, right);
        }

        if (leftNumber != rightNumber)
        {
            return leftNumber ? -1 : 1;
        }

        return Math.Sign(string.CompareOrdinal(left, right));
    }
}
