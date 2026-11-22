using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class ParcelPaymentScenarios
{
    [AtlasScenario(FreshWorld=true,TimeoutMs=180000)]
    public async Task HistoryArchivePreservesParcelSaleCreditAndRepeatedConfirmation()
    {
        Coins();var seller=await Ordinary("ArchSaleSeller");var buyer=await Ordinary("ArchSaleBuyer");
        string parcel=Offer("Archive Sale");await Assign(seller,parcel);
        Good(Mod.Sales!.List(As(seller),[parcel,"coins","6"]));Deposit(buyer);
        string token=Token(Mod.Sales.Buy(As(buyer),[parcel,"ledger","me"]));
        Good(Mod.Sales.Buy(As(buyer),["confirm",token]));
        Good(Eco.ArchiveHistory(Admin,at:DateTimeOffset.UtcNow.AddDays(31)));
        Assert.Contains(Data.ArchivedTransactions,r=>r.Summary.Id==token);
        Assert.NotNull(Eco.Transaction(token)!.ParcelSale);
        Mod.Factions!.Load();Currency.Journal.Load();Eco.Initialize();Mod.Ledger!.ReconcileLedgerCredits();
        Good(Mod.Sales.Buy(As(buyer),["confirm",token]));
        Assert.Equal(14,Value("player",buyer.Player.PlayerUID));Assert.Equal(6,Value("player",seller.Player.PlayerUID));
        Assert.Equal(buyer.Player.PlayerUID,Parcels.Find(parcel).OwnerId);Data.Validate();NoEngineErrors();
    }
}
