using Atlas.Api;
using Atlas.XUnit;
using System.Text.Json;
using FactionFramework;
using FactionFramework.EconomyJournal;
using HarmonyLib;
using Microsoft.Data.Sqlite;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.Common.Database;
using Xunit;

namespace EconomyJournalPrototype;

internal enum WalletCrashSave { PayerOnly, RecipientOnly, Both }

internal sealed record WalletCrashEvidence(string World, long SavedSequence, string TransactionId, WalletCrashSave Saved,
    Dictionary<string, string> SidecarHashes, string IntentHash)
{
    internal const string Filename = "wallet-crash-evidence.json";
}

public sealed class PackagedJournalForcedStopWriter : AtlasScenarioBase
{
    internal sealed record CrashBoundary(IGameDbConnection Connection, string Handoff, string Data, string World,
        Action<SqliteConnection> Verify, string? SkipPlayerUid);
    private static CrashBoundary? boundary;
    private static Action<string>? beforeWalletApply;

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task LeaveNativePlayerReceiptsAheadOfTheWorldAndExitWithoutShutdown()
    {
        // The opt-in runner uses its own output directory and process. A normal
        // test invocation cannot reach the deliberate process exit.
        string handoff = Environment.GetEnvironmentVariable("SSFF_FORCED_STOP_HANDOFF")
            ?? throw new InvalidOperationException("Use the isolated forced-stop test runner.");
        Assert.False(File.Exists(handoff));
        var api = World.Api;
        var host = PackagedJournalForcedStopReader.Host(api);
        var player = await World.JoinPlayer(PackagedJournalForcedStopReader.PlayerName);
        await World.Until(() => host.BillingNativeSave!.Published(0), timeoutTicks: 3000);
        var slot = player.Player.InventoryManager.ActiveHotbarSlot;
        slot.Itemstack = new(api.World.GetItem(new AssetLocation("game:gear-rusty")), 10);
        slot.MarkDirty();
        await JournalEconomyCommandScenarios.Say(player, "/ledger deposit me gears 4", "Deposit completed");
        string ledger = host.Read().Ledger(new Party(PartyKind.Player, player.Player.PlayerUID))!.Id;
        string group = Assert.Single(host.Read().Account(ledger, "gears")!.Coins.Keys);
        await World.SaveNow();
        long saved = host.Read().Sequence;
        Assert.True(host.BillingNativeSave!.Published(saved));

        await JournalEconomyCommandScenarios.Say(player, "/ledger deposit me gears 1", "Deposit completed");
        // Ask for the inverse movement through the actual withdrawal command.
        await JournalEconomyCommandScenarios.Say(player, $"/ledger withdraw me gears {group} 2", "Withdrawal completed");
        Assert.Equal(3, host.Read().Balance(ledger, "gears"));
        Assert.Equal(7, PackagedJournalForcedStopReader.Carried(player));
        Assert.Equal(saved, host.BillingNativeSave.SavedRoot()!.Sequence);
        string path = Path.GetDirectoryName(api.GetOrCreateDataPath("ModConfig"))!;
        string world = Directory.GetFiles(api.GetOrCreateDataPath("Saves"), "*.vcdbs").Single();
        string inventory = api.GetOrCreateDataPath("FactionFrameworkJournalInventory/" + JournalPersistence.Hash(host.Read().WorldId));
        var ids = Directory.GetFiles(inventory, "*.json").Select(File.ReadAllBytes).Select(JournalInventoryCodec.Decode)
            .Where(record => record.Operation.CrashFence!.AcceptedSequence > saved).Select(record => record.Operation.Request.Id).ToArray();
        Assert.Equal(2, ids.Length);
        await CrashDuringSave(new(host.BillingNativeSave.Connection, handoff, path, world,
            db => Assert.All(ids, id => Assert.True(HasReceipt(ReadPlayer(db, player.Player.PlayerUID), id))), null), async () => await World.SaveNow());
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public Task LeaveOnlyTheWalletPayerSavedAndExitWithoutShutdown() => CrashWithWalletSave(WalletCrashSave.PayerOnly);

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public Task LeaveOnlyTheWalletRecipientSavedAndExitWithoutShutdown() => CrashWithWalletSave(WalletCrashSave.RecipientOnly);

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public Task LeaveBothWalletPlayersSavedAndExitWithoutShutdown() => CrashWithWalletSave(WalletCrashSave.Both);

    private async Task CrashWithWalletSave(WalletCrashSave savedPlayers)
    {
        string handoff = Environment.GetEnvironmentVariable("SSFF_FORCED_STOP_HANDOFF")
            ?? throw new InvalidOperationException("Use the isolated forced-stop test runner.");
        Assert.False(File.Exists(handoff));
        var api = World.Api;
        var host = PackagedJournalForcedStopReader.Host(api);
        var payer = await World.JoinPlayer(PackagedJournalForcedStopReader.WalletPayerName);
        var recipient = await World.JoinPlayer(PackagedJournalForcedStopReader.WalletRecipientName);
        await World.Until(() => host.BillingNativeSave!.Published(0), timeoutTicks: 3000);
        var gear = api.World.GetItem(new AssetLocation("game:gear-rusty"));
        foreach (var (player, quantity) in new[] { (payer, 10), (recipient, 2) })
        {
            var slot = player.Player.InventoryManager.ActiveHotbarSlot;
            slot.Itemstack = new(gear, quantity);
            slot.MarkDirty();
        }

        await World.SaveNow();
        long saved = host.Read().Sequence;
        var native = host.BillingNativeSave!;
        Assert.True(native.Published(saved));
        string source = Path.GetDirectoryName(api.GetOrCreateDataPath("ModConfig"))!;
        string worldFile = Directory.GetFiles(api.GetOrCreateDataPath("Saves"), "*.vcdbs").Single();
        string payerUid = payer.Player.PlayerUID, recipientUid = recipient.Player.PlayerUID;
        byte[] payerBefore, recipientBefore;
        using (var db = OpenSavedWorld(worldFile))
        {
            payerBefore = ReadPlayer(db, payerUid);
            recipientBefore = ReadPlayer(db, recipientUid);
        }

        string quote = await JournalEconomyCommandScenarios.Say(payer,
            $"/currency pay {PackagedJournalForcedStopReader.WalletRecipientName} gears 3", "/currency confirm");
        string confirm = Assert.Single(quote.Split('\n'), line => line.StartsWith("/currency confirm ", StringComparison.Ordinal)).Trim();
        string transaction = confirm.Split(' ')[^1];
        string world = host.Read().WorldId;
        string directory = api.GetOrCreateDataPath("FactionFrameworkJournalInventory/" + JournalPersistence.Hash(world));
        string walletPath = Path.Combine(directory, "wallets", transaction + ".json");
        var applied = new List<string>();
        var hook = new Harmony("ssff.tests.wallet-intent");
        beforeWalletApply = id =>
        {
            var intent = JsonSerializer.Deserialize<JournalWalletRecovery>(File.ReadAllBytes(walletPath), JournalInventoryCodec.Options)!;
            Assert.Equal(JournalWalletRecoveryStatus.Prepared, intent.Status);
            Assert.Equal(transaction, intent.Intent.Opening.Id);
            Assert.Equal(JournalPersistence.HashBytes(payerBefore), intent.Intent.PayerRow);
            Assert.Equal(JournalPersistence.HashBytes(recipientBefore), intent.Intent.RecipientRow);
            Assert.Contains(id, new[] { intent.Intent.Funding.Id, intent.Intent.Delivery.Id });
            if (applied.Count == 0)
            {
                Assert.Equal(10, PackagedJournalForcedStopReader.Carried(payer));
                Assert.Equal(2, PackagedJournalForcedStopReader.Carried(recipient));
            }
            applied.Add(id);
        };
        try
        {
            hook.Patch(AccessTools.Method(typeof(JournalInventoryProvider), nameof(JournalInventoryProvider.Apply)),
                prefix: new(typeof(PackagedJournalForcedStopWriter), nameof(VerifyWalletIntentBeforeApply)));
            await JournalEconomyCommandScenarios.Say(payer, confirm, "Paid 3 gears");
        }
        finally { beforeWalletApply = null; hook.UnpatchAll(hook.Id); }
        Assert.Equal(new[] { JournalInventoryPayments.IdFor(transaction, "funding"), JournalInventoryPayments.IdFor(transaction, "delivery") }, applied);
        Assert.Equal(7, PackagedJournalForcedStopReader.Carried(payer));
        Assert.Equal(5, PackagedJournalForcedStopReader.Carried(recipient));
        Assert.Equal(saved, native.SavedRoot()!.Sequence);

        var records = Directory.GetFiles(directory, "*.json").Select(File.ReadAllBytes).Select(JournalInventoryCodec.Decode)
            .Where(record => record.Operation.Request.TransactionId == transaction).ToArray();
        var payerReceipt = Assert.Single(records, record => record.Operation.Input.Player == payerUid);
        var recipientReceipt = Assert.Single(records, record => record.Operation.Input.Player == recipientUid);
        Assert.All(records, record => Assert.Equal(JournalInventoryStage.Applied, record.Stage));
        var sidecars = records.Select(record => record.Operation.Request.Id)
            .ToDictionary(id => id, id => JournalPersistence.HashBytes(File.ReadAllBytes(Path.Combine(directory, id + ".json"))));
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(handoff)!, WalletCrashEvidence.Filename),
            JsonSerializer.Serialize(new WalletCrashEvidence(world, saved, transaction, savedPlayers, sidecars,
                JournalPersistence.HashBytes(File.ReadAllBytes(walletPath)))));

