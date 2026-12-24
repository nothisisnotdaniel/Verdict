using Microsoft.Extensions.Options;

namespace Verdict.Relay;

/// <summary>Answers <c>421</c> to a request whose <c>Host</c> is not one of the relay's own names: <c>localhost</c>,
/// <c>127.0.0.1</c>, <c>[::1]</c> and the <c>Relay:HostNames</c> entries. A page on a DNS-rebinding name that
/// resolves to the relay's address sends its own name, so it cannot reach any endpoint. Only the request's
/// <c>Host</c> (Kestrel's parsed value, or <c>:authority</c> on HTTP/2) is read, never a forwarded header; the port
/// is ignored and the name must equal an allowed one without regard to case. The answer has no body and no header
/// that holds a name.</summary>
internal sealed class HostCheck
{
    private static readonly string[] Loopback = ["localhost", "127.0.0.1", "[::1]"];

    private readonly HashSet<string> allowed;

    public HostCheck(IOptions<RelayOptions> options)
    {
        allowed = new HashSet<string>(Loopback, StringComparer.OrdinalIgnoreCase);
        allowed.UnionWith(options.Value.HostNames);
    }

    /// <summary>True when <paramref name="host"/>'s name, without its port, equals an allowed name.</summary>
    public bool Allows(HostString host)
    {
        if (!host.HasValue)
        {
            return false;
        }

        string name = host.Host;
        return name.Length > 0 && allowed.Contains(name);
    }

    /// <summary>The middleware: refuses with 421 and stops, or calls <paramref name="next"/>.</summary>
    public static Task CheckAsync(HttpContext context, RequestDelegate next)
    {
        HostCheck check = context.RequestServices.GetRequiredService<HostCheck>();
        if (check.Allows(context.Request.Host))
        {
            return next(context);
        }

        context.Response.StatusCode = StatusCodes.Status421MisdirectedRequest;
        return Task.CompletedTask;
    }
}
