using System.Buffers.Text;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;

namespace Verdict.Relay;

/// <summary>The invite API (docs/relay.md, "Invites"): a card kept under a random id for 60 minutes and handed out
/// once. Error bodies are fixed texts; the card is never parsed or logged, and the id is never logged.</summary>
internal static class InviteEndpoints
{
    /// <summary>The largest card stored: a peer card is at most 512 characters.</summary>
    public const int MaxCardBytes = 512;

    public const int IdBytes = 16;

    /// <summary>How long the relay keeps an invite that nobody takes.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(60);

    private const int IdLength = 22;

    public static void Map(WebApplication app)
    {
        app.MapPost("/invites/{id}", PostAsync);
        app.MapPost("/invites/{id}/take", Take);
    }

    /// <summary>True for canonical base64url (no padding) of 16 bytes. The same rule as Core's
    /// <c>InviteCode.IsId</c> (the relay does not reference Core): change both together.</summary>
    public static bool IsId(string? id)
    {
        if (id is null || id.Length != IdLength || !MailboxKey.IsBase64Url(id))
        {
            return false;
        }

        byte[] bytes;
        try
        {
            bytes = Base64Url.DecodeFromChars(id);
        }
        catch (FormatException)
        {
            return false;
        }

        return bytes.Length == IdBytes && string.Equals(Base64Url.EncodeToString(bytes), id, StringComparison.Ordinal);
    }

    private static async Task<IResult> PostAsync(
        string id,
        HttpContext context,
        IMailboxStore store,
        TimeProvider time,
        ClientRateLimiter limiter,
        ClientShare share,
        IOptions<RelayOptions> settings)
    {
        RelayOptions options = settings.Value;
        if (!IsId(id))
        {
            return Results.Text("bad request", statusCode: StatusCodes.Status400BadRequest);
        }

        if (!MailboxEndpoints.IsOctetStream(context.Request.ContentType))
        {
            return Results.Text("unsupported media type", statusCode: StatusCodes.Status415UnsupportedMediaType);
        }

        if (context.Request.ContentLength > MaxCardBytes)
        {
            return Results.Text("too large", statusCode: StatusCodes.Status413PayloadTooLarge);
        }

        IHttpMaxRequestBodySizeFeature? limit = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (limit is not null && !limit.IsReadOnly)
        {
            limit.MaxRequestBodySize = MaxCardBytes;
        }

        byte[]? card = await MailboxEndpoints.ReadAtMostAsync(
            context.Request.Body,
            MaxCardBytes,
            context.RequestAborted);
        if (card is null)
        {
            return Results.Text("too large", statusCode: StatusCodes.Status413PayloadTooLarge);
        }

        if (card.Length == 0)
        {
            return Results.Text("bad request", statusCode: StatusCodes.Status400BadRequest);
        }

        DateTimeOffset now = time.GetUtcNow();
        string client = limiter.ClientOf(context);
        InviteRefusal refusal = store.TryAddInvite(
            id,
            card,
            share.SenderOf(client),
            share.NetworkOf(client),
            now,
            now + Lifetime,
            options.MaxInvites,
            options.ClientMaxInvites,
            options.NetworkMaxInvites);
        return refusal switch
        {
            InviteRefusal.None => Results.StatusCode(StatusCodes.Status201Created),
            InviteRefusal.StoreFull => Results.Text("relay full", statusCode: StatusCodes.Status507InsufficientStorage),
            InviteRefusal.ClientFull => Results.Text("client full", statusCode: StatusCodes.Status429TooManyRequests),
            InviteRefusal.NetworkFull => Results.Text(
                "network full",
                statusCode: StatusCodes.Status429TooManyRequests),
            _ => Results.Text("conflict", statusCode: StatusCodes.Status409Conflict),
        };
    }

    /// <summary>Hands the card out once. An unknown, used, expired or malformed id all get the same answer, so the
    /// endpoint tells nothing about which ids exist or existed.</summary>
    private static IResult Take(string id, IMailboxStore store, TimeProvider time)
    {
        byte[]? card = IsId(id) ? store.TakeInvite(id, time.GetUtcNow()) : null;
        return card is null
            ? Results.Text("not found", statusCode: StatusCodes.Status404NotFound)
            : Results.Bytes(card, "application/octet-stream");
    }
}
