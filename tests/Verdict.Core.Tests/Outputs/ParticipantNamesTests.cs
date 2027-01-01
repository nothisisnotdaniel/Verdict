using Verdict.Core.Identity;
using Verdict.Core.Outputs;
using Verdict.Core.Tests.Identity;

namespace Verdict.Core.Tests.Outputs;

/// <summary>Job 811 AC-7: the name lookup from the peer book and the own name.</summary>
public sealed class ParticipantNamesTests
{
    private static readonly PublicIdentity Own = new("own card", Instances.Bytes(1), Instances.Bytes(2));
    private static readonly PublicIdentity Ann = new("Ann", Instances.Bytes(11), Instances.Bytes(12));
    private static readonly PublicIdentity Bob = new("Bob \"the\" 🙂", Instances.Bytes(21), Instances.Bytes(22));

    [Fact]
    public void GivesTheOwnNameAPeersNameAndNullForAnUnknownId()
    {
        PeerBook book = new(Own);
        book.Add(Ann);
        book.Add(Bob);

        Func<ParticipantId, string?> names = ParticipantNames.From(book, "Me");

        Assert.Equal("Me", names(ParticipantId.FromSigningKey(Own.SigningKey)));
        Assert.Equal("Ann", names(ParticipantId.FromSigningKey(Ann.SigningKey)));
        Assert.Equal("Bob \"the\" 🙂", names(ParticipantId.FromSigningKey(Bob.SigningKey)));
        Assert.Null(names(ParticipantId.FromSigningKey(Instances.Bytes(31))));
        Assert.Null(names(new ParticipantId("ann")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \t")]
    public void OwnIdGivesNullWhenTheOwnNameIsNullOrBlank(string? ownName)
    {
        PeerBook book = new(Own);
        book.Add(Ann);

        Func<ParticipantId, string?> names = ParticipantNames.From(book, ownName);

        Assert.Null(names(ParticipantId.FromSigningKey(Own.SigningKey)));
        Assert.Equal("Ann", names(ParticipantId.FromSigningKey(Ann.SigningKey)));
    }

    // Job 1164, AC-4
    [Fact]
    public void ARemovedPeerKeepsItsName()
    {
        PeerBook book = new(Own);
        book.Add(Ann);
        Func<ParticipantId, string?> names = ParticipantNames.From(book, "Me");

        book.Remove(Ann.SigningKey);

        Assert.Equal("Ann", names(ParticipantId.FromSigningKey(Ann.SigningKey)));
    }

    [Fact]
    public void APeerAddedLaterIsFoundByTheSameLookup()
    {
        PeerBook book = new(Own);
        Func<ParticipantId, string?> names = ParticipantNames.From(book, "Me");

        book.Add(Ann);

        Assert.Equal("Ann", names(ParticipantId.FromSigningKey(Ann.SigningKey)));
    }
}