        // Suppress one player write only for split saves. Both-player saves use the engine's normal order.
        string? skipped = savedPlayers switch
        {
            WalletCrashSave.PayerOnly => recipientUid,
            WalletCrashSave.RecipientOnly => payerUid,
            _ => null
        };
        void VerifyPlayer(SqliteConnection db, JournalInventoryRecord receipt, byte[] previousRow)
        {
            byte[] row = ReadPlayer(db, receipt.Operation.Input.Player);
            if (receipt.Operation.Input.Player == skipped)
            {
                Assert.Equal(previousRow, row);
                Assert.False(HasReceipt(row, receipt.Operation.Request.Id));
            }
            else Assert.True(HasReceipt(row, receipt, applied: true), $"The applied receipt is missing for {receipt.Operation.Request.Id}.");
        }
        await CrashDuringSave(new(native.Connection, handoff, source, worldFile, db =>
        {
            VerifyPlayer(db, payerReceipt, payerBefore);
            VerifyPlayer(db, recipientReceipt, recipientBefore);
        }, skipped), async () => await World.SaveNow());
    }

    private static void VerifyWalletIntentBeforeApply(string id) => beforeWalletApply?.Invoke(id);

    internal static async Task CrashDuringSave(CrashBoundary crash, System.Func<Task> save)
    {
        var hook = new Harmony("ssff.tests.forced-stop");
        boundary = crash;
        try
        {
            var type = crash.Connection.GetType();
            if (crash.SkipPlayerUid != null)
                hook.Patch(AccessTools.Method(type, nameof(IGameDbConnection.SetPlayerData)),
                    prefix: new(typeof(PackagedJournalForcedStopWriter), nameof(KeepPreviousPlayerRow)));
            hook.Patch(AccessTools.Method(type, nameof(IGameDbConnection.StoreGameData)),
                prefix: new(typeof(PackagedJournalForcedStopWriter), nameof(StopBeforeWorldWrite)));
            await save();
            Assert.Fail("The native world save returned without reaching the crash boundary.");
        }
        finally { boundary = null; hook.UnpatchAll(hook.Id); }
    }

    private static bool KeepPreviousPlayerRow(IGameDbConnection __instance, string playeruid)
        => boundary is not { } crash || !ReferenceEquals(__instance, crash.Connection) || playeruid != crash.SkipPlayerUid;

    private static SqliteConnection OpenSavedWorld(string path)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, DefaultTimeout = 5, Pooling = false }.ToString());
        db.Open();
        return db;
    }

    internal static byte[] ReadPlayer(SqliteConnection db, string uid)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "select data from playerdata where playeruid = $uid";
        cmd.Parameters.AddWithValue("$uid", uid);
        return (byte[])(cmd.ExecuteScalar() ?? throw new InvalidOperationException("The expected player row was not saved."));
    }

    private static bool HasReceipt(byte[] bytes, string id)
        => bytes.AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes(JournalInventoryProvider.ReceiptPrefix + id)) >= 0;

    private static bool HasReceipt(byte[] row, JournalInventoryRecord record, bool applied)
    {
        using var image = new MemoryStream();
        using var writer = new BinaryWriter(image);
        writer.Write(JournalInventoryProvider.ReceiptPrefix + record.Operation.Request.Id);
        writer.Write(JournalPersistence.Hash(new { record.Hash, applied }));
        return row.AsSpan().IndexOf(image.ToArray()) >= 0;
    }

    internal static void AssertSavedRollbackReceipt(SqliteConnection db, JournalInventoryRecord record)
    {
        byte[] row = ReadPlayer(db, record.Operation.Input.Player);
        Assert.True(HasReceipt(row, record, applied: false), "The native player row has no rollback receipt.");
        Assert.False(HasReceipt(row, record, applied: true), "The native player row still has the applied receipt.");
    }

    internal static void AssertSavedAppliedReceipt(SqliteConnection db, JournalInventoryRecord record)
    {
        byte[] row = ReadPlayer(db, record.Operation.Input.Player);
        Assert.True(HasReceipt(row, record, applied: true), "The native player row has no applied receipt.");
        Assert.False(HasReceipt(row, record, applied: false), "The native player row has a rollback receipt.");
    }

    private static void StopBeforeWorldWrite(IGameDbConnection __instance)
    {
        if (boundary is not { } current || !ReferenceEquals(__instance, current.Connection)) return;
        using var db = OpenSavedWorld(current.World);
        current.Verify(db);
        // Materialize the committed SQLite view (including WAL records) before
        // the abrupt exit. The pending native metadata write never executes.
        string snapshot = Path.ChangeExtension(current.Handoff, ".vcdbs");
        using (var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = snapshot, Pooling = false }.ToString()))
        { target.Open(); db.BackupDatabase(target); }
        File.WriteAllLines(current.Handoff, [current.Data, snapshot]);
        System.Diagnostics.Process.GetCurrentProcess().Kill();
    }
}

