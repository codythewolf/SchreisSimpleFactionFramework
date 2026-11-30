using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.API.Datastructures;
using Xunit;

namespace EconomyJournalPrototype;

internal static class InventoryPaymentFixture
{
    internal static IEnumerable<ItemSlot> Slots(IPlayer player) => new[] { "hotbar", "backpack" }
        .SelectMany(name => player.InventoryManager.GetOwnInventory(name)).OfType<ItemSlot>().Where(s => s is not ItemSlotBackpack);
    internal static void Hold(ICoreServerAPI api, IPlayer player, int gold)
    {
        foreach (var slot in Slots(player)) slot.Itemstack = null;
        player.InventoryManager.ActiveHotbarSlot.Itemstack = gold == 0 ? null : new(api.World.GetItem(new AssetLocation("game:gear-temporal")), gold);
    }
    internal static long Value(IPlayer player) => Slots(player).Where(s => s.Itemstack?.Item != null).Sum(s => (long)s.StackSize * (s.Itemstack!.Item.Code.ToString() switch {
        "game:gear-rusty" => 1, "game:ingot-copper" or "game:ingot-tin" => 8, "game:gear-temporal" => 32, _ => 0 }));
    internal static void Fill(ICoreServerAPI api, IPlayer player)
    { foreach (var slot in Slots(player)) slot.Itemstack = new(api.World.GetItem(new AssetLocation("game:ingot-iron")), 64); }
}

