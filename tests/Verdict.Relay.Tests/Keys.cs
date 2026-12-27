using System.Buffers.Text;
using System.Globalization;
using System.Text;
using Org.BouncyCastle.Math.EC.Rfc8032;

namespace Verdict.Relay.Tests;

/// <summary>A test Ed25519 key pair made from a seed byte, and signed relay requests made with it.</summary>
internal sealed class TestKey
{
    private readonly byte[] privateKey;

    public TestKey(byte seed)
    {
        privateKey = new byte[Ed25519.SecretKeySize];
        for (int i = 0; i < privateKey.Length; i++)
        {
            privateKey[i] = (byte)(seed + i);
        }

        PublicKey = new byte[Ed25519.PublicKeySize];
        Ed25519.GeneratePublicKey(privateKey, 0, PublicKey, 0);
        Mailbox = Base64Url.EncodeToString(PublicKey);
    }

    public byte[] PublicKey { get; }

    public string Mailbox { get; }

    public byte[] Sign(byte[] data)
    {
        byte[] signature = new byte[Ed25519.SignatureSize];
        Ed25519.Sign(privateKey, 0, data, 0, data.Length, signature, 0);
        return signature;
    }

    /// <summary>A request whose headers are signed by this key over <paramref name="signedMethod"/> and
    /// <paramref name="signedPath"/> (by default the request's own).</summary>
    public HttpRequestMessage Signed(
        HttpMethod method,
        string path,
        DateTimeOffset at,
        string nonce,
        HttpMethod? signedMethod = null,
        string? signedPath = null)
    {
        long timestamp = at.ToUnixTimeSeconds();
        string text = string.Create(
            CultureInfo.InvariantCulture,
            $"verdict-relay-v1\n{(signedMethod ?? method).Method}\n{signedPath ?? path}\n{timestamp}\n{nonce}");
        HttpRequestMessage request = new(method, path);
        request.Headers.Add("X-Verdict-Timestamp", timestamp.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add("X-Verdict-Nonce", nonce);
        request.Headers.Add("X-Verdict-Signature", Base64Url.EncodeToString(Sign(Encoding.UTF8.GetBytes(text))));
        return request;
    }
}

/// <summary>Nonces for tests: distinct and fixed per number.</summary>
internal static class Nonces
{
    public static string Of(int number, int bytes = 16)
    {
        byte[] nonce = new byte[bytes];
        BitConverter.GetBytes(number).CopyTo(nonce, 0);
        nonce[^1] = 0x5a;
        return Base64Url.EncodeToString(nonce);
    }
}
