namespace Verdict.Core.Tests;

/// <summary>A clock that stands still at a fixed instant until a test moves it (no package).</summary>
internal sealed class FakeTimeProvider : TimeProvider
{
    private DateTimeOffset now;

    public FakeTimeProvider(DateTimeOffset start)
    {
        now = start;
    }

    public override DateTimeOffset GetUtcNow()
    {
        return now;
    }

    public void Advance(TimeSpan by)
    {
        now = now.Add(by);
    }
}
