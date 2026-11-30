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

internal sealed record WalletCrashEvidence(string World, long SavedSequence, string TransactionId, Dictionary<string, string> SidecarHashes,
    string IntentHash)
{
    internal const string Filename = "wallet-crash-evidence.json";
}

public sealed class PackagedJournalForcedStopWriter : AtlasScenarioBase
{
    private sealed record CrashBoundary(IGameDbConnection Connection, string Handoff, string Data, string World,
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
            db => Assert.All(ids, id => Assert.True(HasReceipt(ReadPlayer(db, player.Player.PlayerUID), id))), null));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public Task LeaveOnlyTheWalletPayerSavedAndExitWithoutShutdown() => CrashWithWalletSplitSave(savePayer: true);

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public Task LeaveOnlyTheWalletRecipientSavedAndExitWithoutShutdown() => CrashWithWalletSplitSave(savePayer: false);

    private async Task CrashWithWalletSplitSave(bool savePayer)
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
            JsonSerializer.Serialize(new WalletCrashEvidence(world, saved, transaction, sidecars,
                JournalPersistence.HashBytes(File.ReadAllBytes(walletPath)))));

        // Keep one previous native row to recreate a stop between the
        // two writes regardless of the engine's player iteration order.
        var (written, skipped, previousRow) = savePayer ? (payerReceipt, recipientReceipt, recipientBefore)
            : (recipientReceipt, payerReceipt, payerBefore);
        await CrashDuringSave(new(native.Connection, handoff, source, worldFile, db =>
        {
            Assert.True(HasReceipt(ReadPlayer(db, written.Operation.Input.Player), written.Operation.Request.Id));
            byte[] skippedRow = ReadPlayer(db, skipped.Operation.Input.Player);
            Assert.Equal(previousRow, skippedRow);
            Assert.False(HasReceipt(skippedRow, skipped.Operation.Request.Id));
        }, skipped.Operation.Input.Player));
    }

    private static void VerifyWalletIntentBeforeApply(string id) => beforeWalletApply?.Invoke(id);

    private async Task CrashDuringSave(CrashBoundary crash)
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
            await World.SaveNow();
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

    private static byte[] ReadPlayer(SqliteConnection db, string uid)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "select data from playerdata where playeruid = $uid";
        cmd.Parameters.AddWithValue("$uid", uid);
        return (byte[])(cmd.ExecuteScalar() ?? throw new InvalidOperationException("The expected player row was not saved."));
    }

    private static bool HasReceipt(byte[] bytes, string id)
        => bytes.AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes(JournalInventoryProvider.ReceiptPrefix + id)) >= 0;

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
    public async Task S01_WalletSplitSaveRefundsOnlyTheSavedDebit()
    {
        var api = World.Api;
        string data = Path.GetDirectoryName(api.GetOrCreateDataPath("ModConfig"))!;
        var expected = JsonSerializer.Deserialize<WalletCrashEvidence>(File.ReadAllText(Path.Combine(data, WalletCrashEvidence.Filename)))!;
        var save = api.WorldManager.SaveGame;
        Assert.Equal(expected.World, save.SavegameIdentifier);
        var manifest = JournalPersistence.DecodeManifest(expected.World, save.GetData(JournalPersistence.RootKey));
        Assert.Equal(expected.SavedSequence, manifest.LastSequence);

        var host = Host(api);
        var payer = await World.JoinPlayer(WalletPayerName);
        Assert.Equal(10, Carried(payer));
        await World.SaveNow();
        await World.Until(() => host.Read().Transaction(expected.TransactionId)?.Cancelled == true, timeoutTicks: 3000);

        var recipient = await World.JoinPlayer(WalletRecipientName);
        Assert.Equal(2, Carried(recipient));
        await AssertWalletCancellation(host, expected, payer, recipient, expectedPayerCoins: 10);
        string sidecars = api.GetOrCreateDataPath("FactionFrameworkJournalInventory/" + JournalPersistence.Hash(expected.World));
        foreach (var (id, hash) in expected.SidecarHashes)
            Assert.Equal(hash, JournalPersistence.HashBytes(File.ReadAllBytes(Path.Combine(sidecars, id + ".json"))));

        var slot = payer.Player.InventoryManager.ActiveHotbarSlot;
        slot.Itemstack!.StackSize++;
        slot.MarkDirty();
        await World.SaveNow();
        payer.Player.Disconnect();
        recipient.Player.Disconnect();
        await World.Until(() => !payer.IsConnected && !recipient.IsConnected);
        string wallet = Path.Combine(sidecars, "wallets", expected.TransactionId + ".json");
        string seed = Path.Combine(Path.GetDirectoryName(typeof(PackagedJournalForcedStopReader).Assembly.Location)!, "PackagedForcedStopSeed", "data");
        File.Copy(wallet, Path.Combine(seed, Path.GetRelativePath(data, wallet)), overwrite: true);
        Console.WriteLine($"Wallet {expected.TransactionId}: payer restored to 10, recipient stayed at 2, original transaction cancelled.");
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S02_WalletSplitSavePreservesASecondRestartAndAReplay()
    {
        var host = Host(World.Api);
        string data = Path.GetDirectoryName(World.Api.GetOrCreateDataPath("ModConfig"))!;
        var expected = JsonSerializer.Deserialize<WalletCrashEvidence>(File.ReadAllText(Path.Combine(data, WalletCrashEvidence.Filename)))!;
        var payer = await World.JoinPlayer(WalletPayerName);
        var recipient = await World.JoinPlayer(WalletRecipientName);
        await AssertWalletCancellation(host, expected, payer, recipient, expectedPayerCoins: 11);
    }

    private static async Task AssertWalletCancellation(JournalRuntime host, WalletCrashEvidence expected, ITestPlayer payer,
        ITestPlayer recipient, int expectedPayerCoins)
    {
        var view = host.Read();
        var cancelled = view.Transaction(expected.TransactionId)!;
        Assert.True(cancelled.Cancelled);
        Assert.Equal(0, cancelled.Currencies["gears"].Delivered);
        Assert.Equal(0, cancelled.Currencies["gears"].AvailableHeld);
        Assert.Equal("server", view.Request(expected.TransactionId)!.Actor);
        await JournalEconomyCommandScenarios.Say(payer, "/currency confirm " + expected.TransactionId, "Payment cancelled");
        Assert.Equal(view.Sequence, host.Read().Sequence);
        Assert.Equal(expectedPayerCoins, Carried(payer));
        Assert.Equal(2, Carried(recipient));
    }

    [AtlasScenario(TimeoutMs = 120000)]
    public async Task RecipientOnlyWalletSaveRequiresReviewAndPreservesInventories()
    {
        var api = World.Api;
        string data = Path.GetDirectoryName(api.GetOrCreateDataPath("ModConfig"))!;
        var expected = JsonSerializer.Deserialize<WalletCrashEvidence>(File.ReadAllText(Path.Combine(data, WalletCrashEvidence.Filename)))!;
        var save = api.WorldManager.SaveGame;
        Assert.Equal(expected.World, save.SavegameIdentifier);
        byte[] root = save.GetData(JournalPersistence.RootKey);
        Assert.Equal(expected.SavedSequence, JournalPersistence.DecodeManifest(expected.World, root).LastSequence);
        var mod = api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
        Assert.Null(mod.StartupJournal);
        Assert.Null(mod.Economy);
        Assert.Contains($"Carried payment {expected.TransactionId} has a saved recipient credit. Administrator review required.", mod.JournalStartupError);

        var recipient = await World.JoinPlayer(WalletRecipientName);
        var payer = await World.JoinPlayer(WalletPayerName);
        await World.SaveNow();
        Assert.Equal(10, Carried(payer));
        Assert.Equal(5, Carried(recipient));
        Assert.Equal(root, save.GetData(JournalPersistence.RootKey));
        string sidecars = api.GetOrCreateDataPath("FactionFrameworkJournalInventory/" + JournalPersistence.Hash(expected.World));
        foreach (var (id, hash) in expected.SidecarHashes)
            Assert.Equal(hash, JournalPersistence.HashBytes(File.ReadAllBytes(Path.Combine(sidecars, id + ".json"))));
        Assert.Equal(expected.IntentHash,
            JournalPersistence.HashBytes(File.ReadAllBytes(Path.Combine(sidecars, "wallets", expected.TransactionId + ".json"))));
        Console.WriteLine($"Wallet {expected.TransactionId}: journal startup required review. Payer retained 10 gears and recipient retained 5. Saved journal root, intent and both receipts were preserved.");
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
