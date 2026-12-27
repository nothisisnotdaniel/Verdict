using System.Diagnostics;
using Microsoft.Extensions.Hosting.Systemd;
using Microsoft.Extensions.Hosting.WindowsServices;

namespace Verdict.Relay.Updates;

/// <summary>How the new executable gets started after an update.</summary>
internal enum RestartMode
{
    /// <summary>systemd, a Windows service or launchd restarts the relay when it exits with
    /// <see cref="RestartModes.ExitCode"/>.</summary>
    ServiceManager,

    /// <summary>No service manager: the relay starts the new executable itself before it exits.</summary>
    SelfStart,
}

internal static class RestartModes
{
    /// <summary>EX_TEMPFAIL: the exit code after an update under a service manager (a non-zero code, so Windows
    /// failure actions with <c>failureflag 1</c> restart the service too).</summary>
    public const int ExitCode = 75;

    /// <summary>The launchd label of deploy/relay/com.verdict.relay.plist.</summary>
    public const string LaunchdLabel = "com.verdict.relay";

    /// <summary><see cref="RestartMode.ServiceManager"/> under systemd, a Windows service or launchd
    /// (<c>XPC_SERVICE_NAME</c> = <c>com.verdict.relay</c>), else <see cref="RestartMode.SelfStart"/>.</summary>
    public static RestartMode Pick(bool systemd, bool windowsService, Func<string, string?> environment)
    {
        if (systemd || windowsService
            || string.Equals(environment("XPC_SERVICE_NAME"), LaunchdLabel, StringComparison.Ordinal))
        {
            return RestartMode.ServiceManager;
        }

        return RestartMode.SelfStart;
    }

    /// <summary>The mode of this process.</summary>
    public static RestartMode Current()
    {
        return Pick(
            SystemdHelpers.IsSystemdService(),
            WindowsServiceHelpers.IsWindowsService(),
            Environment.GetEnvironmentVariable);
    }

    /// <summary>What <c>Program.Run</c> does once the host has stopped: 0 when no restart was asked; after an update
    /// <see cref="ExitCode"/> under a service manager, or for <see cref="RestartMode.SelfStart"/> it starts
    /// <paramref name="executable"/> with the same arguments and working directory and returns 0.</summary>
    public static int Finish(
        RelayRestarter restarter,
        RestartMode mode,
        string executable,
        string[] args,
        Action<ProcessStartInfo> start)
    {
        if (!restarter.Requested)
        {
            return 0;
        }

        if (mode == RestartMode.ServiceManager)
        {
            return ExitCode;
        }

        ProcessStartInfo info = new(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Environment.CurrentDirectory,
        };
        foreach (string arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        start(info);
        return 0;
    }
}

/// <summary>Stops the relay after an update so the new executable runs.</summary>
internal interface IRelayRestarter
{
    public void Restart();
}

/// <summary>Stops the host gracefully (open requests finish, SQLite closes); <c>Program.Run</c> then reads
/// <see cref="Requested"/> (<see cref="RestartModes.Finish"/>).</summary>
internal sealed class RelayRestarter : IRelayRestarter
{
    private readonly IHostApplicationLifetime lifetime;
    private readonly RestartMode mode;
    private readonly Action<int> setExitCode;
    private int requested;

    public RelayRestarter(IHostApplicationLifetime lifetime)
        : this(lifetime, RestartModes.Current(), code => Environment.ExitCode = code)
    {
    }

    public RelayRestarter(IHostApplicationLifetime lifetime, RestartMode mode, Action<int> setExitCode)
    {
        this.lifetime = lifetime;
        this.mode = mode;
        this.setExitCode = setExitCode;
    }

    public bool Requested => Volatile.Read(ref requested) == 1;

    public RestartMode Mode => mode;

    public void Restart()
    {
        Volatile.Write(ref requested, 1);
        if (mode == RestartMode.ServiceManager)
        {
            // A Windows service reports its exit code to the service manager while the host stops, before Run
            // returns, so it is set here too.
            setExitCode(RestartModes.ExitCode);
        }

        lifetime.StopApplication();
    }
}
