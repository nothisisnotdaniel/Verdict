using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Verdict.Core.Relay;

/// <summary>Talks to one relay (docs/relay.md): posts sealed blobs to a recipient's mailbox, and fetches and deletes
/// messages of the own mailbox with signed requests; with a channel, all three use the keys' channel mailbox. Answers are read up to a size cap and checked against the
/// relay's schema; nothing else in them is trusted.</summary>
public sealed class RelayClient
{
    /// <summary>The largest blob the relay takes.</summary>
    public const int MaxBlobBytes = 65536;

    /// <summary>The most messages one fetch returns.</summary>
    public const int MaxListed = 100;

    /// <summary>The largest answer read: a full list of base64 blobs plus room for ids and times.</summary>
    public const int MaxResponseBytes = 10 * 1024 * 1024;

    /// <summary>The largest invite card the relay stores and the client reads back.</summary>
    public const int MaxInviteBytes = 512;

    /// <summary>The channel of Context's messages: a second mailbox of the same key
    /// (<c>mailboxes/&lt;key&gt;/context</c>), with its own messages, quotas and fetch window.</summary>
    public const string ContextChannel = "context";

    private const int MaxIdLength = 64;

    private readonly HttpClient http;
    private readonly Uri relayUrl;
    private readonly IRelaySigner signer;
    private readonly TimeProvider time;
    private readonly INonceSource nonces;
    private readonly string channelSuffix;

    /// <summary>A client for the default mailbox of each key.</summary>
    public RelayClient(HttpClient http, Uri relayUrl, IRelaySigner signer, TimeProvider time, INonceSource nonces)
        : this(http, relayUrl, signer, time, nonces, null)
    {
    }

    /// <param name="channel">Null for the default mailbox of each key, or <see cref="ContextChannel"/> to post to,
    /// fetch from and delete in the keys' <c>context</c> mailbox. Any other text throws
    /// <see cref="ArgumentException"/>.</param>
    public RelayClient(
        HttpClient http, Uri relayUrl, IRelaySigner signer, TimeProvider time, INonceSource nonces, string? channel)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(relayUrl);
        ArgumentNullException.ThrowIfNull(signer);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(nonces);
        if (!relayUrl.IsAbsoluteUri || (relayUrl.Scheme != Uri.UriSchemeHttps && relayUrl.Scheme != Uri.UriSchemeHttp))
        {
            throw new ArgumentException("The relay URL must be an absolute http or https URL.", nameof(relayUrl));
        }

        if (channel is not null && !string.Equals(channel, ContextChannel, StringComparison.Ordinal))
        {
            throw new ArgumentException("The channel is not known.", nameof(channel));
        }

