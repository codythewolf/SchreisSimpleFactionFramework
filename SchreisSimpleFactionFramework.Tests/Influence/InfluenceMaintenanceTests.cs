using FactionFramework;
using Xunit;
namespace SchreisSimpleFactionFramework.Tests;
public sealed class InfluenceMaintenanceTests
{
    private static InfluenceSettings Settings()=>new(){Maintenance=[new(){Type=new(){Kind=InfluenceRuleKind.EffectiveMembers},BaseValue=5,Increment="5",MinimumActiveCount=1}]};
    [Theory]
    [InlineData(0,0)][InlineData(1,5)][InlineData(2,10)][InlineData(3,15)]
    public void RequiredMembershipUsesResultingActiveCountAndZeroException(int active,long expected)=>Assert.Equal(expected,InfluenceMaintenanceRules.RequiredMembers(Settings(),active));
    [Theory]
    [InlineData(0,3)][InlineData(5,2)][InlineData(9,2)][InlineData(10,1)][InlineData(15,0)]
    public void DisableEnoughNewestOriginalFoundationsAndIgnoreInactiveRecords(int full,int count)
    {
        InfluenceRecord[] records=[new(){Id="old",Active=true,FoundedSequence=1},new(){Id="new",Active=true,FoundedSequence=3},new(){Id="middle",Active=true,FoundedSequence=2},new(){Id="disabled",Active=false,FoundedSequence=4}];var selected=InfluenceMaintenanceRules.DisableOrder(Settings(),records,full);Assert.Equal(count,selected.Length);Assert.Equal(new[]{"new","middle","old"}.Take(count),selected.Select(r=>r.Id));Assert.All(records.Take(3),r=>Assert.True(r.Active));
    }
    [Fact]
    public void RulesUseMaximumConditionRatherThanAddingAndIgnoreInactiveFloor()
    {
        var settings=Settings();settings.Maintenance.Add(new(){Type=new(){Kind=InfluenceRuleKind.EffectiveMembers},BaseValue=7,MinimumActiveCount=2});Assert.Equal(5,InfluenceMaintenanceRules.RequiredMembers(settings,1));Assert.Equal(10,InfluenceMaintenanceRules.RequiredMembers(settings,2));settings.Maintenance.Clear();Assert.Equal(0,InfluenceMaintenanceRules.RequiredMembers(settings,3));
    }
}
