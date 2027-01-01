using System.Net;
using System.Text;

namespace OldBuilds;

/// <summary>A relay in memory with empty mailboxes: it takes every blob and lists none.</summary>
internal sealed class EmptyRelay : HttpMessageHandler
{
    public int Requests { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        Requests++;
        bool post = request.Method == HttpMethod.Post;
        return Task.FromResult(new HttpResponseMessage(post ? HttpStatusCode.Created : HttpStatusCode.OK)
        {
            Content = new StringContent(post ? "{\"id\":\"m1\"}" : "[]", Encoding.UTF8, "application/json"),
        });
    }
}

/// <summary>The lines the two programs exchange.</summary>
internal static class Lines
{
    public const string Opened = "opened";
    public const string Continue = "continue";
    public const string Refused = "refused: ";
    public const string Done = "done";
}
