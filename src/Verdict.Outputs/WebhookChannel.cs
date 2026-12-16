using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Verdict.Core.Outputs;

namespace Verdict.Outputs;

/// <summary>
/// POSTs each decision as <see cref="DecisionJson"/> to the configured URL, signed with the shared secret
/// (<see cref="WebhookSignature"/>), with <c>X-Verdict-Delivery</c>, <c>X-Verdict-Timestamp</c> and
/// <c>X-Verdict-Signature</c>. The secret file is read on every attempt (opened once; size and mode checked on that
/// handle). Every result text is fixed: it never holds the URL, the secret or the response body. The channel posts
/// through its own process-wide client (<see cref="CreateHandler"/>), which follows no redirects; any 3xx, and an
/// answer from another URL (a second guard for a client that followed one), is <see cref="PublishOutcome.Failed"/>.
/// Behaviour: docs/outputs.md.
/// </summary>
public sealed class WebhookChannel : IOutputChannel
{
    public const string DeliveryHeader = "X-Verdict-Delivery";
    public const string TimestampHeader = "X-Verdict-Timestamp";
    public const string SignatureHeader = "X-Verdict-Signature";

    public const string BadRequestId = "The request id cannot be used as a webhook delivery id.";
    public const string SecretUnreadable = "The webhook secret file cannot be read.";
    public const string SecretLength = "The webhook secret is too short or too long.";
    public const string SecretShared = "The webhook secret file can be read by other users.";
    public const string Unreachable = "The webhook could not be reached.";
    public const string NoAnswer = "The webhook did not answer within 30 seconds.";
    public const string RetryStatus = "The webhook asked to try again later (408 or 429).";
    public const string ServerError = "The webhook answered with a server error (5xx).";
    public const string Redirected = "The webhook answered with a redirect (3xx), which is not followed.";
    public const string Refused = "The webhook refused the decision (4xx).";
    public const string UnexpectedStatus = "The webhook answered with an unexpected status.";

    /// <summary>The fewest characters of the trimmed secret.</summary>
    public const int MinSecretLength = 32;

    /// <summary>The largest secret file read.</summary>
    public const long MaxSecretBytes = 4096;

    /// <summary>How long one POST may take until it counts as no answer (on the channel's
    /// <see cref="TimeProvider"/>).</summary>
    public static readonly TimeSpan AnswerLimit = TimeSpan.FromSeconds(30);

    private const UnixFileMode GroupOrOther = UnixFileMode.GroupRead | UnixFileMode.GroupWrite
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite;

    /// <summary>The one client every webhook channel posts with: created once, never disposed (it keeps no cookies
    /// and sends no credentials, so sharing it leaks nothing between URLs).</summary>
    private static readonly HttpClient SharedClient = new(CreateHandler(), disposeHandler: false);

    private readonly WebhookChannelConfig config;
    private readonly TimeProvider time;
    private readonly HttpClient http;

    /// <summary>A channel that posts through the process-wide redirect-free client.</summary>
    public WebhookChannel(WebhookChannelConfig config, TimeProvider time)
        : this(config, time, SharedClient)
    {
    }

