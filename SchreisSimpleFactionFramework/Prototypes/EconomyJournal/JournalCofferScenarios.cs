using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Xunit;

namespace EconomyJournalPrototype;

// Scratch servers do not stage the production mod/assets. This explicit physical
// oracle tests the journal backend with real native players, slots and receipts.
internal sealed class CofferWorldFixture : IJournalCofferWorld
{
    internal readonly Dictionary<(int, int, int, int), string> Blocks = new();
    internal readonly List<(string Player, CofferView View)> Sent = new();
    internal readonly HashSet<string> Denied = new();
    private static (int, int, int, int) Key(BlockPos pos) => (pos.X, pos.Y, pos.Z, pos.dimension);
    internal void Add(BlockPos pos, string id = "") => Blocks[Key(pos)] = id;
    public string? Assignment(BlockPos pos) => Blocks.GetValueOrDefault(Key(pos));
    public void Assign(BlockPos pos, string id) { Assert.True(Blocks.ContainsKey(Key(pos))); Blocks[Key(pos)] = id; }
    public void Access(IPlayer player, BlockPos pos, EnumBlockAccessFlags access)
    { if (Denied.Contains(player.PlayerUID)) throw new UnauthorizedAccessException("Denied local access."); }
    public void Send(IPlayer player, BlockPos pos, CofferView view) => Sent.Add((player.PlayerUID, view));
    internal CofferView Last(IPlayer player) => Sent.Last(s => s.Player == player.PlayerUID).View;
}

