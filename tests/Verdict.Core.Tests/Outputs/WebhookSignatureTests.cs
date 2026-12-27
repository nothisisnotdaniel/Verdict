using System.Text;
using Verdict.Core.Outputs;

namespace Verdict.Core.Tests.Outputs;

/// <summary>AC-6: the webhook signature and its check.</summary>
public sealed class WebhookSignatureTests
{
    private const string KnownVector = "f8154f7836affc5f25b54085c923a2cab8c2acab55819c7fc55ba9a55879eb06";

    private static readonly byte[] Secret = Encoding.UTF8.GetBytes("0123456789abcdef0123456789abcdef");
    private static readonly byte[] Body = Encoding.UTF8.GetBytes("{\"version\":1}");

    [Fact]
    public void SignsTimestampDotBodyWithHmacSha256()
    {
        // Known vector: python3 -c "import hmac,hashlib;print(hmac.new(b'0123456789abcdef0123456789abcdef',
        //   b'1765789200.{\"version\":1}', hashlib.sha256).hexdigest())"
        string signature = WebhookSignature.Sign(Secret, 1765789200, Body);

        Assert.Equal("sha256=" + KnownVector, signature);
    }

    [Fact]
    public void VerifyAcceptsExactlyTheSignature()
    {
        string signature = WebhookSignature.Sign(Secret, 1765789200, Body);

        Assert.True(WebhookSignature.Verify(Secret, 1765789200, Body, signature));
        Assert.False(WebhookSignature.Verify(Secret, 1765789201, Body, signature));
        Assert.False(WebhookSignature.Verify(Secret, 1765789200, Encoding.UTF8.GetBytes("{\"version\":2}"), signature));
        Assert.False(WebhookSignature.Verify(
            Encoding.UTF8.GetBytes("0123456789abcdef0123456789abcdeF"), 1765789200, Body, signature));
        Assert.False(WebhookSignature.Verify(Secret, 1765789200, Body, signature.ToUpperInvariant()));
        Assert.False(WebhookSignature.Verify(Secret, 1765789200, Body, signature[7..]));
        Assert.False(WebhookSignature.Verify(Secret, 1765789200, Body, signature + " "));
        Assert.False(WebhookSignature.Verify(Secret, 1765789200, Body, ""));
    }
}
