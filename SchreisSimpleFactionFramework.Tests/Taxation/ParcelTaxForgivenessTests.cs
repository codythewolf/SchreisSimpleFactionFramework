using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class InfluenceScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParcelTaxForgivenessAuditsDebtAndRejectsAfterAutomaticCollection()
    {
        var leader = await Ordinary("ForgiveTaxLead");
        var payer = await Ordinary("ForgiveTaxPayer");
        var officer = await Ordinary("ForgiveTaxClerk");
        await Found(leader, "town", "Forgiveness Town");
        await Join(leader, officer, "Forgiveness Town");
        await leader.Say("/faction setrank \"Forgiveness Town\" ForgiveTaxClerk officer");
        LandFees();
        Currencies();
        string parcelId = ClaimSelection(payer, "Forgiveness Field", null);
        Good(Mod.Wilderness!.Claim(As(payer), ["confirm", ClaimPreview(payer)]));

        var parcels = Mod.Parcels!;
        var economy = Mod.Economy!;
        var log = new ParcelTaxCreditorLog(World.Api, parcels, Mod.Factions!, Mod.Currencies!);
        string factionId = Find("Forgiveness Town")!.Id;
        var world = parcels.Snapshot();
        var parcel = world.Parcels.Single(p => p.Id == parcelId);
        long day = (long)Math.Floor(World.Api.World.Calendar.TotalDays);
        var first = world.Taxes.StartCycle(parcel, factionId, new("coins", 5, 0), day - 3, day - 2);
        var second = world.Taxes.StartCycle(parcel, factionId, new("coins", 7, 0), day - 2, day - 1);
        world.Taxes.Issue(first.Id, day);
        world.Taxes.Issue(second.Id, day);
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(world));
        parcels.Load();

        const string reason = "Failed harvest relief";
        Assert.False(log.Forgive(As(payer), [first.Id, reason], economy).Succeeded);
        Assert.False(log.Forgive(As(officer), [first.Id, reason], economy).Succeeded);
        Assert.False(log.Forgive(As(leader), [first.Id, " "], economy).Succeeded);
        await leader.Say("/faction rank \"Forgiveness Town\" permission officer ForgiveParcelTaxes true");
        string stalePermission = Confirmation(log.Forgive(As(officer), [first.Id, reason], economy), "/faction taxforgive confirm ");
        await leader.Say("/faction rank \"Forgiveness Town\" permission officer ForgiveParcelTaxes false");
        Assert.False(log.Forgive(As(officer), ["confirm", stalePermission], economy).Succeeded);

        int chatStart = leader.Client.ChatLines().Count();
        await leader.Say($"/faction taxforgive {first.Id} \"{reason}\"");
        string confirm = leader.Client.ChatLines().Skip(chatStart).SelectMany(line => line.Split('\n'))
            .Single(line => line.StartsWith("/faction taxforgive confirm ", StringComparison.Ordinal));
        await leader.Say(confirm);
        parcels.Load();

        var saved = parcels.Snapshot().Taxes;
        var forgiveness = Assert.Single(saved.Forgiveness).Value;
        Assert.Equal(reason, forgiveness.Reason);
        Assert.Equal(5, forgiveness.Amount);
        Assert.Equal(leader.Player.PlayerUID, forgiveness.Actor);
        Assert.Equal(5, saved.Obligations.Single(bill => bill.CycleId == first.Id).Amount);
        Assert.Null(parcels.CurrentTaxCollectionBill(first.Id, day));
        Assert.Equal(second.Id, Assert.Single(parcels.PreviewTaxTransfer(parcelId, "player", payer.Player.PlayerUID).Bills).CycleId);
        Assert.Contains("Bill forgiven", log.Handle(As(leader), factionId, ["full"]).Message);
        Assert.DoesNotContain(reason, log.Handle(As(leader), factionId, ["incoming"]).Message);
        var manual = new ParcelTaxPaymentCommands(World.Api, parcels, Mod.Factions!, economy, Mod.Currencies!);
        Assert.Contains("Forgiven", manual.Inspect(As(payer), [parcelId]).Message);

        string stalePayment = Confirmation(log.Forgive(As(leader), [second.Id, reason], economy), "/faction taxforgive confirm ");
        Hold(payer, "game:gear-rusty", 7);
        Good(economy.Deposit(As(payer), "me", "coins"));
        economy.ProcessTaxCollections(parcels, day);
        Assert.Equal(second.Id, Assert.Single(economy.Data().TaxPayments).CycleId);
        Assert.False(log.Forgive(As(leader), ["confirm", stalePayment], economy).Succeeded);
        Assert.Single(parcels.Snapshot().Taxes.Forgiveness);
        Assert.Equal(7, TaxTestBalance("faction", factionId, "coins"));
        NoEngineErrors();
    }
}
