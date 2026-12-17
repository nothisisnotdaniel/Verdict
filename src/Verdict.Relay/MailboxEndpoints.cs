using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;

namespace Verdict.Relay;

/// <summary>The mailbox API (docs/relay.md, "Endpoints"). Error bodies are fixed texts; blobs are never parsed or
/// logged.</summary>
internal static class MailboxEndpoints
{
    public const int MaxListed = 100;
    public const string Unauthorized = "unauthorized";

    /// <summary>The one channel: a second mailbox per key, for Context (docs/relay.md, "Channels"). Its routes are
    /// literal, so any other text after the key matches no route and is a 404 for every method.</summary>
    public const string ContextChannel = "context";

    public static void Map(WebApplication app)
    {
        app.MapGet("/health", () => Results.Text("ok"));
        app.MapPost("/mailboxes/{key}", PostAsync);
        app.MapGet("/mailboxes/{key}", List);
        app.MapDelete("/mailboxes/{key}/messages/{id}", Delete);
        app.MapPost("/mailboxes/{key}/" + ContextChannel, PostChannelAsync);
        app.MapGet("/mailboxes/{key}/" + ContextChannel, ListChannel);
        app.MapDelete("/mailboxes/{key}/" + ContextChannel + "/messages/{id}", DeleteChannel);
    }

    /// <summary>The name a channel's messages, nonces and claim are stored under: <c>&lt;key&gt;/context</c>. A key is
    /// base64url text, which has no <c>/</c>, so this never equals a key's default mailbox or another key's
    /// channel.</summary>
    public static string ChannelMailbox(string key)
    {
        return key + "/" + ContextChannel;
    }

