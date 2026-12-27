using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Verdict.Relay.Updates;

namespace Verdict.Relay.Tests.Updates;

/// <summary>Job 717 AC-9: how the relay restarts after an update. No real restart runs here.</summary>
public sealed class RestartModeTests
{
    [Theory]
    [InlineData(true, false, null, true)]
    [InlineData(false, true, null, true)]
    [InlineData(false, false, "com.verdict.relay", true)]
    [InlineData(false, false, "com.apple.Terminal", false)]
    [InlineData(false, false, null, false)]
    public void PickFollowsTheServiceManager(bool systemd, bool windowsService, string? xpc, bool serviceManager)
    {
        RestartMode expected = serviceManager ? RestartMode.ServiceManager : RestartMode.SelfStart;
        Dictionary<string, string?> environment = new(StringComparer.Ordinal) { ["XPC_SERVICE_NAME"] = xpc };

        RestartMode mode = RestartModes.Pick(systemd, windowsService, name => environment.GetValueOrDefault(name));

        Assert.Equal(expected, mode);
    }

    [Theory]
    [InlineData(true, 75)]
    [InlineData(false, null)]
    public void RestartStopsTheHostGracefully(bool serviceManager, int? exitCode)
    {
        RestartMode mode = serviceManager ? RestartMode.ServiceManager : RestartMode.SelfStart;
        FakeLifetime lifetime = new();
        List<int> codes = [];
        RelayRestarter restarter = new(lifetime, mode, codes.Add);
        Assert.False(restarter.Requested);

        restarter.Restart();

        Assert.True(restarter.Requested);
        Assert.Equal(1, lifetime.Stops);
        Assert.Equal(exitCode is null ? [] : [exitCode.Value], codes);
    }

    [Fact]
    public void ServiceManagerRunReturns75WithoutStarting()
    {
        RelayRestarter restarter = new(new FakeLifetime(), RestartMode.ServiceManager, _ => { });
        restarter.Restart();
        List<ProcessStartInfo> started = [];

        int code = RestartModes.Finish(restarter, restarter.Mode, "/opt/verdict-relay/verdict-relay", [], started.Add);

        Assert.Equal(75, code);
        Assert.Empty(started);
    }

    [Fact]
    public void SelfStartStartsTheNewExecutableWithTheSameArguments()
    {
        RelayRestarter restarter = new(new FakeLifetime(), RestartMode.SelfStart, _ => { });
        restarter.Restart();
        List<ProcessStartInfo> started = [];
        string exe = Path.Combine(Path.GetTempPath(), "verdict-relay");

        string[] args = ["--Urls=http://127.0.0.1:5480", "x y"];

        int code = RestartModes.Finish(restarter, restarter.Mode, exe, args, started.Add);

        Assert.Equal(0, code);
        ProcessStartInfo info = Assert.Single(started);
        Assert.Equal(exe, info.FileName);
        Assert.Equal(["--Urls=http://127.0.0.1:5480", "x y"], info.ArgumentList);
        Assert.Equal(Environment.CurrentDirectory, info.WorkingDirectory);
        Assert.False(info.UseShellExecute);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RunWithoutAnUpdateReturnsZero(bool serviceManager)
    {
        RestartMode mode = serviceManager ? RestartMode.ServiceManager : RestartMode.SelfStart;
        RelayRestarter restarter = new(new FakeLifetime(), mode, _ => { });
        List<ProcessStartInfo> started = [];

        Assert.Equal(0, RestartModes.Finish(restarter, mode, "verdict-relay", [], started.Add));
        Assert.Empty(started);
    }

    private sealed class FakeLifetime : IHostApplicationLifetime
    {
        public int Stops { get; private set; }

        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => CancellationToken.None;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication()
        {
            Stops++;
        }
    }
}
