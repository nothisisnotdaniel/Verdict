using System.Reflection;
using System.Runtime.CompilerServices;
using Verdict.Core.Identity;
using Verdict.Identity;

namespace Verdict.Core.Tests;

/// <summary>Job 745, AC-16 (job 848: and Verdict.Native; job 1104: and Verdict.DecisionUi; job
/// 1155: and Verdict.Requests): Verdict.Core, Verdict.Identity and Verdict.Outputs are public-signed with the public
/// key in <c>Verdict.snk</c>, so that a strong-named app (Context) can reference them without <c>CS8002</c>. An
/// architecture test, like <see cref="CoreDependencyTests"/>.</summary>
public sealed class StrongNameTests
{
    /// <summary>The size of a public key blob of a 2048-bit RSA key: 12 bytes of header, 20 of key header and
    /// 256 of modulus. A key pair file (with the private key) has 1172 bytes.</summary>
    private const int PublicKeyBlobBytes = 288;

    private static readonly Assembly[] Libraries =
    [
        typeof(PublicIdentity).Assembly,
        typeof(KeyStore).Assembly,
        typeof(global::Verdict.Outputs.JsonOutputStore).Assembly,
        typeof(global::Verdict.Native.NativePlatform).Assembly,
        typeof(global::Verdict.DecisionUi.DecisionScreen).Assembly,
        typeof(global::Verdict.Requests.RequestService).Assembly,
    ];

    [Fact]
    public void LibrariesAreTheSixExpectedAssemblies()
    {
        Assert.Equal(
            new[]
            {
                "Verdict.Core", "Verdict.Identity", "Verdict.Outputs", "Verdict.Native", "Verdict.DecisionUi",
                "Verdict.Requests",
            },
            Libraries.Select(assembly => assembly.GetName().Name));
    }

    [Fact]
    public void CoreIdentityAndOutputsHaveTheSameNonEmptyPublicKeyToken()
    {
        byte[]? token = Libraries[0].GetName().GetPublicKeyToken();

        Assert.NotNull(token);
        Assert.Equal(8, token.Length);
        foreach (Assembly assembly in Libraries)
        {
            Assert.Equal(token, assembly.GetName().GetPublicKeyToken());
        }
    }

    [Fact]
    public void LibrariesAndTestsCarryThePublicKeyOfTheCommittedFile()
    {
        byte[] expected = File.ReadAllBytes(RepoFiles.PathOf("Verdict.snk"));

        foreach (Assembly assembly in Libraries.Append(typeof(StrongNameTests).Assembly))
        {
            Assert.Equal(expected, assembly.GetName().GetPublicKey());
        }
    }

    // A public key blob only: RSA public key (0x06, "RSA1"), no private key blob (0x07, "RSA2").
    [Fact]
    public void KeyFileHoldsOnlyAPublicKey()
    {
        byte[] blob = File.ReadAllBytes(RepoFiles.PathOf("Verdict.snk"));

        Assert.Equal(PublicKeyBlobBytes, blob.Length);
        Assert.Equal(0x06, blob[12]);
        Assert.Equal("RSA1"u8.ToArray(), blob[20..24]);
        Assert.Equal(2048, BitConverter.ToInt32(blob, 24));
    }

    [Theory]
    [InlineData("Verdict.Core")]
    [InlineData("Verdict.Identity")]
    [InlineData("Verdict.Outputs")]
    [InlineData("Verdict.Native")]
    [InlineData("Verdict.DecisionUi")]
    [InlineData("Verdict.Requests")]
    public void LibraryProjectsSuppressNoStrongNameWarning(string project)
    {
        string text = RepoFiles.ReadText("src", project, project + ".csproj");

        Assert.DoesNotContain("CS8002", text, StringComparison.Ordinal);
    }

    // Every friend is named with the key, so no unsigned assembly of that name gets at the internals.
    [Fact]
    public void EveryFriendIsNamedWithThePublicKey()
    {
        string hex = Convert.ToHexString(File.ReadAllBytes(RepoFiles.PathOf("Verdict.snk")));

        foreach (Assembly assembly in Libraries)
        {
            foreach (InternalsVisibleToAttribute friend in assembly.GetCustomAttributes<InternalsVisibleToAttribute>())
            {
                Assert.EndsWith(", PublicKey=" + hex, friend.AssemblyName, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