[AtlasWorld(SaveFile = "PackagedForcedStopSeed/atlas.vcdbs")]
[AtlasDataFiles("PackagedForcedStopSeed/data")]
public sealed class PackagedJournalForcedStopConflict : AtlasScenarioBase
{
    [AtlasScenario(TimeoutMs = 120000)]
    public async Task ChangedWalletRecipientSlotPreventsRollbackAndPreservesTheCredit()
    {
        var api = World.Api;
        var host = PackagedJournalForcedStopReader.Host(api);
        var expected = PackagedJournalForcedStopReader.ReadWalletEvidence(api);
        string? uid = null;
        (int Original, int Moved)? preserved = null;
        ItemSlot? moved = null;
        void MoveCoin(IServerPlayer player)
        {
            if (player.PlayerName != PackagedJournalForcedStopReader.WalletRecipientName) return;
            uid = player.PlayerUID;
            var slot = player.InventoryManager.ActiveHotbarSlot;
            Assert.Equal(5, slot.StackSize);
            moved = InventoryPaymentFixture.Slots(player).First(candidate => candidate.Empty);
            var coin = slot.Itemstack!.Clone();
            coin.StackSize = 1;
            slot.Itemstack.StackSize--;
            moved.Itemstack = coin;
            slot.MarkDirty();
            moved.MarkDirty();
        }
        void InspectDisconnect(IServerPlayer player)
        {
            if (player.PlayerUID == uid) preserved = (player.InventoryManager.ActiveHotbarSlot.StackSize, moved!.StackSize);
        }
        api.Event.PlayerJoin += MoveCoin;
        api.Event.PlayerDisconnect += InspectDisconnect;
        try
        {
            var joining = World.JoinPlayer(PackagedJournalForcedStopReader.WalletRecipientName);
            await World.Until(() => preserved.HasValue, timeoutTicks: 450);
            try { await joining; }
            catch (Exception) when (preserved.HasValue) { /* The expected disconnect can end the join. */ }
            Assert.Equal((4, 1), preserved);
            var payer = await World.JoinPlayer(PackagedJournalForcedStopReader.WalletPayerName);
            Assert.Equal(10, PackagedJournalForcedStopReader.Carried(payer));
            await World.SaveNow();
            Assert.Null(host.Read().Transaction(expected.TransactionId));
            PackagedJournalForcedStopReader.AssertWalletReceipts(api, expected);
        }
        finally
        {
            api.Event.PlayerJoin -= MoveCoin;
            api.Event.PlayerDisconnect -= InspectDisconnect;
        }
    }

