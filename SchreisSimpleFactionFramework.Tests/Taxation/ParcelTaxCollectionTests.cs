using Atlas.XUnit;
using FactionFramework;
using Vintagestory.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class InfluenceScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParcelTaxCollectionHonorsOldestBillAndDeliversHeldFundsAfterReload()
    {
        using var selection = new SelectedMarker();
        var governor = await Ordinary("CollectGov");
        var payer = await Ordinary("CollectPayer");
        await Found(governor, "town", "Collection Town");
        Configure(new() { Reach = 16, Founding = [] });
        Place(governor);
        Commit(governor, "Collection Town", Preview(governor, "Collection Town", "found"));
        LandFees();
        Currencies();
        string parcelId = ClaimSelection(payer, "Collection Field", null);
        Good(Mod.Wilderness!.Claim(As(payer), ["confirm", ClaimPreview(payer)]));
        var parcels = Mod.Parcels!;
        var economy = Mod.Economy!;
        var creditorLog = new ParcelTaxCreditorLog(World.Api, parcels, Mod.Factions!, Mod.Currencies!);
        Assert.False(creditorLog.Handle(As(payer), "Collection Town", ["full"]).Succeeded);
        string creditor = Find("Collection Town")!.Id;
        Hold(payer, "game:gear-rusty", 7);
        Good(economy.Deposit(As(payer), "me", "coins"));
        Hold(payer, "game:gear-rusty", 20);
        Good(economy.Freeze(Admin, "faction:" + creditor, true, "Test held payment"));

        await governor.Say("/faction tax \"Collection Town\" draft coins 10 0");
        await governor.Say("/faction tax \"Collection Town\" enable");
        var calendar = Assert.IsType<GameCalendar>(World.Api.World.Calendar);
        void Cross(long boundary)
        {
            ApproachTaxBoundary(calendar, boundary);
            TickPastTaxBoundary(calendar, boundary);
        }
        long opening = Assert.Single(parcels.Snapshot().Taxes.ActivePolicies).Value.NextCutoff;
        Cross(opening);
        var first = Assert.Single(parcels.Snapshot().Taxes.Cycles);
        await governor.Say("/faction tax \"Collection Town\" draft coins 5 0");
        await governor.Say("/faction tax \"Collection Town\" enable");
        Cross(first.DueDay);
        Assert.Equal(7, TaxTestBalance("player", payer.Player.PlayerUID, "coins"));
        Assert.Equal(20, payer.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        var second = parcels.Snapshot().Taxes.Cycles.Single(c => c.Id != first.Id);
        await governor.Say("/faction tax \"Collection Town\" draft credits 4 0");
        await governor.Say("/faction tax \"Collection Town\" enable");
        Cross(second.DueDay);
        var deferred = Assert.Single(economy.InspectRegister(Admin).TaxRetries, r => r.CycleId == first.Id);
        Assert.Equal(TaxRetryOutcome.InsufficientFunds, deferred.Outcome);
        Assert.True(deferred.Attempts >= 2);
        var deferredLog = creditorLog.Handle(As(governor), "Collection Town", ["full"]);
        Good(deferredLog);
        Assert.Single(deferredLog.Message.Split('\n'), line => line.Contains("Collection deferred: insufficient funds"));
        Assert.Contains("No entries.", creditorLog.Handle(As(governor), "Collection Town", ["incoming"]).Message);
        Assert.Empty(economy.InspectRegister(Admin).TaxPayments);
        Assert.Equal(7, TaxTestBalance("player", payer.Player.PlayerUID, "coins"));

        Hold(payer, "game:gear-rusty", 3);
        Good(economy.Deposit(As(payer), "me", "coins"));
        parcels.Snapshot();
        Assert.Empty(economy.InspectRegister(Admin).TaxPayments);
        Cross(second.DueDay + 1);
        var held = Assert.Single(economy.InspectRegister(Admin).TaxPayments);
        Assert.True(held.Held);
        Assert.Equal(first.Id, held.CycleId);
        Assert.Equal(10, held.Amount);
        Assert.Contains("Funds held for delivery", creditorLog.Handle(As(governor), "Collection Town", ["full"]).Message);
        Assert.Contains("No entries.", creditorLog.Handle(As(governor), "Collection Town", ["incoming"]).Message);
        Assert.Equal(0, TaxTestBalance("player", payer.Player.PlayerUID, "coins"));
        Assert.Equal(0, TaxTestBalance("faction", creditor, "coins"));
        var taxState = parcels.Snapshot().Taxes;
        Assert.Equal(0, taxState.OutstandingAmount(taxState.Obligations.Single(o => o.CycleId == first.Id)));
        Assert.Equal(second.Id, Assert.Single(parcels.PreviewTaxTransfer(parcelId, "player", payer.Player.PlayerUID).Bills).CycleId);

        parcels.Save();
        Mod.Factions!.Load();
        parcels.Load();
        Assert.Equal(held, Assert.Single(economy.InspectRegister(Admin).TaxPayments));
        var scheduler = parcels.TaxScheduler!;
        scheduler.Dispose();
        scheduler.Start();
        Good(economy.Freeze(Admin, "faction:" + creditor, false, "Restore creditor ledger"));
        Good(economy.Freeze(Admin, "faction:" + creditor, false, "Repeat unfreeze"));
        var delivered = Assert.Single(economy.InspectRegister(Admin).TaxPayments);
        Assert.False(delivered.Held);
        Assert.Equal(10, TaxTestBalance("faction", creditor, "coins"));
        Assert.Equal(0, TaxTestBalance("player", payer.Player.PlayerUID, "coins"));
        var posted = Assert.Single(economy.InspectRegister(Admin).Transactions, tx => tx.Id == (held.FundingTransactionId ?? held.CycleId));
        Assert.Equal(TransactionState.Posted, posted.State);
        Assert.True(posted.Tax!.WasHeld);
        Assert.NotNull(posted.Tax.DeliveredUtc);
        Assert.Equal(delivered.FundingTransactionId ?? delivered.CycleId, delivered.DeliveryTransactionId);
        Assert.Equal(0, posted.Legs.Where(l => l.Endpoint.StartsWith("escrow:", StringComparison.Ordinal)).Sum(l => l.Delta));

        var third = parcels.Snapshot().Taxes.Cycles.Single(c => c.Terms.Currency == "credits");
        Hold(payer, "game:ingot-tin", 4);
        Good(economy.Deposit(As(payer), "me", "credits"));
        Cross(third.DueDay);
        var final = economy.InspectRegister(Admin);
        Assert.Equal(2, final.TaxPayments.Count);
        var creditPayment = final.TaxPayments.Single(p => p.CycleId == third.Id);
        Assert.Equal(third.Id, creditPayment.DeliveryTransactionId);
        Assert.Equal(4, TaxTestBalance("faction", creditor, "credits"));
        Assert.Equal(0, TaxTestBalance("player", payer.Player.PlayerUID, "credits"));
        Assert.Equal(5, parcels.PreviewTaxTransfer(parcelId, "player", payer.Player.PlayerUID).Bills.Single().Amount);


        Good(economy.Freeze(Admin, "faction:" + creditor, true, "Test daily delivery"));
        Hold(payer, "game:gear-rusty", 5);
        Good(economy.Deposit(As(payer), "me", "coins"));
        Cross(third.DueDay + 1);
        var stillHeld = economy.InspectRegister(Admin).TaxPayments.Single(p => p.CycleId == second.Id);
        Assert.True(stillHeld.Held);
        Assert.Equal(0, TaxTestBalance("player", payer.Player.PlayerUID, "coins"));

        // Simulate the server stopping after the unfreeze committed but before its delivery callback ran.
        var interrupted = economy.InspectRegister(Admin);
        var creditorLedger = interrupted.Ledgers.Single(l => l.OwnerKind == "faction" && l.OwnerId == creditor);
        creditorLedger.Frozen = false;
        Good(economy.Commit(interrupted, "ledger-unfrozen", "server", [creditorLedger.Id], "Test interruption"));
        Assert.True(economy.InspectRegister(Admin).TaxPayments.Single(p => p.CycleId == second.Id).Held);
        await governor.Say("/faction tax \"Collection Town\" disable");
        Assert.Empty(parcels.Snapshot().Taxes.ActivePolicies);
        Cross(third.DueDay + 2);
        var retried = economy.InspectRegister(Admin);
        Assert.All(retried.TaxPayments, payment => Assert.False(payment.Held));
        Assert.Equal(2, retried.Transactions.Count(tx => tx.Operation == "tax-collected" && tx.Tax is { WasHeld: true, DeliveredUtc: not null }));
        Assert.Equal(15, TaxTestBalance("faction", creditor, "coins"));
        Assert.Empty(parcels.PreviewTaxTransfer(parcelId, "player", payer.Player.PlayerUID).Bills);

        var release = Mod.Boundaries!.ReleaseAll(As(payer), [parcelId]);
        Good(Mod.Boundaries.ReleaseAll(As(payer), ["confirm", Confirmation(release, "/parcel releaseall confirm ")]));
        Assert.Empty(parcels.Snapshot().Taxes.Releases.SelectMany(r => r.Adjustments));
        Assert.Equal(3, economy.InspectRegister(Admin).TaxPayments.Count);
        Assert.Equal(15, TaxTestBalance("faction", creditor, "coins"));

        var auditor = await Ordinary("CollectAuditor");
        await Join(governor, auditor, "Collection Town");
        await governor.Say("/faction setrank \"Collection Town\" CollectAuditor officer");
        Assert.False(creditorLog.Handle(As(auditor), "Collection Town", ["incoming"]).Succeeded);
        await governor.Say("/faction rank \"Collection Town\" permission officer ViewParcelTaxReceivables true");
        var incoming = creditorLog.Handle(As(auditor), "Collection Town", ["incoming"]);
        Good(incoming);
        Assert.Equal(3, incoming.Message.Split('\n').Count(line => line.Contains("Payment received")));
        Assert.DoesNotContain("Funds held", incoming.Message);
        Assert.DoesNotContain("deferred", incoming.Message);
        Assert.Contains($"parcel ID={parcelId}", incoming.Message);
        Assert.False(creditorLog.Handle(As(auditor), "Collection Town", ["incoming", "2"]).Succeeded);
        Good(creditorLog.Handle(Admin, creditor, ["full", "2"]));
        int chatStart = auditor.Client.ChatLines().Count();
        await auditor.Say("/faction taxlog \"Collection Town\" incoming");
        Assert.Contains(auditor.Client.ChatLines().Skip(chatStart), line => line.Contains("Incoming payments"));
        NoEngineErrors();
    }

    private long TaxTestBalance(string kind, string owner, string currency)
        => Mod.Economy!.InspectRegister(Admin).Ledgers.SingleOrDefault(l => l.OwnerKind == kind && l.OwnerId == owner)
            ?.Currencies.SingleOrDefault(c => c.Tag == currency)?.Value ?? 0;
}
