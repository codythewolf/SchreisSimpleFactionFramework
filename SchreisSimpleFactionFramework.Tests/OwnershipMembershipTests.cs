using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class OwnershipMembershipTests
{
    [Fact]
    public void TagExpiryUsesTheOriginalAbsoluteTimeAndCopyDoesNotShareMutablePenaltyState()
    {
        var faction = F("origin", "province", "owner");
        faction.TraitorTag = new() { BetrayedFactionId = "betrayed", AppliedAtUnixSeconds = 100, ExpiresAtUnixSeconds = 200 };
        Assert.False(faction.TraitorTag.IsActive(99));
        Assert.True(faction.TraitorTag.IsActive(100));
        Assert.True(faction.TraitorTag.IsActive(199));
        Assert.False(faction.TraitorTag.IsActive(200));
        faction.Copy().TraitorTag!.ExpiresAtUnixSeconds = 999;
        Assert.Equal(200, faction.TraitorTag.ExpiresAtUnixSeconds);
    }
    private static FactionRecord F(string name, string type, string owner, string? parent = null, params string[] members) => new()
    {
        Id = name, Name = name, TypeId = type, LeaderUid = owner, ParentResidenceId = parent,
        MemberUids = members.Append(owner).Distinct().ToList()
    };
    private static FactionMembershipModel Model(params FactionRecord[] records) => new(records, new Dictionary<string, FactionTypeDefinition>
    {
        ["realm"] = new(),
        ["province"] = new() { AllowedParentTypeIds = new() { "realm" } },
        ["town"] = new() { AllowedParentTypeIds = new() { "province" } }
    });

    [Fact]
    public void OwnerMayLeadSiblingsButCannotJoinOrdinarySiblingOrIndependentResidence()
    {
        var root = F("root", "province", "other");
        var a = F("a", "town", "owner", "root");
        var b = F("b", "town", "owner", "root");
        Assert.Empty(Model(root, a, b).ResidentialConflicts());
        b.LeaderUid = "other";
        b.MemberUids.Add("other");
        Assert.Contains(Model(root, a, b).ResidentialConflicts(), c => c.PlayerUid == "owner");
        b.LeaderUid = "owner";
        b.ParentResidenceId = null;
        Assert.Contains(Model(root, a, b).ResidentialConflicts(), c => c.PlayerUid == "owner");
    }

    [Fact]
    public void OwnershipSupportsRequiredParentsInSeparateBranchesWithoutBroadMembershipExemption()
    {
        var root = F("root", "realm", "root-owner");
        var a = F("a", "province", "a-owner", "root", "owner");
        var b = F("b", "province", "b-owner", "root", "owner");
        var leafA = F("leaf-a", "town", "owner", "a");
        var leafB = F("leaf-b", "town", "owner", "b");
        Assert.Empty(Model(root, a, b, leafA, leafB).ResidentialConflicts());
        leafB.LeaderUid = "successor";
        leafB.MemberUids.Add("successor");
        Assert.Contains(Model(root, a, b, leafA, leafB).ResidentialConflicts(), c => c.PlayerUid == "owner");
    }
}
