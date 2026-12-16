using Microsoft.Extensions.DependencyInjection;
using Photino.Blazor;
using Verdict.Core.Identity;
using Verdict.Core.Relay;
using Verdict.Identity;

namespace Verdict.Desktop;

/// <summary>Opens the data folder <c>&lt;ApplicationData&gt;/Verdict</c> through <see cref="VerdictApp"/>, starts
/// polling once settings name a relay URL, and shows the window (docs/desktop.md). A refused data file shows its fixed
/// message instead of the pages.</summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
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

/// <summary>What the start gave the window: the app, or the fixed message of a refused data file.</summary>
internal sealed class StartResult
{
    public StartResult(VerdictApp? app, string? error)
    {
        App = app;
        Error = error;
    }

    public VerdictApp? App { get; }

    public string? Error { get; }
}
