using System.Text.Json;
using FactionFramework;
using Xunit;
namespace SchreisSimpleFactionFramework.Tests;

public sealed class DiplomacyRulesTests
{
    private static FactionRecord F(string uid, string? parent = null) => new() { Id = Guid.NewGuid().ToString("N"), Name = uid, LeaderUid = uid, ParentResidenceId = parent, MemberUids = [uid] };
    [Fact]
    public void SymmetricRootRelationshipsApplyAcrossBothTreesButNotAffiliations()
    {
        var a = F("A"); var ac = F("AC", a.Id); var b = F("B"); var bc = F("BC", b.Id); var guild = F("Guild");
        guild.AffiliatedResidenceIds.Add(a.Id); var factions = new[] { a, ac, b, bc, guild }; var data = new FactionDiplomacyData();
        data.Set(a.Id, b.Id, DiplomaticStatus.Allied, 1000, "Alliance"); data.Validate(factions);
        Assert.Equal(DiplomaticStatus.Allied, data.Between(factions, ac.Id, bc.Id));
        Assert.Equal(DiplomaticStatus.Allied, data.Between(factions, bc.Id, ac.Id));
        Assert.Equal(DiplomaticStatus.Neutral, data.Between(factions, guild.Id, bc.Id));
        Assert.Equal(DiplomaticStatus.Neutral, data.Between(factions, a.Id, ac.Id));
        ac.ParentResidenceId = null;
        Assert.Equal(DiplomaticStatus.Neutral, data.Between(factions, ac.Id, bc.Id));
        Assert.Equal(DiplomaticStatus.Allied, data.Between(factions, a.Id, b.Id));
    }
    [Fact]
    public void RelationshipTransitionsRetainEndedEvidenceAndCopyDoesNotAlias()
    {
        var a = F("A"); var b = F("B"); var data = new FactionDiplomacyData();
        data.Set(a.Id, b.Id, DiplomaticStatus.Allied, 1000, "Alliance");
        var copy = data.Copy(); copy.Set(a.Id, b.Id, DiplomaticStatus.Hostile, 1010, "Declaration");
        Assert.Equal(DiplomaticStatus.Allied, data.BetweenRoots(a.Id, b.Id));
        Assert.Equal(1010, copy.Relationships[0].EndedUtc);
        Assert.Equal("Alliance", copy.Relationships[0].Reason); Assert.Equal("Declaration", copy.Relationships[0].EndReason);
        copy.Set(b.Id, a.Id, DiplomaticStatus.Neutral, 1020, "Peace");
        Assert.Equal(DiplomaticStatus.Neutral, copy.BetweenRoots(a.Id, b.Id)); Assert.Equal(2, copy.Relationships.Count);
        JsonSerializer.Deserialize<FactionDiplomacyData>(JsonSerializer.Serialize(copy))!.Validate([a, b]);
    }
    [Theory]
    [InlineData("expiry")]
    [InlineData("leader")]
    [InlineData("parent")]
    [InlineData("relation")]
    public void PendingConsentRejectsChangedCircumstances(string change)
    {
        var a = F("A"); var b = F("B"); var c = F("C"); var factions = new[] { a, b, c }; var data = new FactionDiplomacyData();
        var p = new DiplomaticProposal { FromId = a.Id, ToId = b.Id, FromLeader = a.LeaderUid, ToLeader = b.LeaderUid,
            Requested = DiplomaticStatus.Allied, CreatedUtc = 1000, ExpiresUtc = 1600 };
        data.Proposals.Add(p); Assert.True(data.Current(p, factions, 1599));
        if (change == "leader") a.LeaderUid = "new";
        if (change == "parent") a.ParentResidenceId = c.Id;
        if (change == "relation") data.Set(a.Id, b.Id, DiplomaticStatus.Hostile, 1500, "Declaration");
        long now = change == "expiry" ? 1600 : 1599;
        Assert.False(data.Current(p, factions, now)); data.Prune(factions, now);
        Assert.Equal(change == "expiry" ? "expired" : "cancelled", p.State);
    }
    [Fact]
    public void InvalidSelfDuplicateAndDescendantRelationshipRecordsReject()
    {
        var a = F("A"); var b = F("B"); var child = F("Child", a.Id); var data = new FactionDiplomacyData();
        Assert.Throws<InvalidOperationException>(() => data.Set(a.Id, a.Id, DiplomaticStatus.Hostile, 1000, "Self"));
        data.Set(a.Id, b.Id, DiplomaticStatus.Allied, 1000, "Alliance");
        data.Relationships.Add(new() { FirstId = b.Id, SecondId = a.Id, Status = DiplomaticStatus.Hostile, StartedUtc = 1000, Reason = "Duplicate" });
        Assert.Throws<InvalidOperationException>(() => data.Validate([a, b, child]));
        data.Relationships.RemoveAt(1); data.Relationships[0].FirstId = child.Id;
        Assert.Throws<InvalidOperationException>(() => data.Validate([a, b, child]));
    }
    [Fact]
    public void ParcelDiplomacyUsesFullSourcesAndExistingPrecedenceAndCannotGrantManagement()
    {
        var owner = F("Owner"); var ally = F("Ally"); var enemy = F("Enemy"); var child = F("Child", ally.Id);
        foreach (var f in new[] { owner, ally, enemy, child }) { f.RankData = FactionRankData.Create(f, true); }
        child.MemberUids.Add("guest"); child.RankData!.MemberRankIds["guest"] = "member";
        enemy.MemberUids.Add("guest"); enemy.RankData!.MemberRankIds["guest"] = "member";
        var data = new FactionDiplomacyData(); data.Set(owner.Id, ally.Id, DiplomaticStatus.Allied, 1000, "Alliance"); data.Set(owner.Id, enemy.Id, DiplomaticStatus.Hostile, 1000, "Hostility");
        var context = new ParcelRelationshipContext([owner, ally, enemy, child], data);
        var grant = ParcelPolicies.ParseRule(owner, ["friends", "diplomacy", "ally", "use"]);
        var deny = ParcelPolicies.ParseRule(owner, ["enemies", "diplomacy", "enemy", "none"]);
        var player = new ParcelPrivilegeRule { Id = "guest", Condition = ParcelRuleCondition.Player, PlayerUid = "guest", Interaction = ParcelInteractionScope.Build };
        Assert.Equal(ParcelInteractionScope.Use, ParcelPolicies.Interaction([grant, player], owner, "guest", context));
        Assert.Equal(ParcelInteractionScope.None, ParcelPolicies.Interaction([grant, deny, player], owner, "guest", context));
        child.RankData.MemberRankIds["guest"] = "initiate";
        context = new ParcelRelationshipContext([owner, ally, child], data);
        Assert.False(context.Matches(owner, "guest", ParcelRuleCondition.Ally));
        Assert.Equal(ParcelInteractionScope.Build, ParcelPolicies.Interaction([grant, deny], owner, "Owner", context));
        Assert.False(ParcelPolicies.Matches(grant, null, "guest", context));
        Assert.Throws<InvalidOperationException>(() => ParcelPolicies.ParseRule(owner, ["bad", "diplomacy", "ally", "use", "ExpandParcel"]));
    }
    [Fact]
    public void InvalidUtcAndDuplicatePendingProposalsReject()
    {
        var a = F("A"); var b = F("B"); var data = new FactionDiplomacyData();
        var p = new DiplomaticProposal { FromId = a.Id, ToId = b.Id, FromLeader = "A", ToLeader = "B", Requested = DiplomaticStatus.Allied, CreatedUtc = 1000, ExpiresUtc = long.MaxValue };
        data.Proposals.Add(p); Assert.Throws<InvalidOperationException>(() => data.Validate([a, b]));
        p.ExpiresUtc = 2000; data.Validate([a, b]);
        data.Proposals.Add(new() { FromId = b.Id, ToId = a.Id, FromLeader = "B", ToLeader = "A", Requested = DiplomaticStatus.Allied, CreatedUtc = 1000, ExpiresUtc = 2000 });
        Assert.Throws<InvalidOperationException>(() => data.Validate([a, b]));
    }}
