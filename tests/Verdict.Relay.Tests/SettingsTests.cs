using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Options;

namespace Verdict.Relay.Tests;

/// <summary>Job 713: every numeric <c>Relay</c> setting has a range, and a setting out of range, not a number or
/// unknown stops the start with a readable error.</summary>
public sealed class SettingsTests
{
    private const string HostNamesRule =
        "Relay setting HostNames must list host names without scheme, port or path.";

    private static readonly string[] Numeric =
    [
        "RetentionDays",
        "UnclaimedRetentionDays",
        "MaxBlobBytes",
        "MailboxMaxMessages",
        "RequestsPerMinute",
        "BackupsKept",
        "MaxInvites",
        "ClientMaxInvites",
        "NetworkMaxInvites",
        "MailboxMaxBytes",
        "MaxTotalBytes",
        "ClientMaxBytes",
        "UnclaimedMaxBytes",
        "UpdateIntervalHours",
    ];

    public static TheoryData<string> NumericSettings => new(Numeric);

    public static TheoryData<string, string> BelowMinimum
    {
        get
        {
            TheoryData<string, string> rows = new();
            foreach (string setting in Numeric)
            {
                rows.Add(setting, "0");
                rows.Add(setting, "-1");
            }

            return rows;
        }
    }

    // AC-1
    [Theory]
    [MemberData(nameof(BelowMinimum))]
    public async Task SettingBelowItsMinimumStopsTheStart(string setting, string value)
    {
        using TempFolder folder = new();

        OptionsValidationException error = await Assert.ThrowsAsync<OptionsValidationException>(
            () => StartAsync(folder, ("Relay:" + setting, value)));

        Assert.Equal([setting], error.Failures);
    }

