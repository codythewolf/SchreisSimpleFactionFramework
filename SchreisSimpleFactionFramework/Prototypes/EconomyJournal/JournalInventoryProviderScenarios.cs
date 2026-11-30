using System.Collections.Immutable;
using TextEncoding = System.Text.Encoding;
using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;

namespace EconomyJournalPrototype;

internal sealed class InventoryEvidenceMemory : IJournalInventoryFiles
{
    internal readonly Dictionary<string, byte[]> Data = new(StringComparer.Ordinal);
    internal Action? BeforeWrite, AfterWrite;
    public IEnumerable<string> Ids() => Data.Keys.ToArray();
    public byte[] Read(string id) => Data[id].ToArray();
    public void Write(string id, byte[]? expected, byte[] bytes)
    {
        BeforeWrite?.Invoke();
        JournalValidation.Require(expected == null ? !Data.ContainsKey(id) : Data.TryGetValue(id, out var current) && current.AsSpan().SequenceEqual(expected), "Inventory evidence changed before publication.");
        Data[id] = bytes.ToArray(); AfterWrite?.Invoke();
    }
}
internal sealed class InventoryProviderFixture : IDisposable
{
    internal readonly JournalCoordinator Bank;
    internal readonly CoordinatorPolicy Policy = new(); // Only test intent/settlement authorization is synthetic.
    internal readonly JournalInventoryProvider Provider;
    internal readonly JournalRequest Request;
    internal readonly CurrencyInventoryPlan Plan;
    internal readonly ITestPlayer Player;
    private readonly ICoreServerAPI api;
    internal InventoryProviderFixture(ICoreServerAPI api, ITestPlayer player, EvidenceKind kind = EvidenceKind.InventoryFunding,
        IJournalInventoryFiles? files = null, IJournalStorage? storage = null)
    {
        this.api = api; Player = player;
        string ledger = RuntimeFixture.Id();
        Bank = JournalCoordinator.Create(storage ?? new CoordinatorStore(), Policy,
            new(api.WorldManager.SaveGame.SavegameIdentifier, 0, JsonSerializer.Serialize(RuntimeFixture.Catalogue()),
                [new(ledger, new(PartyKind.Server, "server"), 0, true, false)], [], [], [], []), false);
        var nativePlanner = new JournalCurrencyPlanner(api.World);
        if (kind == EvidenceKind.InventoryDelivery)
        {
            var issue = nativePlanner.Issue(Bank.Read(), RuntimeFixture.Id(), ledger, "coins", "1", 20);
            CoordinatorFixture.Submit(Bank, RuntimeFixture.Id(), new TransactionOpened(JournalLedgerAdapter.Terms(JournalTransactionKind.Adjustment, ledger,
                new(PartyKind.System, "adjustment"), new(PartyKind.Server, "server"), "coins", 20)), new AdjustmentCommitted(issue, "test held delivery"));
            CoordinatorFixture.Submit(Bank, RuntimeFixture.Id(), new TransactionOpened(JournalLedgerAdapter.Terms(JournalTransactionKind.LedgerAdministration,
                ledger, new(PartyKind.Server, "server"), new(PartyKind.Server, "server"))), new LedgerStatusChanged(ledger, 0, false, false, "test ready"));
        }
        Plan = new(api.World); Plan.Include(player.Player);
        if (kind == EvidenceKind.InventoryFunding) Plan.Deduct(player.Player, s => s.Item?.Code.ToString() == "game:gear-rusty", 3);
        else Plan.Insert(player.Player, new(api.World.GetItem(new AssetLocation("game:gear-rusty")), 1), 3);
        var input = new JournalInventoryInput(player.Player.PlayerUID, "coins", 3, kind, SlotsHash(Plan));
        Request = new(RuntimeFixture.Id(), RuntimeFixture.Id(), player.Player.PlayerUID, "inventory.prepare", JournalInventoryCodec.Input(input));
        var person = new Party(PartyKind.Player, player.Player.PlayerUID); var server = new Party(PartyKind.Server, "server");
        var terms = new TransactionTerms(kind == EvidenceKind.InventoryFunding ? JournalTransactionKind.Transfer : JournalTransactionKind.Withdrawal,
            new("inventory", Request.TransactionId), kind == EvidenceKind.InventoryFunding ? person : server, kind == EvidenceKind.InventoryFunding ? server : person, ContractFixture.Map(3L), null, null);
        var events = ImmutableArray.Create<JournalPayload>(new TransactionOpened(terms));
        if (kind == EvidenceKind.InventoryDelivery)
        {
            var account = Bank.Read().Account(ledger, "coins")!; var coin = Assert.Single(account.Coins).Value;
            events = events.Add(new FundingCommitted(new([new(new(EndpointKind.Ledger, ledger), "coins", -3), new(new(EndpointKind.Held, Request.TransactionId), "coins", 3)],
                [new(ledger, "coins", coin.Id, coin, coin with { Quantity = coin.Quantity - 3 })], [],
                [new(ledger, "coins", Bank.Read().Ledger(ledger)!.Revision, account.Revision)], Bank.Read().CatalogueHash), true, null));
        }
        Bank.Submit(Request, 0, events, ContractFixture.Now);
        Provider = new(api, Bank.Read, () => { }, files);
        Policy.CheckEvidence = Provider.VerifyEvidence;
    }
    internal static string SlotsHash(CurrencyInventoryPlan plan) => JournalPersistence.Hash(plan.Records().Select(r => new JournalInventorySlot(r.Inventory, r.Index, r.Before, r.After)).ToImmutableArray());
    internal JournalRequest AcceptPlan(CurrencyInventoryPlan plan)
    {
        var input = JsonSerializer.Deserialize<JournalInventoryInput>(Request.PayloadJson)! with { SlotsHash = SlotsHash(plan) };
        var request = Request with { Id = RuntimeFixture.Id(), TransactionId = RuntimeFixture.Id(), PayloadJson = JournalInventoryCodec.Input(input) };
        var terms = Bank.Read().Transaction(Request.TransactionId)!.Terms with { Origin = new("inventory", request.TransactionId) };
        Bank.Submit(request, 0, [new TransactionOpened(terms)], ContractFixture.Now); return request;
    }
    internal OperationEvidence Prepare() => Provider.Prepare(RuntimeFixture.As(Player), Request, Player.Player, Plan);
    internal OperationEvidence Apply() => Provider.Apply(RuntimeFixture.As(Player), Request.Id, Player.Player);
    internal void Settle(OperationEvidence proof)
    {
        var movement = new MoneyMovement([new(new(proof.Kind == EvidenceKind.InventoryFunding ? EndpointKind.Inventory : EndpointKind.Held,
            proof.Kind == EvidenceKind.InventoryFunding ? Player.Player.PlayerUID : Request.TransactionId), "coins", -3),
            new(new(proof.Kind == EvidenceKind.InventoryFunding ? EndpointKind.Held : EndpointKind.Inventory,
                proof.Kind == EvidenceKind.InventoryFunding ? Request.TransactionId : Player.Player.PlayerUID), "coins", 3)], [], [proof], [], Bank.Read().CatalogueHash);
        CoordinatorFixture.Submit(Bank, Request.TransactionId, proof.Kind == EvidenceKind.InventoryFunding ? new FundingCommitted(movement, true, null) : new HeldDelivered(movement));
    }
    public void Dispose() => Provider.Dispose();
}

