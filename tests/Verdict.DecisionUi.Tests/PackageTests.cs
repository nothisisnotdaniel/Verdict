using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Xml.Linq;
using Verdict.Core.Tests;
using Verdict.Tests.Shared;

namespace Verdict.DecisionUi.Tests;

/// <summary>Job 1104 (AC-4, AC-11): the library, copied to a temp folder and packed there, is a package that
/// <c>tests/PackageHost</c> restores from that folder and shows. No network and no write to the machine's packages
/// folder: the only source is the temp folder, and the machine's packages are the read-only fallback.</summary>
public sealed class PackageTests : IClassFixture<PackageTests.PackedLibrary>
{
    private const string Version = "1.2.3-test.4";

    private readonly PackedLibrary library;

    public PackageTests(PackedLibrary library)
    {
        this.library = library;
    }

    // AC-11
    [Fact]
    public void ThePackageHasItsIdVersionRepositoryAssemblyStylesheetAndOneDependency()
    {
        using ZipArchive package = ZipFile.OpenRead(library.Package);
        string[] entries = [.. package.Entries.Select(entry => entry.FullName)];
        using Stream stream = package.GetEntry("Verdict.DecisionUi.nuspec")!.Open();
        XElement metadata = XDocument.Load(stream).Root!.Elements().Single(
            element => element.Name.LocalName == "metadata");

        Assert.Equal("Verdict.DecisionUi", Value(metadata, "id"));
        Assert.Equal(Version, Value(metadata, "version"));
        Assert.Equal(
            "https://github.com/nothisisnotdaniel/Verdict",
            (string?)metadata.Elements().Single(element => element.Name.LocalName == "repository").Attribute("url"));
        XElement dependency = Assert.Single(
            metadata.Descendants(), element => element.Name.LocalName == "dependency");
        Assert.Equal("Microsoft.AspNetCore.Components.Web", (string?)dependency.Attribute("id"));
        Assert.Equal("9.0.1", (string?)dependency.Attribute("version"));
        Assert.DoesNotContain(metadata.Descendants(), element => element.Name.LocalName == "frameworkReference");
        Assert.Contains("lib/net10.0/Verdict.DecisionUi.dll", entries);
        Assert.Contains("staticwebassets/decision.css", entries);
        Assert.Contains("LICENSE.md", entries);
        Assert.Contains("decision-ui.md", entries);
    }

    // AC-4
    [Fact]
    public void AHostRestoresThePackageAndShowsTheScreen()
    {
        string host = library.CopyHost();

        library.Dotnet("restore", host, "--configfile", library.Config, "-p:DecisionUiVersion=" + Version);
        library.Dotnet("build", host, "--no-restore", "-p:DecisionUiVersion=" + Version);
        string output = library.Dotnet("run", "--project", host, "--no-build", "-p:DecisionUiVersion=" + Version);

        Assert.Contains("The decision screen shows every part.", output, StringComparison.Ordinal);
        Assert.True(Directory.Exists(Path.Combine(library.Packages, "verdict.decisionui", Version)));
    }

    // The host is not part of the solution and is the only project without a lock file (AC-12).
    [Fact]
    public void OnlyTheHostTurnsTheLockFileOff()
    {
        Assert.DoesNotContain("PackageHost", RepoFiles.ReadText("Verdict.slnx"), StringComparison.Ordinal);
        string separator = Path.DirectorySeparatorChar.ToString();
        string[] projects = new[] { "src", "tests" }
            .SelectMany(folder => Directory.GetFiles(RepoFiles.PathOf(folder), "*.*proj", SearchOption.AllDirectories))
            .Where(file => !file.Contains(separator + "obj" + separator, StringComparison.Ordinal)
                && !file.Contains(separator + "bin" + separator, StringComparison.Ordinal))
            .Where(file => File.ReadAllText(file) is string text
                && (text.Contains("RestorePackagesWithLockFile", StringComparison.Ordinal)
                    || text.Contains("RestoreLockedMode", StringComparison.Ordinal)))
            .Select(file => Path.GetFileName(file))
            .ToArray();

        Assert.Equal(["PackageHost.csproj"], projects);
    }

    private static string? Value(XElement metadata, string name)
    {
        return metadata.Elements().Single(element => element.Name.LocalName == name).Value;
    }

    /// <summary>The library's sources in a temp folder of their own, packed into its <c>feed</c> folder.</summary>
    public sealed class PackedLibrary : IDisposable
    {
        // Below the 120 s of the hang blame, so a hanging dotnet fails with its command and output.
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(100);

        private readonly string root =
            Path.Combine(Path.GetTempPath(), "verdict-package-" + Guid.NewGuid().ToString("N"));

        public PackedLibrary()
        {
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

        public string Package => Path.Combine(root, "feed", "Verdict.DecisionUi." + Version + ".nupkg");

        public void Dispose()
        {
            TempFolders.Delete(root);
        }

        public string CopyHost()
        {
            string host = Path.Combine(root, "tests", "PackageHost");
            Copy(RepoFiles.PathOf("tests", "PackageHost"), host);
            return host;
        }

        /// <summary>Runs <c>dotnet</c> to its end, bounded by <see cref="Limit"/>, and returns its output.</summary>
        public string Dotnet(params string[] arguments)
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

            using Process process = Process.Start(start)!;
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
            Assert.True(
                ended && process.ExitCode == 0,
                $"dotnet {string.Join(' ', arguments)} {(ended ? "failed" : "did not end in time")}:\n{text}");
            return text;
        }

        private void Pack()
        {
            string project = Path.Combine(root, "src", "Verdict.DecisionUi");
            Copy(RepoFiles.PathOf("src", "Verdict.DecisionUi"), project);
            foreach (string file in new[]
            {
                "Directory.Build.props", "Verdict.snk", "LICENSE.md", "docs/decision-ui.md",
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

            Dotnet("restore", project, "--locked-mode", "--force", "--configfile", Config);
            Dotnet("pack", project, "--no-restore", "-c", "Release", "-p:Version=" + Version, "-o", feed);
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
