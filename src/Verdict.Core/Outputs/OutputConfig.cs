using System.Text.Json;

namespace Verdict.Core.Outputs;

/// <summary>
/// The output channels configured in the user's JSON file:
/// <c>{"channels":[{"type":"adr-git","name":..,"repository":..,"folder":..,"branch":..}]}</c>, plus
/// <c>{"type":"context","name":..,"folder":..}</c> and
/// <c>{"type":"webhook","name":..,"url":..,"secretFile":..,"proxy":..}</c> (<c>proxy</c> is optional).
/// <see cref="Parse"/> refuses a bad file with <see cref="OutputConfigException"/> and a fixed text. Format:
/// docs/outputs.md.
/// </summary>
public sealed class OutputConfig
{
    public const string AdrGitType = "adr-git";
    public const string ContextType = "context";
    public const string WebhookType = "webhook";
    public const string DefaultAdrFolder = "docs/adr";

    public const string InvalidJson = "The output config is not valid JSON.";
    public const string NoChannelList = "The output config needs a \"channels\" list.";
    public const string ChannelNotObject = "Every channel must be a JSON object.";
    public const string WrongValueType = "A channel setting must be a string.";
    public const string UnknownType = "A channel has an unknown type.";
    public const string BlankName = "Every channel needs a name.";
    public const string DuplicateName = "Channel names must be unique.";
    public const string RepositoryNotAbsolute = "An adr-git channel needs an absolute repository path.";
    public const string BadFolder = "The ADR folder must be a relative path without \"..\".";
    public const string ContextFolderNotAbsolute = "A context channel needs an absolute folder path.";
    public const string WebhookUrlNotAbsolute = "A webhook channel needs an absolute URL.";
    public const string WebhookUrlNotHttps =
        "A webhook URL must use https (http only for localhost, 127.0.0.1 or [::1]).";
    public const string WebhookUrlUserInfo = "A webhook URL must not hold a user name or password.";
    public const string WebhookSecretNotAbsolute = "A webhook channel needs an absolute secretFile path.";
    public const string WebhookProxyNotHttp =
        "A webhook proxy must be an http URL with a host and an optional port only.";
    public const string WebhookProxyUserInfo = "A webhook proxy URL must not hold a user name or password.";
    public const string WebhookProxyNeedsHttps = "A webhook proxy can be set only for an https webhook URL.";

    public OutputConfig(IEnumerable<OutputChannelConfig> channels)
    {
        ArgumentNullException.ThrowIfNull(channels);
        Channels = Array.AsReadOnly(channels.ToArray());
    }

    /// <summary>No channels.</summary>
    public static OutputConfig Empty { get; } = new([]);

    public IReadOnlyList<OutputChannelConfig> Channels { get; }

