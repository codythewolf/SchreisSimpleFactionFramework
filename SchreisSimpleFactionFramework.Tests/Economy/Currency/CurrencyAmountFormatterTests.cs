using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class CurrencyAmountFormatterTests
{
    private static CurrencyDefinition Currency()=>new() {BaseUnitName="crown",BaseUnitPluralName="crowns",Items=[
        new() {Id="gold",DisplayName="Gold Coin",PluralDisplayName="Gold Coins",BaseUnits=20},
        new() {Id="silver",DisplayName="Silver Coin",PluralDisplayName="Silver Coins",BaseUnits=10},
        new() {Id="copper",DisplayName="Copper Coin",PluralDisplayName="Copper Coins",BaseUnits=1}]};
    [Fact]
    public void BaseUnitsAndDenominationBreakdownsUseConfiguredNames()
    {
        var currency=Currency(); Assert.Equal("1 crown",CurrencyAmountFormatter.BaseUnits("coin",currency,1));
        Assert.Equal("0 crowns",CurrencyAmountFormatter.BaseUnits("coin",currency,0));
        Assert.Equal("2 Gold Coins and 1 Silver Coin and 4 Copper Coins",CurrencyAmountFormatter.Breakdown("coin",currency,54));
        Assert.Equal("5 Silver Coins and 4 crowns",CurrencyAmountFormatter.InDenomination("coin",currency,54,"silver"));
        Assert.Equal("1 crown",CurrencyAmountFormatter.InDenomination("coin",currency,1,"silver"));
    }
    [Fact]
    public void EqualValuesUseCatalogueOrderAndLegacyNamesRemainCompatible()
    {
        var currency=Currency();currency.Items.Insert(0,new() {Id="alternate",DisplayName="Mark",PluralDisplayName="Marks",BaseUnits=20});
        Assert.Equal("2 Marks",CurrencyAmountFormatter.Breakdown("coin",currency,40));
        Assert.Equal("37 coins base units",CurrencyAmountFormatter.BaseUnits("coins",new(),37));
        Assert.Equal("2000000000000 crowns",CurrencyAmountFormatter.BaseUnits("coin",currency,2000000000000));
        Assert.Throws<InvalidOperationException>(()=>CurrencyAmountFormatter.BaseUnits("coin",currency,-1));
    }
}
