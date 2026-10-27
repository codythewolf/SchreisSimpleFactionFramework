using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class ParcelRelationshipRuleTests
{
    private static FactionRecord F(string name,string member,string? parent=null)
    {
        var f=new FactionRecord {Id=Guid.NewGuid().ToString("N"),Name=name,LeaderUid="owner-"+name,ParentResidenceId=parent,MemberUids=["owner-"+name,member]};
        f.RankData=FactionRankData.Create(f,true); return f;
    }
    [Fact]
    public void DistancesUseDirectSourcesAndSharedPriorityIncludesBothDirections()
    {
        var root=F("root","far"); var parent=F("parent","near",root.Id); var owner=F("owner","direct",parent.Id);
        var child=F("child","near",owner.Id); var grandchild=F("grandchild","deep",child.Id);
        var context=new ParcelRelationshipContext([root,parent,owner,child,grandchild]);
        var directAncestor=ParcelPolicies.ParseRule(owner,["a","ancestor","direct","use"]);
        var directChild=ParcelPolicies.ParseRule(owner,["d","descendant","direct","traverse"]);
        var indirect=ParcelPolicies.ParseRule(owner,["far","ancestor","indirect","none"]);
        Assert.Equal(ParcelInteractionScope.Traverse,ParcelPolicies.Interaction([directAncestor,directChild],owner,"near",context));
        Assert.False(ParcelPolicies.Matches(directChild,owner,"deep",context));
        Assert.True(ParcelPolicies.Matches(ParcelPolicies.ParseRule(owner,["deep","descendant","indirect","use"]),owner,"deep",context));
        Assert.Equal(ParcelInteractionScope.None,ParcelPolicies.Interaction([indirect],owner,"far",context));
        child.RankData!.MemberRankIds["near"]="initiate";
        Assert.Equal(ParcelInteractionScope.Use,ParcelPolicies.Interaction([directAncestor,directChild],owner,"near",context));
        child.ParentResidenceId=null;
        Assert.False(ParcelPolicies.Matches(directChild,owner,"near",context));
    }
    [Fact]
    public void RelationshipPriorityOverridesPlayerReferencesAndRankRulesOverrideRelationships()
    {
        var parent=F("parent","guest"); var owner=F("target","guest",parent.Id);
        var context=new ParcelRelationshipContext([parent,owner]);
        var personal=ParcelPolicies.ParseRule(owner,["person","player","guest","build"],s=>s);
        var ancestor=ParcelPolicies.ParseRule(owner,["ancestor","ancestor","direct","use"]);
        var rank=ParcelPolicies.ParseRule(owner,["rank","exactrank","member","none"]);
        Assert.Equal(ParcelInteractionScope.Use,ParcelPolicies.Interaction([personal,ancestor],owner,"guest",context));
        Assert.Equal(ParcelInteractionScope.None,ParcelPolicies.Interaction([personal,ancestor,rank],owner,"guest",context));
        Assert.Equal(ParcelInteractionScope.Build,ParcelPolicies.Interaction([personal,ancestor,rank],owner,owner.LeaderUid,context));
    }
    [Fact]
    public void AffiliationWorksInBothDirectionsWithoutInheritedSourcesAndRequiresFullMembership()
    {
        var residence=F("residence","citizen"); var child=F("child","childmember",residence.Id); var association=F("association","guildmember");
        association.AffiliatedResidenceIds.Add(residence.Id); var context=new ParcelRelationshipContext([residence,child,association]);
        var rule=ParcelPolicies.ParseRule(residence,["aff","association","affiliated","use"]);
        Assert.True(ParcelPolicies.Matches(rule,residence,"guildmember",context));
        Assert.True(ParcelPolicies.Matches(rule,association,"citizen",context));
        Assert.False(ParcelPolicies.Matches(rule,association,"childmember",context));
        association.RankData!.MemberRankIds["guildmember"]="initiate"; Assert.False(ParcelPolicies.Matches(rule,residence,"guildmember",context));
        association.AffiliatedResidenceIds.Clear(); Assert.False(ParcelPolicies.Matches(rule,association,"citizen",context));
    }
    [Fact]
    public void NonRankConditionsCannotCarryManagementAndFactionConditionsStayDormantWithoutFactionOwnership()
    {
        var f=F("target","guest");
        foreach(var selector in new[]{new[]{"ancestor","direct"},new[]{"descendant","indirect"},new[]{"association","affiliated"},new[]{"player","guest"}})
            Assert.Throws<InvalidOperationException>(()=>ParcelPolicies.ParseRule(f,["bad",selector[0],selector[1],"use","RenameParcel"],s=>s));
        var rank=ParcelPolicies.ParseRule(null,["dormant","minrank","0","build"]);
        var person=ParcelPolicies.ParseRule(null,["person","player","guest","use"],s=>s);
        Assert.Equal(ParcelInteractionScope.Use,ParcelPolicies.Interaction([rank,person],null,"guest"));
        Assert.Equal(ParcelInteractionScope.None,ParcelPolicies.Interaction([rank,person],null,"outsider"));
    }
}
