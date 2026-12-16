namespace Verdict.Desktop.Tests;

/// <summary>An update source with no network (job 716): it records each call and answers as set. Thread-safe,
/// because the update loop calls it from a pool thread while the test reads it.</summary>
internal sealed class FakeUpdateSource : IUpdateSource
{
    private readonly Lock gate = new();
    private readonly List<string> calls = [];
    private readonly TaskCompletionSource<bool> never = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public FakeUpdateSource(UpdateChannel channel)
    {
        Channel = channel;
    }

    public UpdateChannel Channel { get; }

    /// <summary>What <see cref="IsInstalled"/> answers.</summary>
    public bool Installed { get; set; } = true;

    /// <summary>The newer version <see cref="CheckAsync"/> finds, or null for none.</summary>
    public string? Newer { get; set; }

    /// <summary>Thrown by the member it names ("IsInstalled", "CheckAsync", "DownloadAsync"), when set.</summary>
    public Exception? Throw { get; set; }

    public string? ThrowIn { get; set; }

    /// <summary>When true, <see cref="CheckAsync"/> never completes.</summary>
    public bool Hang { get; set; }

    public string? FoundVersion { get; private set; }

    /// <summary>The member names in call order.</summary>
    public IReadOnlyList<string> Calls
    {
        get
        {
            lock (gate)
            {
                return calls.ToArray();
            }
        }
    }

    public int Count(string member)
    {
        lock (gate)
        {
            return calls.Count(call => call == member);
        }
    }

    public bool IsInstalled
    {
        get
        {
            Record(nameof(IsInstalled));
            return Installed;
        }
    }

    public Task<bool> CheckAsync()
    {
        Record(nameof(CheckAsync));
        if (Hang)
        {
            return never.Task;
        }

        FoundVersion = Newer;
        return Task.FromResult(Newer is not null);
    }

    public Task DownloadAsync()
    {
        Record(nameof(DownloadAsync));
        return Task.CompletedTask;
    }

    public void ApplyOnExit()
    {
        Record(nameof(ApplyOnExit));
    }

    private void Record(string member)
    {
        lock (gate)
        {
            calls.Add(member);
        }

        if (Throw is not null && ThrowIn == member)
        {
            throw Throw;
        }
    }
}

/// <summary>The source factory of the tests: makes a <see cref="FakeUpdateSource"/> per call, set up by
/// <see cref="Setup"/>, and records the channel of each call.</summary>
internal sealed class FakeUpdateSources
{
    private readonly Lock gate = new();
    private readonly List<FakeUpdateSource> made = [];

    /// <summary>Applied to each new source before the loop uses it.</summary>
    public Action<FakeUpdateSource> Setup { get; set; } = _ => { };

    public IReadOnlyList<FakeUpdateSource> Made
    {
        get
        {
            lock (gate)
            {
                return made.ToArray();
            }
        }
    }

    /// <summary>Every member call of every source made so far, counted by name.</summary>
    public int Count(string member)
    {
        return Made.Sum(source => source.Count(member));
    }

    public IUpdateSource Make(UpdateChannel channel)
    {
        FakeUpdateSource source = new(channel);
        Setup(source);
        lock (gate)
        {
            made.Add(source);
        }

        return source;
    }
}
