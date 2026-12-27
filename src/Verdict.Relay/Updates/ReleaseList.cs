using System.Text.Json;
using System.Text.RegularExpressions;

namespace Verdict.Relay.Updates;

/// <summary>One published release of the GitHub release list: its tag, version and asset names. The names are only
/// compared, never followed.</summary>
internal sealed class Release
{
    public Release(string tag, RelayVersion version, bool prerelease, IReadOnlyList<string> assets)
    {
        Tag = tag;
        Version = version;
        Prerelease = prerelease;
        Assets = assets;
    }

    public string Tag { get; }

    public RelayVersion Version { get; }

    public bool Prerelease { get; }

    public IReadOnlyList<string> Assets { get; }

    public bool HasAsset(string name)
    {
        return Assets.Contains(name, StringComparer.Ordinal);
    }
}

/// <summary>Reads the GitHub release list (<c>GET /repos/.../releases</c>) and picks the release a relay updates
/// to.</summary>
internal static class ReleaseList
{
    // The tags release.yml makes: vX.Y.Z for a release, vX.Y.Z-develop.N for a develop prerelease (ASCII digits).
    private static readonly Regex Tag = new(
        @"\Av[0-9]+\.[0-9]+\.[0-9]+(-develop\.[0-9]+)?\z",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    /// <summary>The published releases whose tag is a release.yml tag; drafts and other tags are left out. Throws
    /// <see cref="UpdateException"/> when the body is not a JSON array of release objects.</summary>
    public static IReadOnlyList<Release> Parse(byte[] json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new UpdateException(UpdateException.UnreadableList);
            }

            List<Release> releases = [];
            foreach (JsonElement item in document.RootElement.EnumerateArray())
            {
                Release? release = Read(item);
                if (release is not null)
                {
                    releases.Add(release);
                }
            }

            return releases;
        }
        catch (JsonException exception)
        {
            throw new UpdateException(UpdateException.UnreadableList, exception);
        }
        catch (InvalidOperationException exception)
        {
            // A property of the wrong JSON kind (GetString on a number, GetBoolean on a string).
            throw new UpdateException(UpdateException.UnreadableList, exception);
        }
    }

    /// <summary>The release to install, or null when there is none: the highest version of
    /// <paramref name="channel"/> (<c>release</c>: non-prerelease <c>vX.Y.Z</c>; <c>develop</c>: prerelease
    /// <c>vX.Y.Z-develop.N</c>) when it is above <paramref name="running"/>, or below it while
    /// <paramref name="channel"/> differs from <paramref name="buildChannel"/> (a channel switch, as in the
    /// desktop).</summary>
    public static Release? Pick(
        IReadOnlyList<Release> releases,
        UpdateChannel channel,
        RelayVersion running,
        UpdateChannel buildChannel)
    {
        Release? best = null;
        foreach (Release release in releases)
        {
            bool develop = release.Version.IsPrerelease;
            bool fits = channel == UpdateChannel.Develop
                ? release.Prerelease && develop
                : !release.Prerelease && !develop;
            if (fits && (best is null || release.Version.CompareTo(best.Version) > 0))
            {
                best = release;
            }
        }

        if (best is null)
        {
            return null;
        }

        int order = best.Version.CompareTo(running);
        if (order > 0 || (order < 0 && channel != buildChannel))
        {
            return best;
        }

        return null;
    }

    private static Release? Read(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            throw new UpdateException(UpdateException.UnreadableList);
        }

        if (!item.TryGetProperty("tag_name", out JsonElement tagElement)
            || tagElement.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        string tag = tagElement.GetString()!;
        if (Flag(item, "draft") || !Tag.IsMatch(tag))
        {
            return null;
        }

        RelayVersion? version = RelayVersion.Parse(tag[1..]);
        if (version is null)
        {
            // Digits with a leading zero or too many to count.
            return null;
        }

        List<string> assets = [];
        if (item.TryGetProperty("assets", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement asset in list.EnumerateArray())
            {
                if (asset.ValueKind == JsonValueKind.Object
                    && asset.TryGetProperty("name", out JsonElement name)
                    && name.ValueKind == JsonValueKind.String)
                {
                    assets.Add(name.GetString()!);
                }
            }
        }

        return new Release(tag, version, Flag(item, "prerelease"), assets);
    }

    private static bool Flag(JsonElement item, string name)
    {
        return item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;
    }
}
