using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class RankValidationTests
{
    private static FactionRecord Record()
    {
        var f = new FactionRecord { Id = Guid.NewGuid().ToString("N"), Name = "Town", TypeId = "town", LeaderUid = "owner", MemberUids = new() { "owner", "member-uid" } };
        f.RankData = FactionRankData.Create(f, true);
        return f;
    }

    [Fact]
    public void PeerPrecedenceDoesNotConferPeerPermissionsAndIdentitySurvivesRename()
    {
        var f = Record();
        f.RankData!.Ranks.Add(new() { Id = "treasurer", Name = "Treasurer", Kind = FactionRankKind.Custom, Precedence = 500, Permissions = new() { FactionPermission.EditDescription } });
        f.RankData.Ranks.Add(new() { Id = "guard", Name = "Guard Captain", Kind = FactionRankKind.Custom, Precedence = 500, Permissions = new() { FactionPermission.Kick } });
        f.RankData.MemberRankIds["member-uid"] = "treasurer";
        FactionRanks.Validate(f);
        Assert.True(FactionRanks.Has(f, "member-uid", FactionPermission.EditDescription));
        Assert.False(FactionRanks.Has(f, "member-uid", FactionPermission.Kick));
        FactionRanks.Rank(f, "member-uid").Name = "Steward";
        FactionRanks.Validate(f);
        Assert.Equal("treasurer", FactionRanks.Rank(f, "member-uid").Id);
    }

    [Fact]
    public void MalformedRanksAssignmentsAndIdentityCollisionsAreRejected()
    {
        var f = Record();
        f.RankData!.Ranks[0].Name = "member";
        Assert.Throws<InvalidOperationException>(() => FactionRanks.Validate(f));
        f = Record();
        f.RankData!.MemberRankIds["member-uid"] = "leader";
        Assert.Throws<InvalidOperationException>(() => FactionRanks.Validate(f));
        f = Record();
        f.RankData!.Ranks.Add(f.RankData.Ranks[0].Copy());
        Assert.Throws<InvalidOperationException>(() => FactionRanks.Validate(f));
        f = Record();
        f.RankData!.Ranks[2].AssignableRankIds.Add("officer");
        Assert.Throws<InvalidOperationException>(() => FactionRanks.Validate(f));
    }

    [Fact]
    public void RecognizedMemberStandingCannotGrantAdministrativeAuthority()
    {
        var f = Record();
        FactionRanks.Required(f, FactionRankKind.Member).Permissions.Add(FactionPermission.Invite);
        Assert.Throws<InvalidOperationException>(() => FactionRanks.Validate(f));
    }
}
