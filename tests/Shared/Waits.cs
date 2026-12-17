using System.Diagnostics;

namespace Verdict.Tests.Shared;

/// <summary>Waits for an observable state, bounded by a named limit; never for time itself. One copy, linked into
/// the core and the desktop test projects.</summary>
internal static class Waits
{
    public static readonly TimeSpan BackgroundWorkLimit = TimeSpan.FromSeconds(10);

    public static void Until(Func<bool> condition, string what)
    {
        Until(condition, what, BackgroundWorkLimit);
    }

    /// <summary>As <see cref="Until(Func{bool}, string)"/>, bounded by <paramref name="limit"/> (the helper's own
    /// tests pass a short one).</summary>
    public static void Until(Func<bool> condition, string what, TimeSpan limit)
    {
        Stopwatch watch = Stopwatch.StartNew();
        SpinWait spin = default;
        while (!condition())
        {
            if (watch.Elapsed > limit)
            {
                Assert.Fail($"Timed out after {limit.TotalSeconds} s waiting for {what}.");
            }

            spin.SpinOnce(sleep1Threshold: 10);
        }
    }

    /// <summary>The result of <paramref name="work"/>, run on a pool thread (so a call that blocks before its first
    /// await cannot hold the test's thread) and bounded by <see cref="BackgroundWorkLimit"/>: past it the test fails
    /// with a message naming <paramref name="what"/> instead of hanging the run.</summary>
    public static Task<T> Within<T>(Func<Task<T>> work, string what)
    {
        return Within(work, what, BackgroundWorkLimit);
    }

    /// <summary>As <see cref="Within{T}(Func{Task{T}}, string)"/>, bounded by <paramref name="limit"/> (the helper's
    /// own tests pass a short one).</summary>
    public static async Task<T> Within<T>(Func<Task<T>> work, string what, TimeSpan limit)
    {
        try
        {
            return await Task.Run(work).WaitAsync(limit);
        }
        catch (TimeoutException)
        {
            Assert.Fail($"Timed out after {limit.TotalSeconds} s waiting for {what}.");
            throw;
        }
    }
}
