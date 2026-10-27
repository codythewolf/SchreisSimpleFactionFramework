using System.Text.Json;
using System.Text.Json.Nodes;
using FactionFramework;
using Xunit;
namespace SchreisSimpleFactionFramework.Tests;
public sealed class CurrencyLedgerValidationTests
{
    private static CurrencyCredit Credit()=>new(){Id=Guid.NewGuid().ToString("N"),ParcelId=Guid.NewGuid().ToString("N"),ListingId=Guid.NewGuid().ToString("N"),BuyerUid="buyer",RecipientUid="seller",CurrencyTag="coins",BaseUnits=14,CreatedUtc=DateTimeOffset.UtcNow.ToString("O"),CurrencySnapshot=JsonSerializer.Serialize(new CurrencyDefinition{Enabled=true,DisplayName="Coins",Items=[new(){Id="coin",DisplayName="Coin",ItemCode="game:gear-rusty",BaseUnits=1}]})};
    [Fact]public void PendingAndPaidCreditsRequireDistinctDurableCompletionEvidence()
    {var credit=Credit();var data=new ParcelWorldData{CurrencyCredits=[credit]};Assert.Throws<InvalidOperationException>(()=>data.Validate(100,100));data.CompletedPurchaseTransactionIds.Add(credit.Id);data.Validate(100,100);credit.PayoutState="paid";Assert.Throws<InvalidOperationException>(()=>data.Validate(100,100));credit.PayoutId=Guid.NewGuid().ToString("N");credit.PaidUtc=DateTimeOffset.UtcNow.ToString("O");data.CompletedPurchaseTransactionIds.Add(credit.PayoutId);data.Validate(100,100);data.CurrencyCredits.Add(JsonSerializer.Deserialize<CurrencyCredit>(JsonSerializer.Serialize(credit))!);Assert.Throws<InvalidOperationException>(()=>data.Validate(100,100));}
    [Fact]public void LegacyRegisterStartsWithEmptyLedgerAndMalformedCreditsReject()
    {var json=JsonNode.Parse(JsonSerializer.Serialize(new ParcelWorldData()))!;json.AsObject().Remove("CurrencyCredits");var legacy=JsonSerializer.Deserialize<ParcelWorldData>(json.ToJsonString())!;legacy.Validate(100,100);Assert.Empty(legacy.CurrencyCredits);Assert.Throws<JsonException>(()=>JsonSerializer.Deserialize<CurrencyCredit>("{\"Id\":\""+Guid.NewGuid().ToString("N")+"\"}"));var credit=Credit();credit.BaseUnits=0;Assert.Throws<InvalidOperationException>(()=>credit.Validate());}
}
