using System.Diagnostics;
using Microsoft.Extensions.Options;
using Verdict.Relay.Updates;

namespace Verdict.Relay;

/// <summary>The relay host: a small ASP.NET minimal API, run as a systemd or Windows service, a launchd daemon or a
/// container (deploy/relay/). Public and partial so tests can start it in <c>WebApplicationFactory</c>.</summary>
public partial class Program
{
    public const string HealthCheckArgument = "--health-check";

    /// <summary>The limit of one update request, the archive download included.</summary>
    private static readonly TimeSpan UpdateTimeout = TimeSpan.FromMinutes(10);

    public static int Main(string[] args)
    {
        if (args.Length >= 1 && args[0] == HealthCheckArgument)
        {
            return HealthCheck(args.Length > 1 ? args[1] : "http://127.0.0.1:5480/health");
        }

        return Run(args, Console.Error);
    }

    /// <summary>Builds and runs the relay. A <c>Relay</c> setting that is out of range, not a number or unknown stops
    /// the start: one line per problem on <paramref name="error"/> (the setting and what it allows, never its value)
    /// and exit code 1. Other start exceptions are not caught. After a self-update (docs/relay.md, "Updates") it
    /// returns 75 under a service manager, or starts the new executable and returns 0.</summary>
    internal static int Run(string[] args, TextWriter error)
    {
        try
        {
            WebApplication app = Build(args);
            RelayRestarter restarter = app.Services.GetRequiredService<RelayRestarter>();
            app.Run();
            return RestartModes.Finish(
                restarter,
                restarter.Mode,
                Environment.ProcessPath ?? "",
                args,
                info => Process.Start(info)?.Dispose());
        }
        catch (Exception exception) when (SettingsErrors(exception) is { } errors)
        {
            foreach (Exception settingsError in errors)
            {
                WriteSettingsError(settingsError, error);
            }

            return 1;
        }
    }

    /// <summary>The settings errors in <paramref name="exception"/>: itself, or every inner exception of an
    /// <see cref="AggregateException"/> (as <c>ValidateOnStart</c> throws for several failing options); null when
    /// any part is another error, which then is not caught.</summary>
    internal static IReadOnlyList<Exception>? SettingsErrors(Exception exception)
    {
        IReadOnlyList<Exception> parts = exception is AggregateException aggregate
            ? aggregate.Flatten().InnerExceptions
            : [exception];
        bool all = parts.Count > 0 && parts.All(part =>
            part is RelaySettingsException
            || (part is OptionsValidationException validation && validation.OptionsType == typeof(RelayOptions)));
        return all ? parts : null;
    }

    private static void WriteSettingsError(Exception exception, TextWriter error)
    {
        if (exception is OptionsValidationException validation)
        {
            foreach (string failure in validation.Failures)
            {
                if (failure == nameof(RelayOptions.HostNames))
                {
                    error.WriteLine(RelayOptions.HostNamesRule);
                    continue;
                }

                SettingRange? range = RelayOptions.Ranges.FirstOrDefault(row => row.Name == failure);
                error.WriteLine(range is null ? "Relay setting " + failure + " is not valid." : range.Rule());
            }

            return;
        }

        error.WriteLine(exception.Message);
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

        // A setting out of its range (a zero limit would refuse every post) stops the start; each failure text is
        // the setting's name and nothing else. A value that is not a number or an unknown key stops it too.
        IConfigurationSection section = builder.Configuration.GetSection(RelayOptions.Section);
        OptionsBuilder<RelayOptions> relayOptions = builder.Services.AddOptions<RelayOptions>()
            .Configure(options => RelaySettingsException.Bind(section, options));
        foreach (SettingRange range in RelayOptions.Ranges)
        {
            relayOptions.Validate(range.Allows, range.Name);
        }

        relayOptions.Validate(
            options => options.HostNames.All(RelayOptions.IsHostName),
            nameof(RelayOptions.HostNames));
        relayOptions.ValidateOnStart();
        builder.Services
            .AddOptions<Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions>()
            .Configure<IOptions<RelayOptions>>((kestrel, relay) =>
            {
                kestrel.AddServerHeader = false;
                kestrel.Limits.MaxRequestBodySize = relay.Value.MaxBlobBytes;
            });
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IMailboxStore, SqliteMailboxStore>();
        builder.Services.AddSingleton<RequestAuthenticator>();
        builder.Services.AddSingleton<ClientRateLimiter>();
        builder.Services.AddSingleton<ClientShare>();
        builder.Services.AddSingleton<HostCheck>();
        builder.Services.AddHostedService<PurgeService>();
        builder.Services.AddHostedService<InviteSweepService>();
        builder.Services.AddHostedService<BackupService>();
        builder.Services.AddSingleton<IRelayInstall, RelayInstall>();
        builder.Services.AddSingleton(services => new RelayRestarter(
            services.GetRequiredService<IHostApplicationLifetime>()));
        builder.Services.AddSingleton<IRelayRestarter>(services => services.GetRequiredService<RelayRestarter>());
        // HTTPS redirects only (SocketsHttpHandler never follows one to http); the factory's request log lines,
        // which hold URLs, are left out.
        builder.Services.AddHttpClient(RelayUpdateService.HttpClientName, client => client.Timeout = UpdateTimeout)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 5,
            })
            .RemoveAllLoggers();
        builder.Services.AddHostedService<RelayUpdateService>();

        WebApplication app = builder.Build();
        // First, ahead of the rate limit, every endpoint and the 404 answer: a request whose Host is not the relay's
        // own name gets 421 (DNS rebinding, docs/relay.md "Host names").
        app.Use(HostCheck.CheckAsync);
        app.Use(MailboxEndpoints.LimitAsync);
        MailboxEndpoints.Map(app);
        InviteEndpoints.Map(app);
        return app;
    }
}