    public static OutputConfig Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new OutputConfigException(InvalidJson);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("channels", out JsonElement list)
                || list.ValueKind != JsonValueKind.Array)
            {
                throw new OutputConfigException(NoChannelList);
            }

            List<OutputChannelConfig> channels = [];
            HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
            foreach (JsonElement channel in list.EnumerateArray())
            {
                OutputChannelConfig parsed = ParseChannel(channel);
                if (!names.Add(parsed.Name))
                {
                    throw new OutputConfigException(DuplicateName);
                }

                channels.Add(parsed);
            }

            return new OutputConfig(channels);
        }
    }

    private static OutputChannelConfig ParseChannel(JsonElement channel)
    {
        if (channel.ValueKind != JsonValueKind.Object)
        {
            throw new OutputConfigException(ChannelNotObject);
        }

        string? type = Text(channel, "type");
        if (type is not (AdrGitType or ContextType or WebhookType))
        {
            throw new OutputConfigException(UnknownType);
        }

        string? name = Text(channel, "name");
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new OutputConfigException(BlankName);
        }

        return type switch
        {
            ContextType => ParseContext(channel, name.Trim()),
            WebhookType => ParseWebhook(channel, name.Trim()),
            _ => ParseAdrGit(channel, name.Trim()),
        };
    }

    private static AdrGitChannelConfig ParseAdrGit(JsonElement channel, string name)
    {
        string? repository = Text(channel, "repository");
        if (string.IsNullOrWhiteSpace(repository) || !Path.IsPathFullyQualified(repository))
        {
            throw new OutputConfigException(RepositoryNotAbsolute);
        }

        string? folder = Text(channel, "folder");
        if (string.IsNullOrWhiteSpace(folder))
        {
            folder = DefaultAdrFolder;
        }

        if (Path.IsPathRooted(folder)
            || folder.Split('/', '\\').Any(part => part == "..")
            || folder.Any(char.IsControl))
        {
            throw new OutputConfigException(BadFolder);
        }

        string? branch = Text(channel, "branch");
        return new AdrGitChannelConfig(
            name,
            repository,
            folder,
            string.IsNullOrWhiteSpace(branch) ? null : branch.Trim());
    }

    private static ContextChannelConfig ParseContext(JsonElement channel, string name)
    {
        string? folder = Text(channel, "folder");
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder) || folder.Any(char.IsControl))
        {
            throw new OutputConfigException(ContextFolderNotAbsolute);
        }

        return new ContextChannelConfig(name, folder);
    }

    private static WebhookChannelConfig ParseWebhook(JsonElement channel, string name)
    {
        string? url = Text(channel, "url");
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri))
        {
            throw new OutputConfigException(WebhookUrlNotAbsolute);
        }

        bool https = string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal);
        bool loopbackHttp = string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.Ordinal)
            && WebhookChannelConfig.IsLoopbackName(uri.Host);
        if (!https && !loopbackHttp)
        {
            throw new OutputConfigException(WebhookUrlNotHttps);
        }

        if (uri.UserInfo.Length > 0)
        {
            throw new OutputConfigException(WebhookUrlUserInfo);
        }

        string? secretFile = Text(channel, "secretFile");
        if (string.IsNullOrWhiteSpace(secretFile)
            || !Path.IsPathFullyQualified(secretFile)
            || secretFile.Any(char.IsControl))
        {
            throw new OutputConfigException(WebhookSecretNotAbsolute);
        }

        string? proxyText = Text(channel, "proxy");
        if (proxyText is null)
        {
            return new WebhookChannelConfig(name, uri, secretFile);
        }

        // A value that is not even a URL is refused here; every other rule is WebhookChannelConfig.ProxyError.
        if (!Uri.TryCreate(proxyText.Trim(), UriKind.Absolute, out Uri? proxy))
        {
            throw new OutputConfigException(WebhookProxyNotHttp);
        }

        string? proxyError = WebhookChannelConfig.ProxyError(uri, proxy);
        if (proxyError is not null)
        {
            throw new OutputConfigException(proxyError);
        }

        return new WebhookChannelConfig(name, uri, secretFile, proxy);
    }

    /// <summary>A string setting, null when missing or JSON null; any other value kind is refused.</summary>
    private static string? Text(JsonElement channel, string key)
    {
        if (!channel.TryGetProperty(key, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new OutputConfigException(WrongValueType);
        }

        return value.GetString();
    }
}

/// <summary>One configured channel: its type and unique name.</summary>
public abstract class OutputChannelConfig
{
    protected OutputChannelConfig(string type, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Type = type;
        Name = name;
    }

    public string Type { get; }

    public string Name { get; }
}

/// <summary>An <c>adr-git</c> channel: ADRs in <see cref="Folder"/> of the git work tree at
/// <see cref="Repository"/>, committed only while HEAD is on <see cref="Branch"/> when one is set.</summary>
public sealed class AdrGitChannelConfig : OutputChannelConfig
{
    public AdrGitChannelConfig(string name, string repository, string folder, string? branch)
        : base(OutputConfig.AdrGitType, name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repository);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        Repository = repository;
        Folder = folder;
        Branch = branch;
    }

    /// <summary>The absolute path of the git work tree.</summary>
    public string Repository { get; }

    /// <summary>The ADR folder, relative to the repository (default docs/adr).</summary>
    public string Folder { get; }

    /// <summary>The branch HEAD must be on, or null for any.</summary>
    public string? Branch { get; }
}

/// <summary>A <c>context</c> channel: one decision JSON file per request in <see cref="Folder"/>, which Context
/// reads.</summary>
public sealed class ContextChannelConfig : OutputChannelConfig
{
    public ContextChannelConfig(string name, string folder)
        : base(OutputConfig.ContextType, name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        Folder = folder;
    }

    /// <summary>The absolute path of the drop folder.</summary>
    public string Folder { get; }
}

