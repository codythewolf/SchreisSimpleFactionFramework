using System.Text.Json;
using FactionFramework;
using Xunit;
namespace SchreisSimpleFactionFramework.Tests;
public sealed class InfluenceRuleTests
{
    [Theory]
    [InlineData(0,null)][InlineData(1,null)][InlineData(2,10)][InlineData(3,15)][InlineData(4,20)][InlineData(5,null)]
    public void BoundedFixedGrowthStartsAtMinimum(int count,int? expected)
    {var rule=new InfluenceRule{BaseValue=10,Increment="5",WhenTotalSoiIs="[2:4]"};rule.Validate(false);Assert.Equal(expected==null?(decimal?)null:expected.Value,rule.Evaluate(count));}
    [Fact]
    public void PercentageIsCompoundedWithoutIntermediateRoundingAndBaseIsUnchanged()
    {var rule=new InfluenceRule{BaseValue=1,Increment="50%",WhenTotalSoiIs="[2:]"};Assert.Equal(1,rule.Evaluate(2));Assert.Equal(1.5m,rule.Evaluate(3));Assert.Equal(2.25m,rule.Evaluate(4));Assert.Equal(3.375m,rule.Evaluate(5));Assert.Equal(1.5m,rule.Evaluate(3));Assert.Equal(1,rule.BaseValue);rule.BaseValue=0;Assert.Equal(0,rule.Evaluate(10000));}
    [Theory]
    [InlineData("[-1:]")][InlineData("[4:2]")][InlineData("[2]")][InlineData("[100001:]")]
    public void BadBoundsReject(string bounds)=>Assert.ThrowsAny<Exception>(()=>new InfluenceRule{WhenTotalSoiIs=bounds}.Validate(false));
    [Theory]
    [InlineData("-1")][InlineData("-5%")][InlineData("")][InlineData("hello")]
    public void BadIncrementRejects(string value)=>Assert.ThrowsAny<Exception>(()=>new InfluenceRule{Increment=value}.Validate(false));
    [Fact]
    public void MaintenanceHasFloorOnlyAndZeroActiveNeverRequiresMaintenance()
    {var rule=new InfluenceRule{BaseValue=5,Increment="5",MinimumActiveCount=1};rule.Validate(true);Assert.Null(rule.Evaluate(0,true));Assert.Equal(5,rule.Evaluate(1,true));Assert.Equal(10,rule.Evaluate(2,true));rule.MinimumActiveCount=0;Assert.Null(rule.Evaluate(0,true));Assert.Equal(10,rule.Evaluate(1,true));rule.WhenTotalSoiIs="[:4]";Assert.Throws<InvalidOperationException>(()=>rule.Validate(true));}
    [Fact]
    public void IncrementMayBeJsonNumberAndSettingsCopiesAreIndependent()
    {var r=JsonSerializer.Deserialize<InfluenceRule>("{\"Type\":{\"Kind\":\"EffectiveMembers\"},\"BaseValue\":10,\"Increment\":5}")!;Assert.Equal(20,r.Evaluate(2));var s=new InfluenceSettings();var copy=s.Copy();copy.Founding[0].BaseValue=99;Assert.Equal(1,s.Founding[0].BaseValue);Assert.Equal(32,InfluenceSettings.Defaults("province").Reach);}
    [Fact]
    public void AllUpperCaseAliasExpandsOnlyTerritorialRightsAndReturnsIndependentArray()
    {var rights=InfluencePermissions.Resolve("MANAGESOI");Assert.Equal(5,rights.Length);Assert.DoesNotContain(FactionPermission.LedgerPay,rights);rights[0]=FactionPermission.LedgerPay;Assert.DoesNotContain(FactionPermission.LedgerPay,InfluencePermissions.Resolve("manageSOI"));Assert.Throws<InvalidOperationException>(()=>InfluencePermissions.Resolve("nonsense"));}
    [Fact]
    public void SquareIsExactlyTwiceReachAndMustFitWorld()
    {var r=new InfluenceRecord{X=100,Y=10,Z=100,Reach=10};r.ValidateBounds(200,256,200);Assert.Equal(400,r.Area);r.X=9;Assert.Throws<InvalidOperationException>(()=>r.ValidateBounds(200,256,200));r.X=190;r.ValidateBounds(200,256,200);r.X=191;Assert.Throws<InvalidOperationException>(()=>r.ValidateBounds(200,256,200));}
    [Fact]
    public void AuthorizationAndMaintenanceTypesAreNotNumericCosts()
    {var r=new InfluenceRule{Type=new(){Kind=InfluenceRuleKind.AdminAuthorization},Increment="5%"};Assert.Throws<InvalidOperationException>(()=>r.Validate(false));r.Increment=null;r.Validate(false);Assert.Throws<InvalidOperationException>(()=>r.Validate(true));Assert.Throws<InvalidOperationException>(()=>new InfluenceSettings{Relocation=[r]}.Validate());}
    [Theory]
    [InlineData("30m",1800)][InlineData("2h",7200)][InlineData("7d",604800)]
    public void RealGrantDurationIsNotGameTime(string text,int seconds)=>Assert.Equal(seconds,InfluenceService.ParseDuration(text).TotalSeconds);
    [Theory]
    [InlineData("0d")][InlineData("-1h")][InlineData("1y")][InlineData("1.5h")]
    public void BadDurationsReject(string text)=>Assert.Throws<InvalidOperationException>(()=>InfluenceService.ParseDuration(text));
    [Fact]
    public void RetainedFoundationAndExactGrantLinksAreRequiredForLiveRecords()
    {
        string faction=Guid.NewGuid().ToString("N"),soi=Guid.NewGuid().ToString("N"),grant=Guid.NewGuid().ToString("N");var operation=new InfluenceOperation{Id=Guid.NewGuid().ToString("N"),Kind="found",FactionId=faction,InfluenceId=soi,Actor="test",Utc=DateTimeOffset.UtcNow,GameDays=1,Details=JsonSerializer.Serialize(new{Payment=JsonSerializer.Serialize(new{Costs=Array.Empty<CurrencyCost>(),Ledger=(string?)null}),Grant=grant})};var world=new InfluenceWorldData{Revision=1,Sequence=1,Records=[new(){Id=soi,FactionId=faction,Name="Home",X=100,Y=10,Z=100,Reach=8,FoundedSequence=1,FoundedGameDays=1,Active=true,StateReason="founded"}],Grants=[new(){Id=grant,FactionId=faction,Issuer="test",IssuedUtc=DateTimeOffset.UtcNow,State="consumed",OperationId=operation.Id}],Operations=[operation]};FactionRecord[] factions=[new(){Id=faction}];world.Validate(factions,1000,256,1000);world.Operations.Clear();Assert.Throws<InvalidOperationException>(()=>world.Validate(factions,1000,256,1000));world.Operations.Add(operation);operation.Details=JsonSerializer.Serialize(new{Payment=JsonSerializer.Serialize(new{Costs=Array.Empty<CurrencyCost>(),Ledger=(string?)null}),Grant=Guid.NewGuid().ToString("N")});Assert.Throws<InvalidOperationException>(()=>world.Validate(factions,1000,256,1000));
    }

    [Theory]
    [InlineData("{}")][InlineData("{\"Type\":{}}")][InlineData("{\"BaseValue\":1}")]
    public void RuleTypeIsRequiredByBothConfigurationSerializers(string json)
    {
        Assert.ThrowsAny<Exception>(()=>JsonSerializer.Deserialize<InfluenceRule>(json));
        Assert.ThrowsAny<Exception>(()=>Newtonsoft.Json.JsonConvert.DeserializeObject<InfluenceRule>(json));
    }

}
