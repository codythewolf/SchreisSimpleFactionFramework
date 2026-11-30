using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.Server;
using Xunit;
using static EconomyJournalPrototype.JournalEconomyCommandScenarios;

namespace EconomyJournalPrototype;

internal sealed record PackagedBackupRehearsalSeed(string DataDirectory, string SaveFile, string World, string Creditor,
    string Bill, string Coffer, int CofferX, int CofferY, int CofferZ, string Owner, int CarriedGears,
    IReadOnlyDictionary<string, long> Balances, string ArchivedPayment, JournalArchiveLocation Archive);

[AtlasWorld(SaveFile = "PackagedBackupRestoreSeed/data/Saves/atlas.vcdbs")]
[AtlasDataFiles("PackagedBackupRestoreSeed/data")]
[TestCaseOrderer("EconomyJournalPrototype.StageOrderer", "EconomyJournal.Prototype.Tests")]
public sealed class PackagedBackupRestoreScenarios : AtlasScenarioBase
{
    private const string Currency = "gears";
    private ICoreServerAPI Api => World.Api;

    [AtlasScenario(TimeoutMs = 120000)]
    public async Task S01_RestoreSnapshotAndDeliverTheHeldPayout()
    {
        var seed = ReadSeed();
        var host = VerifyRestoredJournal(seed);
        AssertHeldPayout(host, seed, delivered: false);
        var player = await World.JoinPlayer("Rehearse00");
        Assert.Equal(seed.Owner, player.Player.PlayerUID);
        var pos = new BlockPos(seed.CofferX, seed.CofferY, seed.CofferZ, 0);
        await player.TeleportTo(pos.AddCopy(-1, 0, 0));
        await World.Until(() => Api.World.BlockAccessor.GetBlockEntity(pos) != null, timeoutTicks: 3000);
        var block = Assert.IsType<BlockEntityEconomyCoffer>(Api.World.BlockAccessor.GetBlockEntity(pos));
        Assert.Equal(seed.Coffer, block.CofferId);
        int carried = InventoryPaymentFixture.Slots(player.Player)
            .Where(slot => slot.Itemstack?.Collectible.Code.ToString() == "game:gear-rusty").Sum(slot => slot.StackSize);
        Assert.Equal(seed.CarriedGears, carried);
        using var capture = new EconomyBenchmarkScenarios.ViewCapture(Api);
        host.Coffers!.OpenCoffer(player.Player, pos, block.CofferId);
        Assert.False(capture.View(player).Close);

        await Say(player, $"/ledger freeze faction:{seed.Creditor} false \"Deliver restored payout\"", "unfrozen");
        await World.Until(() => host.Read().Transaction(seed.Bill)!.Currencies[Currency].Delivered == 3, timeoutTicks: 3000);
        AssertHeldPayout(host, seed, delivered: true);
        player.Player.Disconnect();
        await World.Until(() => !player.IsConnected);
        await World.SaveNow();
        Assert.True(host.BillingNativeSave!.Published(host.Read().Transaction(seed.Bill)!.LastSequence));
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S02_RestartTheRestoredWorldAndVerifyOnePayout()
    {
        var seed = ReadSeed();
        var host = VerifyRestoredJournal(seed);
        AssertHeldPayout(host, seed, delivered: true);
        Console.WriteLine($"Restored {seed.World}. Verified {seed.Balances.Count} player balances, Coffer {seed.Coffer}, archive {seed.ArchivedPayment}, and one delivery of 3 gears for {seed.Bill}.");
    }

    private PackagedBackupRehearsalSeed ReadSeed() => JsonSerializer.Deserialize<PackagedBackupRehearsalSeed>(
        File.ReadAllText(Path.Combine(Api.GetOrCreateDataPath("."), "backup-rehearsal.json")))!;

    private JournalRuntime VerifyRestoredJournal(PackagedBackupRehearsalSeed seed)
    {
        var backend = Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
        Assert.True(backend.StartupJournal is { IsReady: true }, backend.JournalStartupError);
        var host = backend.StartupJournal!;
        Assert.Equal(seed.World, host.Read().WorldId);
        Assert.Null(Environment.GetEnvironmentVariable(FactionFrameworkModSystem.BackendVariable));
        string data = Path.GetDirectoryName(Api.GetOrCreateDataPath("ModConfig"))!;
        Assert.NotEqual(seed.DataDirectory, data);
        string worldPath = ((ServerMain)Api.World).Config.WorldConfig.SaveFileLocation;
        Assert.Equal(Path.Combine(data, "Saves", "atlas.vcdbs"), worldPath);
        var view = host.Read();
        string Ledger(string uid) => view.Ledger(new Party(PartyKind.Player, uid))!.Id;
        foreach (var (uid, balance) in seed.Balances)
            Assert.Equal(balance, view.Balance(Ledger(uid), Currency));
        var coffer = Assert.IsType<JournalCofferDefinition>(view.Coffer(seed.Coffer));
        Assert.Equal(Ledger(seed.Owner), coffer.Ledger);
        Assert.Equal(Currency, coffer.Currency);
        Assert.False(coffer.Invalidated);

        var archive = new JournalArchives(seed.World, JournalArchiveFiles.ForWorld(Api)).Read(seed.Archive);
        var archivedFunding = Assert.Single(archive.Commits, row => row.Commit.Request.TransactionId == seed.ArchivedPayment
            && row.Commit.Events.Any(entry => entry.Payload is FundingCommitted)).Commit;
        var fundingFromHistory = host.ReadAudit(history => Assert.Single(history, commit => commit.Request.Action == "ledger.payment-attempt"), seed.ArchivedPayment);
        Assert.Equal(archivedFunding.Receipt, fundingFromHistory.Receipt);
        Assert.Equal(1, view.Transaction(seed.ArchivedPayment)!.Currencies[Currency].Delivered);
        return host;
    }

    private static void AssertHeldPayout(JournalRuntime host, PackagedBackupRehearsalSeed seed, bool delivered)
    {
        var view = host.Read();
        var factionLedger = view.Ledger(new Party(PartyKind.Faction, seed.Creditor))!;
        var progress = view.Transaction(seed.Bill)!.Currencies[Currency];
        Assert.Equal(3, progress.Collected);
        Assert.Equal(delivered ? 3 : 0, progress.Delivered);
        Assert.Equal(delivered ? 0 : 3, progress.AvailableHeld);
        Assert.Equal(delivered ? 3 : 0, view.Balance(factionLedger.Id, Currency));
        Assert.Equal(!delivered, factionLedger.Frozen);
        Assert.Equal(delivered ? 1 : 0, host.ReadAudit(
            history => history.SelectMany(commit => commit.Events).Count(entry => entry.Payload is HeldDelivered), seed.Bill));
    }
}
