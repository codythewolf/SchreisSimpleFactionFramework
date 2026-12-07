using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class LegacyRecordAliasScenarios : AtlasScenarioBase
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task LegacyListedAndUnownedPurchasesShareOneActiveQuoteAndAcceptBothForms()
    {
        var api = World.Api;
        EconomyService.Require(ConfigurationInitialization.Initialize(api));
        var types = new FactionTypeService(api, new FactionRequirementService(api));
        Assert.True(types.Load());
        var factions = new FactionService(api, types);
        factions.Load();
        Assert.True(factions.IsLoaded, factions.LoadError);
        var parcels = new ParcelService(api, factions: factions);
        parcels.Load();
        Assert.True(parcels.IsLoaded, parcels.LoadError);
        var currency = new CurrencyService(api, types, factions);
        using var economy = new EconomyService(api, factions, currency) { TaxParcels = parcels };
        currency.Journal.EconomyActionCommitted = economy.HasCommitted;
        currency.Journal.SaleActionCommitted = parcels.HasCompletedSale;
        EconomyService.Require(currency.Load());
        factions.InventoryJournal = currency.Journal;
        currency.Journal.Load();
        economy.Initialize();
        Assert.True(economy.IsInitialized);

        var buyer = await World.JoinPlayer("LegacyBuyBuyer");
        var seller = await World.JoinPlayer("LegacyBuySeller");
        var player = RuntimeFixture.As(buyer);
        var slot = buyer.Player.InventoryManager.ActiveHotbarSlot;
        slot.Itemstack = new ItemStack(api.World.GetItem(new AssetLocation("game:gear-rusty")), 8);
        slot.MarkDirty();
        const string tag = "gears";
        string sale = RuntimeFixture.Id(), vacant = RuntimeFixture.Id();
        string sellerUid = seller.Player.PlayerUID;
        EconomyService.Require(parcels.RegisterWilderness(sale, "Listed Land", 0,
            [ParcelSubplot.Between(180, 180, 181, 181)], "player", sellerUid, sellerUid, "server", RuntimeFixture.Id()));
        EconomyService.Require(parcels.SetSale(RuntimeFixture.As(seller), sale, new()
        {
            Id = RuntimeFixture.Id(), SellerUid = sellerUid, SellerKind = "player",
            Price = new() { CurrencyId = tag, BaseUnits = 2 }
        }));
        EconomyService.Require(parcels.Register(vacant, "Vacant Land", 0, [ParcelSubplot.Between(190, 180, 191, 181)], "server"));
        EconomyService.Require(parcels.EditPurchaseOffer(vacant, offer =>
        {
            offer.Enabled = offer.PriceConfigured = true;
            offer.Cost = new() { CurrencyId = tag, BaseUnits = 3 };
        }));

        var utc = DateTimeOffset.UtcNow;
        var payments = new ParcelPaymentService(currency, parcels, economy);
        var purchases = new ParcelPurchaseService(api, parcels, factions, currency, () => utc, payments);
        using var sales = new ParcelSaleService(api, parcels, factions, currency, new(parcels, currency, economy), () => utc, payments);
        FactionOperationResult Buy(params string[] arguments) => sales.HandlesBuy(player, arguments)
            ? sales.Buy(player, arguments) : purchases.Buy(player, arguments);
        string Preview(string id)
        {
            var result = Buy(id);
            EconomyService.Require(result);
            return Assert.Single(result.Message.Split('\n'), line => line.StartsWith("/parcel buy confirm ", StringComparison.Ordinal)).Split(' ')[^1];
        }

        string old = Preview(sale);
        string current = Preview(vacant);
        Assert.False(Buy("confirm", old).Succeeded);
        Assert.False(Buy("confirm", "Listed Land", ParcelBuyConfirmation.Code(old)).Succeeded);
        Assert.False(Buy("confirm", "Listed Land", ParcelBuyConfirmation.Code(current)).Succeeded);
        utc += TimeSpan.FromSeconds(60);
        Assert.Contains("expired", Buy("confirm", "Vacant Land", ParcelBuyConfirmation.Code(current)).Message);
        Assert.False(Buy("confirm", current).Succeeded);
        Assert.Equal(8, slot.StackSize);

        current = Preview(vacant);
        string listed = Preview(sale);
        Assert.False(Buy("confirm", current).Succeeded);
        EconomyService.Require(Buy("confirm", "Listed Land", ParcelBuyConfirmation.Code(listed)));
        Assert.Equal(buyer.Player.PlayerUID, parcels.Find(sale).OwnerId);
        Assert.Equal(6, slot.StackSize);
        listed = Preview(vacant);
        EconomyService.Require(Buy("confirm", listed));
        Assert.Equal(buyer.Player.PlayerUID, parcels.Find(vacant).OwnerId);
        Assert.Equal(3, slot.StackSize);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task LegacyCoinGroupAndBillCommandsAcceptAliasesAndFullIds()
    {
        var api = World.Api;
        EconomyService.Require(ConfigurationInitialization.Initialize(api));
        var types = new FactionTypeService(api, new FactionRequirementService(api));
        Assert.True(types.Load());
        var factions = new FactionService(api, types);
        factions.Load();
        Assert.True(factions.IsLoaded, factions.LoadError);
        var parcels = new ParcelService(api, factions: factions);
        parcels.Load();
        Assert.True(parcels.IsLoaded, parcels.LoadError);
        var currency = new CurrencyService(api, types, factions);
        using var economy = new EconomyService(api, factions, currency) { TaxParcels = parcels };
        currency.Journal.EconomyActionCommitted = economy.HasCommitted;
        currency.Journal.TaxInventoryActionCommitted = economy.HasTaxInventoryFunding;
        EconomyService.Require(currency.Load());
        factions.InventoryJournal = currency.Journal;
        currency.Journal.Load();
        economy.Initialize();
        Assert.True(economy.IsInitialized);

        var player = await World.JoinPlayer("LegacyAlias");
        var caller = RuntimeFixture.As(player);
        string uid = player.Player.PlayerUID;
        const string tag = "gears";
        var slot = player.Player.InventoryManager.ActiveHotbarSlot;
        slot.Itemstack = new ItemStack(api.World.GetItem(new AssetLocation("game:gear-rusty")), 6);
        slot.MarkDirty();
        EconomyService.Require(economy.Deposit(caller, "me", tag));
        var ledger = economy.InspectLedger(caller, "me");
        string group = Assert.Single(Assert.Single(ledger.Currencies).Coins).Id;
        string alias = RecordAlias.Format(RecordAlias.CoinGroup, group);
        Assert.Contains(alias, economy.Describe(caller, "me"));
        EconomyService.Require(economy.Withdraw(caller, "me", tag, alias, 1));
        EconomyService.Require(economy.Withdraw(caller, "me", tag, group, 1));
        EconomyService.Require(economy.Freeze(RuntimeFixture.Admin, ledger.Id, true, "Check alias correction"));
        EconomyService.Require(economy.Adjust(RuntimeFixture.Admin, ledger.Id, tag, "remove", alias, 1, "Check alias correction"));
        EconomyService.Require(economy.Freeze(RuntimeFixture.Admin, ledger.Id, false, "Resume payments"));
        Assert.Equal(3, Assert.Single(economy.InspectLedger(caller, "me").Currencies).Value);

        string parcelId = RuntimeFixture.Id();
        EconomyService.Require(parcels.RegisterWilderness(parcelId, "Alias Parcel", 0,
            [ParcelSubplot.Between(180, 180, 180, 180), ParcelSubplot.Between(181, 180, 181, 180)],
            "player", uid, uid, "server", RuntimeFixture.Id()));
        var world = parcels.Snapshot();
        long day = (long)Math.Floor(api.World.Calendar.TotalDays);
        var cycle = world.Taxes.StartCycle(Assert.Single(world.Parcels), "server", new(tag, 0, 1), day - 2, day - 1);
        Assert.NotNull(world.Taxes.Issue(cycle.Id, day));
        api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(world));
        parcels.Load();

        string billAlias = BillReference.Alias(cycle.Id);
        var clock = DateTimeOffset.UtcNow;
        var payments = new ParcelTaxPaymentCommands(api, parcels, factions, economy, currency, () => clock);
        string bills = payments.Inspect(caller, [parcelId]).Message;
        Assert.Contains(cycle.Id, bills);
        Assert.Contains(billAlias, bills);

        (string Code, string Token) Preview(string bill)
        {
            var result = payments.Pay(caller, [parcelId, bill, "ledger", "me"]);
            EconomyService.Require(result);
            string prefix = $"/parcel taxpay confirm {billAlias} ";
            string code = Assert.Single(result.Message.Split('\n'), line => line.Contains(prefix, StringComparison.Ordinal)).Split(' ')[^1];
            string token = Assert.Single(result.Message.Split('\n'), line => line.StartsWith("/parcel taxpay confirm ", StringComparison.Ordinal)).Split(' ')[^1];
            Assert.StartsWith(RecordAlias.TaxPay, code);
            return (code, token);
        }

        var expired = Preview(cycle.Id);
        clock = clock.AddSeconds(60);
        Assert.Contains("expired", payments.Pay(caller, ["confirm", billAlias, expired.Code]).Message);
        var stale = Preview(billAlias);
        Assert.NotEqual(expired.Code, stale.Code);
        Assert.False(payments.Pay(caller, ["confirm", billAlias, expired.Code]).Succeeded);
        Assert.False(payments.Pay(caller, ["confirm", expired.Token]).Succeeded);

        var purchases = new ParcelPurchaseService(api, parcels, factions, currency);
        using var boundaries = new ParcelBoundaryService(api, parcels, currency, purchases);
        string subplot = parcels.Find(parcelId).Subplots[1].Id;
        var release = boundaries.Release(caller, [parcelId, subplot]);
        EconomyService.Require(release);
        string releaseToken = Assert.Single(release.Message.Split('\n'), line => line.StartsWith("/parcel release confirm ", StringComparison.Ordinal)).Split(' ')[^1];
        EconomyService.Require(boundaries.Release(caller, ["confirm", releaseToken]));
        Assert.Contains("changed", payments.Pay(caller, ["confirm", billAlias, stale.Code]).Message);
        Assert.Equal(3, Assert.Single(economy.InspectLedger(caller, "me").Currencies).Value);
        Assert.Empty(economy.InspectRegister(RuntimeFixture.Admin).TaxPayments);

        var current = Preview(billAlias);
        EconomyService.Require(payments.Pay(caller, ["confirm", billAlias, current.Code]));
        Assert.Equal(2, Assert.Single(economy.InspectLedger(caller, "me").Currencies).Value);
        Assert.Equal(1, Assert.Single(economy.InspectRegister(RuntimeFixture.Admin).TaxPayments).Amount);
        Assert.False(payments.Pay(caller, ["confirm", current.Token]).Succeeded);
        Assert.False(payments.Pay(caller, [parcelId, billAlias, "ledger", "me"]).Succeeded);
    }
}
