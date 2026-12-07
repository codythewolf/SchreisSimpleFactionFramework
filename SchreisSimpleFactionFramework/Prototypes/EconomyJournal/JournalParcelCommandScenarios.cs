using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;
using static EconomyJournalPrototype.JournalEconomyCommandScenarios;

namespace EconomyJournalPrototype;

public sealed class JournalParcelCommandScenarios : AtlasScenarioBase
{
    private async Task<ITestPlayer> Join(string name, bool admin = false)
    {
        var player = await World.JoinPlayer(name);
        World.Api.Permissions.SetRole(player.Player, admin ? "admin" : "suplayer");
        if (!admin) World.Api.Permissions.DenyPrivilege(player.Player.PlayerUID, Privilege.controlserver);
        Assert.Equal(admin, player.Player.HasPrivilege(Privilege.controlserver));
        InventoryPaymentFixture.Hold(World.Api, player.Player, 0);
        return player;
    }

    internal static async Task<string> Quote(ITestPlayer player, string command, string operation, string expected)
    {
        string text = await Say(player, command, expected);
        return Assert.Single(text.Split('\n'), line => line.StartsWith($"/parcel {operation} confirm ", StringComparison.Ordinal)).Trim();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task SaleAndUnownedOfferChatSettleOfflineSellerAndMixedAcquisition()
    {
        var buyer = await Join("JParcelBuyer");
        var seller = await Join("JParcelSeller");
        var admin = await Join("JParcelAdmin", admin: true);
        var parcels = ParcelPaymentFixture.Parcels(World.Api);
        using var host = ParcelPaymentFixture.Host(World.Api, parcels);
        host.RegisterParcelCommands(_ => null);
        var land = ParcelPaymentFixture.List(parcels, seller);
        await Say(seller, "/parcel sale \"Journal sale\" cancel", "cancel");
        await Say(buyer, "/parcel sale \"Journal sale\" coins 13", "Only the player owner");
        await Say(seller, "/parcel sale \"Journal sale\" coins 13", "For sale");
        await Say(buyer, "/parcel sale list", "For sale");
        InventoryPaymentFixture.Hold(World.Api, buyer.Player, 1);
        string sale = await Quote(buyer, "/parcel buy \"Journal sale\" inventory", "buy", "Deduct value");
        await Say(seller, sale, "another buyer");
        Assert.Equal(32, InventoryPaymentFixture.Value(buyer.Player));
        seller.Player.Disconnect();
        await World.Until(() => !seller.IsConnected);
        await Say(buyer, sale, "transaction completed");
        Assert.Equal(buyer.Player.PlayerUID, parcels.Find(land.Id).OwnerId);
        Assert.Equal(19, InventoryPaymentFixture.Value(buyer.Player));
        var sellerLedger = host.Read().Ledger(ParcelPaymentFixture.Personal(seller))!;
        Assert.Equal(13, host.Read().Balance(sellerLedger.Id, "coins"));
        Assert.Empty(parcels.Credits());

        string unowned = RuntimeFixture.Id();
        ParcelPaymentFixture.Good(parcels.Register(unowned, "Vacant Lot", 0, [ParcelSubplot.Between(110, 100, 111, 101)], "server"));
        await Say(buyer, "/parcel offer \"Vacant Lot\" price coins 9", "Only server administrators");
        await Say(admin, "/parcel offer \"Vacant Lot\" price coins 9", "Currency cost");
        await Say(admin, "/parcel offer \"Vacant Lot\" requirement game:stick 1 consume", "game:stick");
        await Say(admin, "/parcel offer \"Vacant Lot\" enable true", "Offer: enabled");
        await Say(buyer, "/parcel offer \"Vacant Lot\" info", "Offer: enabled");
        var slot = InventoryPaymentFixture.Slots(buyer.Player).First(s => s.Empty);
        slot.Itemstack = new(World.Api.World.GetItem(new AssetLocation("game:stick")), 1);
        slot.MarkDirty();
        string ledger = RuntimeFixture.Register(host, ParcelPaymentFixture.Personal(buyer));
        RuntimeFixture.Issue(host, ledger, "2", 2);
        string acquire = await Quote(buyer, "/parcel buy \"Vacant Lot\" ledger me", "buy", "game:stick");
        await Say(buyer, acquire, "transaction completed");
        Assert.Equal(buyer.Player.PlayerUID, parcels.Find(unowned).OwnerId);
        Assert.Equal(7, host.Read().Balance(ledger, "coins"));
        Assert.Equal(13, host.Read().Balance(sellerLedger.Id, "coins"));
        Assert.Equal(19, InventoryPaymentFixture.Value(buyer.Player));
        Assert.True(slot.Empty);
        Assert.Equal(2, host.Read().Transaction(acquire.Split(' ')[^1])!.Terms.Debits!.Value.Length);
        long sequence = host.Read().Sequence;
        await Say(buyer, acquire, "transaction completed");
        Assert.Equal(sequence, host.Read().Sequence);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task NamedBuyConfirmsOneQuoteAcrossListingsAndOffersWithoutChangingPaymentTerms()
    {
        var buyer = await Join("NamedBuyBuyer");
        var seller = await Join("NamedBuySeller");
        var parcels = ParcelPaymentFixture.Parcels(World.Api);
        using var host = ParcelPaymentFixture.Host(World.Api, parcels);
        host.RegisterParcelCommands(_ => null);
        var listing = ParcelPaymentFixture.List(parcels, seller);
        string lot = RuntimeFixture.Id();
        ParcelPaymentFixture.Good(parcels.Register(lot, "Vacant Lot", 0, [ParcelSubplot.Between(110, 100, 111, 101)], "server"));
        ParcelPaymentFixture.Good(parcels.EditPurchaseOffer(lot, offer =>
        {
            offer.Enabled = offer.PriceConfigured = true;
            offer.Cost = new() { CurrencyId = "coins", BaseUnits = 9 };
            offer.Requirements = [new() { ItemCode = "game:stick", Quantity = 1, Consume = true }];
        }));
        string ledger = RuntimeFixture.Register(host, ParcelPaymentFixture.Personal(buyer));
        RuntimeFixture.Issue(host, ledger, "2", 2);
        InventoryPaymentFixture.Hold(World.Api, buyer.Player, 1);
        var stick = InventoryPaymentFixture.Slots(buyer.Player).First(s => s.Empty);
        stick.Itemstack = new(World.Api.World.GetItem(new AssetLocation("game:stick")), 1);
        stick.MarkDirty();

        string Full(string text) => Assert.Single(text.Split('\n'), line => line.StartsWith("/parcel buy confirm ", StringComparison.Ordinal));
        string Code(string text) => ParcelBuyConfirmation.Code(Full(text).Split(' ')[^1]);
        string Named(string name, string text) => $"/parcel buy confirm \"{name}\" {Code(text)}";

        var caller = RuntimeFixture.As(buyer);
        var utc = DateTimeOffset.UtcNow;
        var expired = host.Parcels!.Preview(caller, listing.Id, ParcelPaymentFixture.Personal(buyer), null, utc);
        Assert.Throws<InvalidOperationException>(() => host.Parcels.ConfirmBuy(caller, listing.Name,
            ParcelBuyConfirmation.Code(expired.Id), utc.AddSeconds(60)));
        Assert.Null(host.Read().Transaction(expired.Id));
        var before = host.Read().Sequence;

        string sale = await Say(buyer, "/parcel buy \"Journal sale\"", "Deduct value");
        string offer = await Say(buyer, "/parcel buy \"Vacant Lot\" ledger me", "Ledger owner: NamedBuyBuyer (personal)");
        Assert.Contains(Named("Vacant Lot", offer), offer);
        Assert.Contains("Carried item requirements: 1 x game:stick (consumed)", offer);
        await Say(buyer, Full(sale), "preview is missing");
        await Say(buyer, Named("Journal sale", sale), "must match");
        await Say(seller, Named("Vacant Lot", offer), "preview missing");
        await Say(buyer, Named("Journal sale", offer), "must match");
        sale = await Say(buyer, "/parcel buy \"Journal sale\" inventory", "Deduct value");
        await Say(buyer, Full(offer), "preview is missing");
        Assert.Equal(before, host.Read().Sequence);
        Assert.Equal(16, host.Read().Balance(ledger, "coins"));

        var hotbar = buyer.Player.InventoryManager.ActiveHotbarSlot;
        hotbar.Itemstack = new(World.Api.World.GetItem(new AssetLocation("game:gear-rusty")), 13);
        hotbar.MarkDirty();
        await Say(buyer, Named("Journal sale", sale), "deduction or change differs");
        Assert.Equal(before, host.Read().Sequence);
        Assert.Equal(13, InventoryPaymentFixture.Value(buyer.Player));
        Assert.Equal(seller.Player.PlayerUID, parcels.Find(listing.Id).OwnerId);

        offer = await Say(buyer, "/parcel buy \"Vacant Lot\" ledger me", "Purchase preview");
        ParcelPaymentFixture.Good(parcels.EditPurchaseOffer(lot, current => current.Cost!.BaseUnits = 10));
        await Say(buyer, Named("Vacant Lot", offer), "changed after preview");
        Assert.Equal(before, host.Read().Sequence);
        Assert.Equal(16, host.Read().Balance(ledger, "coins"));
        Assert.False(stick.Empty);
        offer = await Say(buyer, "/parcel buy \"Vacant Lot\" ledger me", "Purchase preview");
        await Say(buyer, Named("Vacant Lot", offer), "transaction completed");
        Assert.Equal(buyer.Player.PlayerUID, parcels.Find(lot).OwnerId);
        Assert.Equal(6, host.Read().Balance(ledger, "coins"));
        Assert.True(stick.Empty);
        Assert.Equal(13, InventoryPaymentFixture.Value(buyer.Player));
        long committed = host.Read().Sequence;
        await Say(buyer, Full(offer), "transaction completed");
        Assert.Equal(committed, host.Read().Sequence);

        sale = await Say(buyer, "/parcel buy \"Journal sale\" inventory", "Deduct value");
        await Say(buyer, Named("Journal sale", sale), "transaction completed");
        Assert.Equal(buyer.Player.PlayerUID, parcels.Find(listing.Id).OwnerId);
        string proceeds = host.Read().Ledger(ParcelPaymentFixture.Personal(seller))!.Id;
        Assert.Equal(13, host.Read().Balance(proceeds, "coins"));
        Assert.Equal(6, host.Read().Balance(ledger, "coins"));
        Assert.Equal(0, InventoryPaymentFixture.Value(buyer.Player));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task WildernessAndExpansionChatUseSeparatePoliciesAndFenceStaleAndWrongRouteTokens()
    {
        var buyer = await Join("JLandBuyer");
        var admin = await Join("JLandAdmin", admin: true);
        var parcels = ParcelPaymentFixture.Parcels(World.Api);
        using var host = ParcelPaymentFixture.Host(World.Api, parcels);
        host.RegisterParcelCommands(_ => null);
        await Say(buyer, "/parcel wilderness fees coins 3 2", "Only server administrators");
        await Say(admin, "/parcel wilderness fees coins 3 2", "Pricing: configured");
        await Say(admin, "/parcel wilderness enable true", "Wilderness acquisition: enabled");
        await Say(admin, "/parcel expansion fees coins 2 1", "Pricing: configured");
        await Say(admin, "/parcel expansion enable true", "Parcel expansion: enabled");
        InventoryPaymentFixture.Hold(World.Api, buyer.Player, 1);
        var token = InventoryPaymentFixture.Slots(buyer.Player).First(s => s.Empty);
        token.Itemstack = new(World.Api.World.GetItem(new AssetLocation("game:gear-rusty")), 1);
        token.MarkDirty();

        await Say(buyer, "/parcel claim new \"Open Range\"", "Temporary parcel");
        await Select(buyer, "claim", 100, 100, 101, 101);
        await Say(buyer, "/parcel claim info", "Area: 4 square blocks");
        Assert.Equal(33, InventoryPaymentFixture.Value(buyer.Player));
        string stale = await Quote(buyer, "/parcel claim preview", "claim", "Deduct value");
        await Say(buyer, "/parcel claim start", "Temporary subplot");
        await Say(buyer, "/parcel claim discard", "discarded");
        await Say(buyer, "/parcel claim confirm", "preview missing");
        await Quote(buyer, "/parcel claim preview", "claim", "Deduct value");
        await Say(buyer, "/parcel claim preview ledger me", "funding ledger has no stored balance");
        await Say(buyer, "/parcel claim confirm", "preview missing");
        string claim = await Quote(buyer, "/parcel claim preview inventory", "claim", "Payment source: carried inventory");
        Assert.Contains("/parcel claim confirm", buyer.Client.ChatLines().SelectMany(line => line.Split('\n')));
        await Say(buyer, stale, "preview missing");
        await Say(buyer, "/parcel buy confirm " + claim.Split(' ')[^1], "parcel operation");
        Assert.Equal(33, InventoryPaymentFixture.Value(buyer.Player));
        await Say(buyer, "/parcel claim confirm", "transaction completed");
        Assert.Equal(21, InventoryPaymentFixture.Value(buyer.Player));
        string parcel = parcels.Find("Open Range").Id;
        Assert.Equal(4, parcels.Find(parcel).Area);
        long claimSequence = host.Read().Sequence;
        await Say(buyer, "/parcel claim confirm", "Begin with /parcel claim new");
        await Say(buyer, claim, "transaction completed");
        Assert.Equal(claimSequence, host.Read().Sequence);
        Assert.Equal(21, InventoryPaymentFixture.Value(buyer.Player));

        await Say(buyer, "/parcel expand select \"Open Range\"", "Selected");
        await Select(buyer, "expand", 102, 100, 102, 101);
        string staleExpansion = await Quote(buyer, "/parcel expand preview", "expand", "Additional area: 2");
        await Say(buyer, "/parcel expand start", "Temporary subplot");
        await Say(buyer, "/parcel expand discard", "discarded");
        await Say(buyer, "/parcel expand confirm", "preview missing");
        await Quote(buyer, "/parcel expand preview", "expand", "Additional area: 2");
        await Say(buyer, "/parcel expand preview ledger me", "funding ledger has no stored balance");
        await Say(buyer, "/parcel expand confirm", "preview missing");
        Assert.Equal(4, parcels.Find(parcel).Area);
        Assert.Equal(21, InventoryPaymentFixture.Value(buyer.Player));

        string ledger = RuntimeFixture.Register(host, ParcelPaymentFixture.Personal(buyer));
        RuntimeFixture.Issue(host, ledger, "2", 1);
        string expansion = await Quote(buyer, "/parcel expand preview ledger me", "expand", "Additional area: 2");
        Assert.Contains("/parcel expand confirm", buyer.Client.ChatLines().SelectMany(line => line.Split('\n')));
        await Say(buyer, staleExpansion, "preview missing");
        await Say(buyer, "/parcel expand confirm", "transaction completed");
        Assert.Equal(6, parcels.Find(parcel).Area);
        Assert.Equal(4, host.Read().Balance(ledger, "coins"));
        Assert.Equal(20, InventoryPaymentFixture.Value(buyer.Player));
        Assert.Equal(OperationOutcome.Completed, parcels.JournalReceipt(expansion.Split(' ')[^1])!.Outcome);
        long sequence = host.Read().Sequence;
        await Say(buyer, "/parcel expand confirm", "Select an owned parcel");
        await Say(buyer, expansion, "transaction completed");
        Assert.Equal(sequence, host.Read().Sequence);
        Assert.Equal(4, host.Read().Balance(ledger, "coins"));
        await World.SaveNow();
    }

    private static async Task Select(ITestPlayer player, string operation, int x1, int z1, int x2, int z2)
    {
        player.Player.Entity.Pos.X = x1 + .5;
        player.Player.Entity.Pos.Z = z1 + .5;
        await Say(player, $"/parcel {operation} start", "Temporary subplot");
        player.Player.Entity.Pos.X = x2 + .5;
        player.Player.Entity.Pos.Z = z2 + .5;
        await Say(player, $"/parcel {operation} end", "Valid");
        await Say(player, $"/parcel {operation} add", "Added");
    }
}
