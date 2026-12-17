using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Verdict.Tests.Shared;

namespace Verdict.Core.Tests.Outputs;

/// <summary>A minimal HTTP proxy on <c>127.0.0.1</c>, port 0. It reads the head of one request per connection
/// (a <c>CONNECT</c> from a client that tunnels), records it and then either answers with a fixed status and
/// <c>Connection: close</c>, opens a tunnel to a fixed loopback port (whatever host the <c>CONNECT</c> names, so no
/// name is ever looked up), or never answers. It counts every accepted connection.</summary>
internal sealed class LoopbackConnectProxy : IAsyncDisposable
{
    private const int MaxHeaderBytes = 64 * 1024;

    private readonly TcpListener listener;
    private readonly HttpStatusCode? status;
    private readonly string? header;
    private readonly int? tunnelPort;
    private readonly ConcurrentQueue<LoopbackRequest> requests = new();
    private readonly ConcurrentQueue<Task> served = new();
    private readonly CancellationTokenSource stop = new();
    private readonly Task loop;
    private int connections;

    private LoopbackConnectProxy(HttpStatusCode? status, string? header, int? tunnelPort)
    {
        this.status = status;
        this.header = header;
        this.tunnelPort = tunnelPort;
        listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        loop = Task.Run(AcceptAsync);
    }

    public int Port { get; }

    /// <summary>The proxy URL for a channel's <c>proxy</c> setting.</summary>
    public Uri Address => new("http://127.0.0.1:" + Port.ToString(CultureInfo.InvariantCulture));

    public int Connections => Volatile.Read(ref connections);

    public IReadOnlyList<LoopbackRequest> Requests => [.. requests];

    /// <summary>A proxy that answers every request with <paramref name="status"/> and, when given, one more header
    /// line (<c>Name: value</c>).</summary>
    public static LoopbackConnectProxy Answering(HttpStatusCode status, string? header = null)
    {
        return new LoopbackConnectProxy(status, header, null);
    }

    /// <summary>A proxy that answers 200 and then carries the bytes to and from <c>127.0.0.1:port</c>.</summary>
    public static LoopbackConnectProxy TunnellingTo(int port)
    {
        return new LoopbackConnectProxy(null, null, port);
    }

    /// <summary>A proxy that reads the request and never answers; it holds the connection until the client closes
    /// it or the proxy is disposed.</summary>
    public static LoopbackConnectProxy Silent()
    {
        return new LoopbackConnectProxy(null, null, null);
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        listener.Stop();
        await loop.WaitAsync(Waits.BackgroundWorkLimit);
        await Task.WhenAll(served).WaitAsync(Waits.BackgroundWorkLimit);
        stop.Dispose();
    }

    private async Task AcceptAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (SocketException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            Interlocked.Increment(ref connections);
            served.Enqueue(HandleAsync(client));
        }
    }

    /// <summary>Serves one connection; a client that goes away and the proxy's own stop end it quietly.</summary>
    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                await ServeAsync(client.GetStream());
            }
            catch (IOException)
            {
                // The client or the tunnel target went away.
            }
            catch (SocketException)
            {
                // The tunnel target refused the connection.
            }
            catch (ObjectDisposedException)
            {
                // One side of a tunnel was closed while the other still copied.
            }
            catch (OperationCanceledException)
            {
                // The proxy was disposed.
            }
        }
    }

    private async Task ServeAsync(NetworkStream stream)
    {
        byte[] buffer = new byte[8192];
        List<byte> received = [];
        int headerEnd = -1;
        while (headerEnd < 0)
        {
            int count = await stream.ReadAsync(buffer, stop.Token);
            if (count == 0 || received.Count + count > MaxHeaderBytes)
            {
                return;
            }

            received.AddRange(buffer.AsSpan(0, count));
            headerEnd = IndexOfBlankLine(received);
        }

        string head = Encoding.ASCII.GetString(received.GetRange(0, headerEnd).ToArray());
        string[] lines = head.Split("\r\n");
        string[] requestLine = lines[0].Split(' ');
        Dictionary<string, string> headers = new(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines.Skip(1))
        {
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            }
        }

        // What followed the head in the same reads: nothing, for a client that waits for the tunnel.
        byte[] early = [.. received.GetRange(headerEnd + 4, received.Count - headerEnd - 4)];
        requests.Enqueue(new LoopbackRequest(requestLine[0], requestLine[1], headers, early));

        if (status is { } fixedStatus)
        {
            StringBuilder answer = new();
            answer.Append(CultureInfo.InvariantCulture, $"HTTP/1.1 {(int)fixedStatus} Status\r\n");
            if (header is not null)
            {
                answer.Append(header).Append("\r\n");
            }

            answer.Append("Content-Length: 0\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(Encoding.ASCII.GetBytes(answer.ToString()), stop.Token);
            await stream.FlushAsync(stop.Token);
            return;
        }

        if (tunnelPort is not { } port)
        {
            // Never answer: hold the connection until the client closes it (or the proxy stops).
            while (await stream.ReadAsync(buffer, stop.Token) > 0)
            {
            }

            return;
        }

        using TcpClient target = new();
        await target.ConnectAsync(IPAddress.Loopback, port, stop.Token);
        NetworkStream upstream = target.GetStream();
        await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), stop.Token);
        if (early.Length > 0)
        {
            await upstream.WriteAsync(early, stop.Token);
        }

        // Until one side closes; closing both then ends the other copy (HandleAsync swallows how it ends).
        Task up = stream.CopyToAsync(upstream, stop.Token);
        Task down = upstream.CopyToAsync(stream, stop.Token);
        await Task.WhenAny(up, down);
        target.Close();
        stream.Close();
        await Task.WhenAll(up, down);
    }

    private static int IndexOfBlankLine(List<byte> bytes)
    {
        for (int i = 0; i + 3 < bytes.Count; i++)
        {
            if (bytes[i] == '\r' && bytes[i + 1] == '\n' && bytes[i + 2] == '\r' && bytes[i + 3] == '\n')
            {
                return i;
            }
        }

        return -1;
    }
}
