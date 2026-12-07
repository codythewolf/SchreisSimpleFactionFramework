using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class InfluenceScenarios
{
#if SSFF_DEVELOPER_DIAGNOSTICS
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParcelTaxDissolutionResolvesBillsOnlyOnCompletedRemoval()
    {
        var firstLeader = await Ordinary("TaxCloseLead");
        var secondLeader = await Ordinary("TaxCloseOther");
        var payer = await Ordinary("TaxClosePayer");
        await Found(firstLeader, "town", "Closing Treasury");
        await Found(secondLeader, "town", "Closing Relief");
        LandFees();
        Currencies();
        string parcelId = ClaimSelection(payer, "Dissolution Tax Land", null);
        Good(Mod.Wilderness!.Claim(As(payer), ["confirm", ClaimPreview(payer)]));

        var parcels = Mod.Parcels!;
        var economy = Mod.Economy!;
        var factions = Mod.Factions!;
        string treasuryCreditor = Find("Closing Treasury")!.Id;
        string reliefCreditor = Find("Closing Relief")!.Id;
        string treasuryLedger = "faction:" + treasuryCreditor;
        string reliefLedger = "faction:" + reliefCreditor;
        long day = (long)Math.Floor(World.Api.World.Calendar.TotalDays);
        var world = parcels.Snapshot();
        var parcel = world.Parcels.Single(p => p.Id == parcelId);
        var kept = world.Taxes.StartCycle(parcel, treasuryCreditor, new("coins", 6, 0), day - 5, day - 4);
        var paid = world.Taxes.StartCycle(parcel, treasuryCreditor, new("coins", 2, 0), day - 4, day - 3);
        var waived = world.Taxes.StartCycle(parcel, reliefCreditor, new("coins", 4, 0), day - 3, day - 2);
        world.Taxes.Issue(kept.Id, day);
        world.Taxes.Issue(paid.Id, day);
        world.Taxes.Issue(waived.Id, day);
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(world));
        parcels.Load();

        Good(economy.Freeze(Admin, treasuryLedger, true, "Test held tax"));
        var manual = new ParcelTaxPaymentCommands(World.Api, parcels, factions, economy, Mod.Currencies!);
        Hold(payer, "game:gear-rusty", 2);
        string payment = Confirmation(manual.Pay(As(payer), [parcelId, paid.Id]), "/parcel taxpay confirm ");
        Good(manual.Pay(As(payer), ["confirm", payment]));
        Assert.False(economy.PreviewDissolution(As(firstLeader), treasuryLedger, TaxReceivableDisposition.Treasury).Succeeded);
        Good(economy.Freeze(Admin, treasuryLedger, false, "Restore creditor"));
        Assert.False(economy.PreviewDissolution(As(firstLeader), treasuryLedger).Succeeded);
        Assert.False(economy.PreviewDissolution(As(payer), treasuryLedger, TaxReceivableDisposition.Forgive).Succeeded);

        Good(factions.SetRemovalCompletionFailureTest("Closing Treasury", true));
        int start = firstLeader.Client.ChatLines().Count();
        await firstLeader.Say($"/ledger dissolve {treasuryLedger} treasury");
        var output = firstLeader.Client.ChatLines().Skip(start).SelectMany(line => line.Split('\n')).ToArray();
        Assert.Contains(output, line => line.Contains(kept.Id) && line.Contains("6 coins base units"));
        Assert.DoesNotContain(output, line => line.Contains(paid.Id));
        await firstLeader.Say(output.Single(line => line.StartsWith("/ledger dissolve ", StringComparison.Ordinal)));
        await World.Until(() => Find("Closing Treasury") is { RemovalPending: true }, timeoutTicks: 2400);
        Assert.Empty(economy.Data().TaxReceivableResolutions);
        Assert.Null(parcels.CurrentTaxCollectionBill(kept.Id, day));
        Assert.Contains(parcels.PreviewTaxTransfer(parcelId, "player", payer.Player.PlayerUID).Bills,
            bill => bill.CycleId == kept.Id && bill.CreditorId == treasuryCreditor);

        var closing = economy.Data().Ledgers.Single(l => l.OwnerId == treasuryCreditor);
        Assert.Equal(2, TaxTestBalance("faction", treasuryCreditor, "coins"));
        Assert.DoesNotContain(economy.Data().Transactions, t => t.Operation == "faction-dissolved");

        factions.Load();
        parcels.Load();
        string? rejectedPosting = null;
        using (new RegisterWriteFault((_, _) => { }, (key, bytes) =>
        {
            if (key != "schreissimplefactions:factiondata" || rejectedPosting != null) return;
            var saved = JsonSerializer.Deserialize<FactionWorldData>(bytes)!;
            if (saved.Factions.Any(f => f.Id == treasuryCreditor)) return;
            rejectedPosting = saved.Economy.Transactions.Single(t => t.Operation == "faction-dissolved").Id;
            throw new IOException("Simulate failure after accepting the dissolution save.");
        }))
        {
            await firstLeader.Say("/faction remove \"Closing Treasury\"");
        }
        Assert.NotNull(rejectedPosting);
        Assert.True(Find("Closing Treasury")!.RemovalPending);
        Assert.Empty(economy.Data().TaxReceivableResolutions);
        Assert.Equal(2, TaxTestBalance("faction", treasuryCreditor, "coins"));
        Assert.Equal(0, TaxTestBalance("server", "server", "coins"));
        Assert.DoesNotContain(economy.Data().Transactions, t => t.Id == rejectedPosting);

        factions.Load();
        await firstLeader.Say("/faction remove \"Closing Treasury\"");
        await World.Until(() => Find("Closing Treasury") == null, timeoutTicks: 2400);
        var posting = Assert.Single(economy.Data().Transactions, t => t.Operation == "faction-dissolved");
        Assert.Equal(rejectedPosting, posting.Id);
        Assert.Equal(TransactionState.Posted, posting.State);
        Assert.Contains(new TransactionLeg("ledger:" + closing.Id, "coins", -2), posting.Legs);
        string server = economy.Data().Ledgers.Single(l => l.OwnerKind == "server").Id;
        Assert.Contains(new TransactionLeg("ledger:" + server, "coins", 2), posting.Legs);

        factions.Load();
        await firstLeader.Say("/faction remove \"Closing Treasury\"");
        Assert.Single(economy.Data().Transactions, t => t.Operation == "faction-dissolved");
        var reassigned = Assert.Single(economy.Data().TaxReceivableResolutions.Values);
        Assert.Equal(TaxReceivableDisposition.Treasury, reassigned.Disposition);
        var audit = Assert.Single(reassigned.Bills);
        Assert.Equal(kept.Id, audit.CycleId);
        Assert.Equal(kept.DueDay, audit.DueDay);
        Assert.Equal(1, audit.IssuanceOrder);
        Assert.Equal(6, audit.Amount);
        Assert.Equal("server", parcels.CurrentTaxCollectionBill(kept.Id, day)!.CreditorId);
        Assert.Contains("Server treasury", manual.Inspect(As(payer), [parcelId]).Message);
        Assert.Equal(2, TaxTestBalance("server", "server", "coins"));

        start = secondLeader.Client.ChatLines().Count();
        await secondLeader.Say($"/ledger dissolve {reliefLedger} forgive");
        string reliefConfirmation = secondLeader.Client.ChatLines().Skip(start).SelectMany(line => line.Split('\n'))
            .Single(line => line.StartsWith("/ledger dissolve ", StringComparison.Ordinal));
        await secondLeader.Say(reliefConfirmation);
        await World.Until(() => Find("Closing Relief") == null, timeoutTicks: 2400);
        Assert.Null(parcels.CurrentTaxCollectionBill(waived.Id, day));
        Assert.Contains("Forgiven", manual.Inspect(As(payer), [parcelId]).Message);

        Hold(payer, "game:gear-rusty", 6);
        Good(economy.Deposit(As(payer), "me", "coins"));
        economy.ProcessTaxCollections(parcels, day + 1);
        Assert.Equal(8, TaxTestBalance("server", "server", "coins"));
        Assert.Equal("server", economy.Data().TaxPayments.Single(p => p.CycleId == kept.Id).CreditorId);
        Assert.Empty(parcels.PreviewTaxTransfer(parcelId, "player", payer.Player.PlayerUID).Bills);
        var log = new ParcelTaxCreditorLog(World.Api, parcels, factions, Mod.Currencies!);
        Assert.Contains("Bill forgiven", log.Handle(Admin, reliefCreditor, ["full"]).Message);
        Assert.Contains("Payment received", log.Handle(Admin, "server", ["incoming"]).Message);
        var error = Assert.Single(World.BootDiagnostics, e => e.Level is
            Vintagestory.API.Common.EnumLogType.Error or Vintagestory.API.Common.EnumLogType.Fatal);
        Assert.Contains("Simulate failure after accepting the dissolution save.", error.Message);
    }
#endif
}
