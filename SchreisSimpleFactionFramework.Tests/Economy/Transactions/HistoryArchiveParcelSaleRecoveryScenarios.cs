using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class ParcelPaymentScenarios
{
    [AtlasScenario(FreshWorld=true,TimeoutMs=180000)]
    public async Task HistoryArchivePinsUnsettledSaleMarkerAndRepairsRestoredMarkerWithoutPayingAgain()
    {
        Coins();var seller=await Ordinary("ArchMarkerSeller");var buyer=await Ordinary("ArchMarkerBuyer");
        string parcel=Offer("Archive Marker");await Assign(seller,parcel);
        Good(Mod.Sales!.List(As(seller),[parcel,"coins","6"]));Deposit(buyer);
        string token=Token(Mod.Sales.Buy(As(buyer),[parcel,"ledger","me"]));
        using(new PayoutMarkerFault())Good(Mod.Sales.Buy(As(buyer),["confirm",token]));
        Assert.Equal("pending",Assert.Single(Parcels.Credits()).PayoutState);
        Assert.Equal(TransactionState.Posted,Data.Transactions.Single(t=>t.Id==token).State);
        Good(Eco.ArchiveHistory(Admin,at:DateTimeOffset.UtcNow.AddDays(31)));
        Assert.Contains(Data.Transactions,t=>t.Id==token);
        Assert.DoesNotContain(Data.ArchivedTransactions,r=>r.Summary.Id==token);
        Mod.Ledger!.ReconcileLedgerCredits();Assert.Equal("paid",Assert.Single(Parcels.Credits()).PayoutState);
        Good(Eco.ArchiveHistory(Admin,at:DateTimeOffset.UtcNow.AddDays(31)));
        Assert.Contains(Data.ArchivedTransactions,r=>r.Summary.Id==token);
        var restored=Parcels.Snapshot();var credit=Assert.Single(restored.CurrencyCredits);
        restored.CompletedPurchaseTransactionIds.Remove(credit.PayoutId!);
        credit.PayoutState="pending";credit.PaidUtc=null;credit.PayoutId=null;
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey,JsonSerializer.SerializeToUtf8Bytes(restored));
        Parcels.Load();
        string path=Path.Combine(new TransactionArchiveStore(World.Api).ArchiveDirectory,
            Data.ArchivedTransactions.Single(r=>r.Summary.Id==token).BatchId+".json");
        byte[] backup=File.ReadAllBytes(path);
        try
        {
            File.Delete(path);Mod.Ledger.ReconcileLedgerCredits();
            Assert.Equal("paid",Assert.Single(Parcels.Credits()).PayoutState);
            Assert.Equal(14,Value("player",buyer.Player.PlayerUID));Assert.Equal(6,Value("player",seller.Player.PlayerUID));
        }
        finally { File.WriteAllBytes(path,backup); }
        Data.Validate();NoEngineErrors();
    }
}