public sealed class JournalInventoryProviderScenarios : AtlasScenarioBase
{
    private async Task<ITestPlayer> Player(string name)
    {
        var p = await World.JoinPlayer(name); World.Api.Permissions.SetRole(p.Player, "suplayer");
        World.Api.Permissions.RevokePrivilege(p.Player.PlayerUID, Privilege.controlserver, false); World.Api.Permissions.DenyPrivilege(p.Player.PlayerUID, Privilege.controlserver);
        var hotbar = p.Player.InventoryManager.GetOwnInventory("hotbar"); foreach (var slot in hotbar) slot.Itemstack = null;
        Hold(p, 5); return p;
    }
    private void Hold(ITestPlayer player, int quantity)
    {
        var slot = player.Player.InventoryManager.ActiveHotbarSlot;
        slot.Itemstack = quantity == 0 ? null : new(World.Api.World.GetItem(new AssetLocation("game:gear-rusty")), quantity);
        slot.Itemstack?.Attributes.SetString("mint-note", "preserved native attributes"); slot.MarkDirty();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task AcceptedIntentNativeReceiptAndCentralSettlementPreventDuplicateDebit()
    {
        var p = await Player("JiDebit"); var other = await Player("JiOutside"); using var f = new InventoryProviderFixture(World.Api, p);
        Assert.Throws<UnauthorizedAccessException>(() => f.Provider.Prepare(RuntimeFixture.As(other), f.Request, p.Player, f.Plan));
        var prepared = f.Prepare(); Assert.Equal(OperationOutcome.Prepared, prepared.Outcome); Assert.Equal(5, p.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        Assert.Throws<InvalidDataException>(() => { using var duplicate = new JournalInventoryProvider(World.Api, f.Bank.Read, () => { }); });
        var proof = f.Apply(); f.Provider.VerifyEvidence(proof); Assert.Equal(2, p.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        Assert.Equal(proof, f.Apply()); Assert.Equal(2, p.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        Assert.Throws<InvalidDataException>(() => f.Provider.VerifyEvidence(proof with { PayloadHash = new string('A', 64) }));
        f.Settle(proof); Hold(p, 7); // A matching persistent receipt permits later legitimate inventory use.
        Assert.Equal(OperationOutcome.Completed, f.Provider.Reconcile(RuntimeFixture.As(p), f.Request.Id, p.Player).Outcome);
        Assert.Equal(7, p.Player.InventoryManager.ActiveHotbarSlot.StackSize); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task PlanCannotSpendAnUnacceptedIntentOrChangeItsAmountOrNonCurrencyItems()
    {
        var p = await Player("JiIntent"); using var f = new InventoryProviderFixture(World.Api, p);
        Assert.Throws<InvalidOperationException>(() => f.Provider.Prepare(RuntimeFixture.As(p), f.Request with { Id = RuntimeFixture.Id() }, p.Player, f.Plan));
        var wrong = new CurrencyInventoryPlan(World.Api.World); wrong.Include(p.Player); wrong.Deduct(p.Player, s => s.Item?.Code.ToString() == "game:gear-rusty", 2);
        Assert.Throws<InvalidDataException>(() => f.Provider.Prepare(RuntimeFixture.As(p), f.Request, p.Player, wrong));
        var second = p.Player.InventoryManager.GetOwnInventory("hotbar")[1]!; second.Itemstack = new(World.Api.World.GetItem(new AssetLocation("game:ingot-iron")), 1);
        var mixed = new CurrencyInventoryPlan(World.Api.World); mixed.Include(p.Player); mixed.Deduct(p.Player, _ => true, 6);
        Assert.Throws<InvalidDataException>(() => f.Provider.Prepare(RuntimeFixture.As(p), f.Request, p.Player, mixed));
        Assert.Equal(5, p.Player.InventoryManager.ActiveHotbarSlot.StackSize); Assert.Equal(1, second!.StackSize);
        second.Itemstack = null; // Restore the original plan's unchanged pre-image.
        f.Prepare(); f.Apply(); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task UnresolvedOrContradictoryJournalOutcomesNeverOverwriteInventory()
    {
        var p = await Player("JiUnresolved"); using var f = new InventoryProviderFixture(World.Api, p); f.Prepare(); var proof = f.Apply();
        Assert.Throws<JournalRecoveryException>(() => f.Provider.Reconcile(RuntimeFixture.As(p), f.Request.Id, p.Player));
        Assert.Equal(2, p.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        Assert.Equal(proof, f.Provider.Observe(RuntimeFixture.As(p), f.Request.Id, p.Player));
        // A completed native proof alone does not establish financial settlement.
        CoordinatorFixture.Submit(f.Bank, f.Request.TransactionId, new EvidenceRecorded(proof));
        Assert.Throws<JournalRecoveryException>(() => f.Provider.Reconcile(RuntimeFixture.As(p), f.Request.Id, p.Player));
        Assert.Equal(2, p.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        f.Provider.Observe(RuntimeFixture.Admin, f.Request.Id, p.Player); f.Settle(proof);
        Assert.Equal(OperationOutcome.Completed, f.Provider.Reconcile(RuntimeFixture.Admin, f.Request.Id, p.Player).Outcome); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task EvenAnAcceptedSlotFingerprintCannotAuthorizeWrongValueOrNonCurrencyChanges()
    {
        var p = await Player("JiValue"); using var f = new InventoryProviderFixture(World.Api, p);
        var wrong = new CurrencyInventoryPlan(World.Api.World); wrong.Include(p.Player); wrong.Deduct(p.Player, _ => true, 2);
        Assert.Throws<InvalidDataException>(() => f.Provider.Prepare(RuntimeFixture.As(p), f.AcceptPlan(wrong), p.Player, wrong));
        var second = p.Player.InventoryManager.GetOwnInventory("hotbar")[1]!; second.Itemstack = new(World.Api.World.GetItem(new AssetLocation("game:ingot-iron")), 1);
        var mixed = new CurrencyInventoryPlan(World.Api.World); mixed.Include(p.Player); mixed.Deduct(p.Player, _ => true, 6);
        Assert.Throws<InvalidDataException>(() => f.Provider.Prepare(RuntimeFixture.As(p), f.AcceptPlan(mixed), p.Player, mixed));
        Assert.Equal(5, p.Player.InventoryManager.ActiveHotbarSlot.StackSize); Assert.Equal(1, second.StackSize); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task KnownCancelledPlanRestoresOnlyKnownImagesAndUnknownSlotsNeedReview()
    {
        var p = await Player("JiCancelled"); using var f = new InventoryProviderFixture(World.Api, p); f.Prepare();
        Hold(p, 2); // Same attribute-preserving after image, but no completion receipt.
        CoordinatorFixture.Submit(f.Bank, f.Request.TransactionId, new TransactionCancelled("test cancellation"));
        var proof = f.Provider.Reconcile(RuntimeFixture.Admin, f.Request.Id, p.Player);
        Assert.Equal(OperationOutcome.NotCompleted, proof.Outcome); Assert.Equal(5, p.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        Assert.Throws<InvalidDataException>(() => f.Apply()); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task MissingReceiptReplaysCommittedDebitOnceButNeverOverwritesUnknownImage()
    {
        var p = await Player("JiReplay"); using var f = new InventoryProviderFixture(World.Api, p); f.Prepare(); var proof = f.Apply(); f.Settle(proof);
        p.Player.Entity.Attributes.RemoveAttribute(JournalInventoryProvider.ReceiptPrefix + f.Request.Id); Hold(p, 9);
        Assert.Throws<JournalRecoveryException>(() => f.Provider.Reconcile(RuntimeFixture.Admin, f.Request.Id, p.Player)); Assert.Equal(9, p.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        Hold(p, 5); Assert.Equal(OperationOutcome.Completed, f.Provider.Reconcile(RuntimeFixture.Admin, f.Request.Id, p.Player).Outcome); Assert.Equal(2, p.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        f.Provider.Reconcile(RuntimeFixture.Admin, f.Request.Id, p.Player); Assert.Equal(2, p.Player.InventoryManager.ActiveHotbarSlot.StackSize); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task HeldDeliveryProducesAReceiptAndReconcilesWithoutDuplicatingOutput()
    {
        var p = await Player("JiDelivery"); Hold(p, 0); using var f = new InventoryProviderFixture(World.Api, p, EvidenceKind.InventoryDelivery); f.Prepare(); var proof = f.Apply();
        Assert.Equal(3, p.Player.InventoryManager.ActiveHotbarSlot.StackSize); f.Settle(proof);
        p.Player.Entity.Attributes.RemoveAttribute(JournalInventoryProvider.ReceiptPrefix + f.Request.Id); p.Player.InventoryManager.ActiveHotbarSlot.Itemstack = null;
        f.Provider.Reconcile(RuntimeFixture.Admin, f.Request.Id, p.Player); Assert.Equal(3, p.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        f.Provider.Reconcile(RuntimeFixture.Admin, f.Request.Id, p.Player); Assert.Equal(3, p.Player.InventoryManager.ActiveHotbarSlot.StackSize); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task EvidenceWriteFailuresBeforeAndAfterApplicationBlockFurtherNativeWork()
    {
        var p = await Player("JiFileFailure"); var files = new InventoryEvidenceMemory(); using var f = new InventoryProviderFixture(World.Api, p, files: files);
        files.BeforeWrite = () => throw new IOException("before evidence write");
        Assert.Throws<JournalRecoveryException>(() => f.Prepare()); Assert.Equal(5, p.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        Assert.Empty(files.Data); files.BeforeWrite = null; f.Provider.Dispose();
        using var recovered = new JournalInventoryProvider(World.Api, f.Bank.Read, () => { }, files);
        recovered.Prepare(RuntimeFixture.As(p), f.Request, p.Player, f.Plan);
        files.AfterWrite = () => throw new IOException("after evidence write");
        Assert.Throws<JournalRecoveryException>(() => recovered.Apply(RuntimeFixture.As(p), f.Request.Id, p.Player)); Assert.Equal(2, p.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        Assert.Throws<JournalRecoveryException>(() => recovered.VerifyEvidence(null!)); files.AfterWrite = null;
        Assert.Equal(JournalInventoryStage.Applied, JournalInventoryCodec.Decode(files.Data[f.Request.Id]).Stage); recovered.Dispose();
        using var reopened = new JournalInventoryProvider(World.Api, f.Bank.Read, () => { }, files); f.Policy.CheckEvidence = reopened.VerifyEvidence;
        var proof = reopened.Observe(RuntimeFixture.Admin, f.Request.Id, p.Player); Assert.Equal(OperationOutcome.Completed, proof.Outcome);
        f.Settle(proof); reopened.Reconcile(RuntimeFixture.Admin, f.Request.Id, p.Player);
        Assert.Equal(2, p.Player.InventoryManager.ActiveHotbarSlot.StackSize); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task RestorationEvidenceRequiresAPlayerReceiptOrSettledJournalDecision()
    {
        var p = await Player("JiRestoreProof"); using var f = new InventoryProviderFixture(World.Api, p); f.Prepare();
        // Change an untouched slot: the native plan rejects before writes, while
        // its changed currency slots are still safe to establish as restored.
        p.Player.InventoryManager.GetOwnInventory("hotbar")[1]!.Itemstack = new(World.Api.World.GetItem(new AssetLocation("game:ingot-iron")), 1);
        Assert.Throws<JournalRecoveryException>(() => f.Apply()); Assert.Equal(5, p.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        var proof = f.Provider.Observe(RuntimeFixture.Admin, f.Request.Id, p.Player); Assert.Equal(OperationOutcome.NotCompleted, proof.Outcome);
        f.Provider.VerifyEvidence(proof);
        p.Player.Entity.Attributes.RemoveAttribute(JournalInventoryProvider.ReceiptPrefix + f.Request.Id);
        Assert.Throws<InvalidDataException>(() => f.Provider.VerifyEvidence(proof)); Assert.Equal(5, p.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        CoordinatorFixture.Submit(f.Bank, f.Request.TransactionId, new TransactionCancelled("known unsuccessful native attempt"));
        f.Provider.Reconcile(RuntimeFixture.Admin, f.Request.Id, p.Player); f.Provider.VerifyEvidence(proof); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ChangedSlotsAreNotSilentlyReplacedAndLedgerHostRefusesProviderEvidence()
    {
        var p = await Player("JiChanged"); using var f = new InventoryProviderFixture(World.Api, p); f.Prepare(); Hold(p, 9);
        Assert.Throws<JournalRecoveryException>(() => f.Apply()); Assert.Equal(9, p.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        using var host = new JournalRuntime(World.Api, RuntimeFixture.Catalogue, _ => null, new(AllowFreshInitialization: true)); host.Load();
        Assert.False(host.IsReady); Assert.Contains("Inventory provider evidence", host.LoadError!.Message); await World.SaveNow();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task LedgerOnlyHostCannotBypassFinalizedInventoryRecoveryWhenSidecarsAreMissing()
    {
        var p = await Player("JiHostGuard");
        using (var store = new WorldSaveJournalStore(World.Api))
        using (var f = new InventoryProviderFixture(World.Api, p, files: new InventoryEvidenceMemory(), storage: store))
        {
            f.Prepare(); f.Settle(f.Apply()); var ledger = Assert.Single(f.Bank.Snapshot().Ledgers);
            CoordinatorFixture.Submit(f.Bank, RuntimeFixture.Id(), new TransactionOpened(JournalLedgerAdapter.Terms(JournalTransactionKind.LedgerAdministration,
                ledger.Id, ledger.Owner, ledger.Owner)), new LedgerStatusChanged(ledger.Id, 0, false, false, "test delivery"));
            string group = RuntimeFixture.Id(); var stack = new ItemStack(World.Api.World.GetItem(new AssetLocation("game:gear-rusty")), 1);
            var movement = new MoneyMovement([new(new(EndpointKind.Held, f.Request.TransactionId), "coins", -3), new(new(EndpointKind.Ledger, ledger.Id), "coins", 3)],
                [new(ledger.Id, "coins", group, null, new(group, "1", CurrencyInventoryPlan.Encode(stack)!, 3, 1))], [], [new(ledger.Id, "coins", 1, 0)], f.Bank.Read().CatalogueHash);
            CoordinatorFixture.Submit(f.Bank, f.Request.TransactionId, new HeldDelivered(movement));
            Assert.NotNull(f.Bank.Read().Transaction(f.Request.TransactionId)!.FinalizedUtc); await World.SaveNow();
        }
        var before = World.Api.WorldManager.SaveGame.GetData(JournalPersistence.RootKey).ToArray();
        using var host = new JournalRuntime(World.Api, RuntimeFixture.Catalogue, _ => null); host.Load();
        Assert.False(host.IsReady); Assert.Contains("Inventory provider receipts", host.LoadError!.Message);
        Assert.Equal(before, World.Api.WorldManager.SaveGame.GetData(JournalPersistence.RootKey));
    }
}

public sealed class JournalInventoryCodecTests
{
    private static JournalInventoryRecord Record()
    {
        var slots = ImmutableArray.Create(new JournalInventorySlot("hotbar", 0, "before", "after"));
        var input = new JournalInventoryInput("alice", "coins", 3, EvidenceKind.InventoryFunding, JournalPersistence.Hash(slots));
        var request = new JournalRequest(RuntimeFixture.Id(), RuntimeFixture.Id(), "alice", "inventory.prepare", JournalInventoryCodec.Input(input));
        var op = new JournalInventoryOperation(1, "world", request, input, new string('A', 64), slots);
        return new(op, JournalPersistence.Hash(op), JournalInventoryStage.Prepared, null);
    }
    [Theory]
    [InlineData("unknown-field")] [InlineData("missing-stage")] [InlineData("checksum")] [InlineData("duplicate-slot")]
    [InlineData("foreign-inventory")] [InlineData("unknown-stage")] [InlineData("wrong-input")] [InlineData("oversized")]
    public void CorruptOrUnsupportedEvidenceIsRejected(string fault)
    {
        var record = Record();
        if (fault == "checksum") record = record with { Hash = new string('B', 64) };
        if (fault == "unknown-stage") record = record with { Stage = (JournalInventoryStage)99 };
        if (fault is "duplicate-slot" or "foreign-inventory" or "wrong-input")
        {
            var op = record.Operation;
            op = fault switch { "duplicate-slot" => op with { Slots = op.Slots.Add(op.Slots[0]) }, "foreign-inventory" => op with { Slots = [op.Slots[0] with { Inventory = "creative" }] },
                _ => op with { Input = op.Input with { Amount = 4 } } };
            record = record with { Operation = op, Hash = JournalPersistence.Hash(op) };
        }
        byte[] bytes = JournalInventoryCodec.Encode(record);
        if (fault == "unknown-field") bytes = TextEncoding.UTF8.GetBytes(TextEncoding.UTF8.GetString(bytes).Insert(1, "\"Unexpected\":true,"));
        if (fault == "missing-stage") bytes = TextEncoding.UTF8.GetBytes(TextEncoding.UTF8.GetString(bytes).Replace("\"Stage\":0,", ""));
        if (fault == "oversized") bytes = new byte[JournalInventoryCodec.MaxBytes + 1];
        Assert.ThrowsAny<Exception>(() => JournalInventoryCodec.Decode(bytes));
    }
    [Fact]
    public void NativeEvidenceFilesVerifyWritesAndPreserveInterruptedTemporaryFiles()
    {
        string path = Path.Combine(Path.GetTempPath(), "ssff-inventory-evidence-" + RuntimeFixture.Id()); var files = new JournalInventoryFiles(path); var record = Record();
        var bytes = JournalInventoryCodec.Encode(record); files.Write(record.Operation.Request.Id, null, bytes); Assert.Equal(bytes, files.Read(record.Operation.Request.Id));
        Assert.Throws<InvalidDataException>(() => files.Write(record.Operation.Request.Id, null, bytes));
        Assert.Throws<InvalidDataException>(() => files.Write(record.Operation.Request.Id, [0], bytes));
        Assert.Equal(record.Hash, JournalInventoryCodec.Decode(files.Read(record.Operation.Request.Id)).Hash);
        File.WriteAllText(Path.Combine(path, "interrupted.tmp"), "evidence"); Assert.Throws<InvalidDataException>(() => files.Ids()); Assert.True(File.Exists(Path.Combine(path, "interrupted.tmp")));
    }
}