/// <summary>A <c>webhook</c> channel: a signed POST of the decision JSON to <see cref="Url"/>, keyed with the secret in
/// <see cref="SecretFile"/>, sent directly or, when <see cref="Proxy"/> is set, through that proxy. No other proxy
/// (system or environment) is ever used.</summary>
public sealed class WebhookChannelConfig : OutputChannelConfig
{
    /// <summary>A channel without a proxy.</summary>
    public WebhookChannelConfig(string name, Uri url, string secretFile)
        : this(name, url, secretFile, null)
    {
    }

    /// <summary>A channel that posts through <paramref name="proxy"/> when it is not null. A proxy
    /// <see cref="ProxyError"/> refuses throws <see cref="ArgumentException"/> with that fixed text.</summary>
    public WebhookChannelConfig(string name, Uri url, string secretFile, Uri? proxy)
        : base(OutputConfig.WebhookType, name)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentException.ThrowIfNullOrWhiteSpace(secretFile);
        string? proxyError = proxy is null ? null : ProxyError(url, proxy);
        if (proxyError is not null)
        {
            // No parameter name: the message stays exactly the fixed text.
#pragma warning disable CA2208
            throw new ArgumentException(proxyError);
#pragma warning restore CA2208
        }

        Url = url;
        SecretFile = secretFile;
        Proxy = proxy;
    }

    /// <summary>The absolute https URL (http only for a loopback host), without user info.</summary>
    public Uri Url { get; }

    /// <summary>The absolute path of the file that holds the shared secret.</summary>
    public string SecretFile { get; }

    /// <summary>The proxy this channel posts through (<c>http://host[:port]</c>, nothing else), or null for a
    /// direct connection.</summary>
    public Uri? Proxy { get; }

    /// <summary>Why <paramref name="proxy"/> cannot be the proxy of a webhook at <paramref name="url"/> (a fixed
    /// text from <see cref="OutputConfig"/>), or null when it can: an absolute <c>http</c> URL with a host, an
    /// optional port, no user info, no path beyond <c>/</c>, no query and no fragment, and only for an
    /// <c>https</c> webhook URL (so everything sent through the proxy is a CONNECT tunnel).</summary>
    public static string? ProxyError(Uri url, Uri proxy)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(proxy);
        if (!proxy.IsAbsoluteUri
            || !string.Equals(proxy.Scheme, Uri.UriSchemeHttp, StringComparison.Ordinal)
            || proxy.Host.Length == 0)
        {
            return OutputConfig.WebhookProxyNotHttp;
        }

        if (proxy.UserInfo.Length > 0)
        {
            return OutputConfig.WebhookProxyUserInfo;
        }

        // The original text is checked too: Uri drops an empty "?" or "#" from Query and Fragment, removes dot
        // segments ("/." and "/.." end as "/") and reads "\" as "/".
        if (proxy.AbsolutePath != "/"
            || proxy.Query.Length > 0
            || proxy.Fragment.Length > 0
            || !HasNoPathQueryOrFragment(proxy.OriginalString.AsSpan().Trim()))
        {
            return OutputConfig.WebhookProxyNotHttp;
        }

        if (!url.IsAbsoluteUri || !string.Equals(url.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal))
        {
            return OutputConfig.WebhookProxyNeedsHttps;
        }

        return null;
    }

    /// <summary>True when the text as written is <c>http://authority</c> or that plus one closing <c>/</c>:
    /// nothing after the authority that <see cref="Uri"/> would normalise away.</summary>
    private static bool HasNoPathQueryOrFragment(ReadOnlySpan<char> written)
    {
        const string Prefix = "http://";
        if (!written.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        ReadOnlySpan<char> rest = written[Prefix.Length..];
        if (rest.IndexOfAny('?', '#') >= 0)
        {
            return false;
        }

        int slash = rest.IndexOfAny('/', '\\');
        return slash < 0 || (slash == rest.Length - 1 && rest[slash] == '/');
    }

    /// <summary>True for the host names plain http may use: <c>localhost</c>, <c>127.0.0.1</c> and
    /// <c>[::1]</c>.</summary>
    public static bool IsLoopbackName(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            || host is "127.0.0.1" or "[::1]";
    }
}

/// <summary>A refused output config. The message is a fixed text from <see cref="OutputConfig"/>.</summary>
public sealed class OutputConfigException : Exception
{
    public OutputConfigException(string message)
        : base(message)
    {
    }
}
