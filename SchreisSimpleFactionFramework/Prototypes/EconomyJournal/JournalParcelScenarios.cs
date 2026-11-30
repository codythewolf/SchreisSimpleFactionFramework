using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;

namespace EconomyJournalPrototype;

internal static class ParcelPaymentFixture
{
    internal static DateTimeOffset Now => DateTimeOffset.UtcNow;
    internal static ParcelService Parcels(ICoreServerAPI api)
    { var parcels = new ParcelService(api); parcels.Load(); Assert.True(parcels.IsLoaded, parcels.LoadError); return parcels; }
    internal static JournalRuntime Host(ICoreServerAPI api, ParcelService parcels, IJournalInventoryFiles? files = null,
        System.Func<string, FactionRecord?>? factions = null, int tickMilliseconds = 100)
    {
        var host = new JournalRuntime(api, RuntimeFixture.Catalogue, factions ?? (_ => null),
            new(AllowFreshInitialization: true, TickMilliseconds: tickMilliseconds, AutomaticArchives: false, InventoryAdapters: true, ParcelAdapters: true),
            inventoryFiles: files, parcelService: parcels);
        host.Load(); Assert.True(host.IsReady, host.LoadError?.ToString()); return host;
    }
    internal static ParcelRecord List(ParcelService parcels, ITestPlayer seller, long price = 13)
    {
        string id = RuntimeFixture.Id(); Good(parcels.Register(id, "Journal sale", 0, [ParcelSubplot.Between(100, 100, 101, 101)], seller.Player.PlayerUID));
        var parcel = parcels.Find(id); var taxes = parcels.PreviewTaxTransfer(id, "player", seller.Player.PlayerUID);
        Good(parcels.TransferOwnership(id, ParcelService.Fingerprint(parcel), "player", seller.Player.PlayerUID, seller.Player.PlayerUID, seller.Player.PlayerUID, taxes.Stamp));
        Good(parcels.SetSale(RuntimeFixture.As(seller), id, new() { Id = RuntimeFixture.Id(), SellerUid = seller.Player.PlayerUID, SellerKind = "player", Price = new() { CurrencyId = "coins", BaseUnits = price } }));
        return parcels.Find(id);
    }
    internal static void Good(FactionOperationResult result) => Assert.True(result.Succeeded, result.Message);
    internal static Party Personal(ITestPlayer player) => new(PartyKind.Player, player.Player.PlayerUID);
}

