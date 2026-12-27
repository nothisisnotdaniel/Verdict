using Microsoft.Extensions.Logging;
using Verdict.Relay.Updates;

namespace Verdict.Relay.Tests.Updates;

/// <summary>A relay install as a test sets it: by default an updatable linux-x64 single-file release build.</summary>
internal sealed class FakeInstall : IRelayInstall
{
    public string Version { get; set; } = "1.2.0+abc123";

    public string? RuntimeId { get; set; } = RelayInstalls.RuntimeLinuxX64;

    public string ExecutablePath { get; set; } = "";

    public bool IsSingleFile { get; set; } = true;

    public bool InContainer { get; set; }
}

/// <summary>Counts restarts instead of stopping the host.</summary>
internal sealed class FakeRestarter : IRelayRestarter
{
    private int count;

    public int Count => Volatile.Read(ref count);

    public void Restart()
    {
        Interlocked.Increment(ref count);
    }
}

/// <summary>Keeps every log line the relay writes (category and rendered message), for checks on the
/// text.</summary>
internal sealed class LogCapture : ILoggerProvider
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<LogLine> lines = new();

    public IReadOnlyList<LogLine> Lines => lines.ToArray();

    /// <summary>The messages of the update service, in order.</summary>
    public IReadOnlyList<string> Updates => Lines
        .Where(line => line.Category == typeof(RelayUpdateService).FullName)
        .Select(line => line.Message)
        .ToArray();

    public ILogger CreateLogger(string categoryName)
    {
        return new Logger(categoryName, lines);
    }

    public void Dispose()
    {
    }

    private sealed class Logger : ILogger
    {
        private readonly string category;
        private readonly System.Collections.Concurrent.ConcurrentQueue<LogLine> lines;

        public Logger(string category, System.Collections.Concurrent.ConcurrentQueue<LogLine> lines)
        {
            this.category = category;
            this.lines = lines;
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lines.Enqueue(new LogLine(category, logLevel, formatter(state, exception)));
        }
    }
}

internal sealed class LogLine
{
    public LogLine(string category, LogLevel level, string message)
    {
        Category = category;
        Level = level;
        Message = message;
    }

    public string Category { get; }

    public LogLevel Level { get; }

    public string Message { get; }
}
