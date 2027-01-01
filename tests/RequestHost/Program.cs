using System.Text.Json;
using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Core.Relay;
using Verdict.Identity;
using Verdict.Requests;

namespace RequestHost;

/// <summary>Runs a proposer, a decider and a stranger on three data folders with the public types of
/// <c>Verdict.Requests</c>. Every step is checked; the first one that fails ends the host with exit code 1.
/// <c>--break byte</c>, <c>--break stranger</c> and <c>--break remove</c> leave out what the step is about (the changed
/// byte, the missing contact, the withdrawal before the removal), so that step must fail: they show that a failing step
/// reaches the exit code. <c>--crash</c> and <c>--resume</c> with a folder are the two halves of a crash
/// (<see cref="Crash"/>).</summary>
internal static class Program
{
    private static readonly DateTimeOffset Deadline = FixedTime.Now.AddDays(3);

    private static async Task<int> Main(string[] arguments)
    {
        if (arguments is ["--crash" or "--resume", string folder])
        {
            return await CrashAsync(folder, resume: arguments[0] == "--resume");
        }

        string broken = arguments is ["--break", string name] ? name : "";
        string root = Directory.CreateTempSubdirectory("verdict-request-host-").FullName;
        try
        {
            await RunAsync(root, broken);
            Console.WriteLine("The request was received, answered and guarded.");
            return 0;
        }
        catch (StepFailedException error)
        {
            Console.Error.WriteLine("Failed: " + error.Message);
            return 1;
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<int> CrashAsync(string folder, bool resume)
    {
        try
        {
            if (resume)
            {
                await Crash.ResumeAsync(folder);
                Console.WriteLine("The saved answer was sent once and decided the request.");
            }
            else
            {
                await Crash.StopAsync(folder);
            }

            return 0;
        }
        catch (StepFailedException error)
        {
            Console.Error.WriteLine("Failed: " + error.Message);
            return 1;
        }
    }

    private static async Task RunAsync(string root, string broken)
    {
        using MemoryRelay relay = new();
        using HttpClient http = new(relay, disposeHandler: false);
        string first = Path.Combine(root, "Alice");
        FolderState before = FolderCheck.Look(first);
        Check(before == FolderState.NewFolder && !Directory.Exists(first), "the check says new and creates nothing");
        using RequestService proposer = Open(root, "Alice", http);
        FolderState after = FolderCheck.Look(first);
        Check(after == FolderState.Ready, "the check says ready once the service made the folder");
        Console.WriteLine("The folder check said " + before + " before the first open and " + after + " after it.");
        using RequestService decider = Open(root, "Bob", http);
        using RequestService stranger = Open(root, "Mallory", http);
        Check(relay.Posted == 0, "creating a service sends nothing");
        Introduce(proposer, decider);
        Introduce(decider, proposer);

        // A second program on the decider's folder, opened before the request arrives.
        using RequestService second = Open(root, "Bob", http);
        string key = await ReceiveAsync(proposer, decider);
        await AnswerAsync(proposer, decider, second, key);
        await RefuseASecondVerdictAsync(root, relay, decider, key);

        // A request from a sender who is no contact of the decider.
        Introduce(stranger, decider);
        if (broken == "stranger")
        {
            Introduce(decider, stranger);
        }

        Send(stranger, decider, "Do you know me?");
        await PollAsync(stranger);
        await RefuseAsync(relay, decider, "a request from an unknown sender");

        // A request from a contact, with one byte changed on its way.
        Send(proposer, decider, "Was I changed?");
        await PollAsync(proposer);
        if (broken != "byte")
        {
            relay.ChangeAByte(decider.OwnId);
        }

        await RefuseAsync(relay, decider, "a request with a changed byte");
        await RemoveAsync(proposer, decider, broken);
    }

    // A contact who decides in an open request stays; once the request is withdrawn the contact goes.
    private static async Task RemoveAsync(RequestService proposer, RequestService decider, string broken)
    {
        RemovePeerResult refused = await proposer.RemovePeerAsync(decider.OwnId);
        Check(refused.Refusal == RequestService.PeerInOpenRequests, "a contact in an open request is kept");
        Check(
            refused.Blocking.Count == 1 && refused.Blocking[0].Question == "Was I changed?",
            "the open request is named");
        Check(proposer.Peers.Count == 1, "the refused removal changes nothing");

        if (broken != "remove")
        {
            Check(proposer.Withdraw(refused.Blocking[0].Key, null) is null, "the open request is withdrawn");
        }

        Check(proposer.RemovePeer(decider.OwnId).Refusal is null, "the contact is removed");
        Check(proposer.Peers.Count == 0, "the contact is gone");
        ParticipantView person = proposer.Sent[0].Participants[0];
        Check(person.Name == "Bob" && person.Removed, "the old request shows the name of the removed contact");
        Console.WriteLine("The contact was removed.");
    }

    // The decider sees every part of the request as the proposer wrote it.
    private static async Task<string> ReceiveAsync(RequestService proposer, RequestService decider)
    {
        string sent = Send(proposer, decider, "Which database?");
        Check(proposer.Comment(sent, "We need it by spring.") is null, "the proposer comments");
        await PollAsync(proposer, decider);

        Check(decider.Inbox.Count == 1, "the request is in the inbox");
        RequestView request = decider.Inbox[0];
        Check(request.AskerName == "Alice" && !request.IsMine, "the proposer is shown");
        Check(request.Question == "Which database?", "the question is shown");
        Check(request.Context == "We outgrow files.", "the context is shown");
        Check(request.Rule == DecisionRule.SingleOwner, "the rule is shown");
        Check(request.Deadline == Deadline, "the deadline is shown");
        Check(request.Status == RequestStatus.Open && request.IsDecider, "the decider is asked");
        Check(
            request.Options.Select(option => option.Title).SequenceEqual(["SQLite", "Postgres"]),
            "the options are shown");
        Check(
            request.Options[0].Pros.SequenceEqual(["One file", "No server"])
                && request.Options[0].Cons.SequenceEqual(["One writer"]),
            "the pros and cons are shown");
        Check(
            !request.Options[0].Recommended && request.Options[1].Recommended, "the recommendation is shown");
        Check(
            request.Comments.Count == 1 && request.Comments[0].AuthorName == "Alice"
                && request.Comments[0].Text == "We need it by spring.",
            "the comment is shown");
        return request.Key;
    }

    // The decider comments in the second program and decides in the first; the proposer then holds both, and the
    // second program knows the answer.
    private static async Task AnswerAsync(
        RequestService proposer, RequestService decider, RequestService second, string key)
    {
        Check(second.Comment(key, "I know both.") is null, "the decider comments in the second program");
        await PollAsync(decider, proposer);
        Check(
            decider.GiveVerdict(key, decider.Inbox[0].Options[1].Id, "It scales.") is null,
            "the decider gives a verdict");
        Check(
            second.GiveVerdict(key, decider.Inbox[0].Options[0].Id, null) == RequestService.AnsweredElsewhere,
            "another verdict in the second program is refused");
        await PollAsync(decider, proposer);

        RequestView answered = proposer.Sent[0];
        Check(
            answered.Comments.Any(comment => comment.AuthorName == "Bob" && comment.Text == "I know both."),
            "the proposer holds the comment");
        Check(
            answered.Status == RequestStatus.Decided && answered.DecidedTitle == "Postgres",
            "the proposer holds the verdict");
        Check(
            answered.DecidedBy.Count == 1 && answered.DecidedBy[0].Name == "Bob"
                && answered.DecidedBy[0].Reason == "It scales.",
            "the proposer holds the reason");
        await PollAsync(decider);
    }

    private static async Task RefuseASecondVerdictAsync(
        string root, MemoryRelay relay, RequestService decider, string key)
    {
        string before = JsonSerializer.Serialize(decider.Inbox);
        string[] files = [Path.Combine(root, "Bob", "requests.json"), Path.Combine(root, "Bob", "outbox.json")];
        byte[][] stored = files.Select(File.ReadAllBytes).ToArray();
        int posted = relay.Posted;

        Check(
            decider.GiveVerdict(key, decider.Inbox[0].Options[0].Id, "No, that one.") == RequestService.VerdictGiven,
            "a second verdict is refused");
        Check(
            files.Zip(stored, (file, bytes) => File.ReadAllBytes(file).SequenceEqual(bytes)).All(same => same),
            "the refused verdict changes no file");
        Check(JsonSerializer.Serialize(decider.Inbox) == before, "the refused verdict changes no request");
        await PollAsync(decider);
        Check(relay.Posted == posted, "the refused verdict sends nothing");
    }

    private static async Task RefuseAsync(MemoryRelay relay, RequestService decider, string what)
    {
        int refused = decider.RefusedCount;
        string before = JsonSerializer.Serialize(decider.Inbox);
        Check(relay.Waiting(decider.OwnId) == 1, what + " reaches the mailbox");

        await PollAsync(decider);

        Check(JsonSerializer.Serialize(decider.Inbox) == before, what + " is not in the inbox");
        Check(decider.RefusedCount == refused + 1, what + " is refused");
        Check(relay.Waiting(decider.OwnId) == 0, what + " is removed from the relay");
    }

    internal static RequestService Open(string root, string name, HttpClient http)
    {
        RequestService service = new(new RequestServiceOptions
        {
            Folder = Path.Combine(root, name),
            Time = new FixedTime(),
            Random = new SystemRandomSource(),
            Nonces = new RandomNonceSource(),
            Curve = new BouncyCurve25519(),
            Http = http,
            Words = word => word,
            IntakeOn = false,
            ContextStatusOn = false,
            DeadlinesOn = false,
        });
        Check(service.SaveSettings(name, "https://relay.example/") is null, "the settings are saved");
        return service;
    }

    internal static void Introduce(RequestService service, RequestService contact)
    {
        Check(service.AddPeer(contact.OwnCard!) is null, "a contact is added");
    }

    internal static string Send(RequestService from, RequestService to, string question)
    {
        ProposeDraft draft = new()
        {
            Question = question,
            Context = "We outgrow files.",
            Rule = DecisionRule.SingleOwner,
            Deadline = Deadline,
            Recommended = 1,
        };
        draft.Options[0].Title = "SQLite";
        draft.Options[0].Pros = "One file\nNo server";
        draft.Options[0].Cons = "One writer";
        draft.Options[1].Title = "Postgres";
        draft.Deciders.Add(to.OwnId);
        (string? key, string? error) = from.Send(draft);
        Check(error is null, "a request is sent");
        return key!;
    }

    internal static async Task PollAsync(params RequestService[] services)
    {
        foreach (RequestService service in services)
        {
            await service.PollOnceAsync(CancellationToken.None);
        }
    }

    internal static void Check(bool holds, string step)
    {
        if (!holds)
        {
            throw new StepFailedException(step);
        }
    }

    /// <summary>A clock that stands still, so the run does not depend on the time of day.</summary>
    private sealed class FixedTime : TimeProvider
    {
        public static readonly DateTimeOffset Now = new(2026, 3, 2, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow()
        {
            return Now;
        }
    }

    private sealed class StepFailedException : Exception
    {
        public StepFailedException(string step)
            : base(step)
        {
        }
    }
}