        this.http = http;
        this.relayUrl = relayUrl.AbsoluteUri.EndsWith('/') ? relayUrl : new Uri(relayUrl.AbsoluteUri + "/");
        this.signer = signer;
        this.time = time;
        this.nonces = nonces;
        Channel = channel;
        channelSuffix = channel is null ? "" : "/" + channel;
    }

    /// <summary>The channel this client uses; null for the default mailbox.</summary>
    public string? Channel { get; }

    /// <summary>The URL of the relay this client talks to (always ending in a slash).</summary>
    public Uri RelayUrl => relayUrl;

    /// <summary>The mailbox address of a key: base64url without padding.</summary>
    public static string MailboxOf(byte[] publicKey)
    {
        ArgumentNullException.ThrowIfNull(publicKey);
        if (publicKey.Length != 32)
        {
            throw new ArgumentException("A mailbox key has 32 bytes.", nameof(publicKey));
        }

        return Base64Url.EncodeToString(publicKey);
    }

    /// <summary>The text a signed request signs (the relay checks the same text).</summary>
    public static string SignedText(string method, string path, long timestamp, string nonce)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"verdict-relay-v1\n{method}\n{path}\n{timestamp}\n{nonce}");
    }

    /// <summary>Posts a sealed blob to the recipient's mailbox (anonymous). A blob over 65536 bytes or an empty one is
    /// rejected without a request.</summary>
    public async Task<RelayPostResult> PostAsync(byte[] recipientKey, byte[] blob, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(blob);
        string mailbox = MailboxOf(recipientKey);
        if (blob.Length == 0 || blob.Length > MaxBlobBytes)
        {
            return new RelayPostResult(RelayPostOutcome.Rejected, null, null);
        }

        using HttpRequestMessage request = new(HttpMethod.Post, new Uri(relayUrl, "mailboxes/" + mailbox + channelSuffix));
        request.Content = new ByteArrayContent(blob);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        }
        catch (HttpRequestException)
        {
            return new RelayPostResult(RelayPostOutcome.Retry, null, null);
        }
        catch (TaskCanceledException) when (!cancel.IsCancellationRequested)
        {
            return new RelayPostResult(RelayPostOutcome.Retry, null, null);
        }

        using (response)
        {
            int status = (int)response.StatusCode;
            if (response.StatusCode == HttpStatusCode.Created)
            {
                string? id = await ReadPostedIdAsync(response, cancel);
                return new RelayPostResult(RelayPostOutcome.Delivered, status, id);
            }

            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge)
            {
                return new RelayPostResult(RelayPostOutcome.Rejected, status, null);
            }

            return new RelayPostResult(RelayPostOutcome.Retry, status, null);
        }
    }

    /// <summary>Stores <paramref name="card"/> on the relay under the invite id (anonymous, not signed). It never
    /// throws for an answer or a transport fault: the outcome says what happened.</summary>
    public async Task<RelayInviteOutcome> PutInviteAsync(string id, byte[] card, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(card);
        using HttpRequestMessage request = new(HttpMethod.Post, InviteUrl(id, string.Empty));
        request.Content = new ByteArrayContent(card);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        }
        catch (HttpRequestException)
        {
            return RelayInviteOutcome.Failed;
        }
        catch (TaskCanceledException) when (!cancel.IsCancellationRequested)
        {
            return RelayInviteOutcome.Failed;
        }

        using (response)
        {
            return response.StatusCode switch
            {
                HttpStatusCode.Created => RelayInviteOutcome.Stored,
                HttpStatusCode.TooManyRequests or HttpStatusCode.InsufficientStorage => RelayInviteOutcome.Full,
                HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed => RelayInviteOutcome.NotOffered,
                _ => RelayInviteOutcome.Failed,
            };
        }
    }

    /// <summary>Takes the card stored under the invite id (anonymous, not signed); the relay deletes it with the
    /// answer. <see cref="RelayTakeOutcome.NotFound"/> for 404 (unknown, used up or expired) and
    /// <see cref="RelayTakeOutcome.Refused"/> for any other status except 200. Throws
    /// <see cref="RelayException"/> for a 200 over 512 bytes, a network error or a timeout.</summary>
    public async Task<RelayInviteTake> TakeInviteAsync(string id, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(id);
        using HttpRequestMessage request = new(HttpMethod.Post, InviteUrl(id, "/take"));
        using HttpResponseMessage response = await SendAsync(request, cancel);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return new RelayInviteTake(RelayTakeOutcome.NotFound, null);
        }

        if (response.StatusCode != HttpStatusCode.OK)
        {
            return new RelayInviteTake(RelayTakeOutcome.Refused, null);
        }

        return new RelayInviteTake(RelayTakeOutcome.Taken, await ReadInviteAsync(response, cancel));
    }

    /// <summary>Fetches the oldest messages (at most 100) of the own mailbox with a signed GET.</summary>
    public async Task<IReadOnlyList<RelayMessage>> FetchAsync(CancellationToken cancel)
    {
        string path = "mailboxes/" + MailboxOf(signer.PublicKey) + channelSuffix;
        using HttpRequestMessage request = Signed(HttpMethod.Get, path);
        using HttpResponseMessage response = await SendAsync(request, cancel);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new RelayException("The relay refused the fetch.");
        }

        byte[] body = await ReadCappedAsync(response, cancel);
        return ParseList(body);
    }

    /// <summary>Deletes one message of the own mailbox with a signed DELETE; false when the relay no longer has
    /// it.</summary>
    public async Task<bool> DeleteAsync(string messageId, CancellationToken cancel)
    {
        if (!IsId(messageId))
        {
            throw new ArgumentException("A message id is base64url text of at most 64 characters.", nameof(messageId));
        }

        string path = "mailboxes/" + MailboxOf(signer.PublicKey) + channelSuffix + "/messages/" + messageId;
        using HttpRequestMessage request = Signed(HttpMethod.Delete, path);
        using HttpResponseMessage response = await SendAsync(request, cancel);
        return response.StatusCode switch
        {
            HttpStatusCode.NoContent => true,
            HttpStatusCode.NotFound => false,
            _ => throw new RelayException("The relay refused the delete."),
        };
    }

    private HttpRequestMessage Signed(HttpMethod method, string relativePath)
    {
        Uri url = new(relayUrl, relativePath);
        long timestamp = time.GetUtcNow().ToUnixTimeSeconds();
        string nonce = Base64Url.EncodeToString(nonces.Next());
        string text = SignedText(method.Method, url.AbsolutePath, timestamp, nonce);
        byte[] signature = signer.Sign(Encoding.UTF8.GetBytes(text));
        HttpRequestMessage request = new(method, url);
        request.Headers.Add("X-Verdict-Timestamp", timestamp.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add("X-Verdict-Nonce", nonce);
        request.Headers.Add("X-Verdict-Signature", Base64Url.EncodeToString(signature));
        return request;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        try
        {
            return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        }
        catch (HttpRequestException error)
        {
            throw new RelayException("The relay could not be reached.", error);
        }
        catch (TaskCanceledException error) when (!cancel.IsCancellationRequested)
        {
            throw new RelayException("The relay did not answer in time.", error);
        }
    }

    private static async Task<string?> ReadPostedIdAsync(HttpResponseMessage response, CancellationToken cancel)
    {
        try
        {
            byte[] body = await ReadCappedAsync(response, cancel);
            using JsonDocument document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("id", out JsonElement id)
                && id.ValueKind == JsonValueKind.String
                && IsId(id.GetString()))
            {
                return id.GetString();
            }
        }
        catch (JsonException)
        {
            return null;
        }
        catch (RelayException)
        {
            return null;
        }

        return null;
    }

    private Uri InviteUrl(string id, string suffix)
    {
        return new Uri(relayUrl, "invites/" + Uri.EscapeDataString(id) + suffix);
    }

    private static async Task<byte[]> ReadInviteAsync(HttpResponseMessage response, CancellationToken cancel)
    {
        if (response.Content.Headers.ContentLength > MaxInviteBytes)
        {
            throw new RelayException("The relay answer is too large.");
        }

        try
        {
            await using Stream stream = await response.Content.ReadAsStreamAsync(cancel);
            byte[] buffer = new byte[MaxInviteBytes + 1];
            int filled = 0;
            while (filled < buffer.Length)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(filled), cancel);
                if (read == 0)
                {
                    return buffer[..filled];
                }

                filled += read;
            }
        }
        catch (HttpRequestException error)
        {
            throw new RelayException("The relay could not be reached.", error);
        }
        catch (IOException error)
        {
            throw new RelayException("The relay could not be reached.", error);
        }
        catch (TaskCanceledException error) when (!cancel.IsCancellationRequested)
        {
            throw new RelayException("The relay did not answer in time.", error);
        }

        throw new RelayException("The relay answer is too large.");
    }

    private static async Task<byte[]> ReadCappedAsync(HttpResponseMessage response, CancellationToken cancel)
    {
        if (response.Content.Headers.ContentLength > MaxResponseBytes)
        {
            throw new RelayException("The relay answer is too large.");
        }

        await using Stream stream = await response.Content.ReadAsStreamAsync(cancel);
        using MemoryStream copy = new();
        byte[] buffer = new byte[81920];
        while (true)
        {
            int read = await stream.ReadAsync(buffer, cancel);
            if (read == 0)
            {
                return copy.ToArray();
            }

            if (copy.Length + read > MaxResponseBytes)
            {
                throw new RelayException("The relay answer is too large.");
            }

            copy.Write(buffer, 0, read);
        }
    }

    private static List<RelayMessage> ParseList(byte[] body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 4 });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() > MaxListed)
            {
                throw new RelayException("The relay answer does not match its schema.");
            }

            List<RelayMessage> messages = [];
            foreach (JsonElement item in root.EnumerateArray())
            {
                messages.Add(ParseMessage(item));
            }

            return messages;
        }
        catch (JsonException error)
        {
            throw new RelayException("The relay answer is not valid JSON.", error);
        }
    }

    private static RelayMessage ParseMessage(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object
            || !item.TryGetProperty("id", out JsonElement id)
            || id.ValueKind != JsonValueKind.String
            || !IsId(id.GetString())
            || !item.TryGetProperty("receivedAt", out JsonElement receivedAt)
            || receivedAt.ValueKind != JsonValueKind.String
            || !receivedAt.TryGetDateTimeOffset(out DateTimeOffset at)
            || !item.TryGetProperty("blob", out JsonElement blob)
            || blob.ValueKind != JsonValueKind.String
            || !blob.TryGetBytesFromBase64(out byte[]? bytes)
            || bytes.Length == 0
            || bytes.Length > MaxBlobBytes)
        {
            throw new RelayException("The relay answer does not match its schema.");
        }

        return new RelayMessage(id.GetString()!, at, bytes);
    }

    private static bool IsId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > MaxIdLength)
        {
            return false;
        }

        foreach (char c in id)
        {
            bool ok = c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_';
            if (!ok)
            {
                return false;
            }
        }

        return true;
    }
}
