using Verdict.Core;
using Verdict.Identity;
using Verdict.Requests;

namespace RequestHost;

/// <summary>A program that is killed while it polls and saves, in two runs on one folder. The first
/// (<see cref="StopAsync"/>) leaves an answer that is saved but not sent and then holds <c>relay.lock</c> and
/// <c>identity.lock</c> until the test kills it; the second (<see cref="ResumeAsync"/>) must find both locks free
/// and send that answer once.</summary>
internal static class Crash
{
    public const string Ready = "Ready to be killed.";

    public static async Task StopAsync(string root)
    {
        using MemoryRelay relay = new();
        using HttpClient http = new(relay, disposeHandler: false);
        using RequestService proposer = Program.Open(root, "Alice", http);
        using RequestService decider = Program.Open(root, "Bob", http);
        Program.Introduce(proposer, decider);
        Program.Introduce(decider, proposer);
        string key = Program.Send(proposer, decider, "Which database?");
        await Program.PollAsync(proposer, decider);
        Program.Check(
            decider.GiveVerdict(key, decider.Inbox[0].Options[1].Id, "It scales.") is null,
            "the decider gives a verdict");

        // The poll fetches before it sends, so the answer stays in the outbox.
        Task held = relay.HoldFetches();
        Task poll = decider.PollOnceAsync(CancellationToken.None);
        await held;
        using PeerStore.PeerLock files =
            new PeerStore(Path.Combine(root, "Bob")).LockForChange(TimeSpan.FromSeconds(10));
        Console.WriteLine(Ready);
        await poll;
        Program.Check(false, "the program is killed before its poll ends");
    }

    public static async Task ResumeAsync(string root)
    {
        using MemoryRelay relay = new();
        using HttpClient http = new(relay, disposeHandler: false);
        using RequestService proposer = Program.Open(root, "Alice", http);
        using RequestService decider = Program.Open(root, "Bob", http);

        await Program.PollAsync(decider);
        Program.Check(relay.Posted == 1, "the saved answer is sent once");
        await Program.PollAsync(proposer);

        Program.Check(
            proposer.Sent[0].Status == RequestStatus.Decided && proposer.Sent[0].DecidedTitle == "Postgres",
            "the answer decides the request");
        int posted = relay.Posted;
        await Program.PollAsync(decider);
        Program.Check(relay.Posted == posted, "the answer is not sent again");
    }
}
