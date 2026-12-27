using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Verdict.Core.Identity;
using Verdict.Core.Relay;
using Verdict.Core.Tests.Relay;
using Verdict.Identity;
using Verdict.Tests.Shared;

namespace Verdict.Core.Tests.Identity;

/// <summary>AC-4: the instance keys sign relay requests the real relay accepts, and a sealed message travels
/// through it and opens.</summary>
public sealed class RelaySigningTests : IDisposable
{
    private readonly TempFolder temp = new();

    public void Dispose()
    {
        // temp holds the relay's data folder (relay.db); the relay is disposed in the test, before this runs.
        TempFolders.Delete(temp.Path);
    }

    [Fact]
    public async Task RelayClientWithInstanceKeysFetchesItsOwnMailboxFromTheRealRelay()
    {
        FakeTimeProvider clock = new(Requests.Start);
        InstanceKeys ann = new KeyStore(Instances.Curve, new FixedRandomSource(1))
            .LoadOrCreate(Path.Combine(temp.Path, "ann"));
        InstanceKeys bob = new KeyStore(Instances.Curve, new FixedRandomSource(2))
            .LoadOrCreate(Path.Combine(temp.Path, "bob"));
        PeerBook annsBook = Instances.Book(ann, bob);
        byte[] blob = Instances.Envelope.Seal(bob, ann.Identity("ann"), "test", [1, 2, 3], new FixedRandomSource(3));

        using (WebApplicationFactory<global::Verdict.Relay.Program> relay = Relay(clock))
        {
            using HttpClient http = relay.CreateClient();
            RelayClient bobs = new(http, http.BaseAddress!, bob, clock, new FakeNonceSource());
            RelayClient anns = new(http, http.BaseAddress!, ann, clock, new FakeNonceSource());

            IReadOnlyList<RelayMessage> before = await anns.FetchAsync(CancellationToken.None);
            RelayPostResult posted = await bobs.PostAsync(ann.SigningKey, blob, CancellationToken.None);
            IReadOnlyList<RelayMessage> fetched = await anns.FetchAsync(CancellationToken.None);

            Assert.Empty(before);
            Assert.Equal(RelayPostOutcome.Delivered, posted.Outcome);
            RelayMessage message = Assert.Single(fetched);
            OpenedMessage opened = Instances.Envelope.Open(ann, annsBook, message.Blob);
            Assert.Equal(bob.SigningKey, opened.Sender.SigningKey);
            Assert.Equal(new byte[] { 1, 2, 3 }, opened.Payload);
            Assert.True(await anns.DeleteAsync(message.Id, CancellationToken.None));
        }

        Assert.Equal(ann.SigningKey, ((IRelaySigner)ann).PublicKey);
    }

    private WebApplicationFactory<global::Verdict.Relay.Program> Relay(FakeTimeProvider clock)
    {
        string folder = Path.Combine(temp.Path, "relay");
        return new WebApplicationFactory<global::Verdict.Relay.Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Relay:DataFolder", folder);
            builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(clock));
        });
    }
}
