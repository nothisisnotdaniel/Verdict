using System.Collections.Concurrent;
using System.Net;

namespace Verdict.Relay.Tests.Updates;

/// <summary>The GitHub side of a relay update: answers set per URL (anything else is 404), and every request
/// recorded. No request leaves the test.</summary>
internal sealed class FakeGitHub : HttpMessageHandler
{
    private readonly ConcurrentDictionary<string, Func<HttpResponseMessage>> answers = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<SeenRequest> requests = new();

    public int Count => requests.Count;

    public IReadOnlyList<SeenRequest> Requests => requests.ToArray();

    public void Serve(string url, byte[] body)
    {
        Answer(url, () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    }

    public void Answer(string url, Func<HttpResponseMessage> answer)
    {
        answers[url] = answer;
    }

    public void Fail(string url, Func<Exception> error)
    {
        answers[url] = () => throw error();
    }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        string url = request.RequestUri!.AbsoluteUri;
        requests.Enqueue(new SeenRequest(request));
        HttpResponseMessage response = answers.TryGetValue(url, out Func<HttpResponseMessage>? answer)
            ? answer()
            : new HttpResponseMessage(HttpStatusCode.NotFound);
        response.RequestMessage ??= request;
        return Task.FromResult(response);
    }

    /// <summary>The handler factory disposes its handlers when they expire; this one belongs to the test.</summary>
    protected override void Dispose(bool disposing)
    {
    }
}

/// <summary>One request <see cref="FakeGitHub"/> saw.</summary>
internal sealed class SeenRequest
{
    public SeenRequest(HttpRequestMessage request)
    {
        Method = request.Method;
        Url = request.RequestUri!.AbsoluteUri;
        UserAgent = request.Headers.TryGetValues("User-Agent", out IEnumerable<string>? agents)
            ? string.Join(" ", agents)
            : null;
        HeaderNames = request.Headers.Select(header => header.Key).ToArray();
    }

    public HttpMethod Method { get; }

    public string Url { get; }

    public string? UserAgent { get; }

    public IReadOnlyList<string> HeaderNames { get; }
}

/// <summary>A body of <c>length</c> zero bytes made while it is read, without a length header.</summary>
internal sealed class ZeroStream : Stream
{
    private readonly long length;
    private long position;

    public ZeroStream(long length)
    {
        this.length = length;
    }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        int read = (int)Math.Min(count, length - position);
        Array.Clear(buffer, offset, read);
        position += read;
        return read;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        throw new NotSupportedException();
    }

    public override void SetLength(long value)
    {
        throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        throw new NotSupportedException();
    }
}

/// <summary>A body whose <c>Content-Length</c> claims <c>length</c> bytes; nothing is sent if it is read.</summary>
internal sealed class ClaimedLengthContent : HttpContent
{
    private readonly long length;

    public ClaimedLengthContent(long length)
    {
        this.length = length;
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
    {
        return Task.CompletedTask;
    }

    protected override bool TryComputeLength(out long length)
    {
        length = this.length;
        return true;
    }
}
