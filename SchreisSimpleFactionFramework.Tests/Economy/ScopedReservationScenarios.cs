using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class ParcelPaymentScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ScopedRecoveryReadsObserveNewParcelReservationsAndTheirCancellation()
    {
        Coins(); var buyer = await Ordinary("WriteReservation"); Deposit(buyer);
        string parcel = Offer(); var cost = new CurrencyCost { CurrencyId = "coins", BaseUnits = 6 };
        string source = Source(As(buyer), "me", cost);
        var ledger = Data.Ledgers.Single(l => l.Id == source);
        var before = Eco.Read(); Assert.Empty(before.ParcelReservations(source));
        string token = Guid.NewGuid().ToString("N");
        Reserve(As(buyer), source, cost, token, parcel, "parcelpurchase");
        var reserved = Eco.Read(); Assert.Contains(token, reserved.ParcelReservations(source));
        Assert.Throws<RecoveryRequiredException>(() => Eco.Movable(ledger));
        Assert.Empty(before.ParcelReservations(source));
        Good(Mod.ParcelPayments!.Recover());
        Eco.Movable(Data.Ledgers.Single(l => l.Id == source));
        Assert.Contains(token, reserved.ParcelReservations(source));
        Mod.Factions!.Load(); Eco.Initialize();
        Eco.Movable(Data.Ledgers.Single(l => l.Id == source));
        Assert.Equal(20, Value("player", buyer.Player.PlayerUID)); NoEngineErrors();
    }
}