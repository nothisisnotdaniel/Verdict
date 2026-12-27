using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Verdict.Relay.Tests;

/// <summary>AC-2 (sizes, keys), AC-3 (opaque bytes) and job 715 (only <c>application/octet-stream</c>).</summary>
public sealed class PostTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(1000)]
    [InlineData(65536)]
    public async Task PostWithinTheSizeLimitReturns201AndAnId(int size)
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());

        using HttpResponseMessage response = await Relays.PostAsync(host.Client, Relays.Ann.Mailbox, new byte[size]);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(string.IsNullOrEmpty(body.RootElement.GetProperty("id").GetString()));
        Assert.Equal(1, Relays.CountMessages(host.DatabaseFile));
    }

    [Fact]
    public async Task PostOver65536BytesReturns413AndStoresNothing()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());

        using HttpResponseMessage response = await Relays.PostAsync(host.Client, Relays.Ann.Mailbox, new byte[65537]);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal(0, Relays.CountMessages(host.DatabaseFile));
    }

    [Fact]
    public async Task ChunkedPostOver65536BytesReturns413AndStoresNothing()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        using HttpRequestMessage request = new(HttpMethod.Post, "/mailboxes/" + Relays.Ann.Mailbox);
        request.Content = new StreamContent(new MemoryStream(new byte[65537]));
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Headers.TransferEncodingChunked = true;

        using HttpResponseMessage response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal(0, Relays.CountMessages(host.DatabaseFile));
    }

    [Fact]
    public async Task EmptyPostReturns400AndStoresNothing()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());

        using HttpResponseMessage response = await Relays.PostAsync(host.Client, Relays.Ann.Mailbox, []);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, Relays.CountMessages(host.DatabaseFile));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAB")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA+")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task PostToAMalformedKeyReturns400AndStoresNothing(string key)
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());

        using HttpResponseMessage response = await Relays.PostAsync(host.Client, Uri.EscapeDataString(key), [1, 2, 3]);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, Relays.CountMessages(host.DatabaseFile));
    }

    [Theory]
    [InlineData("text/plain")]
    [InlineData("application/x-www-form-urlencoded")]
    [InlineData("multipart/form-data; boundary=x")]
    [InlineData("application/json")]
    [InlineData(null)]
    public async Task PostWithAnotherOrNoContentTypeReturns415AndStoresNothing(string? contentType)
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());

        using HttpResponseMessage response = await PostTypedAsync(host, Relays.Ann.Mailbox, contentType, [1, 2, 3]);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Equal("unsupported media type", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, Relays.CountMessages(host.DatabaseFile));
    }

    [Theory]
    [InlineData("application/octet-stream")]
    [InlineData("APPLICATION/Octet-Stream")]
    [InlineData("application/octet-stream; charset=utf-8")]
    public async Task PostAsOctetStreamInAnyCaseOrWithParametersReturns201(string contentType)
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());

        using HttpResponseMessage response = await PostTypedAsync(host, Relays.Ann.Mailbox, contentType, [1, 2, 3]);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(1, Relays.CountMessages(host.DatabaseFile));
    }

    [Fact]
    public async Task TextPlainPostOver65536BytesReturns415Not413()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());

        using HttpResponseMessage response = await PostTypedAsync(
            host,
            Relays.Ann.Mailbox,
            "text/plain",
            new byte[65537]);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Equal(0, Relays.CountMessages(host.DatabaseFile));
    }

    [Fact]
    public async Task TextPlainPostToAFullRelayReturns415Not507()
    {
        using TempFolder folder = new();
        Dictionary<string, string?> settings = new(StringComparer.Ordinal) { ["Relay:MaxTotalBytes"] = "3" };
        using RelayHost host = new(folder, Relays.Clock(), settings);
        for (int i = 0; i < 3; i++)
        {
            using HttpResponseMessage stored = await Relays.PostAsync(host.Client, Relays.Ann.Mailbox, [1]);
            Assert.Equal(HttpStatusCode.Created, stored.StatusCode);
        }

        using HttpResponseMessage full = await Relays.PostAsync(host.Client, Relays.Ann.Mailbox, [1]);
        using HttpResponseMessage plain = await PostTypedAsync(host, Relays.Ann.Mailbox, "text/plain", [1]);

        Assert.Equal(HttpStatusCode.InsufficientStorage, full.StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, plain.StatusCode);
        Assert.Equal(3, Relays.CountMessages(host.DatabaseFile));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAB")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA+")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task TextPlainPostToAMalformedKeyStillReturns400(string key)
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());

        using HttpResponseMessage response = await PostTypedAsync(host, Uri.EscapeDataString(key), "text/plain", [1]);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, Relays.CountMessages(host.DatabaseFile));
    }

    [Fact]
    public async Task RefusedPostsCountAgainstTheRateAndTheRateAnswers429WhateverTheContentType()
    {
        using TempFolder folder = new();
        Dictionary<string, string?> settings = new(StringComparer.Ordinal) { ["Relay:RequestsPerMinute"] = "3" };
        using RelayHost host = new(folder, Relays.Clock(), settings);
        for (int i = 0; i < 3; i++)
        {
            using HttpResponseMessage refused = await PostTypedAsync(host, Relays.Ann.Mailbox, "text/plain", [1]);
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, refused.StatusCode);
        }

        using HttpResponseMessage plain = await PostTypedAsync(host, Relays.Ann.Mailbox, "text/plain", [1]);
        using HttpResponseMessage octet = await Relays.PostAsync(host.Client, Relays.Ann.Mailbox, [1]);

        Assert.Equal(HttpStatusCode.TooManyRequests, plain.StatusCode);
        Assert.Equal("too many requests", await plain.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.TooManyRequests, octet.StatusCode);
        Assert.Equal("too many requests", await octet.Content.ReadAsStringAsync());
        Assert.Equal(0, Relays.CountMessages(host.DatabaseFile));
    }

    [Fact]
    public async Task GetDeleteAndHealthAnswerAsBeforeWithATextPlainContentType()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        string id = await Relays.PostedIdAsync(host.Client, Relays.Ann.Mailbox, [7]);
        string path = "/mailboxes/" + Relays.Ann.Mailbox;
        using HttpRequestMessage list = Relays.Ann.Signed(HttpMethod.Get, path, Relays.Start, Nonces.Of(1));
        list.Content = new StringContent("x", Encoding.UTF8, "text/plain");
        using HttpRequestMessage delete = Relays.Ann.Signed(
            HttpMethod.Delete,
            path + "/messages/" + id,
            Relays.Start,
            Nonces.Of(2));
        delete.Content = new StringContent("x", Encoding.UTF8, "text/plain");
        using HttpRequestMessage health = new(HttpMethod.Get, "/health");
        health.Content = new StringContent("x", Encoding.UTF8, "text/plain");

        using HttpResponseMessage listed = await host.Client.SendAsync(list);
        using HttpResponseMessage deleted = await host.Client.SendAsync(delete);
        using HttpResponseMessage healthy = await host.Client.SendAsync(health);

        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        Assert.Contains(id, await listed.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.OK, healthy.StatusCode);
        Assert.Equal("ok", await healthy.Content.ReadAsStringAsync());
        Assert.Equal(0, Relays.CountMessages(host.DatabaseFile));
    }

    public static TheoryData<string> OpaqueBlobs()
    {
        return ["random 1", "random 65536", "json", "sql", "zeros and newlines"];
    }

    [Theory]
    [MemberData(nameof(OpaqueBlobs))]
    public async Task StoredBytesComeBackUnchangedFromTheFileAndFromGet(string kind)
    {
        byte[] blob = Blob(kind);
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());

        string id = await Relays.PostedIdAsync(host.Client, Relays.Ann.Mailbox, blob);

        Assert.Equal(blob, Relays.StoredBlob(host.DatabaseFile, id));
        List<(string Id, DateTimeOffset ReceivedAt, byte[] Blob)> listed = await Relays.ListAsync(host, Relays.Ann, 1);
        (string Id, DateTimeOffset ReceivedAt, byte[] Blob) message = Assert.Single(listed);
        Assert.Equal(id, message.Id);
        Assert.Equal(Relays.Start, message.ReceivedAt);
        Assert.Equal(blob, message.Blob);
    }

    /// <summary>A post with the given Content-Type header (none when null), as a browser or another poster could
    /// send it.</summary>
    private static async Task<HttpResponseMessage> PostTypedAsync(
        RelayHost host,
        string mailbox,
        string? contentType,
        byte[] blob)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "/mailboxes/" + mailbox);
        request.Content = new ByteArrayContent(blob);
        if (contentType is not null)
        {
            request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        }

        return await host.Client.SendAsync(request);
    }

    private static byte[] Blob(string kind)
    {
        Random random = new(680);
        return kind switch
        {
            "random 1" => RandomBytes(random, 1),
            "random 65536" => RandomBytes(random, 65536),
            "json" => Encoding.UTF8.GetBytes("""{"id":"x","receivedAt":"2020-01-01T00:00:00Z","blob":"AAAA"}"""),
            "sql" => Encoding.UTF8.GetBytes("'); DROP TABLE messages; DELETE FROM nonces; --"),
            _ => [0, 0, 10, 13, 10, 0, 255],
        };
    }

    private static byte[] RandomBytes(Random random, int length)
    {
        byte[] bytes = new byte[length];
        random.NextBytes(bytes);
        return bytes;
    }
}
