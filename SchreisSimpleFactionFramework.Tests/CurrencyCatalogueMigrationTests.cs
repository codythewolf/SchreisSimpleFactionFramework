using System.Text.Json;
using FactionFramework;
using Vintagestory.API.Datastructures;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class CurrencyCatalogueMigrationTests
{
    private static CurrencyItemDefinition Item(string id,string code)=>new(){Id=id,ItemCode=code,Enabled=false};
    private static CurrencyCatalogue Legacy(params CurrencyItemDefinition[] items)=>new(){SchemaVersion=1,Currencies=new(){["coins"]=new(){DisplayName="Test Coins",Items=items.ToList()}}};
    private static Dictionary<string,string> Attributes(string key,int number){var tree=new TreeAttribute();tree.SetInt(key,number);return new(){[key]=Convert.ToBase64String(tree.ToBytes())};}
    [Fact]
    public void LegacySuffixesSurviveMoveAndFallbackIdsRespectRetiredSequence()
    {
        var old=Legacy(Item("coinage:coin-silver-md_12","coinage:coin-silver-md"),Item("coinage:coin-copper-sm_7","coinage:coin-copper-sm"),Item("0123456789abcdef0123456789abcdef","coinage:coin-gold-sm"));old.Currencies["coins"].NextItemIndex=20;
        var next=CurrencyCatalogueMigration.NumericIds(old);Assert.Equal(2,next.SchemaVersion);Assert.Equal(new[]{"12","7","20"},next.Currencies["coins"].Items.Select(i=>i.Id));Assert.Equal(21,next.Currencies["coins"].NextItemIndex);
        Assert.Equal("12",next.Currencies["coins"].LegacyItemIds[old.Currencies["coins"].Items[0].Id]);Assert.Equal("coinage:coin-silver-md_12",old.Currencies["coins"].Items[0].Id);
        next.Currencies["coins"].Items.RemoveAt(2);Assert.Equal("21",next.Currencies["coins"].AllocateItemId());
        Assert.Equal(JsonSerializer.Serialize(next),JsonSerializer.Serialize(CurrencyCatalogueMigration.NumericIds(next)));
    }
    [Fact]
    public void DuplicateLegacySuffixesGetDistinctStableNumbers()
    {
        var next=CurrencyCatalogueMigration.NumericIds(Legacy(Item("a:coin_1","a:coin"),Item("b:coin_1","b:coin")));Assert.Equal(new[]{"1","2"},next.Currencies["coins"].Items.Select(i=>i.Id));Assert.Equal(2,next.Currencies["coins"].LegacyItemIds.Count);
    }
    [Fact]
    public void ExistingNumericIdsTakePriorityOverLegacySuffixCollisions()
    {
        var next=CurrencyCatalogueMigration.NumericIds(Legacy(Item("a:coin_1","a:coin"),Item("1","b:coin")));
        Assert.Equal(new[]{"2","1"},next.Currencies["coins"].Items.Select(i=>i.Id));Assert.Equal("2",next.Currencies["coins"].LegacyItemIds["a:coin_1"]);
    }
    [Theory]
    [InlineData("0")][InlineData("01")][InlineData("-1")][InlineData("1.0")][InlineData("9223372036854775807")][InlineData("copper")]
    public void VersionTwoRequiresCanonicalPositiveNumericIds(string id)
    {var c=Legacy(Item(id,"game:gear-rusty"));c.SchemaVersion=2;Assert.Throws<InvalidOperationException>(c.Validate);}
    [Fact]
    public void DuplicateDisabledIdsRejectButNumbersAreScopedToTheirCurrency()
    {
        var c=Legacy(Item("1","a:coin"),Item("1","b:coin"));c.SchemaVersion=2;Assert.Throws<InvalidOperationException>(c.Validate);
        c.Currencies["coins"].Items.RemoveAt(1);c.Currencies["other"]=new(){DisplayName="Other",Items=[Item("1","b:coin")]};c.Validate();
    }
    [Fact]
    public void FormatterShowsStructuredDraftsInCatalogueOrderWithoutRepeatingIdenticalAttributes()
    {
        var c=Legacy(Item("7","coinage:coin-copper-sm"),Item("3","coinage:coin-gold-sm"));c.SchemaVersion=2;
        var item=c.Currencies["coins"].Items[0];item.CapturePreset="coinage:coin-*";item.CapturedAttributes=Attributes("coinType",2);item.IdentityAttributes=new(item.CapturedAttributes);item.OutputAttributes=new(item.CapturedAttributes);
        var text=CurrencyInfoFormatter.Format("coins",c);Assert.Contains("coins:\nDisplay Name: 'Test Coins' | Enabled: False",text);Assert.Contains("Founding Costs: None",text);Assert.Contains("Catalogue ID: 7 | Display Name: (name unset) | Item Code: 'coinage:coin-copper-sm' | Value: (value unset) | Enabled: False",text);
        Assert.Contains("Attribute Preset Used: coinage:coin-* | Captured Item Attributes: {coinType=2}",text);Assert.Equal(1,text.Split("coinType=").Length-1);Assert.True(text.IndexOf("Catalogue ID: 7",StringComparison.Ordinal)<text.IndexOf("Catalogue ID: 3",StringComparison.Ordinal));
    }
    [Fact]
    public void FormatterKeepsDifferentIdentityAndOutputRulesVisibleAndShowsNamedCosts()
    {
        var c=Legacy(Item("1","a:coin"));var d=c.Currencies["coins"];d.BaseUnitName="crown";d.BaseUnitPluralName="crowns";var i=d.Items[0];i.CapturedAttributes=Attributes("coinType",2);i.CapturedAttributes.Add("coinShape",Attributes("coinShape",4)["coinShape"]);i.IdentityAttributes=Attributes("coinType",2);i.OutputAttributes=new(i.IdentityAttributes);
        c.FoundingCosts["town"]=new(){CurrencyId="coins",BaseUnits=5};var text=CurrencyInfoFormatter.Format("coins",c);Assert.Contains("Founding Costs: town: 5 crowns",text);Assert.Contains("Identity/Output Attributes: {coinType=2}",text);Assert.Contains("coinShape=4",text);
    }
}
