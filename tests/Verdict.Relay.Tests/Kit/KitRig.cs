using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Verdict.Core.Tests;

namespace Verdict.Relay.Tests.Kit;

/// <summary>
/// Job 1049: the hosting kit on a fake Docker host. Packs the real kit with relay-kit.sh, unpacks it into a temp
/// folder of its own and runs the real updater.sh as a child process with its own HOME and a PATH that starts with
/// the fakes in Kit/Fakes/ (docker, curl, crontab, flock, timeout, sleep). Nothing reaches the network, Docker or
/// the real crontab. Other programs are put in place by child processes, never written by this one: another test's
/// child could hold the file open for writing just when it is started ("text file busy").
/// </summary>
internal sealed class KitRig : IDisposable
{
    public const string Host = "verdict-relay.example.ts.net";
    public const string Data = "the relay's messages";

    /// <summary>The longest one run may take; below the project's 60 s hang limit.</summary>
    private static readonly TimeSpan ExitLimit = TimeSpan.FromSeconds(50);

    /// <summary>Used where they are (committed executable): macOS checks each new program file once, slowly.</summary>
    private static readonly string Fakes = RepoFiles.PathOf("tests", "Verdict.Relay.Tests", "Kit", "Fakes");

    private readonly string root;
    private readonly string packed;

    public KitRig()
    {
        // The kit refuses a path with other characters (macOS temp paths can hold a "+").
        string temp = Path.GetTempPath();
        bool plain = temp.All(letter => char.IsAsciiLetterOrDigit(letter) || "/._-".Contains(letter));
        root = Path.Combine(plain ? temp : "/tmp", "verdict-kit-" + Guid.NewGuid().ToString("N"));
        Fake = Path.Combine(root, "fake");
        Home = Path.Combine(root, "home");
        Kit = Path.Combine(Home, "verdict-relay");
        packed = Path.Combine(root, "packed");
        foreach (string folder in new[] { Fake, Home, packed })
        {
            Directory.CreateDirectory(folder);
        }

        Tool("sh", RepoFiles.PathOf(".github", "scripts", "relay-kit.sh"), "0.1.0", packed);
        Tool("tar", "-xzf", packed + "/verdict-relay-docker-0.1.0.tar.gz", "-C", packed);
        Tool("cp", "-R", packed + "/verdict-relay-docker-0.1.0", Kit);
        SetFake("arch", "arm64\n");
    }

    /// <summary>The fakes' state.</summary>
    public string Fake { get; }

    public string Home { get; }

    /// <summary>The kit's folder on the host.</summary>
    public string Kit { get; set; }

    public string Database => FakeText("data/relay.db");

    public string RunningVersion => FakeText("relay.run") == "running" ? FakeText("relay.tag") : "";

    public string Tag => Env().Split('\n')
        .Single(line => line.StartsWith("VERDICT_TAG=", StringComparison.Ordinal))["VERDICT_TAG=".Length..];

    public string[] Calls => FakeText("calls").Split('\n', StringSplitOptions.RemoveEmptyEntries);

    public string[] Log => KitText("state/updater.log").Split('\n', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The messages the failure command got, one per call.</summary>
    public string[] Failures => FakeText("failures").Split('\n', StringSplitOptions.RemoveEmptyEntries);

    public string[] Images => Directory.GetFiles(Path.Combine(Fake, "images"))
        .Select(file => Path.GetFileName(file)!)
        .Order(StringComparer.Ordinal)
        .ToArray();

    /// <summary>A host whose relay runs v0.1.0 with a database and a failure command.</summary>
    public static KitRig Installed(string tag = "v0.1.0")
    {
        KitRig rig = new();
        rig.WriteEnv(tag);
        Directory.CreateDirectory(Path.Combine(rig.Fake, "images"));
        Directory.CreateDirectory(Path.Combine(rig.Fake, "data"));
        rig.SetFake("images/" + tag, "good");
        rig.SetFake("data/relay.db", Data);
        rig.SetFake("relay.tag", tag);
        rig.SetFake("relay.run", "running");
        rig.SetFake("relay.health", "healthy");
        return rig;
    }

    public void WriteEnv(string tag, string more = "")
    {
        string command = Path.Combine(root, "on failure");
        Program(command, "#!/bin/bash\nprintf '%s|%s\\n' \"$#\" \"$1\" >>\"$FAKE/failures\"\nexit 3\n");
        File.WriteAllText(
            Path.Combine(Kit, ".env"),
            $"# my relay\nTS_HOSTNAME=verdict-relay\nRELAY_HOST={Host}\nTS_AUTHKEY=\nVERDICT_TAG={tag}\n"
            + $"UPDATE_FAILED_COMMAND={command}\n{more}");
    }

    public string Env()
    {
        return KitText(".env");
    }

    /// <summary>Puts a release on the fake GitHub and makes it the latest. Its updater.sh is the real one plus a
    /// line that names the version.</summary>
    public void Release(string tag, string behaviour = "good", bool kit = true)
    {
        string version = tag[1..];
        string folder = Path.Combine(Fake, "releases", tag);
        Directory.CreateDirectory(folder);
        foreach (string runtime in new[] { "linux-x64", "linux-arm64" })
        {
            string name = $"verdict-relay-{version}-{runtime}";
            string source = Path.Combine(packed, tag, name);
            Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "verdict-relay"), behaviour);
            File.WriteAllText(Path.Combine(source, "appsettings.json"), "{}\n");
            Tool("tar", "-czf", $"{folder}/{name}.tar.gz", "-C", Path.Combine(packed, tag), name);
        }

