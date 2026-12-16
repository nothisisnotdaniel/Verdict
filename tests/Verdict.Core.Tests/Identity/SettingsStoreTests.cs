using System.Runtime.Versioning;
using System.Text;
using Verdict.Core.Identity;
using Verdict.Identity;

namespace Verdict.Core.Tests.Identity;

/// <summary>Job 716 (AC-1): settings.json version 2 with the update settings; version 1 loads with the update
/// defaults and is kept as settings.v1.json on the first save. Job 728 made the save write version 3 (the theme
/// tests are in ThemeStoreTests of the desktop tests).</summary>
public sealed class SettingsStoreTests : IDisposable
{
    private const string Invalid = "The settings file is not valid.";
    private const UnixFileMode OwnerReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private const string Version1 = "{\"version\":1,\"name\":\"Alice\",\"relayUrl\":\"https://relay.example/\"}";

    private readonly TempFolder temp = new();

    public void Dispose()
    {
        temp.Dispose();
    }

    [Fact]
    public void Version1_LoadsWithTheUpdateDefaults()
    {
        WriteSettings(Version1);

        VerdictSettings settings = new SettingsStore(temp.Path).Load();

        Assert.Equal(("Alice", "https://relay.example/"), (settings.Name, settings.RelayUrl));
        Assert.True(settings.Updates.Enabled);
        Assert.Null(settings.Updates.Channel);
        Assert.Equal(24, settings.Updates.IntervalHours);
    }

    [Fact]
    public void Version1_NextSaveKeepsItAsSettingsV1_ThenWritesVersion3()
    {
        WriteSettings(Version1);
        SettingsStore store = new(temp.Path);

        store.Save(new VerdictSettings("Bob", null, new UpdateSettings(false, UpdateSettings.Develop, 6)));

        Assert.Equal(Version1, File.ReadAllText(Path.Combine(temp.Path, SettingsStore.Version1FileName)));
        Assert.Contains("\"version\": 3", File.ReadAllText(Path.Combine(temp.Path, SettingsStore.FileName)));
        Assert.False(File.Exists(Path.Combine(temp.Path, SettingsStore.Version2FileName)));
        VerdictSettings loaded = store.Load();
        Assert.Equal("Bob", loaded.Name);
        Assert.False(loaded.Updates.Enabled);
        Assert.Equal(UpdateSettings.Develop, loaded.Updates.Channel);
        Assert.Equal(6, loaded.Updates.IntervalHours);
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void Version1Copy_IsOwnerOnly()
    {
        WriteSettings(Version1);

        new SettingsStore(temp.Path).Save(new VerdictSettings("Bob", null));

        Assert.Equal(OwnerReadWrite, File.GetUnixFileMode(Path.Combine(temp.Path, SettingsStore.Version1FileName)));
    }

    [Fact]
    public void Version1Copy_NeverOverwritesAnExistingOne()
    {
        string kept = Path.Combine(temp.Path, SettingsStore.Version1FileName);
        WriteSettings(Version1);
        SettingsStore store = new(temp.Path);
        store.Save(new VerdictSettings("Bob", null));
        WriteSettings(Version1.Replace("Alice", "Carol", StringComparison.Ordinal));

        store.Save(new VerdictSettings("Dan", null));

        Assert.Equal(Version1, File.ReadAllText(kept));
        Assert.Equal("Dan", store.Load().Name);
    }

    [Fact]
    public void Version2_SaveDoesNotWriteSettingsV1()
    {
        SettingsStore store = new(temp.Path);
        store.Save(new VerdictSettings("Alice", null));

        store.Save(new VerdictSettings("Bob", null));

        Assert.False(File.Exists(Path.Combine(temp.Path, SettingsStore.Version1FileName)));
    }

    [Theory]
    [InlineData(true, null, 1)]
    [InlineData(false, UpdateSettings.Release, 168)]
    [InlineData(true, UpdateSettings.Develop, 24)]
    public void Version2_RoundTrips(bool enabled, string? channel, int hours)
    {
        SettingsStore store = new(temp.Path);

        store.Save(new VerdictSettings("Alice", "https://relay.example/", new UpdateSettings(enabled, channel, hours)));
        VerdictSettings loaded = store.Load();

        Assert.Equal(("Alice", "https://relay.example/"), (loaded.Name, loaded.RelayUrl));
        Assert.Equal((enabled, channel, hours), (loaded.Updates.Enabled, loaded.Updates.Channel,
            loaded.Updates.IntervalHours));
    }

    [Theory]
    [InlineData("{\"enabled\":true,\"channel\":\"beta\",\"intervalHours\":24}")]
    [InlineData("{\"enabled\":true,\"channel\":\"Release\",\"intervalHours\":24}")]
    [InlineData("{\"enabled\":true,\"channel\":null,\"intervalHours\":0}")]
    [InlineData("{\"enabled\":true,\"channel\":null,\"intervalHours\":169}")]
    [InlineData("{\"enabled\":true,\"channel\":null,\"intervalHours\":-1}")]
    [InlineData("{\"enabled\":true,\"channel\":null,\"intervalHours\":1.5}")]
    [InlineData("{\"enabled\":true,\"channel\":null}")]
    [InlineData("{\"channel\":null,\"intervalHours\":24}")]
    [InlineData("{\"enabled\":true,\"intervalHours\":24}")]
    [InlineData("{\"enabled\":\"yes\",\"channel\":null,\"intervalHours\":24}")]
    [InlineData("{\"enabled\":true,\"channel\":null,\"intervalHours\":24,\"extra\":1}")]
    [InlineData("null")]
    public void Version2_RefusesBadUpdates(string updates)
    {
        WriteSettings("{\"version\":2,\"name\":\"Alice\",\"relayUrl\":null,\"updates\":" + updates + "}");

        IdentityException error = Assert.Throws<IdentityException>(() => new SettingsStore(temp.Path).Load());

        Assert.Equal(Invalid, error.Message);
    }

    [Fact]
    public void Version2_RefusesAMissingUpdatesField()
    {
        WriteSettings("{\"version\":2,\"name\":\"Alice\",\"relayUrl\":null}");

        IdentityException error = Assert.Throws<IdentityException>(() => new SettingsStore(temp.Path).Load());

        Assert.Equal(Invalid, error.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(169)]
    public void UpdateSettings_RefusesAnIntervalOutsideTheRange(int hours)
    {
        Assert.False(UpdateSettings.IsValid(null, hours));
        Assert.Throws<ArgumentException>(() => new UpdateSettings(true, null, hours));
    }

    private void WriteSettings(string json)
    {
        string path = Path.Combine(temp.Path, SettingsStore.FileName);
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes(json));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, OwnerReadWrite);
        }
    }
}
