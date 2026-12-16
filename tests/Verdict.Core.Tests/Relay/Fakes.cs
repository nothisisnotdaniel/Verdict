using System.Diagnostics;
using System.Net;
using System.Text;
using Org.BouncyCastle.Math.EC.Rfc8032;
using Verdict.Core.Relay;

namespace Verdict.Core.Tests.Relay;

/// <summary>A relay signer with a BouncyCastle Ed25519 key made from a seed byte (#2 brings the real keys).</summary>
internal sealed class TestRelaySigner : IRelaySigner
{
    private readonly byte[] privateKey;

    public TestRelaySigner(byte seed)
    {
        privateKey = new byte[Ed25519.SecretKeySize];
        for (int i = 0; i < privateKey.Length; i++)
        {
            privateKey[i] = (byte)(seed * 3 + i);
        }

        PublicKey = new byte[Ed25519.PublicKeySize];
        Ed25519.GeneratePublicKey(privateKey, 0, PublicKey, 0);
    }

    public byte[] PublicKey { get; }

    public byte[] Sign(byte[] data)
    {
        byte[] signature = new byte[Ed25519.SignatureSize];
        Ed25519.Sign(privateKey, 0, data, 0, data.Length, signature, 0);
        return signature;
    }

    public bool Verifies(byte[] data, byte[] signature)
    {
        return Ed25519.Verify(signature, 0, PublicKey, 0, data, 0, data.Length);
    }
}

/// <summary>Fixed nonces: 16 bytes holding a running number, so every nonce differs and every run is the
/// same.</summary>
internal sealed class FakeNonceSource : INonceSource
{
    private int next;

    public byte[] Next()
    {
        byte[] nonce = new byte[16];
        BitConverter.GetBytes(Interlocked.Increment(ref next)).CopyTo(nonce, 0);
        return nonce;
    }
}

/// <summary>One request as the handler saw it.</summary>
internal sealed class RecordedRequest
{
    public RecordedRequest(
        HttpMethod method, Uri uri, Dictionary<string, string> headers, byte[] body, string? contentType = null)
    {
        Method = method;
        Uri = uri;
        Headers = headers;
        Body = body;
        ContentType = contentType;
    }

    public HttpMethod Method { get; }

    public Uri Uri { get; }

    public Dictionary<string, string> Headers { get; }

    public byte[] Body { get; }

    /// <summary>The body's Content-Type header, or null without a body.</summary>
    public string? ContentType { get; }
}

/// <summary>An HTTP handler that records each request and answers from a script (a function of the request);
/// a script that throws acts as a network error.</summary>
internal sealed class FakeHttpHandler : HttpMessageHandler
{
    private readonly List<RecordedRequest> requests = [];
    private readonly Lock gate = new();
    private Func<RecordedRequest, HttpResponseMessage> script;

    public FakeHttpHandler(Func<RecordedRequest, HttpResponseMessage> script)
    {
        this.script = script;
    }

    public int Count
    {
        get
        {
            lock (gate)
            {
                return requests.Count;
            }
        }
    }

    public List<RecordedRequest> Requests
    {
        get
        {
            lock (gate)
            {
                return requests.ToList();
            }
        }
    }

    public static HttpResponseMessage Status(HttpStatusCode status, string body = "")
    {
        return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    public void Answer(Func<RecordedRequest, HttpResponseMessage> next)
    {
        lock (gate)
        {
            script = next;
        }
    }

    /// <summary>Waits (bounded) until the handler has recorded at least <paramref name="count"/> requests.</summary>
    public void WaitForCount(int count)
    {
        Waits.Until(() => Count >= count, $"{count} recorded requests");
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        byte[] body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancel);
        Dictionary<string, string> headers = request.Headers.ToDictionary(
            header => header.Key,
            header => string.Join(",", header.Value),
            StringComparer.OrdinalIgnoreCase);
        RecordedRequest recorded = new(
            request.Method, request.RequestUri!, headers, body, request.Content?.Headers.ContentType?.ToString());
        Func<RecordedRequest, HttpResponseMessage> answer;
        lock (gate)
        {
            requests.Add(recorded);
            answer = script;
        }

        return answer(recorded);
    }
}

/// <summary>An inbox that records what it was given and answers by a rule (accept, refuse or throw).</summary>
internal sealed class FakeRelayInbox : IRelayInbox
{
    private readonly Func<RelayMessage, bool> rule;
    private readonly List<RelayMessage> received = [];
    private readonly Lock gate = new();

    public FakeRelayInbox(Func<RelayMessage, bool> rule)
    {
        this.rule = rule;
    }

    public List<RelayMessage> Received
    {
        get
        {
            lock (gate)
            {
                return received.ToList();
            }
        }
    }

    public Task<bool> AcceptAsync(RelayMessage message, CancellationToken cancel)
    {
        lock (gate)
        {
            received.Add(message);
        }

        return Task.FromResult(rule(message));
    }
}

/// <summary>Waits for an observable state, bounded by a named limit; never for time itself.</summary>
internal static class Waits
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

    /// <summary>The result of <paramref name="work"/>, run on a pool thread (so a call that blocks before its first
    /// await cannot hold the test's thread) and bounded by <see cref="BackgroundWorkLimit"/>: past it the test fails
    /// with a message naming <paramref name="what"/> instead of hanging the run.</summary>
    public static async Task<T> Within<T>(Func<Task<T>> work, string what)
    {
        try
        {
            return await Task.Run(work).WaitAsync(BackgroundWorkLimit);
        }
        catch (TimeoutException)
        {
            Assert.Fail($"Timed out after {BackgroundWorkLimit.TotalSeconds} s waiting for {what}.");
            throw;
        }
    }
}
