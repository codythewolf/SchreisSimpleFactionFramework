using System.Text.Json;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;
public sealed class ParcelOfferValidationTests
{
    [Fact]
    public void MissingSavedCostOrRequirementAmountsCannotBecomeFreeOrCheaper()
    {
        Assert.Throws<JsonException>(()=>JsonSerializer.Deserialize<ParcelPurchaseOffer>("""{"Enabled":true,"PriceConfigured":true,"Requirements":[]}"""));
        Assert.Throws<JsonException>(()=>JsonSerializer.Deserialize<ParcelPurchaseOffer>("""{"Enabled":true,"PriceConfigured":true,"Cost":null}"""));
        Assert.Throws<JsonException>(()=>JsonSerializer.Deserialize<ParcelItemRequirement>("""{"ItemCode":"game:gear-rusty","Consume":true}"""));
        Assert.Throws<JsonException>(()=>JsonSerializer.Deserialize<ParcelItemRequirement>("""{"ItemCode":"game:gear-rusty","Quantity":5}"""));
    }
    [Fact]
    public void ExplicitFreePriceAndRetainedRequirementsRoundTripWithoutChangingTheirMeaning()
    {
        var offer=new ParcelPurchaseOffer {Enabled=true,PriceConfigured=true,Requirements=[new() {ItemCode="game:gear-rusty",Quantity=5,Consume=false}]};
        var restored=JsonSerializer.Deserialize<ParcelPurchaseOffer>(JsonSerializer.Serialize(offer))!;restored.Validate();
        Assert.Null(restored.Cost);Assert.Equal(5,Assert.Single(restored.Requirements).Quantity);Assert.False(restored.Requirements[0].Consume);
    }
}
