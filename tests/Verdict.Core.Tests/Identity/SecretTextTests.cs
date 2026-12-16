using System.Buffers.Text;
using Verdict.Core.Identity;
using Verdict.Identity;

namespace Verdict.Core.Tests.Identity;

/// <summary>AC-3: no private key byte leaves the stores in text: not in ToString, not in any refusal.</summary>
public sealed class SecretTextTests : IDisposable
{
    private readonly TempFolder temp = new();

    public void Dispose()
    {
        temp.Dispose();
    }

    [Fact]
    public void ToStringAndEveryRefusalCarryNoFormOfEitherPrivateKey()
    {
        KeyStore store = new(Instances.Curve, new FixedRandomSource(7));
        InstanceKeys keys = store.LoadOrCreate(temp.Path);
        byte[] signingPrivate = File.ReadAllBytes(Path.Combine(temp.Path, "signing.key"));
        byte[] sealingPrivate = File.ReadAllBytes(Path.Combine(temp.Path, "sealing.key"));
        InstanceKeys peer = Instances.Keys(2);
        PeerBook book = Instances.Book(keys, peer);
        byte[] blob = Instances.Envelope.Seal(peer, keys.Identity("own"), "kind", [1, 2], new FixedRandomSource(3));
        byte[] fromStranger = Instances.Envelope.Seal(
            Instances.Keys(4), keys.Identity("own"), "kind", [1], new FixedRandomSource(5));
        byte[] lowOrder = blob.ToArray();
        Array.Clear(lowOrder, 1, 32);
        FakeTimeProvider clock = new(Requests.Start);
        DecisionRequest request = Requests.Open(
            clock, DecisionRule.SingleOwner, [ParticipantId.FromSigningKey(keys.SigningKey)], []);
        OpenedMessage notADecider = Instances.Envelope.Open(
            keys,
            book,
            Instances.Envelope.Seal(
                peer, keys.Identity("own"), "verdict", SignedVerdicts.Payload("request-1", 1, "a", null),
                new FixedRandomSource(6)));

        List<string> texts = [keys.ToString(), store.ToString()!];
        texts.Add(Refusal(() => Instances.Envelope.Open(keys, book, blob[..10])));
        texts.Add(Refusal(() => Instances.Envelope.Open(keys, book, lowOrder)));
        texts.Add(Refusal(() => Instances.Envelope.Open(keys, book, fromStranger)));
        texts.Add(Refusal(() => Instances.Envelope.Open(peer, Instances.Book(peer, keys), blob)));
        texts.Add(Refusal(() => book.Add(keys.Identity("again"))));
        texts.Add(Refusal(() => PeerCard.Parse(PeerCard.Format(keys.Identity("own")) + "x")));
        texts.Add(Refusal(() => SignedVerdicts.Apply(request, notADecider)));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                Path.Combine(temp.Path, "signing.key"),
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
            texts.Add(Refusal(() => store.LoadOrCreate(temp.Path)));
        }

        File.WriteAllBytes(Path.Combine(temp.Path, "sealing.key"), [.. sealingPrivate, 0]);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                Path.Combine(temp.Path, "signing.key"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.SetUnixFileMode(
                Path.Combine(temp.Path, "sealing.key"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        texts.Add(Refusal(() => store.LoadOrCreate(temp.Path)));

        foreach (byte[] secret in new[] { signingPrivate, sealingPrivate })
        {
            string[] forms =
            [
                Convert.ToBase64String(secret),
                Base64Url.EncodeToString(secret),
                Convert.ToHexString(secret),
                Convert.ToHexStringLower(secret),
            ];
            foreach (string text in texts)
            {
                foreach (string form in forms)
                {
                    Assert.DoesNotContain(form, text, StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        Assert.Equal(11 - (OperatingSystem.IsWindows() ? 1 : 0), texts.Count);
    }

    /// <summary>The message and full text (with stack) of the refusal the action throws.</summary>
    private static string Refusal(Action action)
    {
        Exception error = Assert.ThrowsAny<Exception>(action);
        Assert.True(error is IdentityException or DecisionException, error.GetType().Name);
        return error.Message + "\n" + error;
    }
}
