using System.Text.Json;
using FactionFramework;
using Xunit;
namespace SchreisSimpleFactionFramework.Tests;
public sealed class ParcelPaymentTests
{
    private static EconomyWorldData Reserved()
    {
        var ledger=new EconomyLedger{OwnerKind="player",OwnerId="payer",Currencies=[new(){Tag="coins",Coins=[new(){EntryId="1",Template="test-template",Quantity=14,UnitValue=1}]}]};
        var before=JsonSerializer.Deserialize<List<EconomyCurrency>>(JsonSerializer.Serialize(ledger.Currencies))!;before.Single().Coins.Single().Quantity=20;
        return new(){Ledgers=[ledger],ParcelPayments=[new(){Id=Guid.NewGuid().ToString("N"),LedgerId=ledger.Id,Actor="payer",ParcelId=Guid.NewGuid().ToString("N"),RecipientOwner="player:payer",Kind="parcelpurchase",Cost=new(){CurrencyId="coins",BaseUnits=6},Before=before}]};
    }
    [Fact]
    public void PendingReservationRequiresMatchingDebitAndExclusiveSource()
    {
        var data=Reserved();data.Validate();data.ParcelPayments[0].Before[0].Coins[0].Quantity=21;Assert.Throws<InvalidOperationException>(data.Validate);
        data=Reserved();var other=JsonSerializer.Deserialize<EconomyParcelPayment>(JsonSerializer.Serialize(data.ParcelPayments[0]))!;other.Id=Guid.NewGuid().ToString("N");data.ParcelPayments.Add(other);Assert.Throws<InvalidOperationException>(data.Validate);
    }
    [Fact]
    public void OriginalRegistersDefaultToNoReservationsAndMissingReservationImagesReject()
    {
        var data=JsonSerializer.Deserialize<EconomyWorldData>("{\"SchemaVersion\":1,\"Catalogue\":\"\",\"Ledgers\":[],\"Coffers\":[],\"Transactions\":[]}")!;data.Validate();Assert.Empty(data.ParcelPayments);
        var node=JsonSerializer.SerializeToNode(Reserved().ParcelPayments.Single())!;node.AsObject().Remove("Before");Assert.Throws<JsonException>(()=>JsonSerializer.Deserialize<EconomyParcelPayment>(node.ToJsonString()));
    }
    [Fact]
    public void AllParcelCreditsRequireExplicitLedgerDeliveryInSavedData()
    {
        var definition=new CurrencyDefinition{Enabled=true,DisplayName="Coins",Items=[new(){Id="1",DisplayName="Copper",ItemCode="game:gear-rusty",BaseUnits=1}]};
        var credit=new CurrencyCredit{Id=Guid.NewGuid().ToString("N"),ParcelId=Guid.NewGuid().ToString("N"),ListingId=Guid.NewGuid().ToString("N"),BuyerUid="buyer",RecipientUid="seller",CurrencyTag="coins",BaseUnits=6,CurrencySnapshot=JsonSerializer.Serialize(definition),CreatedUtc=DateTimeOffset.UtcNow.ToString("O")};
        credit.Validate();
        var node = JsonSerializer.SerializeToNode(credit)!;
        node.AsObject().Remove("Delivery");
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CurrencyCredit>(node.ToJsonString()));
        credit.Delivery = "inventory";
        Assert.Throws<InvalidOperationException>(credit.Validate);
        credit.RecipientKind="faction";credit.RecipientUid=Guid.NewGuid().ToString("N");Assert.Throws<InvalidOperationException>(credit.Validate);credit.Delivery="ledger";credit.Validate();
    }
}