    [AtlasScenario(TimeoutMs = 120000)]
    public async Task ChangedSlotPreventsLoginAndPreservesTheInventoryAndLedger()
    {
        var api = World.Api;
        var host = PackagedJournalForcedStopReader.Host(api);
        string? uid = null;
        int? preserved = null;
        void ChangeSlot(IServerPlayer player)
        {
            if (player.PlayerName != PackagedJournalForcedStopReader.PlayerName) return;
            uid = player.PlayerUID;
            var slot = player.InventoryManager.ActiveHotbarSlot;
            slot.Itemstack!.StackSize = 9;
            slot.MarkDirty();
        }
        void InspectDisconnect(IServerPlayer player)
        {
            if (player.PlayerUID == uid) preserved = player.InventoryManager.ActiveHotbarSlot.StackSize;
        }
        api.Event.PlayerJoin += ChangeSlot;
        api.Event.PlayerDisconnect += InspectDisconnect;
        try
        {
            var joining = World.JoinPlayer(PackagedJournalForcedStopReader.PlayerName);
            await World.Until(() => preserved.HasValue, timeoutTicks: 450);
            try { await joining; }
            catch (Exception) when (preserved.HasValue) { /* The expected disconnect can end the join. */ }
            Assert.Equal(9, preserved);
            string ledger = host.Read().Ledger(new Party(PartyKind.Player, uid!))!.Id;
            Assert.Equal(4, host.Read().Balance(ledger, "gears"));
        }
        finally
        {
            api.Event.PlayerJoin -= ChangeSlot;
            api.Event.PlayerDisconnect -= InspectDisconnect;
        }
    }
}

[AtlasWorld(SaveFile = "PackagedForcedStopSeed/atlas.vcdbs")]
[AtlasDataFiles("PackagedForcedStopSeed/data")]
[TestCaseOrderer("EconomyJournalPrototype.StageOrderer", "EconomyJournal.Prototype.Tests")]
public sealed class PackagedJournalForcedStopReader : AtlasScenarioBase
{
    internal const string PlayerName = "CrashGearTest";
    internal const string WalletPayerName = "CrashPayer";
    internal const string WalletRecipientName = "CrashPayee";

    internal static JournalRuntime Host(Vintagestory.API.Server.ICoreServerAPI api)
    {
        var mod = api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
        Assert.True(mod.StartupJournal is { IsReady: true }, mod.JournalStartupError);
        return mod.StartupJournal!;
    }

    internal static int Carried(ITestPlayer player) => InventoryPaymentFixture.Slots(player.Player)
        .Where(slot => slot.Itemstack?.Collectible.Code.ToString() == "game:gear-rusty").Sum(slot => slot.StackSize);

