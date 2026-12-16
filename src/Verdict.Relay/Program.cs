namespace Verdict.Relay;

/// <summary>The relay host: a small ASP.NET minimal API, run as a systemd or Windows service, a launchd daemon or a
/// container (deploy/relay/). Public and partial so tests can start it in <c>WebApplicationFactory</c>.</summary>
public partial class Program
{
    public const string HealthCheckArgument = "--health-check";

    public static int Main(string[] args)
    {
        if (args.Length >= 1 && args[0] == HealthCheckArgument)
        {
            return HealthCheck(args.Length > 1 ? args[1] : "http://127.0.0.1:5480/health");
        }

        Build(args).Run();
        return 0;
    }

    /// <summary>For container health checks (the runtime image has no curl): 0 when the relay answers /health.</summary>
    private static int HealthCheck(string url)
    {
        try
        {
            using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(5) };
            using HttpResponseMessage response = http.GetAsync(new Uri(url)).GetAwaiter().GetResult();
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch (HttpRequestException)
        {
            return 1;
        }
        catch (TaskCanceledException)
        {
            return 1;
        }
    }

    internal static WebApplication Build(string[] args)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
        builder.Host.UseSystemd();
        builder.Host.UseWindowsService();

        builder.Services.Configure<RelayOptions>(builder.Configuration.GetSection(RelayOptions.Section));
        // A zero or negative limit would refuse every post; the error names the setting and nothing else.
        builder.Services.AddOptions<RelayOptions>()
            .Validate(options => options.ClientMaxBytes > 0, nameof(RelayOptions.ClientMaxBytes))
            .Validate(options => options.UnclaimedMaxBytes > 0, nameof(RelayOptions.UnclaimedMaxBytes))
            .Validate(options => options.UnclaimedRetentionDays > 0, nameof(RelayOptions.UnclaimedRetentionDays))
            .ValidateOnStart();
        builder.Services
            .AddOptions<Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions>()
            .Configure<Microsoft.Extensions.Options.IOptions<RelayOptions>>((kestrel, relay) =>
            {
                kestrel.AddServerHeader = false;
                kestrel.Limits.MaxRequestBodySize = relay.Value.MaxBlobBytes;
            });
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IMailboxStore, SqliteMailboxStore>();
        builder.Services.AddSingleton<RequestAuthenticator>();
        builder.Services.AddSingleton<ClientRateLimiter>();
        builder.Services.AddSingleton<ClientShare>();
        builder.Services.AddHostedService<PurgeService>();
        builder.Services.AddHostedService<BackupService>();

        WebApplication app = builder.Build();
        app.Use(MailboxEndpoints.LimitAsync);
        MailboxEndpoints.Map(app);
        return app;
    }
}
