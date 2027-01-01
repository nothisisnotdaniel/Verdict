#if OLD_APP || OLD_SERVICE
using Verdict.Core.Identity;
using Verdict.Core.Relay;
using Verdict.Identity;
#if OLD_APP
using Service = Verdict.Desktop.VerdictApp;
using ServiceOptions = Verdict.Desktop.VerdictAppOptions;
#else
using Service = Verdict.Requests.RequestService;
using ServiceOptions = Verdict.Requests.RequestServiceOptions;
#endif

namespace OldBuilds;

/// <summary>Built against an old commit: does one step on a data folder and prints how it ended.</summary>
internal static class Old
{
    private static async Task<int> Main(string[] arguments)
    {
        string step = arguments[0];
        string folder = arguments[1];
        string card = arguments[2];
        try
        {
            switch (step)
            {
                case "Load":
                    new PeerStore(folder).Load(Own(folder));
                    break;
                case "LoadIfChanged":
                    new PeerStore(folder).LoadIfChanged(Own(folder));
                    break;
                case "Change":
                    PublicIdentity own = Own(folder);
                    new PeerStore(folder).Change(own, book => book.Add(PeerCard.Parse(card)));
                    break;
                case "start":
                    await RunAsync(folder, card, wait: false);
                    break;
                case "running":
                    await RunAsync(folder, card, wait: true);
                    break;
                default:
                    return 2;
            }

            Console.WriteLine(Lines.Done);
        }
        catch (IdentityException error)
        {
            Console.WriteLine(Lines.Refused + error.Message);
        }

        return 0;
    }

    private static PublicIdentity Own(string folder)
    {
        InstanceKeys keys = new KeyStore(new BouncyCurve25519(), new SystemRandomSource()).LoadOrCreate(folder);
        return new PublicIdentity("Old", keys.SigningKey, keys.SealingKey);
    }

    // Opens the folder, then (once the other program has converted it, when asked to wait) adds a contact, polls and
    // closes.
    private static async Task RunAsync(string folder, string card, bool wait)
    {
        using EmptyRelay relay = new();
        using HttpClient http = new(relay, disposeHandler: false);
        using Service service = new(new ServiceOptions
        {
            Folder = folder,
            Time = TimeProvider.System,
            Random = new SystemRandomSource(),
            Nonces = new RandomNonceSource(),
            Curve = new BouncyCurve25519(),
            Http = http,
#if OLD_SERVICE
            Words = word => word,
#endif
        });
        if (wait)
        {
            Console.WriteLine(Lines.Opened);
            if (Console.ReadLine() != Lines.Continue)
            {
                throw new InvalidOperationException("The driver ended.");
            }
        }

        Console.WriteLine("add a contact: " + (service.AddPeer(card) ?? "done"));
        await service.PollOnceAsync(CancellationToken.None);
        Console.WriteLine("poll: " + relay.Requests + " request(s)");
    }
}
#endif