public sealed class JournalParcelScenarios : AtlasScenarioBase
{
    private async Task<ITestPlayer> Player(string name, int gold = 0)
    {
        var player = await World.JoinPlayer(name); World.Api.Permissions.SetRole(player.Player, "suplayer");
        World.Api.Permissions.RevokePrivilege(player.Player.PlayerUID, Privilege.controlserver, false); World.Api.Permissions.DenyPrivilege(player.Player.PlayerUID, Privilege.controlserver);
        InventoryPaymentFixture.Hold(World.Api, player.Player, gold); return player;
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task InventorySaleChangesNativeOwnerAndCreditsOfflineSellerOnce()
    {
        var buyer = await Player("JsBuyer", 1); var seller = await Player("JsSeller"); var parcels = ParcelPaymentFixture.Parcels(World.Api); using var host = ParcelPaymentFixture.Host(World.Api, parcels);
        var land = ParcelPaymentFixture.List(parcels, seller); var quote = host.Parcels!.Preview(RuntimeFixture.As(buyer), land.Id, ParcelPaymentFixture.Personal(buyer), null, ParcelPaymentFixture.Now);
        seller.Player.Disconnect(); await World.Until(() => !seller.IsConnected);
        var result = host.Parcels.Confirm(RuntimeFixture.As(buyer), quote.Id, ParcelPaymentFixture.Now); Assert.True(result.Status == JournalParcelStatus.Completed, result.ToString());
        Assert.Equal(19, InventoryPaymentFixture.Value(buyer.Player)); var target = host.Read().Ledger(ParcelPaymentFixture.Personal(seller))!; Assert.Equal(13, host.Read().Balance(target.Id, "coins"));
        var after = parcels.Find(land.Id); Assert.Equal(buyer.Player.PlayerUID, after.OwnerId); Assert.Null(after.SaleOffer); Assert.Empty(parcels.Credits());
        var claim = Assert.Single(World.Api.World.Claims.All); Assert.True(claim.PermittedPlayerUids.ContainsKey(buyer.Player.PlayerUID)); Assert.False(claim.PermittedPlayerUids.ContainsKey(seller.Player.PlayerUID));
        long sequence = host.Read().Sequence; Assert.Equal(JournalParcelStatus.Completed, host.Parcels.Confirm(RuntimeFixture.As(buyer), quote.Id, ParcelPaymentFixture.Now).Status); Assert.Equal(sequence, host.Read().Sequence);
        Assert.Single(after.OwnershipHistory, h => h.TransactionId == quote.Id); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task WholeCoinReservationBindsChangeAndConcurrentSpendingCannotConsumeReservedCoins()
    {
        var buyer = await Player("JsReserve"); var seller = await Player("JsReserveSeller"); var other = await Player("JsOther"); var parcels = ParcelPaymentFixture.Parcels(World.Api); using var host = ParcelPaymentFixture.Host(World.Api, parcels);
        var land = ParcelPaymentFixture.List(parcels, seller); string source = RuntimeFixture.Register(host, ParcelPaymentFixture.Personal(buyer)); RuntimeFixture.Issue(host, source, "3", 1); RuntimeFixture.Issue(host, source, "2", 1);
        string target = RuntimeFixture.Register(host, ParcelPaymentFixture.Personal(other)); var quote = host.Parcels!.Preview(RuntimeFixture.As(buyer), land.Id, ParcelPaymentFixture.Personal(buyer), source, ParcelPaymentFixture.Now);
        host.Parcels.Stage = phase => { if (phase == "domain-receipt") throw new IOException("stop after ownership commit"); };
        Assert.Equal(JournalParcelStatus.Reserved, host.Parcels.Confirm(RuntimeFixture.As(buyer), quote.Id, ParcelPaymentFixture.Now).Status);
        var transaction = host.Read().Transaction(quote.Id)!; Assert.Equal(19, transaction.Reservation!.Change!["coins"]); Assert.Equal(0, transaction.Currencies["coins"].Collected); Assert.Equal(40, host.Read().Balance(source, "coins"));
        Assert.False(host.Ledgers.Pay(RuntimeFixture.As(buyer), RuntimeFixture.Id(), RuntimeFixture.Id(), source, target, "coins", 9, ParcelPaymentFixture.Now).Paid);
        Assert.True(host.Ledgers.Pay(RuntimeFixture.As(buyer), RuntimeFixture.Id(), RuntimeFixture.Id(), source, target, "coins", 5, ParcelPaymentFixture.Now).Paid);
        host.Parcels.Stage = null; var settled = host.Parcels.Resume(RuntimeFixture.As(buyer), quote.Id, ParcelPaymentFixture.Now); Assert.True(settled.Status == JournalParcelStatus.Completed, settled.ToString());
        Assert.Equal(22, host.Read().Balance(source, "coins")); Assert.Equal(5, host.Read().Balance(target, "coins")); Assert.Equal(13, host.Read().Balance(host.Read().Ledger(ParcelPaymentFixture.Personal(seller))!.Id, "coins"));
        Assert.Equal(buyer.Player.PlayerUID, parcels.Find(land.Id).OwnerId); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ChangedListingOrCallerRejectsBeforeFunding()
    {
        var buyer = await Player("JsStale", 1); var seller = await Player("JsStaleSeller"); var outsider = await Player("JsIntruder"); var parcels = ParcelPaymentFixture.Parcels(World.Api); using var host = ParcelPaymentFixture.Host(World.Api, parcels);
        var land = ParcelPaymentFixture.List(parcels, seller); var quote = host.Parcels!.Preview(RuntimeFixture.As(buyer), land.Id, ParcelPaymentFixture.Personal(buyer), null, ParcelPaymentFixture.Now);
        Assert.ThrowsAny<Exception>(() => host.Parcels.Confirm(RuntimeFixture.As(outsider), quote.Id, ParcelPaymentFixture.Now));
        ParcelPaymentFixture.Good(parcels.SetSale(RuntimeFixture.As(seller), land.Id, null));
        Assert.ThrowsAny<Exception>(() => host.Parcels.Confirm(RuntimeFixture.As(buyer), quote.Id, ParcelPaymentFixture.Now)); Assert.Null(host.Read().Transaction(quote.Id));
        Assert.Equal(32, InventoryPaymentFixture.Value(buyer.Player)); Assert.Equal(seller.Player.PlayerUID, parcels.Find(land.Id).OwnerId); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task FrozenSellerRetainsFundedProceedsUntilDeliveryCanRetry()
    {
        var buyer = await Player("JsFrozen", 1); var seller = await Player("JsFrozenSeller"); var parcels = ParcelPaymentFixture.Parcels(World.Api); using var host = ParcelPaymentFixture.Host(World.Api, parcels);
        var administrator = await World.JoinPlayer("JsFrozenAdmin");
        World.Api.Permissions.SetRole(administrator.Player, "admin");
        host.RegisterEconomyCommands(_ => null);
        var land = ParcelPaymentFixture.List(parcels, seller); string target = RuntimeFixture.Register(host, ParcelPaymentFixture.Personal(seller)); host.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), target, true, "paused seller", ParcelPaymentFixture.Now);
        var quote = host.Parcels!.Preview(RuntimeFixture.As(buyer), land.Id, ParcelPaymentFixture.Personal(buyer), null, ParcelPaymentFixture.Now);
        Assert.Equal(JournalParcelStatus.Held, host.Parcels.Confirm(RuntimeFixture.As(buyer), quote.Id, ParcelPaymentFixture.Now).Status); Assert.Equal(19, InventoryPaymentFixture.Value(buyer.Player)); Assert.Equal(0, host.Read().Balance(target, "coins"));
        Assert.Equal(buyer.Player.PlayerUID, parcels.Find(land.Id).OwnerId);
        await JournalEconomyCommandScenarios.Say(buyer, "/ledger reconcilepayments", "Administrator privilege required");
        await JournalEconomyCommandScenarios.Say(administrator, "/ledger reconcilepayments", quote.Id);
        Assert.Equal(0, host.Read().Balance(target, "coins"));
        await JournalEconomyCommandScenarios.Say(administrator, $"/ledger freeze {target} false \"The seller can receive funds\"", "unfrozen");
        await JournalEconomyCommandScenarios.Say(administrator, $"/ledger recover {quote.Id} \"Retry the verified sale credit\"", "Parcel transaction is settled");
        Assert.Equal(13, host.Read().Balance(target, "coins"));
        Assert.Equal(19, InventoryPaymentFixture.Value(buyer.Player));
        await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public Task FailedInventorySaleRefundsExistingHeldFunds() => FailedSale(false, false);
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public Task FailedLedgerSaleReleasesReservationWithoutReplacingStoredCoins() => FailedSale(true, false);
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public Task FullRefundInventoryKeepsFundsHeldUntilThereIsRoom() => FailedSale(false, true);
    private async Task FailedSale(bool fromLedger, bool full)
    {
        var buyer = await Player("JsFailed", fromLedger ? 0 : 1); var seller = await Player("JsFailedSeller"); var parcels = ParcelPaymentFixture.Parcels(World.Api); using var host = ParcelPaymentFixture.Host(World.Api, parcels);
        var land = ParcelPaymentFixture.List(parcels, seller); string? source = null; string? template = null;
        if (fromLedger) { source = RuntimeFixture.Register(host, ParcelPaymentFixture.Personal(buyer)); RuntimeFixture.Issue(host, source, "3", 1); template = Assert.Single(host.Read().Account(source, "coins")!.Coins.Values).Template; }
        var quote = host.Parcels!.Preview(RuntimeFixture.As(buyer), land.Id, ParcelPaymentFixture.Personal(buyer), source, ParcelPaymentFixture.Now);
        host.Parcels.Stage = phase => { if (phase == "before-domain") { ParcelPaymentFixture.Good(parcels.SetSale(RuntimeFixture.As(seller), land.Id, null)); if (full) InventoryPaymentFixture.Fill(World.Api, buyer.Player); } };
        var result = host.Parcels.Confirm(RuntimeFixture.As(buyer), quote.Id, ParcelPaymentFixture.Now);
        Assert.Equal(full ? JournalParcelStatus.Held : fromLedger ? JournalParcelStatus.Cancelled : JournalParcelStatus.Refunded, result.Status);
        Assert.Equal(seller.Player.PlayerUID, parcels.Find(land.Id).OwnerId); Assert.Equal(OperationOutcome.NotCompleted, host.Read().Transaction(quote.Id)!.Operation!.Outcome);
        if (full)
        {
            Assert.Equal(13, host.Read().Transaction(quote.Id)!.Currencies["coins"].AvailableHeld); InventoryPaymentFixture.Hold(World.Api, buyer.Player, 0);
            Assert.Equal(JournalParcelStatus.Refunded, host.Parcels.Resume(RuntimeFixture.As(buyer), quote.Id, ParcelPaymentFixture.Now).Status); Assert.Equal(13, InventoryPaymentFixture.Value(buyer.Player));
        }
        else if (fromLedger) { Assert.Equal(32, host.Read().Balance(source!, "coins")); Assert.Equal(template, Assert.Single(host.Read().Account(source!, "coins")!.Coins.Values).Template); }
        else Assert.Equal(32, InventoryPaymentFixture.Value(buyer.Player));
        Assert.Null(host.Read().Ledger(ParcelPaymentFixture.Personal(seller))); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task AppliedInventoryDebitRecoversByRefundingWithoutAttemptingNewOwnership()
    {
        var buyer = await Player("JsDebit", 1); var seller = await Player("JsDebitSeller"); var files = new InventoryEvidenceMemory(); var parcels = ParcelPaymentFixture.Parcels(World.Api); string root, landId;
        using (var host = ParcelPaymentFixture.Host(World.Api, parcels, files))
        {
            var land = ParcelPaymentFixture.List(parcels, seller); landId = land.Id; var quote = host.Parcels!.Preview(RuntimeFixture.As(buyer), land.Id, ParcelPaymentFixture.Personal(buyer), null, ParcelPaymentFixture.Now); root = quote.Id; bool once = true;
            files.AfterWrite = () => { if (once && files.Data.Values.Any(b => JournalInventoryCodec.Decode(b).Stage == JournalInventoryStage.Applied)) { once = false; throw new IOException("stop after buyer debit"); } };
            host.Parcels.Confirm(RuntimeFixture.As(buyer), root, ParcelPaymentFixture.Now); Assert.Equal(19, InventoryPaymentFixture.Value(buyer.Player)); files.AfterWrite = null; await World.SaveNow();
        }
        var restored = ParcelPaymentFixture.Parcels(World.Api); using var reloaded = ParcelPaymentFixture.Host(World.Api, restored, files);
        Assert.Equal(32, InventoryPaymentFixture.Value(buyer.Player)); Assert.Equal(seller.Player.PlayerUID, restored.Find(landId).OwnerId);
        Assert.Equal(JournalParcelStatus.Refunded, reloaded.Parcels!.Resume(RuntimeFixture.As(buyer), root, ParcelPaymentFixture.Now).Status); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task CommittedOwnershipReceiptResumesAfterHostReloadWithoutASecondTransfer()
    {
        var buyer = await Player("JsReceipt"); var seller = await Player("JsReceiptSeller"); var parcels = ParcelPaymentFixture.Parcels(World.Api); string root, landId, source;
        using (var host = ParcelPaymentFixture.Host(World.Api, parcels))
        {
            var land = ParcelPaymentFixture.List(parcels, seller); landId = land.Id; source = RuntimeFixture.Register(host, ParcelPaymentFixture.Personal(buyer)); RuntimeFixture.Issue(host, source, "3", 1);
            var quote = host.Parcels!.Preview(RuntimeFixture.As(buyer), land.Id, ParcelPaymentFixture.Personal(buyer), source, ParcelPaymentFixture.Now); root = quote.Id;
            host.Parcels.Stage = phase => { if (phase == "domain-receipt") throw new IOException("stop before journal observes ownership"); };
            Assert.Equal(JournalParcelStatus.Reserved, host.Parcels.Confirm(RuntimeFixture.As(buyer), root, ParcelPaymentFixture.Now).Status); Assert.Equal(buyer.Player.PlayerUID, parcels.Find(landId).OwnerId); await World.SaveNow();
        }
        var restored = ParcelPaymentFixture.Parcels(World.Api); using var reloaded = ParcelPaymentFixture.Host(World.Api, restored);
        Assert.Equal(19, reloaded.Read().Balance(source, "coins")); Assert.Equal(13, reloaded.Read().Balance(reloaded.Read().Ledger(ParcelPaymentFixture.Personal(seller))!.Id, "coins"));
        Assert.Single(restored.Find(landId).OwnershipHistory, e => e.TransactionId == root); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task AppliedRefundReceiptCompletesAfterReloadWithoutCreditingTwice()
    {
        var buyer = await Player("JsRefundOnce", 1); var seller = await Player("JsRefundSeller"); var files = new InventoryEvidenceMemory(); var parcels = ParcelPaymentFixture.Parcels(World.Api); string root;
        using (var host = ParcelPaymentFixture.Host(World.Api, parcels, files))
        {
            var land = ParcelPaymentFixture.List(parcels, seller); var quote = host.Parcels!.Preview(RuntimeFixture.As(buyer), land.Id, ParcelPaymentFixture.Personal(buyer), null, ParcelPaymentFixture.Now); root = quote.Id;
            host.Parcels.Stage = phase => { if (phase == "before-domain") ParcelPaymentFixture.Good(parcels.SetSale(RuntimeFixture.As(seller), land.Id, null)); };
            bool once = true; files.AfterWrite = () => { if (once && files.Data.Values.Any(b => JournalInventoryCodec.Decode(b) is { Stage: JournalInventoryStage.Applied, Operation.Input.Kind: EvidenceKind.InventoryDelivery })) { once = false; throw new IOException("stop after refund inventory credit"); } };
            host.Parcels.Confirm(RuntimeFixture.As(buyer), root, ParcelPaymentFixture.Now); Assert.Equal(32, InventoryPaymentFixture.Value(buyer.Player)); files.AfterWrite = null; await World.SaveNow();
        }
        using var reloaded = ParcelPaymentFixture.Host(World.Api, ParcelPaymentFixture.Parcels(World.Api), files);
        Assert.Equal(JournalParcelStatus.Refunded, reloaded.Parcels!.Resume(RuntimeFixture.As(buyer), root, ParcelPaymentFixture.Now).Status); Assert.Equal(32, InventoryPaymentFixture.Value(buyer.Player));
        Assert.Equal(13, reloaded.Read().Transaction(root)!.Currencies["coins"].Refunded); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task MissingOwnershipReceiptBlocksStartupWithoutResettingJournalOrReissuingFunds()
    {
        var buyer = await Player("JsMissing", 1); var seller = await Player("JsMissingSeller"); var parcels = ParcelPaymentFixture.Parcels(World.Api);
        using (var host = ParcelPaymentFixture.Host(World.Api, parcels))
        {
            var land = ParcelPaymentFixture.List(parcels, seller); var quote = host.Parcels!.Preview(RuntimeFixture.As(buyer), land.Id, ParcelPaymentFixture.Personal(buyer), null, ParcelPaymentFixture.Now);
            Assert.Equal(JournalParcelStatus.Completed, host.Parcels.Confirm(RuntimeFixture.As(buyer), quote.Id, ParcelPaymentFixture.Now).Status); await World.SaveNow();
        }
        var save = World.Api.WorldManager.SaveGame; var originalRoot = save.GetData(JournalPersistence.RootKey);
        var node = System.Text.Json.Nodes.JsonNode.Parse(save.GetData(ParcelService.DataKey))!; node.AsObject().Remove("JournalTransfers"); save.StoreData(ParcelService.DataKey, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(node));
        var loaded = ParcelPaymentFixture.Parcels(World.Api); using var rejected = new JournalRuntime(World.Api, RuntimeFixture.Catalogue, _ => null,
            new(InventoryAdapters: true, ParcelAdapters: true), parcelService: loaded); rejected.Load();
        Assert.False(rejected.IsReady); Assert.Contains("receipt", rejected.LoadError!.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(originalRoot, save.GetData(JournalPersistence.RootKey)); Assert.Equal(19, InventoryPaymentFixture.Value(buyer.Player));
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task DelegatedLedgerPayRightsAllowFundingButDoNotGrantFactionPurchaseLeadership()
    {
        var buyer = await Player("JsOfficer"); var leader = await Player("JsLeader"); var seller = await Player("JsRankSeller"); var parcels = ParcelPaymentFixture.Parcels(World.Api);
        var faction = new FactionRecord { Id = RuntimeFixture.Id(), Name = "Custom faction", TypeId = "configured-type", LeaderUid = leader.Player.PlayerUID, MemberUids = [buyer.Player.PlayerUID, leader.Player.PlayerUID] };
        faction.RankData = FactionRankData.Create(faction, true); faction.RankData.MemberRankIds[buyer.Player.PlayerUID] = "officer";
        var rank = FactionRanks.Required(faction, FactionRankKind.Officer); rank.Permissions.Clear(); rank.Permissions.Add(FactionPermission.LedgerPay);
        using var host = ParcelPaymentFixture.Host(World.Api, parcels, factions: id => id == faction.Id ? faction : null); var land = ParcelPaymentFixture.List(parcels, seller);
        string source = RuntimeFixture.Register(host, new(PartyKind.Faction, faction.Id)); RuntimeFixture.Issue(host, source, "3", 1);
        Assert.ThrowsAny<Exception>(() => host.Parcels!.Preview(RuntimeFixture.As(buyer), land.Id, new(PartyKind.Faction, faction.Id), source, ParcelPaymentFixture.Now));
        var quote = host.Parcels!.Preview(RuntimeFixture.As(buyer), land.Id, ParcelPaymentFixture.Personal(buyer), source, ParcelPaymentFixture.Now);
        rank.Permissions.Clear(); Assert.ThrowsAny<Exception>(() => host.Parcels.Confirm(RuntimeFixture.As(buyer), quote.Id, ParcelPaymentFixture.Now)); Assert.Equal(32, host.Read().Balance(source, "coins")); await World.SaveNow();
        rank.Permissions.Add(FactionPermission.LedgerPay);
        quote = host.Parcels.Preview(RuntimeFixture.As(buyer), land.Id, ParcelPaymentFixture.Personal(buyer), source, ParcelPaymentFixture.Now);
        Assert.Equal(JournalParcelStatus.Completed, host.Parcels.Confirm(RuntimeFixture.As(buyer), quote.Id, ParcelPaymentFixture.Now).Status); Assert.Equal(19, host.Read().Balance(source, "coins")); await World.SaveNow();
    }
}
