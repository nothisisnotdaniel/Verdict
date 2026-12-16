using Verdict.Core.Identity;

namespace Verdict.Core.Tests.Identity;

/// <summary>Job 720 AC-1: the fingerprint of a signing key.</summary>
public sealed class FingerprintTests
{
    [Fact]
    public void TheAllZeroKeyGivesItsVector()
    {
        Assert.Equal("m3Vv·Ectq·HZ3O", Fingerprint.Of(new byte[32]));
    }

    [Fact]
    public void Bytes0To31GiveTheirVector()
    {
        Assert.Equal("RgK3·uK4n·_3dc", Fingerprint.Of(Instances.Bytes(0)));
    }

    [Fact]
    public void ItIsTwelveBase64UrlCharactersInThreeGroupsOfFour()
    {
        string text = Fingerprint.Of(Instances.Bytes(77));

        Assert.Equal(14, text.Length);
        string[] groups = text.Split('·');
        Assert.Equal(3, groups.Length);
        Assert.All(groups, group => Assert.Equal(4, group.Length));
        Assert.All(
            string.Concat(groups),
            c => Assert.True(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'));
        Assert.NotEqual(text, Fingerprint.Of(Instances.Bytes(78)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(31)]
    [InlineData(33)]
    public void AKeyThatIsNot32BytesIsRefused(int length)
    {
        IdentityException error = Assert.Throws<IdentityException>(() => Fingerprint.Of(new byte[length]));

        Assert.Equal("A public key does not have 32 bytes.", error.Message);
    }
}
