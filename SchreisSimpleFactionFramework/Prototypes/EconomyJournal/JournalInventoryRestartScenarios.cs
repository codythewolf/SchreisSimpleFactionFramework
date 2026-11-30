using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Vintagestory.Server;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class InventoryProviderSeed : IDisposable
{
    internal static string PathRoot => Path.Combine(AppContext.BaseDirectory, "InventoryProviderSeeds");
    public InventoryProviderSeed() { Directory.CreateDirectory(PathRoot); Clear(); }
    private static void Clear()
    {
        string root = Path.GetFullPath(PathRoot) + Path.DirectorySeparatorChar;
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        { if (!Path.GetFullPath(file).StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unsafe fixture path."); File.Delete(file); }
    }
    public void Dispose() => Clear();
}
[AtlasDataFiles("InventoryProviderSeeds")]
[TestCaseOrderer("EconomyJournalPrototype.StageOrderer", "EconomyJournal.Prototype.Tests")]
public sealed class JournalInventoryRestartScenarios : AtlasScenarioBase, IClassFixture<InventoryProviderSeed>
{
    private static string operation = "", playerUid = "", world = "";
    private void RestoreProviderFiles()
    {
        // Atlas harvests the native world into a new scratch data directory.
        // Carry the real sidecar files explicitly; a normal server keeps its data path.
        string source = Path.Combine(InventoryProviderSeed.PathRoot, "FactionFrameworkJournalInventory");
        Assert.True(Directory.Exists(source));
        foreach (string file in Directory.EnumerateFiles(source, "*.json", SearchOption.AllDirectories))
        {
            string target = Path.Combine(World.Api.GetOrCreateDataPath("FactionFrameworkJournalInventory"), Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target, true);
        }
    }
    private async Task SavePlayerFiles(ITestPlayer player)
    {
        player.Player.Disconnect(); await World.Until(() => !player.IsConnected); await World.Ticks(3); await World.SaveNow();
        var server = (ServerMain)World.Api.World;
        await World.Until(() => !server.PlayerDataManager.playerDataDirty && !server.PlayerDataManager.playerGroupsDirty, timeoutTicks: 3000);
        foreach (string part in new[] { "Playerdata", "FactionFrameworkJournalInventory" })
        {
            string source = World.Api.GetOrCreateDataPath(part);
            foreach (string file in Directory.EnumerateFiles(source, "*.json", SearchOption.AllDirectories))
            { string target = Path.Combine(InventoryProviderSeed.PathRoot, part, Path.GetRelativePath(source, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target, true); }
        }
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S01_SaveSettledFundingWithAnOlderKnownPlayerInventoryImage()
    {
        var player = await World.JoinPlayer("JiRestart"); playerUid = player.Player.PlayerUID; world = World.Api.WorldManager.SaveGame.SavegameIdentifier;
        var slot = player.Player.InventoryManager.ActiveHotbarSlot; slot.Itemstack = new(World.Api.World.GetItem(new AssetLocation("game:gear-rusty")), 5);
        using var store = new WorldSaveJournalStore(World.Api); using var f = new InventoryProviderFixture(World.Api, player, storage: store);
        f.Prepare(); var proof = f.Apply(); f.Settle(proof); operation = f.Request.Id;
        Assert.Equal(2, slot.StackSize);
        // Controlled split-save fixture: the world contains the committed debit,
        // while the player's next real saved image is the known earlier image.
        player.Player.Entity.Attributes.RemoveAttribute(JournalInventoryProvider.ReceiptPrefix + operation);
        slot.Itemstack = new(World.Api.World.GetItem(new AssetLocation("game:gear-rusty")), 5); slot.MarkDirty();
        await SavePlayerFiles(player);
    }
    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S02_ActualRestartReconcilesSavedPlayerAndWorldEvidenceExactlyOnce()
    {
        var player = await World.JoinPlayer("JiRestart"); Assert.Equal(playerUid, player.Player.PlayerUID); Assert.Equal(world, World.Api.WorldManager.SaveGame.SavegameIdentifier);
        RestoreProviderFiles();
        using var store = new WorldSaveJournalStore(World.Api); var bank = JournalCoordinator.Open(store, new CoordinatorPolicy(), world);
        using var provider = new JournalInventoryProvider(World.Api, bank.Read, () => { }); long sequence = bank.Read().Sequence;
        Assert.Equal(5, player.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        Assert.Equal(OperationOutcome.Completed, provider.Reconcile(RuntimeFixture.Admin, operation, player.Player).Outcome);
        Assert.Equal(2, player.Player.InventoryManager.ActiveHotbarSlot.StackSize); Assert.Equal(sequence, bank.Read().Sequence);
        player.Player.InventoryManager.ActiveHotbarSlot.Itemstack = new(World.Api.World.GetItem(new AssetLocation("game:gear-rusty")), 7);
        player.Player.InventoryManager.ActiveHotbarSlot.MarkDirty(); await SavePlayerFiles(player);
    }
    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S03_ActualRestartRetainsReceiptAndDoesNotReplayOverLaterInventoryUse()
    {
        var player = await World.JoinPlayer("JiRestart"); Assert.Equal(playerUid, player.Player.PlayerUID);
        RestoreProviderFiles();
        using var store = new WorldSaveJournalStore(World.Api); var bank = JournalCoordinator.Open(store, new CoordinatorPolicy(), world);
        using var provider = new JournalInventoryProvider(World.Api, bank.Read, () => { });
        Assert.Equal(7, player.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        provider.Reconcile(RuntimeFixture.Admin, operation, player.Player); provider.Reconcile(RuntimeFixture.Admin, operation, player.Player);
        Assert.Equal(7, player.Player.InventoryManager.ActiveHotbarSlot.StackSize); await SavePlayerFiles(player);
    }
}
