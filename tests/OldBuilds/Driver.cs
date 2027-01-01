#if CURRENT
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Verdict.Core;
using Verdict.Core.Identity;
using Verdict.Core.Relay;
using Verdict.Desktop;
using Verdict.Identity;

namespace OldBuilds;

/// <summary>Built against the current code: writes the data folders, runs each old program on copies of them and
/// compares <c>peers.json</c> (bytes and write time) before and after.</summary>
internal static class Driver
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private static string root = "";
    private static string card = "";
    private static int failures;

    private static async Task<int> Main(string[] arguments)
    {
        root = arguments[0];
        string current = Path.Combine(root, "format3");
        Fill(current);
        string older = Copy(current, "format2");
        SetFormat2(older);

        for (int i = 1; i + 1 < arguments.Length; i += 2)
        {
            string build = arguments[i];
            string dll = arguments[i + 1];
            foreach (string step in new[] { "Load", "LoadIfChanged", "Change", "start" })
            {
                string folder = Copy(current, build + "-" + step);
                Snapshot before = Snapshot.Of(folder);
                string output = await RunAsync(dll, step, folder, meanwhile: null);
                Expect(build, step, before, folder, changes: false, output);
                if (!output.Contains(Lines.Refused, StringComparison.Ordinal))
                {
                    Fail(build, step, "was not refused");
                }
            }

            // Opened on format 2, converted by the current code while it runs.
            string shared = Copy(older, build + "-running");
            Snapshot converted = null!;
            string running = await RunAsync(dll, "running", shared, () =>
            {
                Convert(shared);
                converted = Snapshot.Of(shared);
            });
            Expect(build, "open before the conversion, add a contact, poll, close", converted, shared, false, running);

            // The control: the same steps without a conversion must change the file.
            string control = Copy(older, build + "-control");
            Snapshot unconverted = Snapshot.Of(control);
            string controlled = await RunAsync(dll, "running", control, () => { });
            Expect(build, "control on format 2", unconverted, control, changes: true, controlled);
        }

        Console.WriteLine(failures == 0
            ? "Both old builds leave a format 3 file unchanged."
            : failures + " check(s) failed.");
        return failures == 0 ? 0 : 1;
    }

    // Two contacts, a mark and the name of a removed contact, written by the app itself.
    private static void Fill(string folder)
    {
        using HttpClient http = new(new EmptyRelay());
        using VerdictApp app = Open(folder, http);
        Require(app.SaveSettings("Ann", "https://relay.example/") is null, "the settings are saved");
        foreach (string name in new[] { "Bob", "Cleo", "Dora" })
        {
            Require(app.AddPeer(NewCard(name)) is null, "a contact is added");
        }

        Require(app.MarkPeerVerified(app.Peers.Single(peer => peer.Name == "Bob")) is null, "a contact is marked");
        string removed = app.Peers.Single(peer => peer.Name == "Cleo").Id;
        Require(app.RemovePeer(removed).Refusal is null, "a contact is removed");
        string text = File.ReadAllText(Path.Combine(folder, PeerStore.FileName));
        Require((int?)JsonNode.Parse(text)!["version"] == 3, "the file has format 3");
        Require(text.Contains("Cleo", StringComparison.Ordinal), "the removed name is kept");
        card = NewCard("Emil");
    }

    private static void Convert(string folder)
    {
        byte[] old = File.ReadAllBytes(Path.Combine(folder, PeerStore.FileName));
        using HttpClient http = new(new EmptyRelay());
        using VerdictApp app = Open(folder, http);
        Require(app.Peers.Count == 2, "the conversion keeps the contacts");
        Require(FolderCheck.Look(folder) == FolderState.Ready, "the folder is converted");
        Require(
            File.ReadAllBytes(Path.Combine(folder, PeerStore.Version2FileName)).SequenceEqual(old),
            "the old file is kept as a copy");
    }

    private static VerdictApp Open(string folder, HttpClient http)
    {
        return new VerdictApp(new VerdictAppOptions
        {
            Folder = folder,
            Time = TimeProvider.System,
            Random = new SystemRandomSource(),
            Nonces = new RandomNonceSource(),
            Curve = new BouncyCurve25519(),
            Http = http,
        });
    }

    private static string NewCard(string name)
    {
        string folder = Path.Combine(root, "card-" + name);
        InstanceKeys keys = new KeyStore(new BouncyCurve25519(), new SystemRandomSource()).LoadOrCreate(folder);
        return PeerCard.Format(new PublicIdentity(name, keys.SigningKey, keys.SealingKey));
    }

    // Format 2 has the shape of format 3, so only the number differs.
    private static void SetFormat2(string folder)
    {
        string path = Path.Combine(folder, PeerStore.FileName);
        JsonNode file = JsonNode.Parse(File.ReadAllText(path))!;
        file["version"] = 2;
        File.WriteAllText(path, file.ToJsonString());
        Require(FolderCheck.Look(folder) == FolderState.NeedsUpdate, "the folder has format 2");
    }

    private static string Copy(string folder, string name)
    {
        string copy = Path.Combine(root, name);
        Directory.CreateDirectory(copy);
        foreach (string file in Directory.GetFiles(folder))
        {
            File.Copy(file, Path.Combine(copy, Path.GetFileName(file)));
        }

        return copy;
    }

    private static async Task<string> RunAsync(string dll, string step, string folder, Action? meanwhile)
    {
        ProcessStartInfo start = new("dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };
        foreach (string argument in new[] { dll, step, folder, card })
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        using CancellationTokenSource limit = new(Limit);
        try
        {
            StringBuilder output = new();
            while (await process.StandardOutput.ReadLineAsync(limit.Token) is string line)
            {
                output.Append(output.Length == 0 ? "" : "; ").Append(line);
                if (line == Lines.Opened && meanwhile is not null)
                {
                    meanwhile();
                    await process.StandardInput.WriteLineAsync(Lines.Continue);
                }
            }

            await process.WaitForExitAsync(limit.Token);
            Require(process.ExitCode == 0, "the old program ends by itself");
            return output.ToString();
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
    }

    private static void Expect(
        string build, string step, Snapshot before, string folder, bool changes, string output)
    {
        bool changed = !before.Equals(Snapshot.Of(folder));
        Console.WriteLine(build + ", " + step + ": " + (changed ? "changed" : "unchanged") + " (" + output + ")");
        if (changed != changes)
        {
            Fail(build, step, changed ? "changed the format 3 file" : "changed nothing, so this check proves nothing");
        }
    }

    private static void Fail(string build, string step, string what)
    {
        failures++;
        Console.Error.WriteLine("FAILED: " + build + ", " + step + ": " + what);
    }

    private static void Require(bool holds, string what)
    {
        if (!holds)
        {
            throw new InvalidOperationException("Not true: " + what + ".");
        }
    }

    private sealed record Snapshot(string Content, DateTime Written)
    {
        public static Snapshot Of(string folder)
        {
            string path = Path.Combine(folder, PeerStore.FileName);
            return File.Exists(path)
                ? new Snapshot(System.Convert.ToHexString(File.ReadAllBytes(path)), File.GetLastWriteTimeUtc(path))
                : new Snapshot("missing", default);
        }
    }
}
#endif
