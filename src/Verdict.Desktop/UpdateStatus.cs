namespace Verdict.Desktop;

/// <summary>The last update outcome of this run, in memory only (docs/update.md). Thread-safe;
/// <see cref="Changed"/> is raised after each change, on the thread that made it, and a throwing handler is
/// ignored.</summary>
internal sealed class UpdateStatus
{
    private readonly Lock gate = new();
    private UpdateOutcome? last;

    /// <summary>Raised after <see cref="Last"/> changed.</summary>
    public event Action? Changed;

    /// <summary>The outcome of the last check, or null before the first one ended.</summary>
    public UpdateOutcome? Last
    {
        get
        {
            lock (gate)
            {
                return last;
            }
        }

        set
        {
            lock (gate)
            {
                last = value;
            }

            Raise();
        }
    }

    private void Raise()
    {
        if (Changed is not { } changed)
        {
            return;
        }

        foreach (Delegate listener in changed.GetInvocationList())
        {
            try
            {
                ((Action)listener)();
            }
            catch (Exception)
            {
                // A listener's failure never reaches the update loop or the other listeners.
            }
        }
    }
}