    // AC-1: the table covers exactly the numeric settings.
    [Fact]
    public void TableHasOneRowPerNumericSetting()
    {
        string[] expected = Numeric.Order(StringComparer.Ordinal).ToArray();
        string[] numeric = typeof(RelayOptions).GetProperties()
            .Where(property => property.CanWrite
                && (property.PropertyType == typeof(int) || property.PropertyType == typeof(long)))
            .Select(property => property.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();
        string[] table = RelayOptions.Ranges.Select(range => range.Name).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(expected, numeric);
        Assert.Equal(expected, table);
    }

    // AC-2
    [Theory]
    [InlineData("MaxBlobBytes", "65537")]
    [InlineData("RetentionDays", "3651")]
    [InlineData("UnclaimedRetentionDays", "3651")]
    public async Task SettingAboveItsMaximumStopsTheStart(string setting, string value)
    {
        using TempFolder folder = new();

        OptionsValidationException error = await Assert.ThrowsAsync<OptionsValidationException>(
            () => StartAsync(folder, ("Relay:" + setting, value)));

        Assert.Equal([setting], error.Failures);
    }

    // AC-2
    [Theory]
    [InlineData("MaxBlobBytes", "65536")]
    [InlineData("RetentionDays", "3650")]
    [InlineData("UnclaimedRetentionDays", "3650")]
    public async Task SettingAtItsMaximumStarts(string setting, string value)
    {
        await AssertHealthyAsync(new Dictionary<string, string?> { ["Relay:" + setting] = value });
    }

    // AC-3
    [Theory]
    [MemberData(nameof(NumericSettings))]
    public async Task SettingAtItsMinimumStarts(string setting)
    {
        await AssertHealthyAsync(new Dictionary<string, string?> { ["Relay:" + setting] = "1" });
    }

    // AC-3: RelayHost sets only the data folder, so the rest come from appsettings.json.
    [Fact]
    public async Task DefaultsStart()
    {
        await AssertHealthyAsync(null);
    }

    // AC-3, AC-6: keys match the settings without regard to case, as the binder does.
    [Fact]
    public async Task KeyInOtherCaseStarts()
    {
        await AssertHealthyAsync(new Dictionary<string, string?> { ["relay:maxtotalbytes"] = "5" });
    }

    // AC-4
    [Fact]
    public async Task TwoBadSettingsGiveOneErrorNamingBoth()
    {
        using TempFolder folder = new();

        OptionsValidationException error = await Assert.ThrowsAsync<OptionsValidationException>(
            () => StartAsync(folder, ("Relay:MaxTotalBytes", "0"), ("Relay:BackupsKept", "0")));

        Assert.Equal(["BackupsKept", "MaxTotalBytes"], error.Failures.Order(StringComparer.Ordinal));
    }

    // AC-5
    [Theory]
    [InlineData("MaxTotalBytes", "1GB")]
    [InlineData("MaxBlobBytes", "99999999999")]
    [InlineData("TrustForwardedFor", "yes")]
    [InlineData("MaxInvites", "2147483648")]
    [InlineData("ClientMaxInvites", "2147483648")]
    [InlineData("NetworkMaxInvites", "2147483648")]
    [InlineData("NetworkMaxInvites", "many")]
    public async Task ValueThatIsNotANumberStopsTheStart(string setting, string value)
    {
        using TempFolder folder = new();

        RelaySettingsException error = await Assert.ThrowsAsync<RelaySettingsException>(
            () => StartAsync(folder, ("Relay:" + setting, value)));

        Assert.Contains("Relay setting " + setting + " ", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Relay:", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(value, error.Message, StringComparison.Ordinal);
    }

    // AC-6
    [Fact]
    public async Task MisspelledKeyStopsTheStart()
    {
        using TempFolder folder = new();

        RelaySettingsException error = await Assert.ThrowsAsync<RelaySettingsException>(
            () => StartAsync(folder, ("Relay:MaxTotalByte", "5")));

        Assert.Equal("Relay setting MaxTotalByte is not a known setting.", error.Message);
    }

    // AC-7
    [Fact]
    public void RunWritesTheRuleAndReturnsOne()
    {
        using TempFolder folder = new();
        using StringWriter error = new();

        int code = Program.Run(Args(folder, ("Relay:MaxTotalBytes", "0")), error);

        Assert.Equal(1, code);
        string[] lines = Lines(error);
        Assert.Equal(["Relay setting MaxTotalBytes must be from 1 to 9223372036854775807."], lines);
    }

    // AC-7: two failures, one line each.
    [Fact]
    public void RunWritesOneLinePerBadSetting()
    {
        using TempFolder folder = new();
        using StringWriter error = new();

        int code = Program.Run(Args(folder, ("Relay:MaxBlobBytes", "65537"), ("Relay:BackupsKept", "0")), error);

        Assert.Equal(1, code);
        Assert.Equal(
            [
                "Relay setting BackupsKept must be from 1 to 2147483647.",
                "Relay setting MaxBlobBytes must be from 1 to 65536.",
            ],
            Lines(error).Order(StringComparer.Ordinal));
    }

    // AC-7: AC-5 and AC-6 inputs.
    [Theory]
    [InlineData("MaxTotalBytes", "1GB", "Relay setting MaxTotalBytes must be a whole number from 1 to 9223372036854775807.")]
    [InlineData("MaxBlobBytes", "99999999999", "Relay setting MaxBlobBytes must be a whole number from 1 to 65536.")]
    [InlineData("TrustForwardedFor", "yes", "Relay setting TrustForwardedFor must be true or false.")]
    [InlineData("MaxTotalByte", "5", "Relay setting MaxTotalByte is not a known setting.")]
    public void RunWritesOneLineForABindingError(string setting, string value, string expected)
    {
        using TempFolder folder = new();
        using StringWriter error = new();

        int code = Program.Run(Args(folder, ("Relay:" + setting, value)), error);

        Assert.Equal(1, code);
        string line = Assert.Single(Lines(error));
        Assert.Equal(expected, line);
        Assert.DoesNotContain("Relay:", line, StringComparison.Ordinal);
        Assert.DoesNotContain(value, line, StringComparison.Ordinal);
    }

    // AC-7: other start exceptions are not caught.
    [Fact]
    public void RunDoesNotCatchOtherStartErrors()
    {
        using TempFolder folder = new();
        using StringWriter error = new();
        string[] args = [.. Args(folder), "--Urls=not a url"];

        Assert.ThrowsAny<Exception>(() => Program.Run(args, error));
        Assert.Empty(error.ToString());
    }

    // AC-7: several settings errors wrapped in an AggregateException (ValidateOnStart) are caught too.
    [Fact]
    public void SettingsErrorsUnwrapAnAggregate()
    {
        OptionsValidationException validation = new("", typeof(RelayOptions), ["MaxTotalBytes"]);
        RelaySettingsException binding = new("Relay setting X is not a known setting.");
        AggregateException aggregate = new(validation, binding);

        Assert.Equal([validation, binding], Program.SettingsErrors(aggregate));
        Assert.Null(Program.SettingsErrors(new AggregateException(validation, new InvalidOperationException())));
        Assert.Null(Program.SettingsErrors(new OptionsValidationException("", typeof(string), ["x"])));
    }

    // Job 854 AC-4, AC-10: a malformed HostNames entry stops the start with one line that never holds the entry.
    [Theory]
    [InlineData("")]
    [InlineData("https://relay.example.com")]
    [InlineData("relay.example.com:443")]
    [InlineData("relay.example.com/path")]
    [InlineData("*")]
    [InlineData("*.example.com")]
    [InlineData("relay example.com")]
    [InlineData(" relay.example.com")]
    [InlineData("fd00::5")]
    [InlineData("[fd00::5]:443")]
    [InlineData("[relay.example.com]")]
    [InlineData("relay.example.com.")]
    [InlineData(".example.com")]
    [InlineData("relay..example.com")]
    [InlineData("-relay.example.com")]
    [InlineData("relay-.example.com")]
    [InlineData("relay_1.example.com")]
    [InlineData("relay.exämple.com")]
    public void MalformedHostNameStopsTheStartWithOneLine(string entry)
    {
        AssertHostNamesRefused(("Relay:HostNames:0", entry));
    }

    // Job 854 AC-10: the length limits of a DNS name.
    [Fact]
    public void HostNameOverTheLengthLimitsStopsTheStart()
    {
        AssertHostNamesRefused(("Relay:HostNames:0", new string('a', 64) + ".example.com"));
        AssertHostNamesRefused(("Relay:HostNames:0", string.Join('.', Enumerable.Repeat(new string('a', 63), 4))));
        Assert.True(RelayOptions.IsHostName(new string('a', 63) + ".example.com"));
        Assert.True(RelayOptions.IsHostName(string.Join('.', Enumerable.Repeat(new string('a', 49), 5)) + ".abc"));
    }

    // Job 854 AC-10: a scalar instead of a list, and an entry that is itself a section.
    [Theory]
    [InlineData("Relay:HostNames", "relay.example.com")]
    [InlineData("Relay:HostNames:0:Name", "relay.example.com")]
    public void HostNamesThatIsNotAListStopsTheStart(string key, string value)
    {
        AssertHostNamesRefused((key, value));
    }

    // Job 854 AC-10: two malformed entries give the one line, another bad setting its own.
    [Fact]
    public void TwoMalformedHostNamesAndARangeErrorGiveTwoLines()
    {
        using TempFolder folder = new();
        using StringWriter error = new();

        int code = Program.Run(
            Args(
                folder,
                ("Relay:HostNames:0", "*"),
                ("Relay:HostNames:1", "relay.example.com:443"),
                ("Relay:MaxTotalBytes", "0")),
            error);

        Assert.Equal(1, code);
        Assert.Equal(
            [HostNamesRule, "Relay setting MaxTotalBytes must be from 1 to 9223372036854775807."],
            Lines(error).Order(StringComparer.Ordinal));
    }

    // Job 854 AC-11: well-formed entries start.
    [Theory]
    [InlineData("relay.example.com")]
    [InlineData("192.168.1.5")]
    [InlineData("[fd00::5]")]
    [InlineData("[::1]")]
    [InlineData("localhost")]
    [InlineData("Relay-1.Example.COM")]
    public async Task WellFormedHostNameStarts(string entry)
    {
        await AssertHealthyAsync(new Dictionary<string, string?> { ["Relay:HostNames:0"] = entry });
    }

    // Job 854 AC-11: several entries, keys in any case.
    [Fact]
    public async Task SeveralHostNamesInAnyKeyCaseStart()
    {
        await AssertHealthyAsync(new Dictionary<string, string?>
        {
            ["relay:hostnames:0"] = "relay.example.com",
            ["Relay:HostNames:1"] = "192.168.1.5",
        });
    }

    private static void AssertHostNamesRefused(params (string Key, string Value)[] settings)
    {
        using TempFolder folder = new();
        using StringWriter error = new();

        int code = Program.Run(Args(folder, settings), error);

        Assert.Equal(1, code);
        string line = Assert.Single(Lines(error));
        Assert.Equal(HostNamesRule, line);
        foreach ((string _, string value) in settings)
        {
            if (value.Trim().Length > 0)
            {
                Assert.DoesNotContain(value.Trim(), line, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>As Main does: Program.Build, then start (see AvailabilityTests AC-11 for why not
    /// WebApplicationFactory).</summary>
    private static async Task StartAsync(TempFolder folder, params (string Key, string Value)[] settings)
    {
        await using WebApplication app = Program.Build(Args(folder, settings));
        await app.StartAsync();
    }

    private static string[] Args(TempFolder folder, params (string Key, string Value)[] settings)
    {
        List<string> args = ["--Urls=http://127.0.0.1:0", "--Relay:DataFolder=" + folder.Path];
        foreach ((string key, string value) in settings)
        {
            args.Add("--" + key + "=" + value);
        }

        return [.. args];
    }

    private static string[] Lines(StringWriter error)
    {
        string[] lines = error.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r'))
            .ToArray();
        Assert.DoesNotContain(lines, line => line.TrimStart().StartsWith("at ", StringComparison.Ordinal)
            && line.Length > 0 && char.IsWhiteSpace(line[0]));
        return lines;
    }

    private static async Task AssertHealthyAsync(Dictionary<string, string?>? settings)
    {
        using TempFolder folder = new();
        using RelayHost host = new(folder, Relays.Clock(), settings);

        using HttpResponseMessage response = await host.Client.GetAsync(new Uri("/health", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
