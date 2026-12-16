using System.Reflection;
using System.Runtime.InteropServices;

namespace Verdict.Relay.Updates;

/// <summary>What the relay knows about its own install: the running version, its channel, the runtime and the
/// executable. Tests use a fake.</summary>
internal interface IRelayInstall
{
    /// <summary>The informational version (<c>-p:Version</c> of a release build, maybe with
    /// <c>+&lt;commit&gt;</c>).</summary>
    public string Version { get; }

    /// <summary>The runtime id of a relay archive (<c>osx-arm64</c>, <c>win-x64</c>, <c>linux-x64</c>,
    /// <c>linux-arm64</c>), or null on any other OS or architecture.</summary>
    public string? RuntimeId { get; }

    /// <summary>The full path of the running executable.</summary>
    public string ExecutablePath { get; }

    /// <summary>True for a self-contained single-file executable (the release archives' kind).</summary>
    public bool IsSingleFile { get; }

    /// <summary>True inside a container (<c>DOTNET_RUNNING_IN_CONTAINER=true</c>).</summary>
    public bool InContainer { get; }
}

/// <summary>The rules that follow from an <see cref="IRelayInstall"/>.</summary>
internal static class RelayInstalls
{
    public const string RuntimeOsxArm64 = "osx-arm64";
    public const string RuntimeWinX64 = "win-x64";
    public const string RuntimeLinuxX64 = "linux-x64";
    public const string RuntimeLinuxArm64 = "linux-arm64";

    /// <summary>The build's channel: develop for a version with a SemVer prerelease label, release otherwise.</summary>
    public static UpdateChannel BuildChannel(this IRelayInstall install)
    {
        return RelayVersion.ChannelOf(install.Version);
    }

    /// <summary>The version as logged: without the <c>+&lt;commit&gt;</c> part.</summary>
    public static string ShownVersion(this IRelayInstall install)
    {
        return RelayVersion.Core(install.Version);
    }

    /// <summary>Why this build cannot update itself, or null when it can.</summary>
    public static string? CannotUpdateReason(this IRelayInstall install)
    {
        RelayVersion? version = RelayVersion.Parse(install.Version);
        if (version is null || version.Text == RelayVersion.DevelopmentVersion)
        {
            return "development build";
        }

        if (install.InContainer)
        {
            return "running in a container";
        }

        if (!install.IsSingleFile)
        {
            return "not a single-file executable";
        }

        if (install.RuntimeId is null)
        {
            return "unsupported runtime";
        }

        return null;
    }

    /// <summary>The executable's file name in a relay archive: <c>verdict-relay.exe</c> on win-x64, otherwise
    /// <c>verdict-relay</c>.</summary>
    public static string ExecutableName(string runtimeId)
    {
        return runtimeId == RuntimeWinX64 ? "verdict-relay.exe" : "verdict-relay";
    }

    /// <summary>The relay archive's extension: <c>.zip</c> on win-x64, otherwise <c>.tar.gz</c>.</summary>
    public static string ArchiveExtension(string runtimeId)
    {
        return runtimeId == RuntimeWinX64 ? ".zip" : ".tar.gz";
    }

    /// <summary>The runtime id of a relay archive for an OS and process architecture; null for any other.</summary>
    public static string? RuntimeOf(OSPlatform? os, Architecture architecture)
    {
        if (os == OSPlatform.OSX && architecture == Architecture.Arm64)
        {
            return RuntimeOsxArm64;
        }

        if (os == OSPlatform.Windows && architecture == Architecture.X64)
        {
            return RuntimeWinX64;
        }

        if (os == OSPlatform.Linux)
        {
            return architecture switch
            {
                Architecture.X64 => RuntimeLinuxX64,
                Architecture.Arm64 => RuntimeLinuxArm64,
                _ => null,
            };
        }

        return null;
    }
}

/// <summary>The running relay's install.</summary>
internal sealed class RelayInstall : IRelayInstall
{
    public RelayInstall()
    {
        Version = typeof(RelayInstall).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion ?? "";
        ExecutablePath = Environment.ProcessPath ?? "";
        RuntimeId = RelayInstalls.RuntimeOf(CurrentOs(), RuntimeInformation.ProcessArchitecture);
        IsSingleFile = SingleFile(ExecutablePath, AppContext.BaseDirectory);
        InContainer = string.Equals(
            Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"),
            "true",
            StringComparison.OrdinalIgnoreCase);
    }

    public string Version { get; }

    public string? RuntimeId { get; }

    public string ExecutablePath { get; }

    public bool IsSingleFile { get; }

    public bool InContainer { get; }

    /// <summary>A single-file relay runs as <c>verdict-relay[.exe]</c> with no <c>verdict-relay.dll</c> next to it;
    /// <c>dotnet run</c> and a normal publish have the dll, and tests or <c>dotnet verdict-relay.dll</c> run another
    /// executable. (Not <c>Assembly.Location</c>, which the single-file analyzer flags.)</summary>
    internal static bool SingleFile(string processPath, string baseDirectory)
    {
        string name = Path.GetFileNameWithoutExtension(processPath);
        return string.Equals(name, "verdict-relay", StringComparison.Ordinal)
            && !File.Exists(Path.Combine(baseDirectory, "verdict-relay.dll"));
    }

    private static OSPlatform? CurrentOs()
    {
        if (OperatingSystem.IsMacOS())
        {
            return OSPlatform.OSX;
        }

        if (OperatingSystem.IsWindows())
        {
            return OSPlatform.Windows;
        }

        return OperatingSystem.IsLinux() ? OSPlatform.Linux : null;
    }
}
