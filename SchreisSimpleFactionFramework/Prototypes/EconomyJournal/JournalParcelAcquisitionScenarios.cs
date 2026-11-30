using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class JournalParcelAcquisitionScenarios : AtlasScenarioBase
{
    private const string Token = "game:ingot-iron";
    private const string Coin = "game:gear-rusty";

    private async Task<ITestPlayer> Buyer()
    {
        var buyer = await World.JoinPlayer("AcquisitionBuyer");
        InventoryPaymentFixture.Hold(World.Api, buyer.Player, 0);
        return buyer;
    }

    private string Offer(ParcelService parcels, int price, params ParcelItemRequirement[] requirements)
    {
        string id = RuntimeFixture.Id();
        ParcelPaymentFixture.Good(parcels.Register(id, "Acquisition parcel", 0, [ParcelSubplot.Between(100, 100, 101, 101)], "server"));
        ParcelPaymentFixture.Good(parcels.EditPurchaseOffer(id, offer =>
        {
            offer.Enabled = offer.PriceConfigured = true;
            offer.Cost = price == 0 ? null : new() { CurrencyId = "coins", BaseUnits = price };
            offer.Requirements = requirements.ToList();
        }));
        return id;
    }

    private void Put(ITestPlayer buyer, string code, int quantity, int index, string? mark = null)
    {
        var slot = InventoryPaymentFixture.Slots(buyer.Player).ElementAt(index);
        slot.Itemstack = new(World.Api.World.GetItem(new AssetLocation(code)), quantity);
        if (mark != null) slot.Itemstack.Attributes.SetString("test-mark", mark);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task FactionAndPlayerDebitsPostInOnePurchaseAndConsumeTheCombinedFee()
    {
        var buyer = await Buyer(); var parcels = ParcelPaymentFixture.Parcels(World.Api);
        var owner = ParcelPaymentFixture.Personal(buyer);
        var faction = new FactionRecord { Id = RuntimeFixture.Id(), Name = "Source treasury", TypeId = "configured-type",
            LeaderUid = owner.Id, MemberUids = [owner.Id] };
        faction.RankData = FactionRankData.Create(faction, true);
        var treasury = new Party(PartyKind.Faction, faction.Id);
        using var host = ParcelPaymentFixture.Host(World.Api, parcels, factions: id => id == faction.Id ? faction : null);
        string source = RuntimeFixture.Register(host, treasury); RuntimeFixture.Issue(host, source, "3", 1);
        string parcel = Offer(parcels, 13, new() { ItemCode = Coin, Quantity = 3, Consume = true },
            new() { ItemCode = Token, Quantity = 1, Consume = false });
        Put(buyer, Coin, 5, 0); Put(buyer, Token, 1, 1);
        var quote = host.Parcels!.Preview(RuntimeFixture.As(buyer), parcel, owner, source, ParcelPaymentFixture.Now);
        var result = host.Parcels.Confirm(RuntimeFixture.As(buyer), quote.Id, ParcelPaymentFixture.Now);
        Assert.True(result.Status == JournalParcelStatus.Completed, result.ToString());
        var transaction = host.Read().Transaction(quote.Id)!;
        var debits = transaction.Terms.Debits!.Value;
        Assert.Equal(2, debits.Length);
        Assert.Contains(debits, d => d.Source == new Endpoint(EndpointKind.Inventory, owner.Id) && d.Owner == owner && d.Amounts["coins"] == 3);
        Assert.Contains(debits, d => d.Source == new Endpoint(EndpointKind.Ledger, source) && d.Owner == treasury && d.Amounts["coins"] == 13);
        Assert.Equal(16, transaction.Currencies["coins"].Delivered);
        Assert.Equal(19, host.Read().Balance(source, "coins"));
        Assert.Equal(2, InventoryPaymentFixture.Value(buyer.Player));
        Assert.Single(InventoryPaymentFixture.Slots(buyer.Player), slot => slot.Itemstack?.Item?.Code.ToString() == Token);
        Assert.Equal(owner.Id, parcels.Find(parcel).OwnerId);
        long sequence = host.Read().Sequence;
        Assert.Equal(JournalParcelStatus.Completed, host.Parcels.Confirm(RuntimeFixture.As(buyer), quote.Id, ParcelPaymentFixture.Now).Status);
        Assert.Equal(sequence, host.Read().Sequence);
        await World.SaveNow();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task FailedMixedPurchaseReleasesOriginalLedgerCoinsAndReturnsInventoryItemsExactlyOnce()
    {
        var buyer = await Buyer(); var parcels = ParcelPaymentFixture.Parcels(World.Api);
        string source, parcel, root;
        using (var host = ParcelPaymentFixture.Host(World.Api, parcels))
        {
            var owner = ParcelPaymentFixture.Personal(buyer);
            source = RuntimeFixture.Register(host, owner); RuntimeFixture.Issue(host, source, "3", 1);
            parcel = Offer(parcels, 13, new() { ItemCode = Coin, Quantity = 3, Consume = true }, new() { ItemCode = Token, Quantity = 1, Consume = true });
            Put(buyer, Coin, 5, 0); Put(buyer, Token, 1, 1, "original token");
            var quote = host.Parcels!.Preview(RuntimeFixture.As(buyer), parcel, owner, source, ParcelPaymentFixture.Now);
            root = quote.Id;
            host.Parcels.Stage = phase =>
            {
                if (phase == "before-domain") ParcelPaymentFixture.Good(parcels.EditPurchaseOffer(parcel, offer => offer.Enabled = false));
            };
            var result = host.Parcels.Confirm(RuntimeFixture.As(buyer), root, ParcelPaymentFixture.Now);
            Assert.True(result.Status == JournalParcelStatus.Refunded, result.ToString());
            Assert.Equal(32, host.Read().Balance(source, "coins"));
            Assert.Equal("3", Assert.Single(host.Read().Account(source, "coins")!.Coins.Values).EntryId);
            Assert.Equal(5, InventoryPaymentFixture.Value(buyer.Player));
            Assert.Equal("original token", Assert.Single(InventoryPaymentFixture.Slots(buyer.Player),
                slot => slot.Itemstack?.Item?.Code.ToString() == Token).Itemstack!.Attributes.GetString("test-mark"));
            Assert.Equal("unowned", parcels.Find(parcel).OwnerKind);
            var transaction = host.Read().Transaction(root)!;
            Assert.Equal(3, transaction.Currencies["coins"].Refunded);
            Assert.Single(transaction.DebitStates!);
            await World.SaveNow();
        }
        using var restored = ParcelPaymentFixture.Host(World.Api, ParcelPaymentFixture.Parcels(World.Api));
        Assert.Equal(JournalParcelStatus.Refunded, restored.Parcels!.Resume(RuntimeFixture.As(buyer), root, ParcelPaymentFixture.Now).Status);
        Assert.Equal(5, InventoryPaymentFixture.Value(buyer.Player));
        Assert.Equal(32, restored.Read().Balance(source, "coins"));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task InterruptedOwnershipWithTwoSourcesResumesWithoutAnotherDebit()
    {
        var buyer = await Buyer(); var parcels = ParcelPaymentFixture.Parcels(World.Api);
        var owner = ParcelPaymentFixture.Personal(buyer);
        string source, root, parcel;
        using (var host = ParcelPaymentFixture.Host(World.Api, parcels))
        {
            source = RuntimeFixture.Register(host, owner); RuntimeFixture.Issue(host, source, "3", 1);
            parcel = Offer(parcels, 13, new ParcelItemRequirement { ItemCode = Coin, Quantity = 3, Consume = true });
            Put(buyer, Coin, 5, 0);
            var quote = host.Parcels!.Preview(RuntimeFixture.As(buyer), parcel, owner, source, ParcelPaymentFixture.Now);
            root = quote.Id;
            host.Parcels.Stage = phase => { if (phase == "domain-receipt") throw new IOException("Pause after committed ownership."); };
            Assert.Equal(JournalParcelStatus.Reserved, host.Parcels.Confirm(RuntimeFixture.As(buyer), root, ParcelPaymentFixture.Now).Status);
            Assert.Equal(owner.Id, parcels.Find(parcel).OwnerId);
            Assert.Equal(3, host.Read().Transaction(root)!.Currencies["coins"].Collected);
            Assert.Equal(13, host.Read().Transaction(root)!.Currencies["coins"].Reserved);
            Assert.Equal(2, InventoryPaymentFixture.Value(buyer.Player));
            await World.SaveNow();
        }
        using var restored = ParcelPaymentFixture.Host(World.Api, ParcelPaymentFixture.Parcels(World.Api));
        Assert.Equal(JournalParcelStatus.Completed, restored.Parcels!.Resume(RuntimeFixture.As(buyer), root, ParcelPaymentFixture.Now).Status);
        Assert.Equal(19, restored.Read().Balance(source, "coins"));
        Assert.Equal(2, InventoryPaymentFixture.Value(buyer.Player));
        Assert.Equal(16, restored.Read().Transaction(root)!.Currencies["coins"].Delivered);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task KeptCoinCannotAlsoPayTheInventoryFee()
    {
        var buyer = await Buyer(); var parcels = ParcelPaymentFixture.Parcels(World.Api);
        using var host = ParcelPaymentFixture.Host(World.Api, parcels);
        var owner = ParcelPaymentFixture.Personal(buyer);
        string parcel = Offer(parcels, 2, new ParcelItemRequirement { ItemCode = Coin, Quantity = 1, Consume = false });
        Put(buyer, Coin, 2, 0);
        Assert.ThrowsAny<Exception>(() => host.Parcels!.Preview(RuntimeFixture.As(buyer), parcel, owner, null, ParcelPaymentFixture.Now));
        Put(buyer, Coin, 3, 0);
        var quote = host.Parcels!.Preview(RuntimeFixture.As(buyer), parcel, owner, null, ParcelPaymentFixture.Now);
        var result = host.Parcels.Confirm(RuntimeFixture.As(buyer), quote.Id, ParcelPaymentFixture.Now);
        Assert.True(result.Status == JournalParcelStatus.Completed, result.ToString());
        Assert.Equal(1, InventoryPaymentFixture.Value(buyer.Player));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public Task NoCurrencyOfferSupportsKeptItems() => NoCurrencyOffer(false);

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public Task NoCurrencyOfferSupportsConsumedItems() => NoCurrencyOffer(true);

    private async Task NoCurrencyOffer(bool consume)
    {
        var buyer = await Buyer(); var parcels = ParcelPaymentFixture.Parcels(World.Api);
        using var host = ParcelPaymentFixture.Host(World.Api, parcels);
        var owner = ParcelPaymentFixture.Personal(buyer);
        string parcel = Offer(parcels, 0, new ParcelItemRequirement { ItemCode = Token, Quantity = 1, Consume = consume });
        Put(buyer, Token, 1, 0);
        var quote = host.Parcels!.Preview(RuntimeFixture.As(buyer), parcel, owner, null, ParcelPaymentFixture.Now);
        var result = host.Parcels.Confirm(RuntimeFixture.As(buyer), quote.Id, ParcelPaymentFixture.Now);
        Assert.True(result.Status == JournalParcelStatus.Completed, result.ToString());
        var transaction = host.Read().Transaction(quote.Id)!;
        Assert.Empty(transaction.Currencies);
        Assert.Equal(consume ? 1 : 0, transaction.Terms.Debits!.Value.Length);
        Assert.Equal(!consume, InventoryPaymentFixture.Slots(buyer.Player).Any(slot => slot.Itemstack?.Item?.Code.ToString() == Token));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task WildernessAndExpansionUseTheirSeparateFeePoliciesAndPersistReceipts()
    {
        var buyer = await Buyer(); var parcels = ParcelPaymentFixture.Parcels(World.Api);
        var owner = ParcelPaymentFixture.Personal(buyer);
        var founding = new ParcelWildernessConfig { Enabled = true, PriceConfigured = true, CurrencyTag = "coins",
            FixedCurrencyFee = 3, CurrencyPerSquareBlock = 2, Requirements = [new() { ItemCode = Token, Quantity = 1 }] };
        var expansion = new ParcelWildernessConfig { Enabled = true, PriceConfigured = true, CurrencyTag = "coins",
            FixedCurrencyFee = 2, CurrencyPerSquareBlock = 1, Requirements = [new() { ItemCode = Coin, Quantity = 1 }] };
        var options = new JournalRuntimeOptions(AllowFreshInitialization: true, AutomaticArchives: false, InventoryAdapters: true, ParcelAdapters: true);
        using var host = new JournalRuntime(World.Api, RuntimeFixture.Catalogue, _ => null, options, parcelService: parcels,
            landPolicy: kind => kind == JournalLandKind.Wilderness ? founding : expansion);
        host.Load();
        Assert.True(host.IsReady, host.LoadError?.ToString());
        Put(buyer, Coin, 20, 0); Put(buyer, Token, 1, 1);
        var selection = new TerritoryLandSelection { Id = RuntimeFixture.Id(), OwnerKind = "player", OwnerId = owner.Id,
            Plots = [ParcelSubplot.Between(100, 100, 101, 101)] };
        var quote = host.Parcels!.PreviewLand(RuntimeFixture.As(buyer), JournalLandKind.Wilderness, selection, "Wilderness parcel", null, ParcelPaymentFixture.Now);
        Assert.Equal(11, quote.Order.Amount);
        var result = host.Parcels.Confirm(RuntimeFixture.As(buyer), quote.Id, ParcelPaymentFixture.Now);
        Assert.True(result.Status == JournalParcelStatus.Completed, result.ToString());
        Assert.Equal(9, InventoryPaymentFixture.Value(buyer.Player));
        Assert.Equal(4, parcels.Find(selection.Id).Area);
        Assert.Equal(OperationOutcome.Completed, parcels.JournalReceipt(quote.Id)!.Outcome);

        var addition = new TerritoryLandSelection { Id = RuntimeFixture.Id(), ParcelId = selection.Id, OwnerKind = "player",
            OwnerId = owner.Id, Plots = [ParcelSubplot.Between(102, 100, 102, 101)] };
        var stale = host.Parcels.PreviewLand(RuntimeFixture.As(buyer), JournalLandKind.Expansion, addition, "", null, ParcelPaymentFixture.Now);
        expansion.FixedCurrencyFee++;
        Assert.ThrowsAny<Exception>(() => host.Parcels.Confirm(RuntimeFixture.As(buyer), stale.Id, ParcelPaymentFixture.Now));
        Assert.Equal(9, InventoryPaymentFixture.Value(buyer.Player));
        var fresh = host.Parcels.PreviewLand(RuntimeFixture.As(buyer), JournalLandKind.Expansion, addition, "", null, ParcelPaymentFixture.Now);
        result = host.Parcels.Confirm(RuntimeFixture.As(buyer), fresh.Id, ParcelPaymentFixture.Now);
        Assert.True(result.Status == JournalParcelStatus.Completed, result.ToString());
        Assert.Equal(3, InventoryPaymentFixture.Value(buyer.Player));
        var parcel = parcels.Find(selection.Id);
        Assert.Equal(owner.Id, parcel.OwnerId); Assert.Equal(6, parcel.Area);
        Assert.Equal(fresh.Id, Assert.Single(parcel.BoundaryHistory).TransactionId);
        Assert.Equal(OperationOutcome.Completed, parcels.JournalReceipt(fresh.Id)!.Outcome);
        await World.SaveNow();
    }
}
