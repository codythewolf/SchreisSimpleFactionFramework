using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.Server;
using Xunit;

namespace EconomyJournalPrototype;

internal sealed class PaymentEvidenceFailure(IJournalInventoryFiles inner, EvidenceKind direction = EvidenceKind.InventoryDelivery) : IJournalInventoryFiles
{
    private bool failed;
    public IEnumerable<string> Ids() => inner.Ids();
    public byte[] Read(string id) => inner.Read(id);
    public void Write(string id, byte[]? expected, byte[] bytes)
    {
        inner.Write(id, expected, bytes);
        var record = JournalInventoryCodec.Decode(bytes);
        if (!failed && record.Stage == JournalInventoryStage.Applied && record.Operation.Input.Kind == direction)
        { failed = true; throw new IOException("controlled stop after applied inventory evidence"); }
    }
}
public sealed class InventoryPaymentSeed : IDisposable
{
    internal static string Root => Path.Combine(AppContext.BaseDirectory, "InventoryPaymentSeeds");
    public InventoryPaymentSeed() { Directory.CreateDirectory(Root); Clear(); }
    private static void Clear()
    {
        string root = Path.GetFullPath(Root) + Path.DirectorySeparatorChar;
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        { if (!Path.GetFullPath(file).StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unsafe fixture path."); File.Delete(file); }
    }
    public void Dispose() => Clear();
}
[AtlasDataFiles("InventoryPaymentSeeds")]
[TestCaseOrderer("EconomyJournalPrototype.StageOrderer", "EconomyJournal.Prototype.Tests")]
public sealed class JournalInventoryPaymentRestartScenarios : AtlasScenarioBase, IClassFixture<InventoryPaymentSeed>
{
    private static string payment = "", payerUid = "", payeeUid = "", world = "", ledger = "";
    private JournalRuntime Host(bool fresh = false, IJournalInventoryFiles? files = null)
    {
        var host = new JournalRuntime(World.Api, RuntimeFixture.Catalogue, _ => null,
            new(AllowFreshInitialization: fresh, AutomaticArchives: false, InventoryAdapters: true), inventoryFiles: files);
        host.Load(); Assert.True(host.IsReady, host.LoadError?.ToString()); return host;
    }
    private void RestoreFiles()
    {
        string source = Path.Combine(InventoryPaymentSeed.Root, "FactionFrameworkJournalInventory");
        foreach (string file in Directory.EnumerateFiles(source, "*.json", SearchOption.AllDirectories))
        {
            string target = Path.Combine(World.Api.GetOrCreateDataPath("FactionFrameworkJournalInventory"), Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target, true);
        }
    }
    private async Task SavePlayers(params ITestPlayer[] players)
    {
        foreach (var player in players) player.Player.Disconnect(); await World.Until(() => players.All(p => !p.IsConnected)); await World.Ticks(3); await World.SaveNow();
        var server = (ServerMain)World.Api.World;
        await World.Until(() => !server.PlayerDataManager.playerDataDirty && !server.PlayerDataManager.playerGroupsDirty, timeoutTicks: 3000);
        foreach (string part in new[] { "Playerdata", "FactionFrameworkJournalInventory" })
        {
            string source = World.Api.GetOrCreateDataPath(part);
            foreach (string file in Directory.EnumerateFiles(source, "*.json", SearchOption.AllDirectories))
            { string target = Path.Combine(InventoryPaymentSeed.Root, part, Path.GetRelativePath(source, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target, true); }
        }
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S01_SaveRealPaymentInterruptedAfterNativeCreditBeforeJournalDelivery()
    {
        var payer = await World.JoinPlayer("JpRestPay"); var payee = await World.JoinPlayer("JpRestGet"); payerUid = payer.Player.PlayerUID; payeeUid = payee.Player.PlayerUID;
        InventoryPaymentFixture.Hold(World.Api, payer.Player, 1); InventoryPaymentFixture.Hold(World.Api, payee.Player, 0); world = World.Api.WorldManager.SaveGame.SavegameIdentifier;
        using var host = Host(true, new PaymentEvidenceFailure(JournalInventoryFiles.ForWorld(World.Api))); payment = RuntimeFixture.Id();
        host.RegisterEconomyCommands(_ => null);
        await JournalEconomyCommandScenarios.Say(payer, "/ledger info me", "No stored coins");
        ledger = host.Read().Ledger(new Party(PartyKind.Player, payerUid))!.Id;
        RuntimeFixture.Issue(host, ledger, "1", 21);
        host.Inventory!.Pay(RuntimeFixture.As(payer), payment, payeeUid, "coins", 13, ContractFixture.Now);
        Assert.Equal(19, InventoryPaymentFixture.Value(payer.Player)); Assert.Equal(13, InventoryPaymentFixture.Value(payee.Player));
        Assert.Equal(13, host.Read().Transaction(payment)!.Currencies["coins"].AvailableHeld); await SavePlayers(payer, payee);
    }
    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S02_RealLoginRecoverySettlesExistingCreditWithoutRepeatingEitherNativeLeg()
    {
        RestoreFiles(); Assert.Equal(world, World.Api.WorldManager.SaveGame.SavegameIdentifier); using var host = Host();
        var payer = await World.JoinPlayer("JpRestPay"); var payee = await World.JoinPlayer("JpRestGet");
        Assert.Equal(payerUid, payer.Player.PlayerUID); Assert.Equal(payeeUid, payee.Player.PlayerUID);
        try { await World.Until(() => host.Read().Transaction(payment)!.Currencies["coins"].Delivered == 13); }
        catch { Assert.Fail("Automatic recovery did not settle; explicit diagnosis: " + host.Inventory!.RetryDelivery(RuntimeFixture.Admin, payment, ContractFixture.Now)); }
        Assert.Equal(19, InventoryPaymentFixture.Value(payer.Player)); Assert.Equal(13, InventoryPaymentFixture.Value(payee.Player));
        // Later vanilla inventory use must not be overwritten on the next login.
        foreach (var player in new[] { payer, payee })
        {
            var slot = InventoryPaymentFixture.Slots(player.Player).First(s => s.Itemstack?.Item?.Code.ToString() == "game:gear-rusty");
            slot.Itemstack!.StackSize--; if (slot.StackSize == 0) slot.Itemstack = null; slot.MarkDirty();
        }
        await SavePlayers(payer, payee);
    }
    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S03_RestartRetainsReceiptsAndDuplicateRequestReturnsExistingSettlement()
    {
        RestoreFiles(); using var host = Host(); var payer = await World.JoinPlayer("JpRestPay"); var payee = await World.JoinPlayer("JpRestGet");
        host.RegisterEconomyCommands(_ => null);
        string statement = await JournalEconomyCommandScenarios.Say(payer, "/ledger info me", "Ledger " + ledger);
        Assert.Contains("Quantity: 21", statement);
        Assert.Equal(18, InventoryPaymentFixture.Value(payer.Player)); Assert.Equal(12, InventoryPaymentFixture.Value(payee.Player)); long sequence = host.Read().Sequence;
        await JournalEconomyCommandScenarios.Say(payer, "/currency confirm " + payment, "Payment already completed");
        Assert.Equal(sequence, host.Read().Sequence); Assert.Equal(18, InventoryPaymentFixture.Value(payer.Player)); Assert.Equal(12, InventoryPaymentFixture.Value(payee.Player));
        await SavePlayers(payer, payee);
    }
}
