using System.Net;
using Microsoft.Extensions.Options;

namespace Verdict.Relay;

/// <summary>A fixed one-minute window of requests per client, on the injected clock. A client is counted by
/// <see cref="ClientShare.PrefixOf"/>: an IPv4 address by itself, an IPv6 address by its /64 prefix.</summary>
internal sealed class ClientRateLimiter
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    // Above this many tracked clients, expired windows are dropped (a normal relay sees a handful of clients;
    // the bound only keeps a flood of addresses from growing the table without end).
    private const int PruneAbove = 10000;

    private readonly Dictionary<string, WindowCount> windows = new(StringComparer.Ordinal);
    private readonly Lock gate = new();
    private readonly TimeProvider time;
    private DateTimeOffset lastPrune = DateTimeOffset.MinValue;
    private readonly RelayOptions options;

    public ClientRateLimiter(TimeProvider time, IOptions<RelayOptions> options)
    {
        this.time = time;
        this.options = options.Value;
    }

    /// <summary>Counts one request of the client (an address as given by <see cref="ClientOf"/>) under its prefix
    /// key; false once that key is over the limit in this window.</summary>
    public bool TryAcquire(string client)
    {
        string key = ClientShare.PrefixOf(client);
        DateTimeOffset now = time.GetUtcNow();
        lock (gate)
        {
            // At most one prune per window, so a flood of new addresses does not scan the table on every request.
            if (windows.Count > PruneAbove && now - lastPrune >= Window)
            {
                Prune(now);
                lastPrune = now;
            }

            if (!windows.TryGetValue(key, out WindowCount? window) || now - window.Start >= Window)
            {
                window = new WindowCount(now);
                windows[key] = window;
            }

            window.Count++;
            return window.Count <= options.RequestsPerMinute;
        }
    }

    /// <summary>The address the limit counts: the connection's, or with <c>TrustForwardedFor</c> and a loopback
    /// connection (a local proxy) the last valid <c>X-Forwarded-For</c> address.</summary>
    public string ClientOf(HttpContext context)
    {
        IPAddress? remote = context.Connection.RemoteIpAddress;
        if (options.TrustForwardedFor && remote is not null && IPAddress.IsLoopback(remote))
        {
            string? forwarded = context.Request.Headers["X-Forwarded-For"].LastOrDefault();
            if (forwarded is not null)
            {
                string last = forwarded.Split(',').Last().Trim();
                if (IPAddress.TryParse(last, out IPAddress? address))
                {
                    return address.ToString();
                }
            }
        }

        return remote?.ToString() ?? "unknown";
    }

    private void Prune(DateTimeOffset now)
    {
        foreach (KeyValuePair<string, WindowCount> entry in windows.ToList())
        {
            if (now - entry.Value.Start >= Window)
            {
                windows.Remove(entry.Key);
            }
        }
    }

    private sealed class WindowCount
    {
        public WindowCount(DateTimeOffset start)
        {
            Start = start;
        }

        public DateTimeOffset Start { get; }

        public int Count { get; set; }
    }
}