    /// <summary>A channel that posts through the given client; tests only.</summary>
    internal WebhookChannel(WebhookChannelConfig config, TimeProvider time, HttpClient http)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(http);
        this.config = config;
        this.time = time;
        this.http = http;
    }

    public string Name => config.Name;

    /// <summary>The handler behind the process-wide client: no redirects, no cookies, no default credentials, and
    /// connections renewed every 5 minutes so the long-lived client still picks up DNS changes.</summary>
    internal static SocketsHttpHandler CreateHandler()
    {
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            Credentials = null,
            PreAuthenticate = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
    }

    public async Task<PublishResult> PublishAsync(DecisionRecord record, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (!AdrDocument.IsUsablePublicationId(record.PublicationId))
        {
            return PublishResult.Failed(BadRequestId);
        }

        SecretRead secret = ReadSecret(config.SecretFile);
        if (secret.Error is not null)
        {
            return PublishResult.RetryLater(secret.Error);
        }

        byte[] body = DecisionJson.Write(record);
        long timestamp = time.GetUtcNow().ToUnixTimeSeconds();
        using HttpRequestMessage request = new(HttpMethod.Post, config.Url);
        request.Content = new ByteArrayContent(body);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add(DeliveryHeader, record.PublicationId);
        request.Headers.Add(TimestampHeader, timestamp.ToString(CultureInfo.InvariantCulture));
        try
        {
            request.Headers.Add(SignatureHeader, WebhookSignature.Sign(secret.Bytes!, timestamp, body));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret.Bytes);
        }

        using CancellationTokenSource limit = new(AnswerLimit, time);
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, limit.Token);
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return PublishResult.RetryLater(NoAnswer);
        }
        catch (HttpRequestException)
        {
            return PublishResult.RetryLater(Unreachable);
        }

        using (response)
        {
            // A client that follows redirects (never the process-wide one) answers for another URL: still a 3xx.
            if (response.RequestMessage?.RequestUri is { } answered && answered != config.Url)
            {
                return PublishResult.Failed(Redirected);
            }

            return Classify(response.StatusCode);
        }
    }

    /// <summary>The result for a response status: 2xx published; 408, 429 and 5xx retried; everything else
    /// failed.</summary>
    public static PublishResult Classify(HttpStatusCode status)
    {
        int code = (int)status;
        return code switch
        {
            >= 200 and < 300 => PublishResult.Published,
            408 or 429 => PublishResult.RetryLater(RetryStatus),
            >= 500 and < 600 => PublishResult.RetryLater(ServerError),
            >= 300 and < 400 => PublishResult.Failed(Redirected),
            >= 400 and < 500 => PublishResult.Failed(Refused),
            _ => PublishResult.Failed(UnexpectedStatus),
        };
    }

    /// <summary>Opens the secret file once, without blocking on a FIFO or a device, and checks on that handle that it
    /// is a regular file, its mode (macOS and Linux) and its size, then reads it.</summary>
    private static SecretRead ReadSecret(string path)
    {
        try
        {
            using SafeFileHandle handle = RegularFile.OpenRead(path);
            if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(handle) & GroupOrOther) != 0)
            {
                return new SecretRead(null, SecretShared);
            }

            long length = RandomAccess.GetLength(handle);
            if (length > MaxSecretBytes)
            {
                return new SecretRead(null, SecretLength);
            }

            byte[] bytes = new byte[length];
            int read = 0;
            while (read < bytes.Length)
            {
                int count = RandomAccess.Read(handle, bytes.AsSpan(read), read);
                if (count == 0)
                {
                    break;
                }

                read += count;
            }

            string text;
            try
            {
                text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, 0, read)
                    .TrimStart('\uFEFF').Trim();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }

            if (text.Length < MinSecretLength)
            {
                return new SecretRead(null, SecretLength);
            }

            return new SecretRead(Encoding.UTF8.GetBytes(text), null);
        }
        catch (IOException)
        {
            return new SecretRead(null, SecretUnreadable);
        }
        catch (UnauthorizedAccessException)
        {
            return new SecretRead(null, SecretUnreadable);
        }
        catch (ArgumentException)
        {
            // Invalid UTF-8 (DecoderFallbackException) or a path the OS refuses.
            return new SecretRead(null, SecretUnreadable);
        }
        catch (PlatformNotSupportedException)
        {
            // A Unix flavour RegularFile has no open flags for.
            return new SecretRead(null, SecretUnreadable);
        }
    }

    private sealed class SecretRead
    {
        public SecretRead(byte[]? bytes, string? error)
        {
            Bytes = bytes;
            Error = error;
        }

        public byte[]? Bytes { get; }

        public string? Error { get; }
    }
}
