using System.Diagnostics;

namespace Verdict.Relay.Tests;

/// <summary>Waits for an observable state (a counter, a file), bounded by a named limit; never for time
/// itself.</summary>
internal static class Wait
{
    public static readonly TimeSpan BackgroundWorkLimit = TimeSpan.FromSeconds(10);

    public static void Until(Func<bool> condition, string what)
    {
        Stopwatch watch = Stopwatch.StartNew();
        SpinWait spin = default;
        while (!condition())
        {
            if (watch.Elapsed > BackgroundWorkLimit)
            {
                Assert.Fail($"Timed out after {BackgroundWorkLimit.TotalSeconds} s waiting for {what}.");
            }

            spin.SpinOnce(sleep1Threshold: 10);
        }
    }
}
