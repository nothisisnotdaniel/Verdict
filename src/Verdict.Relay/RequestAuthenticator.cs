using System.Buffers.Text;
using System.Globalization;
using System.Text;

namespace Verdict.Relay;

/// <summary>Checks a signed request (docs/relay.md, "Signed requests"): timestamp within 300 s of the relay clock,
/// a fresh nonce of 16 to 64 bytes, and an Ed25519 signature by the mailbox key over method, path, timestamp and
/// nonce. Every check runs before the one result is returned, and the caller answers every failure alike.</summary>
internal sealed class RequestAuthenticator
{
    public const string TimestampHeader = "X-Verdict-Timestamp";
    public const string NonceHeader = "X-Verdict-Nonce";
    public const string SignatureHeader = "X-Verdict-Signature";
    public const int MaxSkewSeconds = 300;

    private readonly TimeProvider time;
    private readonly IMailboxStore store;

    public RequestAuthenticator(TimeProvider time, IMailboxStore store)
    {
        this.time = time;
        this.store = store;
    }

    /// <summary>The text a client signs.</summary>
    public static string SignedText(string method, string path, long timestamp, string nonce)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"verdict-relay-v1\n{method}\n{path}\n{timestamp}\n{nonce}");
    }

    public bool IsAuthorized(HttpRequest request, string mailbox, byte[] key)
    {
        string? timestampText = Single(request, TimestampHeader);
        string? nonce = Single(request, NonceHeader);
        string? signatureText = Single(request, SignatureHeader);
        long timestamp = 0;
        if (timestampText is null || nonce is null || signatureText is null)
        {
            return false;
        }

        bool timestampOk = timestampText.Length <= 12
            && long.TryParse(timestampText, NumberStyles.None, CultureInfo.InvariantCulture, out timestamp)
            && Math.Abs(time.GetUtcNow().ToUnixTimeSeconds() - timestamp) <= MaxSkewSeconds;
        bool nonceOk = IsNonce(nonce);
        byte[]? signature = Decode(signatureText);
        string path = request.PathBase.Add(request.Path).Value ?? "";
        byte[] signed = Encoding.UTF8.GetBytes(SignedText(request.Method, path, timestamp, nonce));
        bool signatureOk = signature is not null && Ed25519Verifier.Verify(key, signed, signature);
        if (!timestampOk || !nonceOk || !signatureOk)
        {
            return false;
        }

        DateTimeOffset keepUntil = DateTimeOffset.FromUnixTimeSeconds(timestamp).AddSeconds(MaxSkewSeconds);
        return store.TryUseNonce(mailbox, nonce, keepUntil);
    }

    private static string? Single(HttpRequest request, string name)
    {
        if (!request.Headers.TryGetValue(name, out Microsoft.Extensions.Primitives.StringValues values)
            || values.Count != 1)
        {
            return null;
        }

        string? value = values[0];
        return string.IsNullOrEmpty(value) || value.Length > 200 ? null : value;
    }

    private static bool IsNonce(string nonce)
    {
        byte[]? bytes = Decode(nonce);
        return bytes is not null && bytes.Length >= 16 && bytes.Length <= 64;
    }

    private static byte[]? Decode(string text)
    {
        if (!MailboxKey.IsBase64Url(text))
        {
            return null;
        }

        try
        {
            byte[] bytes = Base64Url.DecodeFromChars(text);
            return Base64Url.EncodeToString(bytes) == text ? bytes : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
