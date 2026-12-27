using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Photino.Blazor;
using Velopack;
using Verdict.Core.Identity;
using Verdict.Core.Relay;
using Verdict.Identity;

namespace Verdict.Desktop;

/// <summary>Runs Velopack's install and update hooks first, opens the data folder <c>&lt;ApplicationData&gt;/Verdict</c>
/// through <see cref="VerdictApp"/>, starts polling once settings name a relay URL and the update loop
/// (docs/update.md), and shows the window (docs/desktop.md). A refused data file shows its fixed message instead of
/// the pages.</summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // First, before anything else: Velopack's install, update and uninstall hooks run here and may exit.
        VelopackApp.Build().Run();
        string folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Verdict");
        using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(30) };
        VerdictApp? verdict = null;
        string? error = null;
        try
        {
            verdict = new VerdictApp(new VerdictAppOptions
            {
                Folder = folder,
                Time = TimeProvider.System,
                Random = new SystemRandomSource(),
                Nonces = new RandomNonceSource(),
                Curve = new BouncyCurve25519(),
                Http = http,
                UpdateSources = channel => new VelopackUpdateSource(
                    channel, UpdateChannels.OfBuild(UpdateChannels.CurrentVersion)),
            });
        }
        catch (IdentityException refused)
        {
            error = refused.Message;
        }

        try
        {
            PhotinoBlazorAppBuilder builder = PhotinoBlazorAppBuilder.CreateDefault(args);
            builder.Services.AddSingleton(new StartResult(verdict, error));
            if (verdict is not null)
            {
                builder.Services.AddSingleton(verdict);
            }

            builder.RootComponents.Add<App>("app");
            PhotinoBlazorApp app = builder.Build();
            app.MainWindow
                .SetTitle("Verdict")
                .SetSize(1100, 750)
                .SetGrantBrowserPermissions(false);
            verdict?.Start();
            app.Run();
        }
        finally
        {
            verdict?.Dispose();
        }
    }
}

/// <summary>What the start gave the window: the app, or the fixed message of a refused data file, shown in the
/// language of the system culture (the Language setting is in the refused file).</summary>
internal sealed class StartResult
{
    public StartResult(VerdictApp? app, string? error, CultureInfo? systemCulture = null)
    {
        App = app;
        Error = error;
        Texts = new Texts(systemCulture ?? CultureInfo.CurrentUICulture);
    }

    /// <summary>The texts of the start error.</summary>
    public Texts Texts { get; }

    public VerdictApp? App { get; }

    public string? Error { get; }
}