    /// <summary>Route matching ignores case, the channel name does not: only <c>context</c> in lower case is the
    /// channel. True for a path whose part after the key is the name in another case (<c>Context</c>), which
    /// <see cref="LimitAsync"/> answers with 404 for every method, like any unknown text there.</summary>
    private static bool IsMiscasedChannel(PathString path)
    {
        string[] parts = (path.Value ?? "").Split('/');
        return parts.Length > 3
            && string.Equals(parts[3], ContextChannel, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(parts[3], ContextChannel, StringComparison.Ordinal);
    }

    private static IResult NotFound()
    {
        return Results.Text("not found", statusCode: StatusCodes.Status404NotFound);
    }

    /// <summary>Counts every mailbox and invite request against the client's per-minute limit, and answers a
    /// channel name in the wrong case with 404.</summary>
    public static async Task LimitAsync(HttpContext context, RequestDelegate next)
    {
        PathString path = context.Request.Path;
        if (path.StartsWithSegments("/mailboxes", StringComparison.Ordinal)
            || path.StartsWithSegments("/invites", StringComparison.Ordinal))
        {
            ClientRateLimiter limiter = context.RequestServices.GetRequiredService<ClientRateLimiter>();
            if (!limiter.TryAcquire(limiter.ClientOf(context)))
            {
                await Results.Text("too many requests", statusCode: StatusCodes.Status429TooManyRequests)
                    .ExecuteAsync(context);
                return;
            }

            if (IsMiscasedChannel(context.Request.Path))
            {
                await NotFound().ExecuteAsync(context);
                return;
            }
        }

        await next(context);
    }

    private static Task<IResult> PostAsync(
        string key,
        HttpContext context,
        IMailboxStore store,
        TimeProvider time,
        ClientRateLimiter limiter,
        ClientShare share,
        IOptions<RelayOptions> settings)
    {
        return PostToAsync(key, key, context, store, time, limiter, share, settings);
    }

    private static Task<IResult> PostChannelAsync(
        string key,
        HttpContext context,
        IMailboxStore store,
        TimeProvider time,
        ClientRateLimiter limiter,
        ClientShare share,
        IOptions<RelayOptions> settings)
    {
        return PostToAsync(key, ChannelMailbox(key), context, store, time, limiter, share, settings);
    }

    /// <param name="key">The key of the request path.</param>
    /// <param name="mailbox">The mailbox the blob is stored in: the key, or its channel.</param>
    private static async Task<IResult> PostToAsync(
        string key,
        string mailbox,
        HttpContext context,
        IMailboxStore store,
        TimeProvider time,
        ClientRateLimiter limiter,
        ClientShare share,
        IOptions<RelayOptions> settings)
    {
        RelayOptions options = settings.Value;
        if (!MailboxKey.TryParse(key, out _))
        {
            return Results.Text("bad request", statusCode: StatusCodes.Status400BadRequest);
        }

        if (!IsOctetStream(context.Request.ContentType))
        {
            return Results.Text("unsupported media type", statusCode: StatusCodes.Status415UnsupportedMediaType);
        }

        long? declared = context.Request.ContentLength;
        if (declared > options.MaxBlobBytes)
        {
            return Results.Text("too large", statusCode: StatusCodes.Status413PayloadTooLarge);
        }

        // The checks of docs/relay.md ("Quotas, retention and backup") in their order, in one locked pass from the
        // declared length before the body is read; TryAdd checks them again when storing.
        string sender = share.SenderOf(limiter.ClientOf(context));
        DateTimeOffset now = time.GetUtcNow();
        DateTimeOffset notBefore = now - options.Retention;
        AddRefusal early = store.Check(
            mailbox,
            Math.Max(1, declared ?? 1),
            sender,
            notBefore,
            options.MailboxMaxMessages,
            options.MailboxMaxBytes,
            options.MaxTotalBytes,
            options.UnclaimedMaxBytes,
            options.ClientMaxBytes);
        if (early != AddRefusal.None)
        {
            return Refused(early);
        }

        IHttpMaxRequestBodySizeFeature? limit = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (limit is not null && !limit.IsReadOnly)
        {
            limit.MaxRequestBodySize = options.MaxBlobBytes;
        }

        byte[]? blob = await ReadAtMostAsync(context.Request.Body, options.MaxBlobBytes, context.RequestAborted);
        if (blob is null)
        {
            return Results.Text("too large", statusCode: StatusCodes.Status413PayloadTooLarge);
        }

        if (blob.Length == 0)
        {
            return Results.Text("bad request", statusCode: StatusCodes.Status400BadRequest);
        }

        StoredMessage? stored = store.TryAdd(
            mailbox,
            blob,
            sender,
            now,
            notBefore,
            options.MailboxMaxMessages,
            options.MailboxMaxBytes,
            options.MaxTotalBytes,
            options.UnclaimedMaxBytes,
            options.ClientMaxBytes,
            out AddRefusal refusal);
        return refusal == AddRefusal.None
            ? Results.Json(new PostResponse(stored!.Id), statusCode: StatusCodes.Status201Created)
            : Refused(refusal);
    }

    /// <summary>Only <c>application/octet-stream</c> (any case, any parameters) is taken: a browser sends that type
    /// only after a CORS preflight, which the relay never answers, so a web page cannot post with a simple
    /// request.</summary>
    internal static bool IsOctetStream(string? contentType)
    {
        return MediaTypeHeaderValue.TryParse(contentType, out MediaTypeHeaderValue? parsed)
            && string.Equals(parsed.MediaType, "application/octet-stream", StringComparison.OrdinalIgnoreCase);
    }

    private static IResult List(
        string key,
        HttpContext context,
        IMailboxStore store,
        RequestAuthenticator authenticator,
        TimeProvider time,
        IOptions<RelayOptions> settings)
    {
        return ListOf(key, key, context, store, authenticator, time, settings);
    }

    private static IResult ListChannel(
        string key,
        HttpContext context,
        IMailboxStore store,
        RequestAuthenticator authenticator,
        TimeProvider time,
        IOptions<RelayOptions> settings)
    {
        return ListOf(key, ChannelMailbox(key), context, store, authenticator, time, settings);
    }

    /// <summary>The signature is by <paramref name="key"/> over the full request path, so one signed for the other
    /// mailbox of the key does not verify here; the nonce and the claim are kept under
    /// <paramref name="mailbox"/>.</summary>
    private static IResult ListOf(
        string key,
        string mailbox,
        HttpContext context,
        IMailboxStore store,
        RequestAuthenticator authenticator,
        TimeProvider time,
        IOptions<RelayOptions> settings)
    {
        if (!MailboxKey.TryParse(key, out byte[] publicKey))
        {
            return Results.Text("bad request", statusCode: StatusCodes.Status400BadRequest);
        }

        if (!authenticator.IsAuthorized(context.Request, mailbox, publicKey))
        {
            return Results.Text(Unauthorized, statusCode: StatusCodes.Status401Unauthorized);
        }

        DateTimeOffset now = time.GetUtcNow();
        store.Claim(mailbox, now);
        DateTimeOffset notBefore = now - settings.Value.Retention;
        List<ListedMessage> listed = store.List(mailbox, notBefore, MaxListed)
            .Select(message => new ListedMessage(message.Id, message.ReceivedAt, Convert.ToBase64String(message.Blob)))
            .ToList();
        return Results.Json(listed);
    }

    private static IResult Delete(
        string key,
        string id,
        HttpContext context,
        IMailboxStore store,
        RequestAuthenticator authenticator,
        TimeProvider time)
    {
        return DeleteFrom(key, key, id, context, store, authenticator, time);
    }

    private static IResult DeleteChannel(
        string key,
        string id,
        HttpContext context,
        IMailboxStore store,
        RequestAuthenticator authenticator,
        TimeProvider time)
    {
        return DeleteFrom(key, ChannelMailbox(key), id, context, store, authenticator, time);
    }

    private static IResult DeleteFrom(
        string key,
        string mailbox,
        string id,
        HttpContext context,
        IMailboxStore store,
        RequestAuthenticator authenticator,
        TimeProvider time)
    {
        if (!MailboxKey.TryParse(key, out byte[] publicKey))
        {
            return Results.Text("bad request", statusCode: StatusCodes.Status400BadRequest);
        }

        if (!authenticator.IsAuthorized(context.Request, mailbox, publicKey))
        {
            return Results.Text(Unauthorized, statusCode: StatusCodes.Status401Unauthorized);
        }

        store.Claim(mailbox, time.GetUtcNow());

        // The id is not format-checked: it is only a bound SQL parameter, and an unknown one is a 404; so is the id
        // of a message in the key's other mailbox.
        return store.Delete(mailbox, id)
            ? Results.NoContent()
            : NotFound();
    }

    /// <summary>The relay holds <c>MaxTotalBytes</c>, or the unclaimed mailboxes hold <c>UnclaimedMaxBytes</c>: 507,
    /// which a client retries later like any 5xx.</summary>
    private static IResult StoreFull()
    {
        return Results.Text("relay full", statusCode: StatusCodes.Status507InsufficientStorage);
    }

    /// <summary>The answer to a refused post: 507 for the relay or the unclaimed pool, 429 for the client or the
    /// mailbox.</summary>
    private static IResult Refused(AddRefusal refusal)
    {
        return refusal switch
        {
            AddRefusal.StoreFull or AddRefusal.UnclaimedFull => StoreFull(),
            AddRefusal.ClientFull => ClientFull(),
            _ => MailboxFull(),
        };
    }

    /// <summary>The client's messages hold <c>ClientMaxBytes</c>.</summary>
    private static IResult ClientFull()
    {
        return Results.Text("client full", statusCode: StatusCodes.Status429TooManyRequests);
    }

    private static IResult MailboxFull()
    {
        return Results.Text("mailbox full", statusCode: StatusCodes.Status429TooManyRequests);
    }

    /// <summary>Reads the body up to <paramref name="max"/> bytes; null when it is longer.</summary>
    internal static async Task<byte[]?> ReadAtMostAsync(Stream body, int max, CancellationToken cancel)
    {
        byte[] buffer = new byte[max + 1];
        int total = 0;
        try
        {
            while (total < buffer.Length)
            {
                int read = await body.ReadAsync(buffer.AsMemory(total), cancel);
                if (read == 0)
                {
                    break;
                }

                total += read;
            }
        }
        catch (BadHttpRequestException error) when (error.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return null;
        }

        return total > max ? null : buffer[..total];
    }

    private sealed class PostResponse
    {
        public PostResponse(string id)
        {
            Id = id;
        }

        public string Id { get; }
    }

    private sealed class ListedMessage
    {
        public ListedMessage(string id, DateTimeOffset receivedAt, string blob)
        {
            Id = id;
            ReceivedAt = receivedAt;
            Blob = blob;
        }

        public string Id { get; }

        public DateTimeOffset ReceivedAt { get; }

        public string Blob { get; }
    }
}
