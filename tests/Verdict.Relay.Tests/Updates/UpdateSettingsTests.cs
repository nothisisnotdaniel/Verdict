using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Verdict.Relay.Tests.Updates;

/// <summary>Job 717 AC-1: the three update settings, their defaults and their start errors.</summary>
public sealed class UpdateSettingsTests
{
    [Fact]
    public void DefaultsAreOnBuildChannelAndOneDay()
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock());

        RelayOptions options = host.Services.GetRequiredService<IOptions<RelayOptions>>().Value;

        Assert.True(options.UpdatesEnabled);
        Assert.Equal("", options.UpdateChannel);
        Assert.Null(options.ChannelSetting);
        Assert.Equal(24, options.UpdateIntervalHours);
        Assert.Equal(TimeSpan.FromHours(24), options.UpdateInterval);
    }

    [Theory]
    [InlineData("UpdateIntervalHours", "0", "Relay setting UpdateIntervalHours must be from 1 to 168.")]
    [InlineData("UpdateIntervalHours", "169", "Relay setting UpdateIntervalHours must be from 1 to 168.")]
    [InlineData("UpdatesEnabled", "maybe", "Relay setting Relay:UpdatesEnabled must be true or false.")]
    [InlineData("UpdateChannel", "nightly", "Relay setting UpdateChannel must be release, develop or empty.")]
    [InlineData("UpdateChannel", "release ", "Relay setting UpdateChannel must be release, develop or empty.")]
    public void BadValueStopsTheStartWithOneLine(string setting, string value, string expected)
    {
        using TempFolder folder = new();
        using StringWriter error = new();
        string[] args =
            ["--Urls=http://127.0.0.1:0", "--Relay:DataFolder=" + folder.Path, "--Relay:" + setting + "=" + value];

        int code = Program.Run(args, error);

        Assert.Equal(1, code);
        string[] lines = error.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r'))
            .ToArray();
        Assert.Equal([expected], lines);
    }

    [Theory]
    [InlineData("Develop")]
    [InlineData("release")]
    [InlineData("")]
    public async Task ChannelInAnyCaseStarts(string channel)
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock(), new Dictionary<string, string?>
        {
            ["Relay:UpdateChannel"] = channel,
            ["Relay:UpdateIntervalHours"] = "168",
        });

        using HttpResponseMessage response = await host.Client.GetAsync(new Uri("/health", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        RelayOptions options = host.Services.GetRequiredService<IOptions<RelayOptions>>().Value;
        Assert.Equal(
            channel.Length == 0 ? null : channel == "Develop" ? Relay.Updates.UpdateChannel.Develop
                : Relay.Updates.UpdateChannel.Release,
            options.ChannelSetting);
    }
}
