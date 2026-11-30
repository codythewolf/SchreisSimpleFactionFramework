using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class InfluenceScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 180000)]
    public async Task BatchedBillingBoundsAttemptsRetainsCommittedBatchesAndResumesSavedCursor()
    {
        var leader = await Ordinary("BatchGov");
        var payer = await Ordinary("BatchPayer");
        var outsider = await Ordinary("BatchOther");
        await Found(leader, "town", "Batch Town");
        string creditor = Find("Batch Town")!.Id;
        Currencies(); LandFees();
        string parcelId = ClaimSelection(payer, "Batch Field", null);
        Good(Mod.Wilderness!.Claim(As(payer), ["confirm", ClaimPreview(payer)]));
        var parcels = Mod.Parcels!;
        var economy = Mod.Economy!;
        var calendar = Assert.IsType<GameCalendar>(World.Api.World.Calendar);
        calendar.Add(100 * calendar.HoursPerDay);
        long day = (long)Math.Floor(calendar.TotalDays);
        Hold(payer, "game:gear-rusty", 50); Good(economy.Deposit(As(payer), "me", "coins"));
        Hold(payer, "game:ingot-tin", 3); Good(economy.Deposit(As(payer), "me", "credits"));
        Hold(outsider, "game:gear-rusty", 3); Good(economy.Deposit(As(outsider), "me", "coins"));
        Good(economy.Freeze(Admin, "faction:" + creditor, true, "Batch held delivery"));
        var source = parcels.Snapshot();
        var parcel = source.Parcels.Single(p => p.Id == parcelId);
        var bills = new List<string>();
        for (int i = 0; i < 35; i++)
        {
            var cycle = source.Taxes.StartCycle(parcel, creditor, new("coins", 1, 0), day - 36 + i, day - 35 + i);
            source.Taxes.Issue(cycle.Id, day); bills.Add(cycle.Id);
        }
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(source));
        parcels.Load();
        var config = World.Api.LoadModConfig<EconomyConfig>(EconomyService.ConfigName);
        config.BillingBatchAttempts = 32; config.BillingBatchIntervalMilliseconds = 60000;
        World.Api.StoreModConfig(config, EconomyService.ConfigName); Good(economy.ReloadConfig(Admin));

        Assert.False(economy.ProcessTaxCollections(parcels, day));
        var committed = economy.Data();
        Assert.Equal(32, committed.TaxPayments.Count);
        Assert.Equal(32, committed.Billing!.Attempts);
        Assert.Equal(18, TaxTestBalance("player", payer.Player.PlayerUID, "coins"));
        Assert.All(committed.TaxPayments, p => Assert.True(p.Held));
        Good(economy.BillingControl(Admin, "pause"));
        await payer.Say("/ledger billing status");
        Assert.Contains(payer.Client.ChatLines(), line => line.Contains("Billing day"));
        Assert.False(economy.BillingControl(As(payer), "resume").Succeeded);
        Assert.False(economy.ProcessTaxCollections(parcels, day));
        Assert.False(economy.Pay(As(payer), "me", "player:" + outsider.Player.PlayerUID, "coins", 1).Succeeded);
        var coins = economy.Data().Ledgers.Single(l => l.OwnerId == payer.Player.PlayerUID).Currencies.Single(c => c.Tag == "coins");
        Assert.False(economy.Withdraw(As(payer), "me", "coins", coins.Coins[0].Id, 1).Succeeded);
        Good(economy.Pay(As(payer), "me", "player:" + outsider.Player.PlayerUID, "credits", 1));
        Good(economy.Pay(As(outsider), "me", "player:" + leader.Player.PlayerUID, "coins", 1));
        Hold(payer, "game:gear-rusty", 1); Good(economy.Deposit(As(payer), "me", "coins"));
        Assert.Equal(32, economy.PendingBilling!.Cursor); // an unattempted group sees funds without restarting paid candidates
        Assert.Throws<InvalidOperationException>(() => economy.PayTaxFromLedger(As(payer), "me", parcels.CurrentTaxCollectionBill(bills[34], day)!, () => { }));
        bool rejected = false;
        bool injected = false;
        using (new RegisterWriteFault((_, _) => { }, (key, bytes) =>
        {
            if (injected || key != FactionService.FactionDataKey
                || !JsonSerializer.Deserialize<FactionWorldData>(bytes)!.Economy.TaxPayments.Any(p => p.CycleId == bills[32])) return;
            injected = true;
            throw new IOException("Injected failure after accepting the uncommitted billing batch.");
        }))
        {
            for (int i = 0; i < 6; i++)
            {
                Good(economy.BillingControl(Admin, "resume"));
                var before = economy.Data();
                byte[] beforeBytes = World.Api.WorldManager.SaveGame.GetData(FactionService.FactionDataKey);
                try { economy.ProcessTaxCollections(parcels, day); }
                catch (InvalidOperationException)
                {
                    rejected = true;
                    var after = economy.Data();
                    Assert.Equal(EconomyArchiveHash.Of(before.Ledgers), EconomyArchiveHash.Of(after.Ledgers));
                    Assert.Equal(JsonSerializer.Serialize(before.Billing), JsonSerializer.Serialize(after.Billing));
                    Assert.Equal(32, after.TaxPayments.Count);
                    Assert.Equal(beforeBytes, World.Api.WorldManager.SaveGame.GetData(FactionService.FactionDataKey));
                    Assert.False(economy.ProcessTaxCollections(parcels, day)); // rejected attempts are paced too
                    break;
                }
            }
        }
        Assert.True(rejected, "The final uncommitted batch should encounter the injected save rejection.");
        Good(economy.BillingControl(Admin, "pause"));
        var saved = economy.Data().Billing!;
        Mod.Factions!.Load(); parcels.Load();
        Assert.Equal(JsonSerializer.Serialize(saved), JsonSerializer.Serialize(economy.Data().Billing));
        Good(economy.Freeze(Admin, "faction:" + creditor, false, "Resume held credits"));
        Assert.True(economy.Data().Billing!.Paused);
        for (int i = 0; i < 10 && economy.PendingBilling != null; i++)
        {
            Good(economy.BillingControl(Admin, "resume"));
            if (economy.ProcessTaxCollections(parcels, day)) economy.FinishBilling(parcels, day);
        }
        var final = economy.Data();
        Assert.Null(final.Billing);
        Assert.Equal(35, final.TaxPayments.Count);
        Assert.All(final.TaxPayments, p => Assert.False(p.Held));
        Assert.Equal(16, TaxTestBalance("player", payer.Player.PlayerUID, "coins"));
        Assert.Equal(35, TaxTestBalance("faction", creditor, "coins"));
        foreach (var id in bills)
        {
            var entry = final.Transactions.Single(t => t.Id == id);
            Assert.Equal(TransactionState.Posted, entry.State);
            Assert.Equal(-1, entry.Changes.Where(c => c.LedgerId == committed.Ledgers.Single(l => l.OwnerId == payer.Player.PlayerUID).Id)
                .Sum(c => c.After * c.UnitValue - c.Before * c.BeforeUnitValue));
        }
        Good(economy.Pay(As(payer), "me", "player:" + outsider.Player.PlayerUID, "coins", 1));
        final.Validate();
    }
}