using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.Server;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class CofferSeed : IDisposable
{
    internal static string Root => Path.Combine(AppContext.BaseDirectory, "JournalCofferSeeds");
    public CofferSeed() { Directory.CreateDirectory(Root); Clear(); }
    private static void Clear()
    {
        string root = Path.GetFullPath(Root) + Path.DirectorySeparatorChar;
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        { if (!Path.GetFullPath(file).StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unsafe fixture path."); File.Delete(file); }
    }
    public void Dispose() => Clear();
}
internal sealed class DepositEvidenceFailure(IJournalInventoryFiles inner) : IJournalInventoryFiles
{
    private bool failed;
    public IEnumerable<string> Ids() => inner.Ids();
    public byte[] Read(string id) => inner.Read(id);
    public void Write(string id, byte[]? expected, byte[] bytes)
    {
        inner.Write(id, expected, bytes);
        if (!failed && JournalInventoryCodec.Decode(bytes).Stage == JournalInventoryStage.Applied)
        { failed = true; throw new IOException("controlled stop after exact deposit debit"); }
    }
}
[AtlasDataFiles("JournalCofferSeeds")]
[TestCaseOrderer("EconomyJournalPrototype.StageOrderer", "EconomyJournal.Prototype.Tests")]
public sealed class JournalCofferRestartScenarios : AtlasScenarioBase, IClassFixture<CofferSeed>
{
    private static string ledger = "", coffer = "", root = "", uid = "", worldId = "";
    private JournalRuntime Host(IJournalInventoryFiles? files = null, CofferWorldFixture? physical = null)
    {
        var host = new JournalRuntime(World.Api, RuntimeFixture.Catalogue, _ => null,
            new(AllowFreshInitialization: true, AutomaticArchives: false, InventoryAdapters: true, CofferAdapters: true), inventoryFiles: files, cofferWorld: physical ?? new CofferWorldFixture());
        host.Load(); Assert.True(host.IsReady, host.LoadError?.ToString()); return host;
    }
    private void RestoreFiles()
    {
        string source = Path.Combine(CofferSeed.Root, "FactionFrameworkJournalInventory");
        foreach (string file in Directory.EnumerateFiles(source, "*.json", SearchOption.AllDirectories))
        {
            string target = Path.Combine(World.Api.GetOrCreateDataPath("FactionFrameworkJournalInventory"), Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target, true);
        }
    }
    private async Task Save(ITestPlayer player)
    {
        player.Player.Disconnect(); await World.Until(() => !player.IsConnected); await World.Ticks(3); await World.SaveNow();
        var server = (ServerMain)World.Api.World;
        await World.Until(() => !server.PlayerDataManager.playerDataDirty && !server.PlayerDataManager.playerGroupsDirty, timeoutTicks: 3000);
        foreach (string part in new[] { "Playerdata", "FactionFrameworkJournalInventory" })
        {
            string source = World.Api.GetOrCreateDataPath(part);
            foreach (string file in Directory.EnumerateFiles(source, "*.json", SearchOption.AllDirectories))
            { string target = Path.Combine(CofferSeed.Root, part, Path.GetRelativePath(source, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target, true); }
        }
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S01_SaveInterruptedCursorDepositAndDetachedReservation()
    {
        var p = await World.JoinPlayer("JcRestart"); uid = p.Player.PlayerUID; worldId = World.Api.WorldManager.SaveGame.SavegameIdentifier;
        InventoryPaymentFixture.Hold(World.Api, p.Player, 0); var physical = new CofferWorldFixture(); var pos = new BlockPos(20, 100, 20); physical.Add(pos);
        using var host = new JournalRuntime(World.Api, RuntimeFixture.Catalogue, _ => null,
            new(AllowFreshInitialization: true, AutomaticArchives: false, InventoryAdapters: true, CofferAdapters: true), inventoryFiles: new DepositEvidenceFailure(JournalInventoryFiles.ForWorld(World.Api)), cofferWorld: physical);
        host.Load(); Assert.True(host.IsReady, host.LoadError?.ToString()); ledger = RuntimeFixture.Register(host, new(PartyKind.Player, uid));
        coffer = host.Coffers!.Bind(RuntimeFixture.As(p), ledger, "coins", pos); host.Coffers.OpenCoffer(p.Player, pos, coffer);
        p.Player.InventoryManager.MouseItemSlot.Itemstack = new(World.Api.World.GetItem(new AssetLocation("game:ingot-copper")), 3);
        p.Player.InventoryManager.MouseItemSlot.Itemstack.Attributes.SetString("mint-note", "restart mint"); root = RuntimeFixture.Id();
        host.Inventory!.CofferDeposit(RuntimeFixture.As(p), root, ledger, "coins", 2, coffer, ContractFixture.Now);
        Assert.Equal(1, p.Player.InventoryManager.MouseItemSlot.StackSize); Assert.Equal(0, host.Read().Balance(ledger, "coins"));
        host.Coffers.Unplaced(coffer, pos); Assert.Null(host.Read().Coffer(coffer)!.Location); await Save(p);
    }
    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S02_LoginRecoversDebitWithoutSessionOrBlockAndRetainsExactMint()
    {
        RestoreFiles(); Assert.Equal(worldId, World.Api.WorldManager.SaveGame.SavegameIdentifier); using var host = Host(); var p = await World.JoinPlayer("JcRestart"); Assert.Equal(uid, p.Player.PlayerUID);
        await World.Until(() => host.Read().Balance(ledger, "coins") == 16);
        var coin = Assert.Single(host.Read().Account(ledger, "coins")!.Coins.Values); Assert.Equal(2, coin.Quantity);
        Assert.Equal("restart mint", CurrencyInventoryPlan.Decode(coin.Template, World.Api.World)!.Attributes.GetString("mint-note")); Assert.Null(host.Read().Coffer(coffer)!.Location);
        Assert.Equal(8, InventoryPaymentFixture.Value(p.Player) + p.Player.InventoryManager.MouseItemSlot.StackSize * 8L);
        // Legitimate later use must not be undone by the next native login.
        foreach (var slot in InventoryPaymentFixture.Slots(p.Player)) slot.Itemstack = null; p.Player.InventoryManager.MouseItemSlot.Itemstack = null; await Save(p);
    }
    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S03_SettledDepositDoesNotRepeatAndDetachedReservationStillRejectsCopies()
    {
        RestoreFiles(); var physical = new CofferWorldFixture(); using var host = Host(physical: physical); var p = await World.JoinPlayer("JcRestart"); await World.Ticks(2);
        Assert.Equal(16, host.Read().Balance(ledger, "coins")); Assert.Equal(0, InventoryPaymentFixture.Value(p.Player)); Assert.True(p.Player.InventoryManager.MouseItemSlot.Empty);
        Assert.Null(host.Read().Coffer(coffer)!.Location); long sequence = host.Read().Sequence;
        Assert.Equal(JournalInventoryPaymentStatus.Completed, host.Inventory!.CofferDeposit(RuntimeFixture.As(p), root, ledger, "coins", 2, coffer, ContractFixture.Now).Status);
        Assert.Equal(sequence, host.Read().Sequence);
        var a = new BlockPos(20, 100, 20); var b = new BlockPos(21, 100, 20); physical.Add(a, coffer); physical.Add(b, coffer);
        host.Coffers!.Place(p.Player, coffer, a); Assert.ThrowsAny<Exception>(() => host.Coffers.CanPlace(p.Player, coffer, b)); await Save(p);
    }
}