public sealed class JournalCofferScenarios : AtlasScenarioBase
{
    private async Task<ITestPlayer> Player(string name)
    {
        var player = await World.JoinPlayer(name); World.Api.Permissions.SetRole(player.Player, "suplayer");
        World.Api.Permissions.RevokePrivilege(player.Player.PlayerUID, Privilege.controlserver, false); World.Api.Permissions.DenyPrivilege(player.Player.PlayerUID, Privilege.controlserver);
        InventoryPaymentFixture.Hold(World.Api, player.Player, 0); player.Player.InventoryManager.MouseItemSlot.Itemstack = null; return player;
    }
    private JournalRuntime Host(CofferWorldFixture physical, IJournalInventoryFiles? files = null, System.Func<string, FactionRecord?>? factions = null, int checkpointAfter = 64)
    {
        var host = new JournalRuntime(World.Api, RuntimeFixture.Catalogue, factions ?? (_ => null),
            new(AllowFreshInitialization: true, AutomaticArchives: false, InventoryAdapters: true, CofferAdapters: true, CheckpointAfterPages: checkpointAfter), inventoryFiles: files, cofferWorld: physical);
        host.Load(); Assert.True(host.IsReady, host.LoadError?.ToString()); return host;
    }
    private ItemStack Coin(int qty, string note = "mint A")
    { var coin = new ItemStack(World.Api.World.GetItem(new AssetLocation("game:ingot-copper")), qty); coin.Attributes.SetString("mint-note", note); return coin; }
    private static CofferRequest Click(CofferView view, int button = (int)EnumMouseButton.Left, bool shift = false, int slot = 0, int wheel = 0)
        => new() { Action = "click", Session = view.Session, Revision = view.Revision, Button = button, Shift = shift, Slot = slot, Wheel = wheel };

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ExactSelectedDepositsMergeOnlyIdenticalAttributesAndDeduplicateRequests()
    {
        var p = await Player("JcDeposit"); var world = new CofferWorldFixture(); using var host = Host(world);
        string ledger = RuntimeFixture.Register(host, new(PartyKind.Player, p.Player.PlayerUID)); p.Player.InventoryManager.ActiveHotbarSlot.Itemstack = Coin(7);
        string id = RuntimeFixture.Id(); var result = host.Inventory!.Deposit(RuntimeFixture.As(p), id, ledger, "coins", 3, ContractFixture.Now);
        Assert.Equal(JournalInventoryPaymentStatus.Completed, result.Status); Assert.Equal(4, p.Player.InventoryManager.ActiveHotbarSlot.StackSize); Assert.Equal(24, host.Read().Balance(ledger, "coins"));
        long sequence = host.Read().Sequence; host.Inventory.Deposit(RuntimeFixture.As(p), id, ledger, "coins", 3, ContractFixture.Now); Assert.Equal(sequence, host.Read().Sequence);
        Assert.ThrowsAny<Exception>(() => host.Inventory.Deposit(RuntimeFixture.As(p), id, ledger, "coins", 4, ContractFixture.Now));
        host.Inventory.Deposit(RuntimeFixture.As(p), RuntimeFixture.Id(), ledger, "coins", null, ContractFixture.Now);
        var group = Assert.Single(host.Read().Account(ledger, "coins")!.Coins.Values); Assert.Equal(7, group.Quantity);
        Assert.Equal("mint A", CurrencyInventoryPlan.Decode(group.Template, World.Api.World)!.Attributes.GetString("mint-note"));
        p.Player.InventoryManager.ActiveHotbarSlot.Itemstack = Coin(2, "mint B"); host.Inventory.Deposit(RuntimeFixture.As(p), RuntimeFixture.Id(), ledger, "coins", null, ContractFixture.Now);
        Assert.Equal(2, host.Read().Account(ledger, "coins")!.Coins.Count); Assert.Equal(72, host.Read().Balance(ledger, "coins")); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task CursorDepositsAndWithdrawalsPreserveNativeStackBehaviorAndRejectPacketReplay()
    {
        var p = await Player("JcCursor"); var world = new CofferWorldFixture(); using var host = Host(world);
        string ledger = RuntimeFixture.Register(host, new(PartyKind.Player, p.Player.PlayerUID)); var pos = new BlockPos(20, 100, 20); world.Add(pos);
        string coffer = host.Coffers!.Bind(RuntimeFixture.As(p), ledger, "coins", pos); host.Coffers.OpenCoffer(p.Player, pos, coffer);
        var mouse = p.Player.InventoryManager.MouseItemSlot; Assert.Equal("mouse", mouse.Inventory.ClassName); mouse.Itemstack = Coin(7);
        var request = Click(world.Last(p.Player), (int)EnumMouseButton.Right); host.Coffers.CofferAction(p.Player, pos, request);
        Assert.Equal(6, mouse.StackSize); Assert.Equal(8, host.Read().Balance(ledger, "coins")); long sequence = host.Read().Sequence;
        Assert.ThrowsAny<Exception>(() => host.Coffers.CofferAction(p.Player, pos, request)); Assert.Equal(sequence, host.Read().Sequence);
        host.Coffers.CofferAction(p.Player, pos, Click(world.Last(p.Player))); Assert.True(mouse.Empty); Assert.Equal(56, host.Read().Balance(ledger, "coins"));
        host.Coffers.CofferAction(p.Player, pos, Click(world.Last(p.Player), (int)EnumMouseButton.Right)); Assert.Equal(4, mouse.StackSize); Assert.Equal(24, host.Read().Balance(ledger, "coins"));
        Assert.Equal("mint A", mouse.Itemstack!.Attributes.GetString("mint-note"));
        host.Coffers.CofferAction(p.Player, pos, Click(world.Last(p.Player), (int)EnumMouseButton.Wheel, wheel: -1)); Assert.Equal(5, mouse.StackSize); Assert.Equal(16, host.Read().Balance(ledger, "coins"));
        host.Coffers.CofferAction(p.Player, pos, Click(world.Last(p.Player), shift: true)); Assert.Equal(16, InventoryPaymentFixture.Value(p.Player)); Assert.Equal(0, host.Read().Balance(ledger, "coins"));
        Assert.Equal(5, mouse.StackSize); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ReservationsSurviveRelocationCheckpointAndHostReloadAndInvalidatedCopiesCannotActivate()
    {
        var p = await Player("JcLocations"); var world = new CofferWorldFixture(); var a = new BlockPos(20, 100, 20); var b = new BlockPos(21, 100, 20); world.Add(a); world.Add(b);
        string ledger, coffer;
        using (var host = Host(world, checkpointAfter: 4))
        {
            ledger = RuntimeFixture.Register(host, new(PartyKind.Player, p.Player.PlayerUID)); RuntimeFixture.Issue(host, ledger, "1", 5);
            coffer = host.Coffers!.Bind(RuntimeFixture.As(p), ledger, "coins", a);
            Assert.ThrowsAny<Exception>(() => host.Coffers.Bind(RuntimeFixture.As(p), ledger, "coins", b)); Assert.ThrowsAny<Exception>(() => host.Coffers.CanPlace(p.Player, coffer, b));
            host.Coffers.CanBreak(p.Player, coffer, a); host.Coffers.Unplaced(coffer, a); world.Assign(a, "");
            Assert.Null(host.Read().Coffer(coffer)!.Location); Assert.ThrowsAny<Exception>(() => host.Coffers.Bind(RuntimeFixture.As(p), ledger, "coins", b));
            world.Assign(b, coffer); host.Coffers.Place(p.Player, coffer, b); Assert.True(host.Coffers.RecoverableAssignment(coffer, b));
            // Force the incremental checkpoint path while retaining Coffer pages.
            host.Pulse(ContractFixture.Now.AddDays(1)); Assert.True(host.IsCheckpointing);
            for (int i = 0; i < 200 && host.IsCheckpointing; i++) host.Pulse(ContractFixture.Now.AddDays(1));
            Assert.False(host.IsCheckpointing); await World.SaveNow();
        }
        using (var host = Host(world))
        {
            Assert.Equal(5, host.Read().Balance(ledger, "coins")); Assert.Equal(new JournalCofferLocation(21, 100, 20, 0), host.Read().Coffer(coffer)!.Location);
            host.Coffers!.Invalidate(RuntimeFixture.As(p), coffer); Assert.True(host.Read().Coffer(coffer)!.Invalidated); Assert.Equal("", world.Assignment(b));
            Assert.ThrowsAny<Exception>(() => host.Coffers.CanPlace(p.Player, coffer, a));
            string replacement = host.Coffers.Bind(RuntimeFixture.As(p), ledger, "coins", a); Assert.NotEqual(coffer, replacement); Assert.Equal(5, host.Read().Balance(ledger, "coins")); await World.SaveNow();
        }
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task LiveViewDepositWithdrawAndManagementRightsAreIndependentAndLocalRevocationClosesSession()
    {
        var leader = await Player("JcLeader"); var member = await Player("JcMember"); var outsider = await Player("JcOutside"); var world = new CofferWorldFixture();
        var faction = new FactionRecord { Id = RuntimeFixture.Id(), Name = "Custom company", TypeId = "server-defined", LeaderUid = leader.Player.PlayerUID,
            MemberUids = [leader.Player.PlayerUID, member.Player.PlayerUID] }; faction.RankData = FactionRankData.Create(faction, true); faction.RankData.MemberRankIds[member.Player.PlayerUID] = "officer";
        var rank = FactionRanks.Required(faction, FactionRankKind.Officer); rank.Permissions.Clear(); rank.Permissions.Add(FactionPermission.LedgerView);
        using var host = Host(world, factions: id => id == faction.Id ? faction : null); string ledger = RuntimeFixture.Register(host, new(PartyKind.Faction, faction.Id)); RuntimeFixture.Issue(host, ledger, "2", 5);
        var pos = new BlockPos(20, 100, 20); world.Add(pos); string coffer = host.Coffers!.Bind(RuntimeFixture.As(leader), ledger, "coins", pos);
        Assert.ThrowsAny<Exception>(() => host.Coffers.OpenCoffer(outsider.Player, pos, coffer)); host.Coffers.OpenCoffer(member.Player, pos, coffer);
        Assert.ThrowsAny<Exception>(() => host.Coffers.OpenCoffer(leader.Player, pos, coffer));
        Assert.ThrowsAny<Exception>(() => host.Coffers.CofferAction(member.Player, pos, Click(world.Last(member.Player)))); Assert.Equal(40, host.Read().Balance(ledger, "coins"));
        member.Player.InventoryManager.MouseItemSlot.Itemstack = Coin(2);
        Assert.ThrowsAny<Exception>(() => host.Coffers.CofferAction(member.Player, pos, Click(world.Last(member.Player)))); Assert.Equal(2, member.Player.InventoryManager.MouseItemSlot.StackSize);
        rank.Permissions.Add(FactionPermission.LedgerDeposit); host.Coffers.CofferAction(member.Player, pos, Click(world.Last(member.Player))); Assert.Equal(56, host.Read().Balance(ledger, "coins"));
        Assert.ThrowsAny<Exception>(() => host.Coffers.CanBreak(member.Player, coffer, pos));
        world.Denied.Add(member.Player.PlayerUID);
        await World.Until(() => world.Last(member.Player).Close); // Independent native refresh timer, no explicit Refresh call.
        Assert.ThrowsAny<Exception>(() => host.Coffers.CofferAction(member.Player, pos, Click(world.Last(member.Player)))); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ScopedRefreshIgnoresOtherLedgersButUpdatesAccountAndFreezeAndRejectsStaleView()
    {
        var p = await Player("JcRefresh"); var world = new CofferWorldFixture(); using var host = Host(world);
        string ledger = RuntimeFixture.Register(host, new(PartyKind.Player, p.Player.PlayerUID)); var pos = new BlockPos(20, 100, 20); world.Add(pos); string coffer = host.Coffers!.Bind(RuntimeFixture.As(p), ledger, "coins", pos);
        host.Coffers.OpenCoffer(p.Player, pos, coffer); var old = world.Last(p.Player); int sent = world.Sent.Count;
        string other = RuntimeFixture.Register(host, new(PartyKind.Server, "server")); RuntimeFixture.Issue(host, other, "1", 1); Assert.Equal(sent, world.Sent.Count);
        p.Player.InventoryManager.ActiveHotbarSlot.Itemstack = Coin(3); host.Inventory!.Deposit(RuntimeFixture.As(p), RuntimeFixture.Id(), ledger, "coins", null, ContractFixture.Now);
        Assert.NotEqual(old.Revision, world.Last(p.Player).Revision); Assert.Equal(3, Assert.Single(world.Last(p.Player).Slots).Quantity);
        Assert.ThrowsAny<Exception>(() => host.Coffers.CofferAction(p.Player, pos, Click(old))); Assert.Equal(24, host.Read().Balance(ledger, "coins"));
        host.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), ledger, true, "review", ContractFixture.Now); Assert.Contains("Frozen", world.Last(p.Player).Summary);
        Assert.ThrowsAny<Exception>(() => host.Coffers.CofferAction(p.Player, pos, Click(world.Last(p.Player)))); Assert.True(p.Player.InventoryManager.MouseItemSlot.Empty); Assert.Equal(24, host.Read().Balance(ledger, "coins")); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task AppliedDepositRecoveryCreditsOnceEvenAfterCursorUseAndSessionClosure()
    {
        var p = await Player("JcRecovery"); var world = new CofferWorldFixture(); var files = new InventoryEvidenceMemory(); string ledger, root;
        using (var host = Host(world, files))
        {
            ledger = RuntimeFixture.Register(host, new(PartyKind.Player, p.Player.PlayerUID)); var pos = new BlockPos(20, 100, 20); world.Add(pos); string coffer = host.Coffers!.Bind(RuntimeFixture.As(p), ledger, "coins", pos); host.Coffers.OpenCoffer(p.Player, pos, coffer);
            p.Player.InventoryManager.MouseItemSlot.Itemstack = Coin(3); bool once = true;
            files.AfterWrite = () => { if (once && files.Data.Values.Any(b => JournalInventoryCodec.Decode(b).Stage == JournalInventoryStage.Applied)) { once = false; throw new IOException("after exact cursor debit"); } };
            root = RuntimeFixture.Id(); host.Inventory!.CofferDeposit(RuntimeFixture.As(p), root, ledger, "coins", 2, coffer, ContractFixture.Now);
            Assert.Equal(1, p.Player.InventoryManager.MouseItemSlot.StackSize); Assert.Equal(0, host.Read().Balance(ledger, "coins")); files.AfterWrite = null;
            host.Coffers.CloseAt(pos); p.Player.InventoryManager.MouseItemSlot.Itemstack = null; await World.SaveNow();
        }
        using var reloaded = Host(world, files); Assert.Equal(16, reloaded.Read().Balance(ledger, "coins")); Assert.True(p.Player.InventoryManager.MouseItemSlot.Empty);
        long sequence = reloaded.Read().Sequence; reloaded.Inventory!.RetryDelivery(RuntimeFixture.As(p), root, ContractFixture.Now); Assert.Equal(sequence, reloaded.Read().Sequence); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task VirtualLongHoldingsPageWithoutCreatingNativeOversizeStacks()
    {
        var p = await Player("JcPages"); var world = new CofferWorldFixture(); using var host = Host(world);
        string ledger = RuntimeFixture.Register(host, new(PartyKind.Player, p.Player.PlayerUID)); long quantity = checked((long)int.MaxValue * 54 + 1);
        RuntimeFixture.Issue(host, ledger, "1", quantity); var pos = new BlockPos(20, 100, 20); world.Add(pos);
        string coffer = host.Coffers!.Bind(RuntimeFixture.As(p), ledger, "coins", pos); host.Coffers.OpenCoffer(p.Player, pos, coffer);
        var view = world.Last(p.Player); Assert.Equal(2, view.Pages); Assert.Equal(54, view.Slots.Count); Assert.All(view.Slots, s => Assert.Equal(int.MaxValue, s.Quantity));
        host.Coffers.CofferAction(p.Player, pos, new() { Action = "page", Session = view.Session, Revision = view.Revision, Page = 1 });
        view = world.Last(p.Player); Assert.Equal(1, Assert.Single(view.Slots).Quantity);
        host.Coffers.CofferAction(p.Player, pos, Click(view)); Assert.Equal(1, p.Player.InventoryManager.MouseItemSlot.StackSize); Assert.Equal(quantity - 1, host.Read().Balance(ledger, "coins")); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task DepositDestinationFreezingAfterDebitHoldsExistingCoinsUntilUnfreeze()
    {
        var p = await Player("JcHeld"); var world = new CofferWorldFixture(); var files = new InventoryEvidenceMemory(); string ledger, root = RuntimeFixture.Id();
        using (var first = Host(world, files))
        {
            ledger = RuntimeFixture.Register(first, new(PartyKind.Player, p.Player.PlayerUID)); p.Player.InventoryManager.ActiveHotbarSlot.Itemstack = Coin(2); bool once = true;
            files.AfterWrite = () => { if (once && files.Data.Values.Any(b => JournalInventoryCodec.Decode(b).Stage == JournalInventoryStage.Applied)) { once = false; throw new IOException("controlled stop"); } };
            first.Inventory!.Deposit(RuntimeFixture.As(p), root, ledger, "coins", null, ContractFixture.Now); files.AfterWrite = null;
            first.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), ledger, true, "recipient paused", ContractFixture.Now); await World.SaveNow();
        }
        using var host = Host(world, files);
        Assert.Equal(JournalInventoryPaymentStatus.Held, host.Inventory!.RetryDelivery(RuntimeFixture.As(p), root, ContractFixture.Now).Status); Assert.Equal(16, host.Read().Transaction(root)!.Currencies["coins"].AvailableHeld);
        Assert.Equal(0, host.Read().Balance(ledger, "coins")); Assert.True(p.Player.InventoryManager.ActiveHotbarSlot.Empty);
        host.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), ledger, false, "usable", ContractFixture.Now);
        Assert.Equal(JournalInventoryPaymentStatus.Completed, host.Inventory.RetryDelivery(RuntimeFixture.As(p), root, ContractFixture.Now).Status); Assert.Equal(16, host.Read().Balance(ledger, "coins")); await World.SaveNow();
    }
}
