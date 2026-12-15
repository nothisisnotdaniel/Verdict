using System.Net;
using System.Text;
using System.Text.Json;

namespace Verdict.Relay.Tests;

/// <summary>AC-2 (sizes, keys) and AC-3 (opaque bytes).</summary>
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