        if (kit)
        {
            KitArchive(tag, UpdaterOf(tag));
        }

        WriteSums(tag);
        SetFake("latest", tag);
    }

    /// <summary>The updater.sh inside the kit of a release made with <see cref="Release"/>.</summary>
    public string UpdaterOf(string tag)
    {
        return RepoFiles.ReadText("deploy", "relay", "kit", "updater.sh") + "# from " + tag + "\n";
    }

    public void KitArchive(string tag, string updater)
    {
        string name = "verdict-relay-docker-" + tag[1..];
        string source = Path.Combine(packed, tag, name);
        Tool("mkdir", "-p", source);
        Tool("cp", "-R", packed + "/verdict-relay-docker-0.1.0/.", source);
        File.WriteAllText(Path.Combine(source, "updater.sh"), updater);
        File.AppendAllText(Path.Combine(source, "compose.yaml"), "# from " + tag + "\n");
        File.AppendAllText(Path.Combine(source, "check.sh"), "# from " + tag + "\n");
        Tool(
            "tar", "-czf", $"{Fake}/releases/{tag}/{name}.tar.gz", "-C", Path.Combine(packed, tag), name);
    }

    /// <summary>Writes the release's SHA256SUMS; a file left out of the release has no line.</summary>
    public void WriteSums(string tag, Func<string, string>? change = null)
    {
        string folder = Path.Combine(Fake, "releases", tag);
        StringBuilder sums = new();
        foreach (string file in Directory.GetFiles(folder, "*.tar.gz").Order(StringComparer.Ordinal))
        {
            string hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));
            sums.Append(hash).Append("  ").Append(Path.GetFileName(file)).Append('\n');
        }

        string text = sums.ToString();
        File.WriteAllText(Path.Combine(folder, "SHA256SUMS"), change is null ? text : change(text));
    }

    /// <summary>One run of updater.sh, started as cron does: by its full path, from another folder.</summary>
    public RunResult Run(params string[] arguments)
    {
        return Start(
            "/bin/bash",
            ["-c", "echo $$ >\"$FAKE/pid\"; exec \"$0\" \"$@\"", Path.Combine(Kit, "updater.sh"), .. arguments],
            Home);
    }

    /// <summary>Runs a script text with bash in the host's home folder.</summary>
    public RunResult Shell(string script)
    {
        return Start("/bin/bash", ["-c", script], Home);
    }

    public void SetFake(string name, string text)
    {
        File.WriteAllText(Path.Combine(Fake, name), text);
    }

    public void ClearFake(string name)
    {
        File.Delete(Path.Combine(Fake, name));
    }

    public string FakeText(string name)
    {
        return ReadOrEmpty(Path.Combine(Fake, name));
    }

    public string KitText(string name)
    {
        return ReadOrEmpty(Path.Combine(Kit, name));
    }

    public string PathInKit(string name)
    {
        return Path.Combine(Kit, name);
    }

    /// <summary>Puts an executable text file in place through cp.</summary>
    public void Program(string path, string text)
    {
        string source = Path.Combine(root, "program-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(source, text);
        Tool("cp", source, path);
        Tool("chmod", "755", path);
    }

    public void Tool(string program, params string[] arguments)
    {
        RunResult result = Start(program, arguments, root);
        Assert.True(result.ExitCode == 0, $"{program} {string.Join(' ', arguments)} failed: {result.Output}");
    }

    public void Dispose()
    {
        Directory.Delete(root, recursive: true);
    }

    private static string ReadOrEmpty(string path)
    {
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    /// <summary>Waits for the process and for the end of its output, so no child of a killed run is left.</summary>
    private RunResult Start(string program, string[] arguments, string folder)
    {
        ProcessStartInfo start = new(program)
        {
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment.Clear();
        start.Environment["HOME"] = Home;
        start.Environment["FAKE"] = Fake;
        start.Environment["PATH"] = Fakes + ":/usr/bin:/bin:/usr/sbin:/sbin";

        using Process process = Process.Start(start)!;
        process.StandardInput.Close();
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(ExitLimit) || !Task.WhenAll(output, errors).Wait(ExitLimit))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"{program} did not end within {ExitLimit.TotalSeconds} s.");
        }

        return new RunResult(process.ExitCode, output.Result + errors.Result);
    }
}

/// <summary>What a child process gave back.</summary>
internal sealed class RunResult
{
    public RunResult(int exitCode, string output)
    {
        ExitCode = exitCode;
        Output = output;
    }

    public int ExitCode { get; }

    public string Output { get; }
}
