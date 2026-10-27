using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class ParcelPolicyRuleTests
{
    private static FactionRecord Faction()
    {
        var faction=new FactionRecord {Id=Guid.NewGuid().ToString("N"),Name="Rules",LeaderUid="leader",MemberUids=["leader","a","b","initiate"]};
        faction.RankData=FactionRankData.Create(faction,true);
        faction.RankData.Ranks.Add(new() {Id="treasurer",Name="Treasurer",Kind=FactionRankKind.Custom,Precedence=500});
        faction.RankData.Ranks.Add(new() {Id="captain",Name="Captain",Kind=FactionRankKind.Custom,Precedence=500});
        faction.RankData.MemberRankIds["a"]="treasurer"; faction.RankData.MemberRankIds["b"]="captain"; faction.RankData.MemberRankIds["initiate"]="initiate";
        return faction;
    }
    [Fact]
    public void ExactRankAndEqualPrecedenceRemainDistinctFromMinimumThresholdAndOwnershipWins()
    {
        var faction=Faction();
        var rules=new[]{ParcelPolicies.ParseRule(faction,["threshold","minrank","100","build"]),
            ParcelPolicies.ParseRule(faction,["office","exactrank","treasurer","traverse"])};
        Assert.Equal(ParcelInteractionScope.Traverse,ParcelPolicies.Interaction(rules,faction,"a"));
        Assert.Equal(ParcelInteractionScope.Build,ParcelPolicies.Interaction(rules,faction,"b"));
        rules[1]=ParcelPolicies.ParseRule(faction,["peers","exactrank","allranks=500","use"]);
        Assert.Equal(ParcelInteractionScope.Use,ParcelPolicies.Interaction(rules,faction,"a")); Assert.Equal(ParcelInteractionScope.Use,ParcelPolicies.Interaction(rules,faction,"b"));
        var deny=ParcelPolicies.ParseRule(faction,["deny","exactrank","treasurer","none"]);
        Assert.Equal(ParcelInteractionScope.None,ParcelPolicies.Interaction(rules.Append(deny),faction,"a"));
        Assert.Equal(ParcelInteractionScope.Build,ParcelPolicies.Interaction(rules.Append(ParcelPolicies.ParseRule(faction,["leaderdeny","exactrank","leader","none"])),faction,"leader"));
        Assert.Equal(ParcelInteractionScope.None,ParcelPolicies.Interaction(rules,faction,"outsider"));
    }
    [Fact]
    public void ManagementRequiresAnExplicitGrantAndFullDirectMembershipIndependentlyOfInteraction()
    {
        var faction=Faction(); var rule=ParcelPolicies.ParseRule(faction,["office","minrank","0","unset","RenameParcel"]);
        Assert.True(ParcelPolicies.Manages([rule],faction,"a",ParcelManagementPermission.RenameParcel));
        Assert.False(ParcelPolicies.Manages([rule],faction,"a",ParcelManagementPermission.ApplyPolicy));
        Assert.False(ParcelPolicies.Manages([rule],faction,"initiate",ParcelManagementPermission.RenameParcel));
        Assert.False(ParcelPolicies.Manages([rule],faction,"outsider",ParcelManagementPermission.RenameParcel));
        Assert.Equal(ParcelInteractionScope.None,ParcelPolicies.Interaction([rule],faction,"a"));
    }
}