    [AtlasScenario(TimeoutMs = 120000)]
    public async Task StopAfterSavingTheWalletRollbackBeforeTheJournalWrite()
    {
        string handoff = Environment.GetEnvironmentVariable("SSFF_FORCED_STOP_RECOVERY_HANDOFF")
            ?? throw new InvalidOperationException("Use the isolated forced-stop test runner.");
        Assert.False(File.Exists(handoff));
        var api = World.Api;
        var expected = ReadWalletEvidence(api);
        AssertPriorWalletRoot(api, expected);
        var host = Host(api);
        Assert.Null(host.Read().Transaction(expected.TransactionId));
        string sidecars = WalletSidecars(api, expected);
        Assert.NotEqual(WalletCrashSave.Both, expected.Saved);
        bool payerSaved = expected.Saved == WalletCrashSave.PayerOnly;
        string id = JournalInventoryPayments.IdFor(expected.TransactionId, payerSaved ? "funding" : "delivery");
        var otherId = JournalInventoryPayments.IdFor(expected.TransactionId, payerSaved ? "delivery" : "funding");
        var rollback = JournalInventoryCodec.Decode(File.ReadAllBytes(Path.Combine(sidecars, id + ".json")));
        var other = JournalInventoryCodec.Decode(File.ReadAllBytes(Path.Combine(sidecars, otherId + ".json")));
        var wallet = JsonSerializer.Deserialize<JournalWalletRecovery>(
            File.ReadAllBytes(Path.Combine(sidecars, "wallets", expected.TransactionId + ".json")), JournalInventoryCodec.Options)!;
        Assert.Equal(payerSaved ? JournalWalletRecoveryStatus.RefundPending : JournalWalletRecoveryStatus.CreditRollbackPending, wallet.Status);
        string? otherRowHash = payerSaved ? wallet.Intent.RecipientRow : wallet.Intent.PayerRow;
        string data = Path.GetDirectoryName(api.GetOrCreateDataPath("ModConfig"))!;
        string worldFile = Directory.GetFiles(api.GetOrCreateDataPath("Saves"), "*.vcdbs").Single();
        var native = host.BillingNativeSave!;
        await PackagedJournalForcedStopWriter.CrashDuringSave(new(native.Connection, handoff, data, worldFile, db =>
        {
            PackagedJournalForcedStopWriter.AssertSavedRollbackReceipt(db, rollback);
            Assert.Equal(otherRowHash, JournalPersistence.HashBytes(PackagedJournalForcedStopWriter.ReadPlayer(db, other.Operation.Input.Player)));
        }, null), async () =>
        {
            var player = await World.JoinPlayer(payerSaved ? WalletPayerName : WalletRecipientName);
            Assert.Equal(rollback.Operation.Input.Player, player.Player.PlayerUID);
            Assert.Equal(payerSaved ? 10 : 2, Carried(player));
            await World.SaveNow();
        });
    }

    [AtlasScenario(TimeoutMs = 120000)]
    public async Task ResumeWalletCancellationAfterTheSecondForcedStop()
    {
        var api = World.Api;
        var expected = ReadWalletEvidence(api);
        AssertPriorWalletRoot(api, expected);
        var host = Host(api);
        // Neither participant has joined. Only the saved rollback receipt can authorize cancellation.
        await World.Until(() => host.Read().Transaction(expected.TransactionId)?.Cancelled == true, timeoutTicks: 450);
        var payer = await World.JoinPlayer(WalletPayerName);
        var recipient = await World.JoinPlayer(WalletRecipientName);
        string reason = expected.Saved == WalletCrashSave.PayerOnly ? "The saved payer debit was refunded." : "The saved recipient credit was rolled back.";
        await AssertWalletCancellation(host, expected, payer, recipient, expectedPayerCoins: 10, reason: reason);
        AssertWalletReceipts(api, expected);
        long cancelledAt = host.Read().Transaction(expected.TransactionId)!.LastSequence;
        await World.SaveNow();
        Assert.True(host.BillingNativeSave!.Published(cancelledAt));
        Console.WriteLine($"Wallet {expected.TransactionId}: cancellation resumed before either participant joined. Payer retained 10 gears, recipient retained 2.");
    }

