using System.Reflection;
using Verdict.Core.Identity;

namespace Verdict.Core.Tests.Identity;

/// <summary>Job 748 AC-1 to AC-4: the fingerprint of a peer's signing key and sealing key (job 720 covered the
/// signing key only).</summary>
public sealed class FingerprintTests
{
    // The verdict-fingerprint-v1 texts of the all-zero signing key and of bytes 0…31 (job 720).
    private static readonly string[] Version1Vectors = ["m3Vv·Ectq·HZ3O", "RgK3·uK4n·_3dc"];

    // AC-1
    [Fact]
    public void TwoAllZeroKeysGiveTheirVector()
    {
        Assert.Equal("Vl0s·KaYU·GacC", Fingerprint.Of(new byte[32], new byte[32]));
    }

    // AC-1
    [Fact]
    public void Bytes0To31And32To63GiveTheirVector()
    {
        Assert.Equal("hJaT·8pyn·ZLsT", Fingerprint.Of(Instances.Bytes(0), Instances.Bytes(32)));
    }

    // AC-2
    [Fact]
    public void AnotherSealingKeyGivesAnotherFingerprint()
    {
        Assert.Equal("ja6c·sBks·UdTT", Fingerprint.Of(Instances.Bytes(0), new byte[32]));
        Assert.NotEqual(
            Fingerprint.Of(Instances.Bytes(0), Instances.Bytes(32)),
            Fingerprint.Of(Instances.Bytes(0), Instances.Bytes(33)));
    }

    // AC-2
    [Fact]
    public void AnotherSigningKeyGivesAnotherFingerprint()
    {
        Assert.NotEqual(
            Fingerprint.Of(Instances.Bytes(0), Instances.Bytes(32)),
            Fingerprint.Of(Instances.Bytes(1), Instances.Bytes(32)));
        Assert.NotEqual(
            Fingerprint.Of(Instances.Bytes(0), Instances.Bytes(32)),
            Fingerprint.Of(new byte[32], Instances.Bytes(32)));
    }

    // AC-2
    [Fact]
    public void SwappingTheTwoKeysGivesAnotherFingerprint()
    {
        Assert.Equal("owp4·xVl5·d4St", Fingerprint.Of(Instances.Bytes(32), Instances.Bytes(0)));
        Assert.NotEqual(
            Fingerprint.Of(Instances.Bytes(0), Instances.Bytes(32)),
            Fingerprint.Of(Instances.Bytes(32), Instances.Bytes(0)));
    }

    [Fact]
    public void ItIsTwelveBase64UrlCharactersInThreeGroupsOfFour()
    {
        string text = Fingerprint.Of(Instances.Bytes(77), Instances.Bytes(177));

        Assert.Equal(14, text.Length);
        string[] groups = text.Split('·');
        Assert.Equal(3, groups.Length);
        Assert.All(groups, group => Assert.Equal(4, group.Length));
        Assert.All(
            string.Concat(groups),
            c => Assert.True(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'));
    }

    // AC-3
    [Theory]
    [InlineData(0)]
    [InlineData(31)]
    [InlineData(33)]
    public void ASigningKeyThatIsNot32BytesIsRefused(int length)
    {
        IdentityException error = Assert.Throws<IdentityException>(
            () => Fingerprint.Of(new byte[length], new byte[32]));

        Assert.Equal("A public key does not have 32 bytes.", error.Message);
    }

    // AC-3
    [Theory]
    [InlineData(0)]
    [InlineData(31)]
    [InlineData(33)]
    public void ASealingKeyThatIsNot32BytesIsRefused(int length)
    {
        IdentityException error = Assert.Throws<IdentityException>(
            () => Fingerprint.Of(new byte[32], new byte[length]));

        Assert.Equal("A public key does not have 32 bytes.", error.Message);
    }

    // AC-3
    [Fact]
    public void TheFingerprintOfAnIdentityIsThatOfItsTwoKeys()
    {
        PublicIdentity identity = new("Ann", Instances.Bytes(11), Instances.Bytes(12));

        Assert.Equal(Fingerprint.Of(identity.SigningKey, identity.SealingKey), Fingerprint.Of(identity));
        Assert.NotEqual(Fingerprint.Of(identity.SealingKey, identity.SigningKey), Fingerprint.Of(identity));
        Assert.Equal(
            Fingerprint.Of(identity),
            Fingerprint.Of(new PublicIdentity("Another name", Instances.Bytes(11), Instances.Bytes(12))));
    }

    // AC-4: no public method takes one key (a span, a memory or an array of bytes), so no caller can compute a
    // fingerprint of the signing key alone. Of(PublicIdentity) has one parameter too, but that is both keys.
    [Fact]
    public void NoPublicMethodTakesASingleKey()
    {
        MethodInfo[] methods = typeof(Fingerprint)
            .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly);

        Assert.Equal(2, methods.Length);
        Assert.All(methods, method => Assert.Equal(nameof(Fingerprint.Of), method.Name));
        Type[][] parameters = methods
            .Select(method => method.GetParameters().Select(parameter => parameter.ParameterType).ToArray())
            .OrderBy(types => types.Length)
            .ToArray();
        Assert.Equal([typeof(PublicIdentity)], parameters[0]);
        Assert.Equal([typeof(ReadOnlySpan<byte>), typeof(ReadOnlySpan<byte>)], parameters[1]);
        Type[] keyTypes =
        [
            typeof(ReadOnlySpan<byte>), typeof(Span<byte>), typeof(ReadOnlyMemory<byte>), typeof(Memory<byte>),
            typeof(byte[]),
        ];
        Assert.DoesNotContain(
            methods,
            method => method.GetParameters().Count(parameter => keyTypes.Contains(parameter.ParameterType)) == 1);
    }

    // AC-4: the new fingerprints of the keys of AC-1 are not the version 1 ones, whatever the second key is.
    [Fact]
    public void NoResultEqualsAVersion1Vector()
    {
        byte[][] keys = [new byte[32], Instances.Bytes(0), Instances.Bytes(32)];
        foreach (byte[] signingKey in keys)
        {
            foreach (byte[] sealingKey in keys)
            {
                Assert.DoesNotContain(Fingerprint.Of(signingKey, sealingKey), Version1Vectors);
            }
        }
    }
}
