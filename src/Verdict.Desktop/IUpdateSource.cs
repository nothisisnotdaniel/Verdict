namespace Verdict.Desktop;

/// <summary>Where <see cref="StartupUpdate"/> gets a newer build of the desktop app from (docs/update.md). The app
/// has one real source, the GitHub releases of this repository; tests use a fake, so no test touches the
/// network.</summary>
internal interface IUpdateSource
{
    /// <summary>True only for a copy put there by the installer; every other copy is never checked or changed.</summary>
    public bool IsInstalled { get; }

    /// <summary>The version the last <see cref="CheckAsync"/> found, or null.</summary>
    public string? FoundVersion { get; }

    /// <summary>Asks the release feed for a newer version and remembers it. True when there is one.</summary>
    public Task<bool> CheckAsync();

    /// <summary>Downloads the version the last <see cref="CheckAsync"/> found.</summary>
    public Task DownloadAsync();

    /// <summary>Has the downloaded version put in place once the app has closed; the app is not started again.</summary>
    public void ApplyOnExit();
}