public sealed class JournalInventoryPaymentScenarios : AtlasScenarioBase
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task RealPolicyRejectsActorSpoofingAndInventedNativeDeliveryProof()
    {
        var payer = await Player("JpPolicyPay", 1); var payee = await Player("JpPolicyGet");
        var planner = new JournalCurrencyPlanner(World.Api.World); var policy = new JournalLedgerPolicy(World.Api, _ => null, planner, () => { });
        var bank = JournalCoordinator.Create(new CoordinatorStore(), policy, new(World.Api.WorldManager.SaveGame.SavegameIdentifier, 0,
            System.Text.Json.JsonSerializer.Serialize(RuntimeFixture.Catalogue()), [], [], [], [], []), false);
        var files = new InventoryEvidenceMemory(); using var provider = new JournalInventoryProvider(World.Api, bank.Read, () => { }, files);
        var rules = new JournalInventoryPaymentPolicy(World.Api, planner, () => provider, policy.RequireLedgerRight); policy.Inventory = rules; policy.InventoryProvider = provider;
        var adapter = new JournalInventoryAdapter(bank, policy, planner, provider, rules, _ => { }, () => { }); adapter.Load(); bool once = true;
        files.AfterWrite = () => { if (once && files.Data.Values.Any(b => JournalInventoryCodec.Decode(b).Stage == JournalInventoryStage.Applied)) { once = false; InventoryPaymentFixture.Fill(World.Api, payee.Player); } };
        string root = RuntimeFixture.Id(); Assert.Equal(JournalInventoryPaymentStatus.Held, adapter.Pay(RuntimeFixture.As(payer), root, payee.Player.PlayerUID, "coins", 13, ContractFixture.Now).Status); files.AfterWrite = null;
        string op = RuntimeFixture.Id(); var input = new JournalInventoryInput(payee.Player.PlayerUID, "coins", 13, EvidenceKind.InventoryDelivery, new string('A', 64));
        var request = new JournalRequest(op, root, payer.Player.PlayerUID, "inventory.prepare", JournalInventoryCodec.Input(input));
        Assert.Throws<UnauthorizedAccessException>(() => policy.Run(RuntimeFixture.As(payer), () => bank.Submit(request with { Actor = "server" }, bank.Read().Transaction(root)!.Revision, [new InventoryIntentRecorded(input)], ContractFixture.Now)));
        policy.Run(RuntimeFixture.As(payer), () => bank.Submit(request, bank.Read().Transaction(root)!.Revision, [new InventoryIntentRecorded(input)], ContractFixture.Now));
        var proof = new OperationEvidence(op, root, op, EvidenceKind.InventoryDelivery, new("inventory", op), OperationOutcome.Completed, new string('B', 64));
        var movement = JournalInventoryPayments.InventoryMovement(bank.Read(), root, JournalInventoryPayments.Order(bank.Read(), root), proof);
        var claim = new JournalRequest(RuntimeFixture.Id(), root, payer.Player.PlayerUID, "inventory.deliver", JournalLedgerAdapter.Json(new JournalInventoryStep(op))); long sequence = bank.Read().Sequence;
        Assert.Throws<InvalidOperationException>(() => policy.Run(RuntimeFixture.As(payer), () => bank.Submit(claim, bank.Read().Transaction(root)!.Revision, [new HeldDelivered(movement)], ContractFixture.Now)));
        Assert.Equal(sequence, bank.Read().Sequence); Assert.Equal(13, bank.Read().Transaction(root)!.Currencies["coins"].AvailableHeld); Assert.Equal(0, InventoryPaymentFixture.Value(payee.Player));
    }
    private async Task<ITestPlayer> Player(string name, int gold = 0)
    {
        var player = await World.JoinPlayer(name); World.Api.Permissions.SetRole(player.Player, "suplayer");
        World.Api.Permissions.RevokePrivilege(player.Player.PlayerUID, Privilege.controlserver, false); World.Api.Permissions.DenyPrivilege(player.Player.PlayerUID, Privilege.controlserver);
        InventoryPaymentFixture.Hold(World.Api, player.Player, gold); return player;
    }
    private JournalRuntime Host(IJournalInventoryFiles? files = null, System.Func<string, FactionRecord?>? factions = null,
        JournalRuntimeOptions? options = null, JournalWriterLimits? limits = null, System.Func<CurrencyCatalogue>? catalogue = null)
    {
        var host = new JournalRuntime(World.Api, catalogue ?? RuntimeFixture.Catalogue, factions ?? (_ => null),
            options ?? new(AllowFreshInitialization: true, AutomaticArchives: false, InventoryAdapters: true), limits, files);
        host.Load(); Assert.True(host.IsReady, host.LoadError?.ToString()); return host;
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task RealWalletPaymentUsesChangeAndBothNativeReceiptsExactlyOnce()
    {
        var payer = await Player("JpPayer", 1); var payee = await Player("JpPayee"); var outsider = await Player("JpOutside"); using var host = Host(); string id = RuntimeFixture.Id();
        Assert.Equal(JournalInventoryPaymentStatus.Completed, host.Inventory!.Pay(RuntimeFixture.As(payer), id, payee.Player.PlayerUID, "coins", 13, ContractFixture.Now).Status);
        Assert.Equal(19, InventoryPaymentFixture.Value(payer.Player)); Assert.Equal(13, InventoryPaymentFixture.Value(payee.Player));
        long sequence = host.Read().Sequence;
        host.Inventory.Pay(RuntimeFixture.As(payer), id, payee.Player.PlayerUID, "coins", 13, ContractFixture.Now); Assert.Equal(sequence, host.Read().Sequence);
        Assert.Throws<InvalidDataException>(() => host.Inventory.Pay(RuntimeFixture.As(payer), id, payee.Player.PlayerUID, "coins", 14, ContractFixture.Now));
        Assert.Throws<InvalidDataException>(() => host.Inventory.Pay(RuntimeFixture.As(outsider), id, payee.Player.PlayerUID, "coins", 13, ContractFixture.Now));
        var transaction = host.Read().Transaction(id)!; Assert.Equal(2, transaction.InventoryPlans!.Count); Assert.Equal(2, transaction.Evidence.Length);
        Assert.All(transaction.Evidence, e => Assert.Equal(OperationOutcome.Completed, e.Outcome)); Assert.NotNull(transaction.FinalizedUtc); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task FullRecipientRejectsBeforeDebitAndTheSameRequestCannotBecomeANewPayment()
    {
        var payer = await Player("JpFullPayer", 1); var payee = await Player("JpFullPayee"); using var host = Host(); InventoryPaymentFixture.Fill(World.Api, payee.Player); string id = RuntimeFixture.Id();
        Assert.Equal(JournalInventoryPaymentStatus.Cancelled, host.Inventory!.Pay(RuntimeFixture.As(payer), id, payee.Player.PlayerUID, "coins", 13, ContractFixture.Now).Status);
        Assert.Equal(32, InventoryPaymentFixture.Value(payer.Player)); Assert.Null(host.Read().Transaction(id)!.InventoryPlans);
        InventoryPaymentFixture.Hold(World.Api, payee.Player, 0);
        Assert.Equal(JournalInventoryPaymentStatus.Cancelled, host.Inventory.Pay(RuntimeFixture.As(payer), id, payee.Player.PlayerUID, "coins", 13, ContractFixture.Now).Status);
        Assert.Equal(32, InventoryPaymentFixture.Value(payer.Player)); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task RecipientBecomingFullAfterDebitLeavesHeldFundsAndRecipientCanResume()
    {
        var payer = await Player("JpRacePayer", 1); var payee = await Player("JpRacePayee"); var files = new InventoryEvidenceMemory(); using var host = Host(files); bool once = true;
        files.AfterWrite = () => {
            if (once && files.Data.Values.Any(b => JournalInventoryCodec.Decode(b).Stage == JournalInventoryStage.Applied))
            { once = false; InventoryPaymentFixture.Fill(World.Api, payee.Player); }
        };
        string id = RuntimeFixture.Id(); Assert.Equal(JournalInventoryPaymentStatus.Held, host.Inventory!.Pay(RuntimeFixture.As(payer), id, payee.Player.PlayerUID, "coins", 13, ContractFixture.Now).Status);
        Assert.Equal(19, InventoryPaymentFixture.Value(payer.Player)); Assert.Equal(13, host.Read().Transaction(id)!.Currencies["coins"].AvailableHeld);
        files.AfterWrite = null; InventoryPaymentFixture.Hold(World.Api, payee.Player, 0);
        Assert.Equal(JournalInventoryPaymentStatus.Completed, host.Inventory.RetryDelivery(RuntimeFixture.As(payee), id, ContractFixture.Now).Status);
        Assert.Equal(19, InventoryPaymentFixture.Value(payer.Player)); Assert.Equal(13, InventoryPaymentFixture.Value(payee.Player)); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ExactWithdrawalPreservesStoredAttributesAndWithdrawPermissionIsIndependent()
    {
        var leader = await Player("JpLeader"); var officer = await Player("JpOfficer");
        var faction = new FactionRecord { Id = RuntimeFixture.Id(), Name = "Custom treasury", TypeId = "server-defined", LeaderUid = leader.Player.PlayerUID,
            MemberUids = [leader.Player.PlayerUID, officer.Player.PlayerUID] }; faction.RankData = FactionRankData.Create(faction, true);
        faction.RankData.MemberRankIds[officer.Player.PlayerUID] = "officer"; var rank = FactionRanks.Required(faction, FactionRankKind.Officer); rank.Permissions.Clear(); rank.Permissions.Add(FactionPermission.LedgerView);
        CurrencyCatalogue Catalogue() { var c = RuntimeFixture.Catalogue(); var attr = new TreeAttribute(); attr.SetString("mint-note", "stored mint"); c.Currencies["coins"].Items[1].OutputAttributes["mint-note"] = Convert.ToBase64String(attr.ToBytes()); return c; }
        using var host = Host(factions: id => id == faction.Id ? faction : null, catalogue: Catalogue);
        string ledger = RuntimeFixture.Register(host, new(PartyKind.Faction, faction.Id)); RuntimeFixture.Issue(host, ledger, "2", 4);
        string group = Assert.Single(host.Read().Account(ledger, "coins")!.Coins).Key;
        Assert.ThrowsAny<Exception>(() => host.Inventory!.Withdraw(RuntimeFixture.As(officer), RuntimeFixture.Id(), ledger, "coins", group, 2, ContractFixture.Now));
        rank.Permissions.Add(FactionPermission.LedgerWithdraw); string id = RuntimeFixture.Id();
        Assert.Equal(JournalInventoryPaymentStatus.Completed, host.Inventory!.Withdraw(RuntimeFixture.As(officer), id, ledger, "coins", group, 2, ContractFixture.Now).Status);
        Assert.Equal(16, host.Read().Balance(ledger, "coins")); Assert.Equal(16, InventoryPaymentFixture.Value(officer.Player));
        var stack = Assert.Single(InventoryPaymentFixture.Slots(officer.Player), s => s.Itemstack != null).Itemstack!; Assert.Equal("stored mint", stack.Attributes.GetString("mint-note"));
        long sequence = host.Read().Sequence; host.Inventory.Withdraw(RuntimeFixture.As(officer), id, ledger, "coins", group, 2, ContractFixture.Now); Assert.Equal(sequence, host.Read().Sequence); await World.SaveNow();
        string last = RuntimeFixture.Id(); host.Inventory.Withdraw(RuntimeFixture.As(officer), last, ledger, "coins", group, 2, ContractFixture.Now);
        Assert.Equal(0, host.Read().Balance(ledger, "coins")); sequence = host.Read().Sequence;
        host.Inventory.Withdraw(RuntimeFixture.As(officer), last, ledger, "coins", group, 2, ContractFixture.Now); Assert.Equal(sequence, host.Read().Sequence);
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task FullWithdrawalInventoryDoesNotDebitTheLedger()
    {
        var player = await Player("JpWithdrawFull"); using var host = Host(); string ledger = RuntimeFixture.Register(host, new(PartyKind.Player, player.Player.PlayerUID)); RuntimeFixture.Issue(host, ledger, "1", 10);
        string group = Assert.Single(host.Read().Account(ledger, "coins")!.Coins).Key; InventoryPaymentFixture.Fill(World.Api, player.Player); string id = RuntimeFixture.Id();
        Assert.Equal(JournalInventoryPaymentStatus.Cancelled, host.Inventory!.Withdraw(RuntimeFixture.As(player), id, ledger, "coins", group, 3, ContractFixture.Now).Status);
        Assert.Equal(10, host.Read().Balance(ledger, "coins")); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public Task AppliedFundingResumesOnHostLoadWithoutRepeatingDebit() => RecoverApplied(EvidenceKind.InventoryFunding);
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public Task AppliedDeliveryResumesOnHostLoadWithoutRepeatingCredit() => RecoverApplied(EvidenceKind.InventoryDelivery);
    private async Task RecoverApplied(EvidenceKind stage)
    {
        var payer = await Player("JpRecoverPay", 1); var payee = await Player("JpRecoverGet"); var files = new InventoryEvidenceMemory(); string id = RuntimeFixture.Id();
        using (var host = Host(files))
        {
            bool once = true; files.AfterWrite = () => {
                if (once && files.Data.Values.Any(b => JournalInventoryCodec.Decode(b) is { Stage: JournalInventoryStage.Applied } r && r.Operation.Input.Kind == stage))
                { once = false; throw new IOException("after native evidence publication"); }
            };
            host.Inventory!.Pay(RuntimeFixture.As(payer), id, payee.Player.PlayerUID, "coins", 13, ContractFixture.Now);
            Assert.Equal(19, InventoryPaymentFixture.Value(payer.Player)); files.AfterWrite = null; await World.SaveNow();
        }
        using var reloaded = Host(files);
        Assert.Equal(13, reloaded.Read().Transaction(id)!.Currencies["coins"].Delivered);
        Assert.Equal(19, InventoryPaymentFixture.Value(payer.Player)); Assert.Equal(13, InventoryPaymentFixture.Value(payee.Player));
        long sequence = reloaded.Read().Sequence; reloaded.Inventory!.Pay(RuntimeFixture.As(payer), id, payee.Player.PlayerUID, "coins", 13, ContractFixture.Now); Assert.Equal(sequence, reloaded.Read().Sequence); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task MissingRequiredProviderFileBlocksReloadWithoutResettingTheWorld()
    {
        var payer = await Player("JpMissingPay", 1); var payee = await Player("JpMissingGet"); var files = new InventoryEvidenceMemory(); string id = RuntimeFixture.Id();
        using (var host = Host(files))
        { files.BeforeWrite = () => throw new IOException("missing publication"); host.Inventory!.Pay(RuntimeFixture.As(payer), id, payee.Player.PlayerUID, "coins", 13, ContractFixture.Now); await World.SaveNow(); }
        files.BeforeWrite = null; var before = World.Api.WorldManager.SaveGame.GetData(JournalPersistence.RootKey).ToArray();
        using var reloaded = new JournalRuntime(World.Api, RuntimeFixture.Catalogue, _ => null, new(InventoryAdapters: true), inventoryFiles: files); reloaded.Load();
        Assert.False(reloaded.IsReady); Assert.Contains("evidence is missing", reloaded.LoadError!.Message); Assert.Equal(before, World.Api.WorldManager.SaveGame.GetData(JournalPersistence.RootKey));
        Assert.Equal(32, InventoryPaymentFixture.Value(payer.Player));
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task UnappliedWithdrawalIntentCanBeCancelledAndRefundedFromExistingHeldFunds()
    {
        var player = await Player("JpRefund"); var files = new InventoryEvidenceMemory(); using var host = Host(files); string ledger = RuntimeFixture.Register(host, new(PartyKind.Player, player.Player.PlayerUID)); RuntimeFixture.Issue(host, ledger, "1", 10);
        string group = Assert.Single(host.Read().Account(ledger, "coins")!.Coins).Key; bool once = true;
        files.AfterWrite = () => {
            if (once && files.Data.Values.Any(b => JournalInventoryCodec.Decode(b).Stage == JournalInventoryStage.Prepared))
            { once = false; player.Player.InventoryManager.GetOwnInventory("hotbar")[1]!.Itemstack = new(World.Api.World.GetItem(new AssetLocation("game:ingot-iron")), 1); }
        };
        string id = RuntimeFixture.Id(); host.Inventory!.Withdraw(RuntimeFixture.As(player), id, ledger, "coins", group, 3, ContractFixture.Now); files.AfterWrite = null;
        Assert.Equal(7, host.Read().Balance(ledger, "coins")); Assert.Equal(0, InventoryPaymentFixture.Value(player.Player));
        Assert.Equal(JournalInventoryPaymentStatus.Cancelled, host.Inventory.RefundWithdrawal(RuntimeFixture.As(player), id, ContractFixture.Now).Status);
        Assert.Equal(10, host.Read().Balance(ledger, "coins")); Assert.Equal(3, host.Read().Transaction(id)!.Currencies["coins"].RefundedFromHeld);
        long sequence = host.Read().Sequence; host.Inventory.RefundWithdrawal(RuntimeFixture.As(player), id, ContractFixture.Now); Assert.Equal(sequence, host.Read().Sequence); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task PageBackpressureRejectsBeforeOpeningOrTouchingNativeSlots()
    {
        var payer = await Player("JpCapacityPay", 1); var payee = await Player("JpCapacityGet");
        using var host = Host(options: new(AllowFreshInitialization: true, CheckpointAfterPages: 6, AutomaticArchives: false, InventoryAdapters: true), limits: new(MaxJournalPages: 8));
        string ledger = RuntimeFixture.Register(host, new(PartyKind.Server, "server")); RuntimeFixture.Issue(host, ledger, "1", 1); string id = RuntimeFixture.Id();
        Assert.Throws<InvalidOperationException>(() => host.Inventory!.Pay(RuntimeFixture.As(payer), id, payee.Player.PlayerUID, "coins", 13, ContractFixture.Now));
        Assert.Null(host.Read().Transaction(id)); Assert.Equal(32, InventoryPaymentFixture.Value(payer.Player));
        for (int i = 0; i < 200 && host.IsCheckpointing; i++) host.Pulse(DateTimeOffset.UtcNow);
        Assert.Equal(JournalInventoryPaymentStatus.Completed, host.Inventory!.Pay(RuntimeFixture.As(payer), id, payee.Player.PlayerUID, "coins", 13, ContractFixture.Now).Status); await World.SaveNow();
    }
}
