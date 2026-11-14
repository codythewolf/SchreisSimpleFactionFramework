using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class InfluenceScenarios
{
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

        factions.Load();
        parcels.Load();
        await firstLeader.Say("/faction remove \"Closing Treasury\"");
        await World.Until(() => Find("Closing Treasury") == null, timeoutTicks: 2400);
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
        NoEngineErrors();
    }
}
