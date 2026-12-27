using System.Net;

namespace Verdict.Relay.Tests;

/// <summary>AC-6: GET lists only the key's unexpired messages; DELETE removes one message of that mailbox.</summary>
public sealed class MailboxTests
{
    [Fact]
    public async Task GetReturnsOnlyThatKeysMessagesOldestFirst()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        string first = await Relays.PostedIdAsync(host.Client, Relays.Ann.Mailbox, [1]);
        host.Clock.Advance(TimeSpan.FromSeconds(5));
        string second = await Relays.PostedIdAsync(host.Client, Relays.Ann.Mailbox, [2]);
        string bobs = await Relays.PostedIdAsync(host.Client, Relays.Bob.Mailbox, [3]);

        List<(string Id, DateTimeOffset ReceivedAt, byte[] Blob)> anns = await Relays.ListAsync(host, Relays.Ann, 1);
        List<(string Id, DateTimeOffset ReceivedAt, byte[] Blob)> bobsList =
            await Relays.ListAsync(host, Relays.Bob, 1);

        Assert.Equal([first, second], anns.Select(message => message.Id));
        Assert.Equal([Relays.Start, Relays.Start.AddSeconds(5)], anns.Select(message => message.ReceivedAt));
        Assert.Equal(bobs, Assert.Single(bobsList).Id);
    }

    [Fact]
    public async Task GetReturnsAtMost100MessagesOldestFirst()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        for (int i = 0; i < 101; i++)
        {
            host.Store.TryAdd(
                Relays.Ann.Mailbox,
                [(byte)i],
                null,
                Relays.Start.AddSeconds(i - 200),
                DateTimeOffset.MinValue,
                int.MaxValue,
                long.MaxValue,
                long.MaxValue,
                long.MaxValue,
                long.MaxValue,
                out _);
        }

        List<(string Id, DateTimeOffset ReceivedAt, byte[] Blob)> listed = await Relays.ListAsync(host, Relays.Ann, 1);

        Assert.Equal(100, listed.Count);
        Assert.Equal([(byte)0], listed[0].Blob);
        Assert.Equal([(byte)99], listed[^1].Blob);
    }

    [Fact]
    public async Task DeleteRemovesOneMessageWith204AndThen404()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        string first = await Relays.PostedIdAsync(host.Client, Relays.Ann.Mailbox, [1]);
        string second = await Relays.PostedIdAsync(host.Client, Relays.Ann.Mailbox, [2]);

        using HttpResponseMessage deleted = await DeleteAsync(host, Relays.Ann, first, 1);
        using HttpResponseMessage again = await DeleteAsync(host, Relays.Ann, first, 2);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal(second, Assert.Single(await Relays.ListAsync(host, Relays.Ann, 3)).Id);
    }

    [Fact]
    public async Task DeleteOfAnotherMailboxesMessageReturns404AndLeavesItAlone()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());
        string bobs = await Relays.PostedIdAsync(host.Client, Relays.Bob.Mailbox, [3]);

        using HttpResponseMessage response = await DeleteAsync(host, Relays.Ann, bobs, 1);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(bobs, Assert.Single(await Relays.ListAsync(host, Relays.Bob, 2)).Id);
    }

    [Fact]
    public async Task HealthAnswersOk()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());

        using HttpResponseMessage response = await host.Client.GetAsync(new Uri("/health", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<HttpResponseMessage> DeleteAsync(RelayHost host, TestKey key, string id, int nonce)
    {
        using HttpRequestMessage request = key.Signed(
            HttpMethod.Delete,
            "/mailboxes/" + key.Mailbox + "/messages/" + id,
            host.Clock.GetUtcNow(),
            Nonces.Of(nonce));
        return await host.Client.SendAsync(request);
    }
}
