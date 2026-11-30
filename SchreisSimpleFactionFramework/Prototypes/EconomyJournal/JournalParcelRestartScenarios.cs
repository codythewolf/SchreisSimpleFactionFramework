using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Server;
using Vintagestory.Server;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class ParcelJournalSeed : IDisposable
{
    internal static string Root => Path.Combine(AppContext.BaseDirectory, "JournalParcelSeeds");
    internal Dictionary<string, byte[]> InventoryReceipts { get; } = new(StringComparer.OrdinalIgnoreCase);
    public ParcelJournalSeed() { Directory.CreateDirectory(Root); Clear(); }
    private static void Clear()
    {
        string root = Path.GetFullPath(Root) + Path.DirectorySeparatorChar;
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        { if (!Path.GetFullPath(file).StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unsafe fixture path."); File.Delete(file); }
    }
    public void Dispose() => Clear();
}
[AtlasDataFiles("JournalParcelSeeds")]
[TestCaseOrderer("EconomyJournalPrototype.StageOrderer", "EconomyJournal.Prototype.Tests")]
public sealed class JournalParcelRestartScenarios(ParcelJournalSeed seed) : AtlasScenarioBase, IClassFixture<ParcelJournalSeed>
{
    private static string root = "", parcelId = "", buyerUid = "", sellerUid = "", world = "", recoveryAudit = "";
    private void RestoreFiles()
    {
        Assert.Equal(world, World.Api.WorldManager.SaveGame.SavegameIdentifier);
        Assert.NotEmpty(seed.InventoryReceipts);
        string directory = World.Api.GetOrCreateDataPath("FactionFrameworkJournalInventory");
        foreach (var receipt in seed.InventoryReceipts)
        {
            string target = Path.Combine(directory, receipt.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, receipt.Value);
        }
    }
    private async Task Save(params ITestPlayer[] players)
    {
        foreach (var player in players) player.Player.Disconnect(); await World.Until(() => players.All(p => !p.IsConnected)); await World.Ticks(3); await World.SaveNow();
        var server = (ServerMain)World.Api.World; await World.Until(() => !server.PlayerDataManager.playerDataDirty && !server.PlayerDataManager.playerGroupsDirty, timeoutTicks: 3000);
        string inventory = World.Api.GetOrCreateDataPath("FactionFrameworkJournalInventory");
        var receipts = Directory.EnumerateFiles(inventory, "*.json", SearchOption.AllDirectories).ToArray();
        Assert.NotEmpty(receipts);
        seed.InventoryReceipts.Clear();
        foreach (string file in receipts)
            seed.InventoryReceipts.Add(Path.GetRelativePath(inventory, file), File.ReadAllBytes(file));

        string playersSource = World.Api.GetOrCreateDataPath("Playerdata");
        foreach (string file in Directory.EnumerateFiles(playersSource, "*.json", SearchOption.AllDirectories))
        {
            string target = Path.Combine(ParcelJournalSeed.Root, "Playerdata", Path.GetRelativePath(playersSource, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, true);
        }
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S01_SaveAppliedOwnershipBeforeFinancialObservation()
    {
        var buyer = await World.JoinPlayer("JsRestartBuyer"); var seller = await World.JoinPlayer("JsRestartSeller"); buyerUid = buyer.Player.PlayerUID; sellerUid = seller.Player.PlayerUID;
        InventoryPaymentFixture.Hold(World.Api, buyer.Player, 1); InventoryPaymentFixture.Hold(World.Api, seller.Player, 0); world = World.Api.WorldManager.SaveGame.SavegameIdentifier;
        var parcels = ParcelPaymentFixture.Parcels(World.Api); using var host = ParcelPaymentFixture.Host(World.Api, parcels); var land = ParcelPaymentFixture.List(parcels, seller); parcelId = land.Id;
        host.RegisterParcelCommands(_ => null);
        string confirmation = await JournalParcelCommandScenarios.Quote(buyer, $"/parcel buy {parcelId}", "buy", "Purchase preview");
        root = confirmation.Split(' ')[^1];
        host.Parcels!.Stage = phase => { if (phase == "domain-receipt") throw new IOException("controlled stop before financial observation"); };
        await JournalEconomyCommandScenarios.Say(buyer, confirmation, "awaiting settlement or recovery");
        Assert.Equal(buyerUid, parcels.Find(parcelId).OwnerId);
        Assert.Equal(19, InventoryPaymentFixture.Value(buyer.Player)); Assert.Null(host.Read().Ledger(ParcelPaymentFixture.Personal(seller))); await Save(buyer, seller);
    }
    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S02_BothPlayersOfflineStillAllowsProvenSaleToPaySeller()
    {
        RestoreFiles(); Assert.Equal(world, World.Api.WorldManager.SaveGame.SavegameIdentifier); Assert.Empty(World.Api.Server.Players);
        var parcels = ParcelPaymentFixture.Parcels(World.Api);
        using var host = ParcelPaymentFixture.Host(World.Api, parcels, tickMilliseconds: 60000);
        host.RegisterEconomyCommands(_ => null);
        var admin = await World.JoinPlayer("JsRestartAdmin");
        World.Api.Permissions.SetRole(admin.Player, "admin");
        Assert.Equal(13, host.Read().Transaction(root)!.Currencies["coins"].AvailableHeld);
        await JournalEconomyCommandScenarios.Say(admin, $"/ledger recover {root} \"Recover the proven offline sale\"", "Parcel transaction is settled");
        recoveryAudit = host.ReadAudit(history => history.Single(commit => commit.Events.Any(e => e.Payload is LedgerRecoveryRequested)).Receipt.TransactionId);
        Assert.Equal(13, host.Read().Balance(host.Read().Ledger(new Party(PartyKind.Player, sellerUid))!.Id, "coins"));
        var claim = Assert.Single(World.Api.World.Claims.All); Assert.True(claim.PermittedPlayerUids.ContainsKey(buyerUid)); Assert.False(claim.PermittedPlayerUids.ContainsKey(sellerUid));
        var buyer = await World.JoinPlayer("JsRestartBuyer"); var seller = await World.JoinPlayer("JsRestartSeller"); Assert.Equal(buyerUid, buyer.Player.PlayerUID); Assert.Equal(19, InventoryPaymentFixture.Value(buyer.Player));
        World.Api.Permissions.SetRole(buyer.Player, "suplayer");
        World.Api.Permissions.SetRole(seller.Player, "suplayer");
        World.Api.Permissions.DenyPrivilege(buyer.Player.PlayerUID, Privilege.controlserver);
        World.Api.Permissions.DenyPrivilege(seller.Player.PlayerUID, Privilege.controlserver);
        string receipt = await JournalEconomyCommandScenarios.Say(seller, "/currency ledger " + root, "Payout: paid");
        Assert.Contains(parcelId, receipt);
        string history = await JournalEconomyCommandScenarios.Say(seller, "/ledger history me", root);
        Assert.Contains("+13", history);
        string destination = host.Read().Ledger(ParcelPaymentFixture.Personal(seller))!.Id;
        await JournalEconomyCommandScenarios.Say(buyer, "/ledger history " + destination, "direct permission");
        // Transfer the land later; the prior ownership receipt remains valid.
        var land = parcels.Find(parcelId); var taxes = parcels.PreviewTaxTransfer(parcelId, "player", sellerUid);
        ParcelPaymentFixture.Good(parcels.TransferOwnership(parcelId, ParcelService.Fingerprint(land), "player", sellerUid, sellerUid, buyerUid, taxes.Stamp));
        Assert.Equal(JournalParcelStatus.Completed, host.Parcels!.Resume(RuntimeFixture.As(buyer), root, ParcelPaymentFixture.Now).Status); await Save(buyer, seller, admin);
    }
    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S03_LaterOwnerDoesNotInvalidateReceiptOrRepeatSaleAfterSecondRestart()
    {
        RestoreFiles(); var parcels = ParcelPaymentFixture.Parcels(World.Api); using var host = ParcelPaymentFixture.Host(World.Api, parcels);
        var buyer = await World.JoinPlayer("JsRestartBuyer"); var seller = await World.JoinPlayer("JsRestartSeller"); Assert.Equal(sellerUid, parcels.Find(parcelId).OwnerId);
        host.RegisterParcelCommands(_ => null);
        host.RegisterEconomyCommands(_ => null);
        var admin = await World.JoinPlayer("JsRestartAdmin");
        World.Api.Permissions.SetRole(admin.Player, "admin");
        await JournalEconomyCommandScenarios.Say(admin, "/ledger transaction " + recoveryAudit, "Recover the proven offline sale");
        await JournalEconomyCommandScenarios.Say(seller, "/currency ledger", "Payout: paid");
        long sequence = host.Read().Sequence;
        await JournalEconomyCommandScenarios.Say(buyer, "/parcel buy confirm " + root, "transaction completed");
        Assert.Equal(sequence, host.Read().Sequence); Assert.Equal(19, InventoryPaymentFixture.Value(buyer.Player)); Assert.Equal(13, host.Read().Balance(host.Read().Ledger(new Party(PartyKind.Player, sellerUid))!.Id, "coins"));
        Assert.Single(parcels.Find(parcelId).OwnershipHistory, e => e.TransactionId == root); await Save(buyer, seller, admin);
    }
}