    [AtlasScenario(TimeoutMs = 120000)]
    public async Task BothSavedWalletRequiresReviewWithoutPairedEvidence()
    {
        var api = World.Api;
        var expected = ReadWalletEvidence(api);
        Assert.Equal(WalletCrashSave.Both, expected.Saved);
        AssertPriorWalletRoot(api, expected);
        var save = api.WorldManager.SaveGame;
        byte[] root = save.GetData(JournalPersistence.RootKey);
        var mod = api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
        Assert.Null(mod.StartupJournal);
        Assert.Null(mod.Economy);
        Assert.Contains($"Carried payment {expected.TransactionId} has a saved recipient credit without conclusive payer evidence. Administrator review required.",
            mod.JournalStartupError);

        var payer = await World.JoinPlayer(WalletPayerName);
        var recipient = await World.JoinPlayer(WalletRecipientName);
        await World.SaveNow();
        Assert.Equal(7, Carried(payer));
        Assert.Equal(5, Carried(recipient));
        Assert.Equal(root, save.GetData(JournalPersistence.RootKey));
        string sidecars = WalletSidecars(api, expected);
        string funding = JournalInventoryPayments.IdFor(expected.TransactionId, "funding");
        string delivery = JournalInventoryPayments.IdFor(expected.TransactionId, "delivery");
        Assert.False(File.Exists(Path.Combine(sidecars, funding + ".json")));
        Assert.Equal(expected.SidecarHashes[delivery], JournalPersistence.HashBytes(File.ReadAllBytes(Path.Combine(sidecars, delivery + ".json"))));
        string walletPath = Path.Combine(WalletSidecars(api, expected), "wallets", expected.TransactionId + ".json");
        byte[] intent = File.ReadAllBytes(walletPath);
        Assert.Equal(expected.IntentHash, JournalPersistence.HashBytes(intent));
        var wallet = JsonSerializer.Deserialize<JournalWalletRecovery>(intent, JournalInventoryCodec.Options)!;
        Assert.Equal(wallet.Intent.Base.Hash, JournalPersistence.HashBytes(root));
        Console.WriteLine($"Wallet {expected.TransactionId}: the missing funding receipt required administrator review. Payer retained 7 gears and recipient retained 5.");
    }

    [AtlasScenario(TimeoutMs = 120000)]
    public async Task StopAfterRecoveringBothWalletChangesBeforeJournalWrite()
    {
        string handoff = Environment.GetEnvironmentVariable("SSFF_FORCED_STOP_RECOVERY_HANDOFF")
            ?? throw new InvalidOperationException("Use the isolated forced-stop test runner.");
        Assert.False(File.Exists(handoff));
        var api = World.Api;
        var expected = ReadWalletEvidence(api);
        Assert.Equal(WalletCrashSave.Both, expected.Saved);
        AssertPriorWalletRoot(api, expected);
        var host = Host(api);
        await World.Until(() => host.Read().Transaction(expected.TransactionId)?.FinalizedUtc != null, timeoutTicks: 450);
        Assert.Empty(api.World.AllOnlinePlayers);
        AssertCompletedWallet(host, expected);
        Assert.Equal(expected.SavedSequence, host.BillingNativeSave!.SavedRoot()!.Sequence);
        string sidecars = WalletSidecars(api, expected);
        var records = expected.SidecarHashes.Keys.Select(id => JournalInventoryCodec.Decode(File.ReadAllBytes(Path.Combine(sidecars, id + ".json")))).ToArray();
        string data = Path.GetDirectoryName(api.GetOrCreateDataPath("ModConfig"))!;
        string worldFile = Directory.GetFiles(api.GetOrCreateDataPath("Saves"), "*.vcdbs").Single();
        await PackagedJournalForcedStopWriter.CrashDuringSave(new(host.BillingNativeSave.Connection, handoff, data, worldFile,
            db => Assert.All(records, record => PackagedJournalForcedStopWriter.AssertSavedAppliedReceipt(db, record)), null),
            async () => await World.SaveNow());
    }

