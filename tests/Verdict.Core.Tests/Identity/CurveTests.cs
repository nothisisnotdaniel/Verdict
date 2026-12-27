using Verdict.Identity;

namespace Verdict.Core.Tests.Identity;

/// <summary>Known answers for <see cref="BouncyCurve25519"/>: RFC 8032 §7.1 test 1 and RFC 7748 §6.1.</summary>
public sealed class CurveTests
{
    private readonly BouncyCurve25519 curve = new();

    [Fact]
    public void Ed25519MatchesRfc8032Test1()
    {
        byte[] privateKey = Convert.FromHexString("9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60");
        byte[] publicKey = Convert.FromHexString("d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a");
        byte[] signature = Convert.FromHexString(
            "e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e06522490155"
            + "5fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b");

        Assert.Equal(publicKey, curve.SigningPublicKey(privateKey));
        Assert.Equal(signature, curve.Sign(privateKey, []));
        Assert.True(curve.Verify(publicKey, [], signature));
        Assert.False(curve.Verify(publicKey, [0], signature));
        Assert.False(curve.Verify(publicKey, [], signature[..63]));
    }

    [Fact]
    public void X25519MatchesRfc7748Section61()
    {
        byte[] alicePrivate = Convert.FromHexString("77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a");
        byte[] alicePublic = Convert.FromHexString("8520f0098930a754748b7ddcb43ef75a0dbf3a0d26381af4eba4a98eaa9b4e6a");
        byte[] bobPrivate = Convert.FromHexString("5dab087e624a8a4b79e17f8b83800ee66f3bb1292618b6fd1c2f8b27ff88e0eb");
        byte[] bobPublic = Convert.FromHexString("de9edb7d7b7dc1b4d35b61c2ece435373f8343c85b78674dadfc7e146f882b4f");
        byte[] shared = Convert.FromHexString("4a5d9d5ba4ce2de1728e3bf480350f25e07e21c947d19e3376f09b3c1e161742");

        Assert.Equal(alicePublic, curve.SealingPublicKey(alicePrivate));
        Assert.Equal(bobPublic, curve.SealingPublicKey(bobPrivate));
        Assert.Equal(shared, curve.Agree(alicePrivate, bobPublic));
        Assert.Equal(shared, curve.Agree(bobPrivate, alicePublic));
    }
}
