using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Verdict.Relay.Tests;

/// <summary>One relay in <c>WebApplicationFactory</c> on a data folder, with the fake clock and the client IP taken
/// from the <c>X-Test-Client-Ip</c> header (the client-IP test middleware). <see cref="Restart"/> starts a new host on
/// the same folder. Optional service overrides replace parts of the relay (the update tests' fakes).</summary>
internal sealed class RelayHost : IDisposable
{
    public const string ClientIpHeader = "X-Test-Client-Ip";
    public const string DefaultClientIp = "203.0.113.10";

    private readonly Dictionary<string, string?> settings;
    private readonly Action<IServiceCollection>? overrides;
    private WebApplicationFactory<Program> factory;

    public RelayHost(
        TempFolder folder,
        FakeTimeProvider clock,
        Dictionary<string, string?>? extra = null,
        Action<IServiceCollection>? overrides = null)
    {
        Folder = folder;
        Clock = clock;
        this.overrides = overrides;
        settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Relay:DataFolder"] = folder.Path,
        };
        foreach (KeyValuePair<string, string?> setting in extra ?? [])
        {
            settings[setting.Key] = setting.Value;
        }

        factory = Create();
        Client = factory.CreateClient();
    }

    public TempFolder Folder { get; }

    public FakeTimeProvider Clock { get; }

    public HttpClient Client { get; private set; }

    public IMailboxStore Store => factory.Services.GetRequiredService<IMailboxStore>();

    public IServiceProvider Services => factory.Services;

    public string DatabaseFile => System.IO.Path.Combine(Folder.Path, SqliteMailboxStore.FileName);

    /// <summary>Stops this host and starts a new one on the same data folder and clock.</summary>
    public void Restart()
    {
        Client.Dispose();
        factory.Dispose();
        factory = Create();
        Client = factory.CreateClient();
    }

    public void Dispose()
    {
        Client.Dispose();
        factory.Dispose();
    }

    private WebApplicationFactory<Program> Create()
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            foreach (KeyValuePair<string, string?> setting in settings)
            {
                builder.UseSetting(setting.Key, setting.Value);
            }

            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<TimeProvider>(Clock);
                services.AddSingleton<IStartupFilter, ClientIpStartupFilter>();
                overrides?.Invoke(services);
            });
        });
    }

    /// <summary>Sets the connection's remote address from the test header, before the relay's own middleware.</summary>
    private sealed class ClientIpStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        {
            return app =>
            {
                app.Use(async (HttpContext context, RequestDelegate inner) =>
                {
                    string ip = context.Request.Headers[ClientIpHeader].FirstOrDefault() ?? DefaultClientIp;
                    context.Connection.RemoteIpAddress = IPAddress.Parse(ip);
                    await inner(context);
                });
                next(app);
            };
        }
    }
}