    [AtlasScenario(TimeoutMs = 120000)]
    public async Task S01_RecoveredWalletCompletionPostsOnceWhileBothPlayersAreOffline()
    {
        var api = World.Api;
        var expected = ReadWalletEvidence(api);
        Assert.Equal(WalletCrashSave.Both, expected.Saved);
        AssertPriorWalletRoot(api, expected);
        var host = Host(api);
        await World.Until(() => host.Read().Transaction(expected.TransactionId)?.FinalizedUtc != null, timeoutTicks: 450);
        Assert.Empty(api.World.AllOnlinePlayers);
        AssertCompletedWallet(host, expected);
        await VerifyRecoveredWalletReplay(host, expected);
        await World.SaveNow();
        Assert.True(host.BillingNativeSave!.Published(host.Read().Transaction(expected.TransactionId)!.LastSequence));
        CopyWalletIntentToRestartSeed(expected);
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S02_RecoveredWalletCompletionReopensAndReplaysItsOriginalReceipt()
    {
        var expected = ReadWalletEvidence(World.Api);
        var host = Host(World.Api);
        AssertCompletedWallet(host, expected);
        Assert.True(host.BillingNativeSave!.Published(host.Read().Transaction(expected.TransactionId)!.LastSequence));
        await VerifyRecoveredWalletReplay(host, expected, confirmNewPayment: true);
    }

    private static void AssertCompletedWallet(JournalRuntime host, WalletCrashEvidence expected)
    {
        var view = host.Read();
        var recovered = view.Transaction(expected.TransactionId)!;
        Assert.False(recovered.Cancelled);
        Assert.False(recovered.NeedsReview);
        Assert.NotNull(recovered.FinalizedUtc);
        Assert.Equal(3, recovered.Currencies["gears"].Collected);
        Assert.Equal(3, recovered.Currencies["gears"].Delivered);
        Assert.Equal(0, recovered.Currencies["gears"].AvailableHeld);
        Assert.Equal(expected.SidecarHashes.Keys.Order(), recovered.Evidence.Select(proof => proof.Id).Order());
        Assert.All(recovered.Evidence, proof => Assert.Equal(OperationOutcome.Completed, proof.Outcome));
        var commit = host.ReadAudit(history => Assert.Single(history), expected.TransactionId);
        Assert.Equal(JournalInventoryPayments.WalletCompletionAction, commit.Request.Action);
        Assert.Equal("server", commit.Request.Actor);
    }

    private async Task VerifyRecoveredWalletReplay(JournalRuntime host, WalletCrashEvidence expected, bool confirmNewPayment = false)
    {
        var payer = await World.JoinPlayer(WalletPayerName);
        var recipient = await World.JoinPlayer(WalletRecipientName);
        long sequence = host.Read().Sequence;
        await JournalEconomyCommandScenarios.Say(payer, "/currency confirm " + expected.TransactionId, "Payment already completed");
        Assert.Equal(sequence, host.Read().Sequence);
        Assert.Equal(7, Carried(payer));
        Assert.Equal(5, Carried(recipient));
        AssertWalletReceipts(World.Api, expected);
        if (confirmNewPayment)
        {
            string quote = await JournalEconomyCommandScenarios.Say(payer, $"/currency pay {WalletRecipientName} gears 1", "/currency confirm");
            string confirmation = Assert.Single(quote.Split('\n'), line => line.StartsWith("/currency confirm ", StringComparison.Ordinal)).Trim();
            await JournalEconomyCommandScenarios.Say(payer, confirmation, "Paid 1");
            Assert.Equal(6, Carried(payer));
            Assert.Equal(6, Carried(recipient));
            AssertCompletedWallet(host, expected);
        }
        payer.Player.Disconnect();
        recipient.Player.Disconnect();
        await World.Until(() => !payer.IsConnected && !recipient.IsConnected);
    }

    [AtlasScenario(TimeoutMs = 120000)]
    public async Task S01_WalletSplitSaveRefundsOnlyTheSavedDebit()
    {
        var api = World.Api;
        var expected = ReadWalletEvidence(api);
        AssertPriorWalletRoot(api, expected);
        var host = Host(api);
        var payer = await World.JoinPlayer(WalletPayerName);
        Assert.Equal(10, Carried(payer));
        await World.SaveNow();
        await World.Until(() => host.Read().Transaction(expected.TransactionId)?.Cancelled == true, timeoutTicks: 3000);

        var recipient = await World.JoinPlayer(WalletRecipientName);
        Assert.Equal(2, Carried(recipient));
        await AssertWalletCancellation(host, expected, payer, recipient, expectedPayerCoins: 10);
        AssertWalletReceipts(api, expected);

        await SaveWalletRestartWithAnExtraGear(expected, payer, recipient, payer);
        Console.WriteLine($"Wallet {expected.TransactionId}: payer restored to 10, recipient stayed at 2, original transaction cancelled.");
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S02_WalletSplitSavePreservesASecondRestartAndAReplay()
    {
        var host = Host(World.Api);
        var expected = ReadWalletEvidence(World.Api);
        var payer = await World.JoinPlayer(WalletPayerName);
        var recipient = await World.JoinPlayer(WalletRecipientName);
        await AssertWalletCancellation(host, expected, payer, recipient, expectedPayerCoins: 11);
    }

    private static async Task AssertWalletCancellation(JournalRuntime host, WalletCrashEvidence expected, ITestPlayer payer,
        ITestPlayer recipient, int expectedPayerCoins, int expectedRecipientCoins = 2, string reason = "The saved payer debit was refunded.")
    {
        var view = host.Read();
        var cancelled = view.Transaction(expected.TransactionId)!;
        Assert.True(cancelled.Cancelled);
        Assert.Equal(0, cancelled.Currencies["gears"].Delivered);
        Assert.Equal(0, cancelled.Currencies["gears"].AvailableHeld);
        Assert.Equal("server", view.Request(expected.TransactionId)!.Actor);
        Assert.Contains(reason, cancelled.CancellationReason);
        await JournalEconomyCommandScenarios.Say(payer, "/currency confirm " + expected.TransactionId, "Payment cancelled");
        Assert.Equal(view.Sequence, host.Read().Sequence);
        Assert.Equal(expectedPayerCoins, Carried(payer));
        Assert.Equal(expectedRecipientCoins, Carried(recipient));
    }

    [AtlasScenario(TimeoutMs = 120000)]
    public async Task S01_RecipientOnlyWalletSaveRollsBackTheSavedCredit()
    {
        var api = World.Api;
        var expected = ReadWalletEvidence(api);
        AssertPriorWalletRoot(api, expected);
        var host = Host(api);

        var recipient = await World.JoinPlayer(WalletRecipientName);
        Assert.Equal(2, recipient.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        await World.SaveNow();
        await World.Until(() => host.Read().Transaction(expected.TransactionId)?.Cancelled == true, timeoutTicks: 3000);
        var payer = await World.JoinPlayer(WalletPayerName);
        await AssertWalletCancellation(host, expected, payer, recipient, expectedPayerCoins: 10,
            reason: "The saved recipient credit was rolled back.");
        AssertWalletReceipts(api, expected);
        await SaveWalletRestartWithAnExtraGear(expected, payer, recipient, recipient);
        Console.WriteLine($"Wallet {expected.TransactionId}: recipient restored to 2 while payer was offline, payer retained 10, original transaction cancelled.");
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S02_RecipientOnlyWalletSavePreservesASecondRestartAndAReplay()
    {
        var host = Host(World.Api);
        var expected = ReadWalletEvidence(World.Api);
        var recipient = await World.JoinPlayer(WalletRecipientName);
        var payer = await World.JoinPlayer(WalletPayerName);
        await AssertWalletCancellation(host, expected, payer, recipient, expectedPayerCoins: 10, expectedRecipientCoins: 3,
            reason: "The saved recipient credit was rolled back.");
    }

    internal static WalletCrashEvidence ReadWalletEvidence(ICoreServerAPI api)
    {
        string data = Path.GetDirectoryName(api.GetOrCreateDataPath("ModConfig"))!;
        return JsonSerializer.Deserialize<WalletCrashEvidence>(File.ReadAllText(Path.Combine(data, WalletCrashEvidence.Filename)))!;
    }

    private static void AssertPriorWalletRoot(ICoreServerAPI api, WalletCrashEvidence expected)
    {
        var save = api.WorldManager.SaveGame;
        Assert.Equal(expected.World, save.SavegameIdentifier);
        Assert.Equal(expected.SavedSequence, JournalPersistence.DecodeManifest(expected.World, save.GetData(JournalPersistence.RootKey)).LastSequence);
    }

    private static string WalletSidecars(ICoreServerAPI api, WalletCrashEvidence expected)
        => api.GetOrCreateDataPath("FactionFrameworkJournalInventory/" + JournalPersistence.Hash(expected.World));

    internal static void AssertWalletReceipts(ICoreServerAPI api, WalletCrashEvidence expected)
    {
        string sidecars = WalletSidecars(api, expected);
        foreach (var (id, hash) in expected.SidecarHashes)
            Assert.Equal(hash, JournalPersistence.HashBytes(File.ReadAllBytes(Path.Combine(sidecars, id + ".json"))));
    }

    private async Task SaveWalletRestartWithAnExtraGear(WalletCrashEvidence expected, ITestPlayer payer, ITestPlayer recipient, ITestPlayer owner)
    {
        var slot = owner.Player.InventoryManager.ActiveHotbarSlot;
        slot.Itemstack!.StackSize++;
        slot.MarkDirty();
        await World.SaveNow();
        payer.Player.Disconnect();
        recipient.Player.Disconnect();
        await World.Until(() => !payer.IsConnected && !recipient.IsConnected);
        CopyWalletIntentToRestartSeed(expected);
    }

    private void CopyWalletIntentToRestartSeed(WalletCrashEvidence expected)
    {
        string data = Path.GetDirectoryName(World.Api.GetOrCreateDataPath("ModConfig"))!;
        string wallet = Path.Combine(WalletSidecars(World.Api, expected), "wallets", expected.TransactionId + ".json");
        string seed = Path.Combine(Path.GetDirectoryName(typeof(PackagedJournalForcedStopReader).Assembly.Location)!, "PackagedForcedStopSeed", "data");
        File.Copy(wallet, Path.Combine(seed, Path.GetRelativePath(data, wallet)), overwrite: true);
    }

    [AtlasScenario(TimeoutMs = 120000)]
    public async Task ReopenTheCrashedWorldAndRestoreTheExactInventoryWithoutChangingTheLedger()
    {
        var host = Host(World.Api);
        var player = await World.JoinPlayer(PlayerName);
        string ledger = host.Read().Ledger(new Party(PartyKind.Player, player.Player.PlayerUID))!.Id;
        Assert.Equal(4, host.Read().Balance(ledger, "gears"));
        Assert.Equal(6, Carried(player));
        var slot = player.Player.InventoryManager.ActiveHotbarSlot;
        slot.Itemstack!.StackSize++;
        slot.MarkDirty();
        await World.SaveNow();
        player.Player.Disconnect();
        await World.Until(() => !player.IsConnected);
        await World.Ticks(3);
        var returning = await World.JoinPlayer(PlayerName);
        Assert.Equal(7, Carried(returning));
        Assert.Equal(4, host.Read().Balance(ledger, "gears"));
    }
}
