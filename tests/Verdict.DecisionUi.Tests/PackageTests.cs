using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Xml.Linq;
using Verdict.Core.Tests;
using Verdict.Tests.Shared;

namespace Verdict.DecisionUi.Tests;

/// <summary>Jobs 1104 and 1155: the five libraries, copied to a temp folder and packed there, are packages that
/// <c>tests/PackageHost</c> (the decision screen) and <c>tests/RequestHost</c> (a proposer and a decider without a
/// user interface) restore from that folder and run. No network and no write to the machine's packages
/// folder: the only source is the temp folder, and the machine's packages are the read-only fallback.</summary>
public sealed class PackageTests : IClassFixture<PackageTests.PackedLibrary>
{
    private const string Version = "1.2.3-test.4";

    private readonly PackedLibrary library;

    public PackageTests(PackedLibrary library)
    {
        this.library = library;
    }

    // Job 1104, AC-11; job 1155: Verdict.Core, where SafeText is, is its second dependency.
    [Fact]
    public void ThePackageHasItsIdVersionRepositoryAssemblyStylesheetAndTwoDependencies()
    {
        using ZipArchive package = ZipFile.OpenRead(library.PackageOf("Verdict.DecisionUi"));
        string[] entries = [.. package.Entries.Select(entry => entry.FullName)];
        using Stream stream = package.GetEntry("Verdict.DecisionUi.nuspec")!.Open();
        XElement metadata = XDocument.Load(stream).Root!.Elements().Single(
            element => element.Name.LocalName == "metadata");

        Assert.Equal("Verdict.DecisionUi", Value(metadata, "id"));
        Assert.Equal(Version, Value(metadata, "version"));
        Assert.Equal(
            "https://github.com/nothisisnotdaniel/Verdict",
            (string?)metadata.Elements().Single(element => element.Name.LocalName == "repository").Attribute("url"));
        Assert.Equal(
            ["Microsoft.AspNetCore.Components.Web 9.0.1", "Verdict.Core " + Version], Dependencies(metadata));
        Assert.DoesNotContain(metadata.Descendants(), element => element.Name.LocalName == "frameworkReference");
        Assert.Contains("lib/net10.0/Verdict.DecisionUi.dll", entries);
        Assert.Contains("staticwebassets/decision.css", entries);
        Assert.Contains("LICENSE.md", entries);
        Assert.Contains("decision-ui.md", entries);
    }

    // Job 1155, AC-1: each package holds its one assembly, its licence and its readme, and names exactly the
    // packages it needs, Verdict's own at the same version.
    [Theory]
    [InlineData("Verdict.Core", "README.md", "")]
    [InlineData("Verdict.Native", "README.md", "")]
    [InlineData(
        "Verdict.Identity", "README.md",
        "BouncyCastle.Cryptography 2.6.2;Verdict.Core " + Version + ";Verdict.Native " + Version)]
    [InlineData("Verdict.Requests", "requests.md", "Verdict.Core " + Version + ";Verdict.Identity " + Version)]
    public void EachLibraryPackageHasItsMetadataAndExactlyItsDependencies(
        string id, string readme, string dependencies)
    {
        using ZipArchive package = ZipFile.OpenRead(library.PackageOf(id));
        string[] entries = [.. package.Entries.Select(entry => entry.FullName)];
        using Stream stream = package.GetEntry(id + ".nuspec")!.Open();
        XElement metadata = XDocument.Load(stream).Root!.Elements().Single(
            element => element.Name.LocalName == "metadata");

        Assert.Equal(id, Value(metadata, "id"));
        Assert.Equal(Version, Value(metadata, "version"));
        Assert.Equal("LICENSE.md", Value(metadata, "license"));
        Assert.Equal(readme, Value(metadata, "readme"));
        Assert.Equal(
            "https://github.com/nothisisnotdaniel/Verdict",
            (string?)metadata.Elements().Single(element => element.Name.LocalName == "repository").Attribute("url"));
        Assert.Equal(dependencies.Split(';', StringSplitOptions.RemoveEmptyEntries), Dependencies(metadata));
        Assert.DoesNotContain(metadata.Descendants(), element => element.Name.LocalName == "frameworkReference");
        Assert.Equal(
            ["lib/net10.0/" + id + ".dll"],
            entries.Where(entry => entry.StartsWith("lib/", StringComparison.Ordinal)));
        Assert.Contains("LICENSE.md", entries);
        Assert.Contains(readme, entries);
    }

