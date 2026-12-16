using Verdict.Core.Outputs;

namespace Verdict.Core.Tests.Outputs;

/// <summary>Decision records for the output tests, built from <see cref="Requests"/> on a fixed fake clock.</summary>
internal static class Records
{
    /// <summary>The decided request from <see cref="Requests.InStatus"/> (Ann chose b, "cheaper").</summary>
    public static DecisionRecord Decided()
    {
        FakeTimeProvider clock = new(Requests.Start);
        return DecisionRecord.From(Requests.InStatus(clock, RequestStatus.Decided));
    }

    /// <summary>A decided single-owner record with the given id, question, context, option b's title, round and
    /// superseded decision.</summary>
    public static DecisionRecord With(
        string id = "request-1",
        string question = "Which database?",
        string context = "We need one by Q1.",
        string titleB = "Option B",
        string reason = "cheaper",
        string pro = "cheap",
        string con = "slow",
        string decider = "ann",
        ContextSource? source = null,
        DecisionRule rule = DecisionRule.SingleOwner,
        int round = 1,
        DecisionRef? supersedes = null)
    {
        DecisionOption a = new("a", "Option A", ["fast"], ["costly"]);
        DecisionOption b = new("b", titleB, [pro], [con]);
        ParticipantId ann = new(decider);
        return new DecisionRecord(
            id,
            Requests.Asker,
            question,
            context,
            [a, b],
            "a",
            [ann],
            [Requests.Eve],
            rule,
            [new Verdict(ann, "b", Requests.Start, reason)],
            "b",
            Requests.Start,
            source,
            round,
            supersedes);
    }

    /// <summary>A majority record of two deciders (one without a reason), from Context, with times that have
    /// fractions of a second and a non-UTC offset.</summary>
    public static DecisionRecord Rich()
    {
        DecisionOption a = new("a", "Option A", ["fast", "proven"], []);
        DecisionOption b = new("b", "Option \"B\" <b>&amp;</b>", [], ["slow\r\nreally"]);
        DecisionOption c = new("c", "Option C", [], []);
        ParticipantId bob = new("bob");
        ParticipantId cid = new("cid");
        DateTimeOffset decided = new DateTimeOffset(2026, 12, 15, 10, 30, 0, TimeSpan.FromHours(1)).AddTicks(1234567);
        return new DecisionRecord(
            "request-9",
            Requests.Asker,
            "Which queue?\u2028Really?",
            "Line one\nline two \u202E evil",
            [a, b, c],
            null,
            [Requests.Ann, bob, cid],
            [],
            DecisionRule.Majority,
            [
                new Verdict(Requests.Ann, "a", Requests.Start.AddMinutes(1), null),
                new Verdict(bob, "a", decided, "it is \"fast\"\n!d fake"),
            ],
            "a",
            decided,
            new ContextSource("Projects/Queue.md", "q-12"));
    }
}

/// <summary>A channel that answers from a script and counts its calls; it can block until released.</summary>
internal sealed class ScriptedChannel : IOutputChannel
{
    private readonly Queue<Func<PublishResult>> script = new();
    private readonly Lock gate = new();
    private int calls;
    private TaskCompletionSource? gateOpen;

    public ScriptedChannel(string name, params Func<PublishResult>[] answers)
    {
        Name = name;
        foreach (Func<PublishResult> answer in answers)
        {
            script.Enqueue(answer);
        }
    }

    public string Name { get; }

    public int Calls => Volatile.Read(ref calls);

    /// <summary>Makes every call wait until <see cref="Release"/>.</summary>
    public void Block()
    {
        gateOpen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public void Release()
    {
        gateOpen?.TrySetResult();
    }

    public async Task<PublishResult> PublishAsync(DecisionRecord record, CancellationToken cancel)
    {
        Interlocked.Increment(ref calls);
        if (gateOpen is not null)
        {
            await gateOpen.Task.WaitAsync(cancel);
        }

        Func<PublishResult> answer;
        lock (gate)
        {
            answer = script.Count > 1 ? script.Dequeue() : script.Peek();
        }

        return answer();
    }
}
