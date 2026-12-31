using Verdict.Core.Identity;

namespace Verdict.Desktop.Tests;

/// <summary>Job 987: an invite upload that finishes after <see cref="VerdictApp.Dispose"/> keeps no reply key and
/// changes nothing. Dispose lands mid-upload through the <see cref="RequestService.InviteCodeMade"/> seam, which runs
/// after the first state lock and before the upload, so the upload completes after Dispose without a delay.</summary>
public sealed class InviteDisposeTests : IDisposable
{
    private readonly Network net = new();

    public void Dispose()
    {
        net.Dispose();
    }

    // AC-1: the code is cleared, no invite is open, and a reply to it is not taken.
    [Fact]
    public async Task UploadEndsAfterDispose_ClearsCode_AndOpensNoInvite()
    {
        VerdictApp alice = net.Open("Alice", 1);
        VerdictApp bob = net.Open("Bob", 2);
        List<InviteCode> codes = [];
        alice.Service.InviteCodeMade = code =>
        {
            codes.Add(code);
            alice.Dispose();
        };

        Assert.Null(await alice.CreateInviteAsync());

        InviteCode made = Assert.Single(codes);
        Assert.True(made.IsCleared);
        Assert.Null(alice.Invite);

        // The card was uploaded, so Bob can take it; his reply proves no open invite of Alice's.
        Assert.Null(await bob.AcceptInviteAsync(made.Text));
        await Network.PollAsync(bob, alice);
        Assert.Empty(alice.Peers);
        Assert.Null(alice.InviteAcceptedBy);
    }

    // AC-2: null, the invite view as it was, and no Changed event from the call.
    [Fact]
    public async Task UploadEndsAfterDispose_ReturnsNull_KeepsView_RaisesNoChanged()
    {
        VerdictApp alice = net.Open("Alice", 1);
        Assert.Null(await alice.CreateInviteAsync());
        InviteView before = alice.Invite!;

        int changes = 0;
        alice.Service.InviteCodeMade = _ =>
        {
            alice.Dispose();
            // Counted from here on, so only what CreateInviteAsync does after Dispose counts.
            alice.Changed += () => Interlocked.Increment(ref changes);
        };

        Assert.Null(await alice.CreateInviteAsync());

        InviteView? after = alice.Invite;
        Assert.Same(before, after);
        Assert.Equal(0, Volatile.Read(ref changes));
    }

    // AC-3: a code made before Dispose has its key cleared by Dispose, as before.
    [Fact]
    public async Task CodeMadeBeforeDispose_IsClearedByDispose()
    {
        VerdictApp alice = net.Open("Alice", 1);
        List<InviteCode> codes = [];
        alice.Service.InviteCodeMade = codes.Add;
        Assert.Null(await alice.CreateInviteAsync());
        InviteCode made = Assert.Single(codes);
        Assert.False(made.IsCleared);

        alice.Dispose();

        Assert.True(made.IsCleared);
    }
}
