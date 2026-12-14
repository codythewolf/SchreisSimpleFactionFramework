using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class HierarchyIndexTests
{
    [Fact]
    public void QueriesSeeReparentingAndStillRejectMissingParentsAndCycles()
    {
        var root = new FactionRecord { Id = "root", TypeId = "test", LeaderUid = "leader", MemberUids = ["leader"] };
        var child = new FactionRecord { Id = "child", TypeId = "test", ParentResidenceId = root.Id,
            LeaderUid = "other", MemberUids = ["other", "leader"] };
        FactionRecord[] records = [root, child];
        var model = new FactionMembershipModel(records, new Dictionary<string, FactionTypeDefinition> { ["test"] = new() });
        Assert.Empty(model.ResidentialConflicts());
        Assert.Equal(root.Id, FactionDiplomacyData.Root(records, child.Id));
        child.ParentResidenceId = null;
        Assert.Equal("leader", Assert.Single(model.ResidentialConflicts()).PlayerUid);
        Assert.Equal(child.Id, FactionDiplomacyData.Root(records, child.Id));
        child.MemberUids.Remove("leader");
        child.ParentResidenceId = "missing";
        Assert.Throws<InvalidOperationException>(() => model.ResidentialConflicts());
        Assert.Throws<InvalidOperationException>(() => new ParcelRelationshipContext(records));
        child.ParentResidenceId = root.Id;
        root.ParentResidenceId = child.Id;
        Assert.Throws<InvalidOperationException>(() => model.ResidentialConflicts());
        Assert.Throws<InvalidOperationException>(() => FactionDiplomacyData.Root(records, root.Id));
    }

    [Fact]
    public void BothDiplomaticEndpointsUseTheSameSnapshot()
    {
        var factions = new Queue<FactionRecord>([new() { Id = "a" }, new() { Id = "b" }]);
        IEnumerable<FactionRecord> Once()
        {
            while (factions.TryDequeue(out var faction)) yield return faction;
        }
        var diplomacy = new FactionDiplomacyData();
        Assert.Equal(DiplomaticStatus.Neutral, diplomacy.Between(Once(), "a", "b"));
    }
}