    // Job 1155: the packages may become public, so none holds symbols, or the folder it was built in (an assembly
    // names its PDB file, which Directory.Build.props maps).
    [Theory]
    [InlineData("Verdict.Core")]
    [InlineData("Verdict.Native")]
    [InlineData("Verdict.Identity")]
    [InlineData("Verdict.Requests")]
    [InlineData("Verdict.DecisionUi")]
    public void NoPackageHoldsSymbolsOrTheFolderItWasBuiltIn(string id)
    {
        using ZipArchive package = ZipFile.OpenRead(library.PackageOf(id));

        Assert.DoesNotContain(
            package.Entries, entry => entry.FullName.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase));
        foreach (ZipArchiveEntry entry in package.Entries)
        {
            using Stream stream = entry.Open();
            using MemoryStream copy = new();
            stream.CopyTo(copy);
            byte[] bytes = copy.ToArray();
            foreach (Encoding encoding in new[] { Encoding.UTF8, Encoding.Unicode })
            {
                Assert.True(bytes.AsSpan().IndexOf(encoding.GetBytes(library.FolderName)) < 0, entry.FullName);
            }
        }
    }

    // Job 1155, AC-1, AC-5, AC-6: the host knows the packages only.
    [Fact]
    public void AHostWithoutAUserInterfaceReceivesAndAnswersARequest()
    {
        string host = library.RequestHost;
        string version = "-p:RequestsVersion=" + Version;

        string output = library.Dotnet("run", "--project", host, "--no-build", version);

        Assert.Contains("The request was received, answered and guarded.", output, StringComparison.Ordinal);
        Assert.Contains("The contact was removed.", output, StringComparison.Ordinal);
        Assert.Contains(
            "The folder check said NewFolder before the first open and Ready after it.",
            output,
            StringComparison.Ordinal);
        foreach (string id in new[] { "verdict.core", "verdict.native", "verdict.identity", "verdict.requests" })
        {
            Assert.True(Directory.Exists(Path.Combine(library.Packages, id, Version)), id);
        }

        // AC-6: a step that does not hold ends the host with a failure.
        ExpectFailure(host, version, "byte", "Failed: a request with a changed byte is not in the inbox");
        ExpectFailure(host, version, "stranger", "Failed: a request from an unknown sender is not in the inbox");
        ExpectFailure(host, version, "remove", "Failed: the contact is removed");
    }

    // Job 1159, AC-4, AC-13: a program killed while it holds relay.lock and identity.lock leaves both free, and the
    // answer it had saved but not sent is sent once by the next one.
    [Fact]
    public void AProgramKilledWhilePollingLeavesItsAnswerToTheNextOne()
    {
        string dll = library.BuiltRequestHost();
        string folder = Path.Combine(Path.GetTempPath(), "verdict-crash-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            library.RunUntilLineThenKill("Ready to be killed.", dll, "--crash", folder);

            string output = library.Dotnet(dll, "--resume", folder);

            Assert.Contains(
                "The saved answer was sent once and decided the request.", output, StringComparison.Ordinal);
        }
        finally
        {
            TempFolders.Delete(folder);
        }
    }

    // Job 1104, AC-4
    [Fact]
    public void AHostRestoresThePackageAndShowsTheScreen()
    {
        string host = library.CopyHost("PackageHost");

        library.Dotnet("restore", host, "--configfile", library.Config, "-p:DecisionUiVersion=" + Version);
        library.Dotnet("build", host, "--no-restore", "-p:DecisionUiVersion=" + Version);
        string output = library.Dotnet("run", "--project", host, "--no-build", "-p:DecisionUiVersion=" + Version);

        Assert.Contains("The decision screen shows every part.", output, StringComparison.Ordinal);
        Assert.True(Directory.Exists(Path.Combine(library.Packages, "verdict.decisionui", Version)));
    }

    // The two hosts are not part of the solution and are the only projects without a lock file (job 1104, AC-12).
    [Fact]
    public void OnlyTheTwoHostsTurnTheLockFileOff()
    {
        Assert.DoesNotContain("PackageHost", RepoFiles.ReadText("Verdict.slnx"), StringComparison.Ordinal);
        Assert.DoesNotContain("RequestHost", RepoFiles.ReadText("Verdict.slnx"), StringComparison.Ordinal);
        string separator = Path.DirectorySeparatorChar.ToString();
        string[] projects = new[] { "src", "tests" }
            .SelectMany(folder => Directory.GetFiles(RepoFiles.PathOf(folder), "*.*proj", SearchOption.AllDirectories))
            .Where(file => !file.Contains(separator + "obj" + separator, StringComparison.Ordinal)
                && !file.Contains(separator + "bin" + separator, StringComparison.Ordinal))
            .Where(file => File.ReadAllText(file) is string text
                && (text.Contains("RestorePackagesWithLockFile", StringComparison.Ordinal)
                    || text.Contains("RestoreLockedMode", StringComparison.Ordinal)))
            .Select(file => Path.GetFileName(file))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["PackageHost.csproj", "RequestHost.csproj"], projects);
    }

    private void ExpectFailure(string host, string version, string broken, string message)
    {
        (int exitCode, string output) = library.Run(
            "run", "--project", host, "--no-build", version, "--", "--break", broken);

        Assert.Equal(1, exitCode);
        Assert.Contains(message, output, StringComparison.Ordinal);
    }

    private static string[] Dependencies(XElement metadata)
    {
        return metadata.Descendants()
            .Where(element => element.Name.LocalName == "dependency")
            .Select(element => (string?)element.Attribute("id") + " " + (string?)element.Attribute("version"))
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    private static string? Value(XElement metadata, string name)
    {
        return metadata.Elements().Single(element => element.Name.LocalName == name).Value;
    }

    /// <summary>The five libraries' sources in a temp folder of their own, packed into its <c>feed</c>
    /// folder.</summary>
    public sealed class PackedLibrary : IDisposable
    {
        // Below the 120 s of the hang blame, so a hanging dotnet fails with its command and output.
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(100);

        private static readonly string[] Libraries =
            ["Verdict.Core", "Verdict.Native", "Verdict.Identity", "Verdict.Requests", "Verdict.DecisionUi"];

        private readonly Lazy<string> requestHost;

        private readonly string root =
            Path.Combine(RealTempPath(), "verdict-package-" + Guid.NewGuid().ToString("N"));

        public PackedLibrary()
        {
            requestHost = new Lazy<string>(BuildRequestHost);
            try
            {
                Pack();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public string Packages => Path.Combine(root, "packages");

        public string Config => Path.Combine(root, "nuget.config");

        /// <summary>The folder of the RequestHost copy, restored from the packages and built once for every test.
        /// </summary>
        public string RequestHost => requestHost.Value;

        /// <summary>The built RequestHost.dll, which <c>dotnet</c> runs without a process in between.</summary>
        public string BuiltRequestHost()
        {
            return Assert.Single(Directory.GetFiles(
                Path.Combine(RequestHost, "bin"), "RequestHost.dll", SearchOption.AllDirectories));
        }

        private string BuildRequestHost()
        {
            string host = CopyHost("RequestHost");
            string version = "-p:RequestsVersion=" + Version;
            Dotnet("restore", host, "--configfile", Config, version);
            Dotnet("build", host, "--no-restore", version);
            return host;
        }

        // On macOS the temp folder is under /var, a link to /private/var. The compiler names its files by the real
        // path, so the build must start from that one for PathMap (Directory.Build.props) to fit.
        private static string RealTempPath()
        {
            string temp = Path.GetTempPath();
            return OperatingSystem.IsMacOS() && temp.StartsWith("/var/", StringComparison.Ordinal)
                ? "/private" + temp
                : temp;
        }

        /// <summary>The temp folder's own name, which only its paths hold.</summary>
        public string FolderName => Path.GetFileName(root);

        public string PackageOf(string id)
        {
            return Path.Combine(root, "feed", id + "." + Version + ".nupkg");
        }

        public void Dispose()
        {
            // The same folder by the temp path's own spelling, the only one TempFolders accepts.
            TempFolders.Delete(Path.Combine(Path.GetTempPath(), FolderName));
        }

        public string CopyHost(string name)
        {
            string host = Path.Combine(root, "tests", name);
            Copy(RepoFiles.PathOf("tests", name), host);
            return host;
        }

        /// <summary>As <see cref="Run"/>, for a command that must succeed; returns its output.</summary>
        public string Dotnet(params string[] arguments)
        {
            (int exitCode, string text) = Run(arguments);
            Assert.True(exitCode == 0, $"dotnet {string.Join(' ', arguments)} failed:\n{text}");
            return text;
        }

        /// <summary>Runs <c>dotnet</c> to its end, bounded by <see cref="Limit"/>, and returns its exit code and
        /// output.</summary>
        public (int ExitCode, string Output) Run(params string[] arguments)
        {
            using Process process = Process.Start(StartOf(arguments))!;
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> error = process.StandardError.ReadToEndAsync();
            bool ended = process.WaitForExit(Limit);
            if (!ended)
            {
                process.Kill(entireProcessTree: true);
            }

            string text = Task.WhenAll(output, error).Wait(TimeSpan.FromSeconds(10))
                ? output.Result + error.Result
                : "(its output did not end)";
            Assert.True(ended, $"dotnet {string.Join(' ', arguments)} did not end in time:\n{text}");
            return (process.ExitCode, text);
        }

        /// <summary>Runs <c>dotnet</c> until it prints <paramref name="line"/> (bounded by <see cref="Limit"/>), then
        /// kills it and waits for its end.</summary>
        public void RunUntilLineThenKill(string line, params string[] arguments)
        {
            using Process process = Process.Start(StartOf(arguments))!;
            using ManualResetEventSlim seen = new();
            StringBuilder text = new();
            void Read(object sender, DataReceivedEventArgs received)
            {
                lock (text)
                {
                    text.AppendLine(received.Data);
                }

                if (received.Data == line)
                {
                    seen.Set();
                }
            }

            process.OutputDataReceived += Read;
            process.ErrorDataReceived += Read;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            bool ready = seen.Wait(Limit);
            bool running = !process.HasExited;
            process.Kill(entireProcessTree: true);
            Assert.True(process.WaitForExit(Limit), "The killed program did not end.");
            lock (text)
            {
                Assert.True(ready && running, $"dotnet {string.Join(' ', arguments)} was not ready:\n{text}");
            }
        }

        private ProcessStartInfo StartOf(string[] arguments)
        {
            ProcessStartInfo start = new(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                WorkingDirectory = root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (string argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            // The test run's own MSBuild settings and any feed credential stay out of the child.
            foreach (string name in start.Environment.Keys.ToArray())
            {
                if (name.StartsWith("MSBuild", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("NuGetPackageSourceCredentials_", StringComparison.OrdinalIgnoreCase))
                {
                    start.Environment.Remove(name);
                }
            }

            start.Environment["NUGET_PACKAGES"] = Packages;
            start.Environment["NUGET_FALLBACK_PACKAGES"] = MachinePackages();
            start.Environment["NuGetAudit"] = "false";
            start.Environment["UseSharedCompilation"] = "false";
            start.Environment["UseRazorBuildServer"] = "false";
            start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
            start.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
            start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            start.Environment["DOTNET_NOLOGO"] = "1";
            return start;
        }

        private void Pack()
        {
            foreach (string name in Libraries)
            {
                Copy(RepoFiles.PathOf("src", name), Path.Combine(root, "src", name));
            }

            foreach (string file in new[]
            {
                "Directory.Build.props", "Verdict.snk", "LICENSE.md", "docs/decision-ui.md", "docs/requests.md",
            })
            {
                string target = Path.Combine([root, .. file.Split('/')]);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(RepoFiles.PathOf(file.Split('/')), target);
            }

            string feed = Path.Combine(root, "feed");
            Directory.CreateDirectory(feed);
            new XDocument(new XElement(
                "configuration",
                new XElement(
                    "packageSources",
                    new XElement("clear"),
                    new XElement("add", new XAttribute("key", "test"), new XAttribute("value", feed))))).Save(Config);

            // One solution, so the five are restored and packed by one command each.
            string solution = Path.Combine(root, "Packages.slnx");
            new XDocument(new XElement(
                "Solution",
                Libraries.Select(name => new XElement(
                    "Project", new XAttribute("Path", $"src/{name}/{name}.csproj"))))).Save(solution);
            Dotnet("restore", solution, "--locked-mode", "--force", "--configfile", Config);
            Dotnet("pack", solution, "--no-restore", "-c", "Release", "-p:Version=" + Version, "-o", feed);
        }

        private static string MachinePackages()
        {
            return typeof(PackageTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .Single(attribute => attribute.Key == "NuGetPackageRoot").Value!;
        }

        // Every file but the build output, which would carry the repository's paths.
        private static void Copy(string from, string to)
        {
            foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(from, file);
                if (relative.Split(Path.DirectorySeparatorChar)[0] is "bin" or "obj")
                {
                    continue;
                }

                string target = Path.Combine(to, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
        }
    }
}
