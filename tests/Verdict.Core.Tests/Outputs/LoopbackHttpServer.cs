using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Verdict.Tests.Shared;

namespace Verdict.Core.Tests.Outputs;

/// <summary>A minimal HTTP/1.1 server on <c>127.0.0.1</c>, port 0: it accepts connections one at a time, reads one
/// request (headers and a <c>Content-Length</c> body), records it and answers with a fixed status, an optional
/// <c>Location</c> and <c>Connection: close</c>. It counts every accepted connection. With a certificate it speaks TLS
/// on every connection (a client that fails the handshake leaves no request).</summary>
internal sealed class LoopbackHttpServer : IAsyncDisposable
{
    private const int MaxHeaderBytes = 64 * 1024;
    private const int MaxBodyBytes = 4 * 1024 * 1024;

    private readonly TcpListener listener;
    private readonly HttpStatusCode status;
    private readonly Uri? location;
    private readonly X509Certificate2? certificate;
    private readonly ConcurrentQueue<LoopbackRequest> requests = new();
    private readonly CancellationTokenSource stop = new();
    private readonly Task loop;
    private int connections;

    public LoopbackHttpServer(HttpStatusCode status, Uri? location = null)
        : this(status, location, null)
    {
    }

    /// <summary>A server that speaks TLS with <paramref name="certificate"/> when it is not null (the caller keeps
    /// and disposes it).</summary>
    public LoopbackHttpServer(HttpStatusCode status, Uri? location, X509Certificate2? certificate)
    {
        this.status = status;
        this.location = location;
        this.certificate = certificate;
        listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        loop = Task.Run(AcceptAsync);
    }

    public int Port { get; }

    /// <summary>The URL of <paramref name="path"/> on this server.</summary>
    public Uri Url(string path)
    {
        return new Uri("http://127.0.0.1:" + Port.ToString(CultureInfo.InvariantCulture) + path);
    }

    public int Connections => Volatile.Read(ref connections);

    public IReadOnlyList<LoopbackRequest> Requests => [.. requests];

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        listener.Stop();
        try
        {
            await loop.WaitAsync(Waits.BackgroundWorkLimit);
        }
        catch (OperationCanceledException)
        {
            // The accept loop ends by cancellation.
        }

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
            using (client)
            {
                // A read or write cancelled by DisposeAsync throws OperationCanceledException out of this loop on
                // purpose: it ends the loop, and DisposeAsync swallows it.
                try
                {
                    if (certificate is null)
                    {
                        await ServeAsync(client.GetStream());
                    }
                    else
                    {
                        await using SslStream tls = new(client.GetStream(), leaveInnerStreamOpen: false);
                        await tls.AuthenticateAsServerAsync(
                            new SslServerAuthenticationOptions { ServerCertificate = certificate }, stop.Token);
                        await ServeAsync(tls);
                    }
                }
                catch (IOException)
                {
                    // The client went away; nothing to record.
                }
                catch (AuthenticationException)
                {
                    // The TLS handshake failed; nothing to record.
                }
            }
        }
    }

    private async Task ServeAsync(Stream stream)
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

        int length = headers.TryGetValue("Content-Length", out string? text)
            ? int.Parse(text, CultureInfo.InvariantCulture)
            : 0;
        if (length > MaxBodyBytes)
        {
            return;
        }

        List<byte> body = received.GetRange(headerEnd + 4, received.Count - headerEnd - 4);
        while (body.Count < length)
        {
            int count = await stream.ReadAsync(buffer, stop.Token);
            if (count == 0)
            {
                return;
            }

            body.AddRange(buffer.AsSpan(0, count));
        }

        requests.Enqueue(new LoopbackRequest(requestLine[0], requestLine[1], headers, [.. body]));

        StringBuilder answer = new();
        answer.Append(CultureInfo.InvariantCulture, $"HTTP/1.1 {(int)status} Status\r\n");
        if (location is not null)
        {
            answer.Append(CultureInfo.InvariantCulture, $"Location: {location.AbsoluteUri}\r\n");
        }

        answer.Append("Content-Length: 0\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(answer.ToString()), stop.Token);
        await stream.FlushAsync(stop.Token);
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

/// <summary>One request a <see cref="LoopbackHttpServer"/> read.</summary>
internal sealed class LoopbackRequest
{
    public LoopbackRequest(string method, string target, IReadOnlyDictionary<string, string> headers, byte[] body)
    {
        Method = method;
        Target = target;
        Headers = headers;
        Body = body;
    }

    public string Method { get; }

    public string Target { get; }

    public IReadOnlyDictionary<string, string> Headers { get; }

    public byte[] Body { get; }
}
