using System.Diagnostics;
using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.Common;
using Vintagestory.Server;
using Xunit;
using static EconomyJournalPrototype.JournalEconomyCommandScenarios;

namespace EconomyJournalPrototype;

public sealed class PackagedJournalSeed : IDisposable
{
    internal static string DirectoryPath => Path.Combine(Path.GetDirectoryName(typeof(PackagedJournalSeed).Assembly.Location)!, "PackagedJournalSeeds");
    internal string World = "", Creditor = "", Bill = "", Sale = "", Parcel = "", Buyer = "", Coffer = "", Leader = "", WalletConfirmation = "";
    internal BlockPos Position = null!;
    internal double CutoffMs;
    internal int LeaderCoins;
    internal IReadOnlyDictionary<string, long> Balances = null!;
    public PackagedJournalSeed() => Clear();
    public void Dispose() => Clear();
    private static void Clear()
    {
        string root = Path.GetFullPath(DirectoryPath) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(root);
        foreach (string file in Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories))
        {
            if (!Path.GetFullPath(file).StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Invalid Atlas seed path.");
            File.Delete(file);
        }
    }
}

[AtlasDataFiles("PackagedJournalSeeds")]
[Trait("Category", "PackagedJournalStartup")]
[TestCaseOrderer("EconomyJournalPrototype.StageOrderer", "EconomyJournal.Prototype.Tests")]
public sealed class PackagedJournalStartupScenarios(PackagedJournalSeed seed) : AtlasScenarioBase, IClassFixture<PackagedJournalSeed>
{
    private const int Online = 24;
    private const string Currency = "gears";
    private const string Settlement = "Rehearsal Town";
    private ICoreServerAPI Api => World.Api;
    private FactionFrameworkModSystem Mod => Api.ModLoader.GetModSystem<FactionFrameworkModSystem>()
        ?? throw new InvalidOperationException("Atlas did not load the packaged Faction Framework mod.");

    private JournalRuntime Ready()
    {
        Assert.True(Mod.StartupJournal is { IsReady: true }, Mod.JournalStartupError ?? "The packaged mod did not start its journal.");
        Assert.Null(Mod.Economy);
        Assert.Null(Mod.ParcelPayments);
        Assert.False(Mod.Currencies!.Journal.IsAvailable);
        Assert.True(Mod.Parcels!.TaxScheduler?.Ready);
        Assert.Same(Mod.StartupJournal!.Coffers, CofferBackends.Find(Api.World));
        return Mod.StartupJournal;
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 300000)]
    public async Task S01_PackagedJournalRunsOneWriterWith24ConcurrentPlayers()
    {
        Assert.Null(Environment.GetEnvironmentVariable(FactionFrameworkModSystem.BackendVariable));
        var host = Ready();
        seed.World = host.Read().WorldId;
        Assert.Single(host.CurrencySnapshot().Currencies);
        using (var competitor = new JournalRuntime(Api, host.CurrencySnapshot, Mod.Factions!.ParcelOwnerRecord))
        {
            competitor.Load();
            Assert.False(competitor.IsReady);
            Assert.NotNull(competitor.LoadError);
        }

        ((ServerMain)Api.World).Config.MaxClients = Online;
        var players = new List<ITestPlayer>();
        for (int i = 0; i < Online; i++) players.Add(await Join(i));
        Assert.Equal(Online, Api.World.AllOnlinePlayers.Length);
        var leader = players[0];
        var seller = players[1];
        var buyer = players[2];
        seed.Leader = leader.Player.PlayerUID;
        seed.Buyer = buyer.Player.PlayerUID;
        var gear = Api.World.GetItem(new AssetLocation("game:gear-rusty"));
        foreach (var player in players)
        {
            var slot = player.Player.InventoryManager.ActiveHotbarSlot;
            slot.Itemstack = new ItemStack(gear, 12);
            slot.MarkDirty();
            await Say(player, "/ledger deposit me gears 8", "Deposit completed");
        }
        await Say(leader, "/faction create settlement \"" + Settlement + "\"", "You founded");
        var faction = Assert.Single(Mod.Factions!.GetFactions());
        seed.Creditor = faction.Id;
        Assert.True(faction.NativeGroupId.HasValue && Api.Groups.PlayerGroupsById.ContainsKey(faction.NativeGroupId.Value));
        await Say(leader, $"/faction soi \"{Settlement}\" list", "SoI");

        var cash = await Say(leader, "/currency pay Rehearse01 gears 1", "/currency confirm");
        seed.WalletConfirmation = Confirmation(cash, "/currency confirm ");
        await Say(leader, seed.WalletConfirmation, "Paid");

        using var capture = new EconomyBenchmarkScenarios.ViewCapture(Api);
        CheckCofferAssets();
        for (int index = 0; index < Online; index++)
        {
            var user = players[index];
            await Say(user, "/coffer create", "Unassigned Coffer received");
            var block = await PlaceCoffer(user, index);
            Assert.IsType(Api.ClassRegistry.GetBlockEntityBehaviorClass("Animatable"), Assert.Single(block.Behaviors));
            Assert.False(LidOpen(block));
            if (index == 0)
            {
                SendCofferAction(block, user, new() { Action = "open" });
                Assert.False(LidOpen(block));
            }
            string ledger = host.Read().Ledger(Player(user))!.Id;
            string cofferId = host.Coffers!.Bind(RuntimeFixture.As(user), ledger, Currency, block.Pos);
            SendCofferAction(block, user, new() { Action = "open" });
            Assert.False(capture.View(user).Close);
            Assert.True(LidOpen(block));
            if (index == 0)
            {
                SendCofferAction(block, user, new() { Action = "close", Session = "stale" });
                Assert.True(LidOpen(block));
                SendCofferAction(block, user, new() { Action = "close", Session = capture.View(user).Session });
                Assert.True(capture.View(user).Close);
                Assert.False(LidOpen(block));
                SendCofferAction(block, user, new() { Action = "open" });
                Assert.True(LidOpen(block));
                seed.Position = block.Pos.Copy();
                seed.Coffer = cofferId;
            }
        }
        Assert.Equal(Online, host.Read().Coffers.Count(c => !c.Invalidated));
        var payments = new List<double>();
        for (int window = 0; window < 3; window++)
            for (int i = 0; i < Online; i++)
            {
                Assert.Equal(Online, Api.World.AllOnlinePlayers.Length);
                var timer = Stopwatch.StartNew();
                await Say(players[i], $"/ledger pay me player:Rehearse{(i + 1) % Online:00} gears 1", "Paid");
                payments.Add(timer.Elapsed.TotalMilliseconds);
            }
        Assert.All(players, player => Assert.Equal(8, Balance(host, Player(player))));

        seed.Parcel = RuntimeFixture.Id();
        int x = Api.WorldManager.MapSizeX / 2 + 900, z = Api.WorldManager.MapSizeZ / 2 + 900;
        Good(Mod.Parcels!.RegisterWilderness(seed.Parcel, "Rehearsal parcel", 0, [ParcelSubplot.Between(x, z, x + 2, z + 2)],
            "player", seller.Player.PlayerUID, seller.Player.PlayerUID, "server", RuntimeFixture.Id()));
        await Say(seller, $"/parcel sale {seed.Parcel} gears 3", "3 gears");
        var buy = await Say(buyer, $"/parcel buy {seed.Parcel} ledger me", "Purchase preview");
        string buyConfirmation = Confirmation(buy, "/parcel buy confirm ");
        seed.Sale = buyConfirmation.Split(' ')[^1];
        await Say(buyer, buyConfirmation, "Parcel transaction completed");
        Assert.Equal(seed.Buyer, Mod.Parcels.Find(seed.Parcel).OwnerId);
        Assert.Equal(11, Balance(host, Player(seller)));
        Assert.Equal(5, Balance(host, Player(buyer)));

        await Say(leader, $"/ledger freeze faction:{faction.Id} true \"Hold rehearsal dues\"", "frozen");
        await Say(leader, $"/faction membertax \"{Settlement}\" draft gears 3", "draft saved");
        await Say(leader, $"/faction membertax \"{Settlement}\" enable", "enabled");
        var clock = Assert.IsType<GameCalendar>(Api.World.Calendar);
        var scheduler = Mod.Parcels.TaxScheduler!;
        var billing = host.BillingCalendar!;
        long opening = Mod.Factions.MembershipTaxSnapshot().Active[faction.Id].NextCutoff;
        JournalBillingCalendarScenarios.Cross(clock, opening);
        await World.Until(() => Mod.Factions.MembershipTaxSnapshot().Cycles.Count != 0 && scheduler.Synchronize(), timeoutTicks: 3000);
        var bill = Assert.Single(Mod.Factions.MembershipTaxSnapshot().Cycles);
        seed.Bill = bill.Id;
        var cutoff = Stopwatch.StartNew();
        JournalBillingCalendarScenarios.Cross(clock, bill.DueDay);
        await World.Until(() => host.Read().Transaction(seed.Bill)?.Currencies[Currency].AvailableHeld == 3
            && billing.PendingCutoff == null && billing.PendingBilling == null, timeoutTicks: 6000);
        seed.CutoffMs = cutoff.Elapsed.TotalMilliseconds;
        Assert.Equal(5, Balance(host, Player(leader)));
        Assert.Equal(0, Balance(host, new(PartyKind.Faction, faction.Id)));
        Assert.Empty(Mod.Factions.TaxPaymentsSnapshot());
        Assert.All(players, player => Assert.True(player.IsConnected));
        Assert.True(host.BillingNativeSave!.Requests > 0);
        var ordered = payments.Order().ToArray();
        Console.WriteLine($"Packaged journal, {Online} online, {payments.Count} payment commands, median {ordered[ordered.Length / 2]:0.0} ms, max {ordered[^1]:0.0} ms. One-bill native cutoff {seed.CutoffMs:0.0} ms.");
        string? report = Environment.GetEnvironmentVariable("SSFF_PACKAGED_JOURNAL_REPORT");
        if (!string.IsNullOrEmpty(report)) File.WriteAllText(report, JsonSerializer.Serialize(new
        {
            Online, PaymentCommands = payments.Count, CommandRoundTripMs = payments, MedianMs = ordered[ordered.Length / 2], MaxMs = ordered[^1], seed.CutoffMs,
            Currency, Coffers = Online, ParcelSales = 1, Bills = 1, BillingDatabaseRequests = host.BillingNativeSave.Requests
        }, new JsonSerializerOptions { WriteIndented = true }));
        string? backupHandoff = Environment.GetEnvironmentVariable("SSFF_BACKUP_REHEARSAL_HANDOFF");
        (string Id, JournalArchiveLocation Location)? archived = backupHandoff == null ? null : await ArchivePaymentForBackup(host, leader);
        await SavePlayers(players);

        // The last inventory change must survive the engine's shutdown save.
        // Earlier steps force autosaves, so they cannot by themselves exercise this path.
        var returningLeader = await Join(0);
        var gearSlot = Assert.Single(InventoryPaymentFixture.Slots(returningLeader.Player), slot => slot.Itemstack?.Collectible == gear);
        var hotbar = returningLeader.Player.InventoryManager.GetHotbarInventory();
        int slotIndex = hotbar.GetSlotId(gearSlot);
        Assert.True(slotIndex >= 0);
        returningLeader.Player.InventoryManager.ActiveHotbarSlotNumber = slotIndex;
        await Say(returningLeader, "/ledger deposit me gears 1", "Deposit completed");
        long lastSequence = host.Read().Sequence;
        Assert.True(JournalPersistence.DecodeManifest(seed.World, Api.WorldManager.SaveGame.GetData(JournalPersistence.RootKey)).LastSequence < lastSequence);
        seed.Balances = players.ToDictionary(player => player.Player.PlayerUID, player => Balance(host, Player(player)));
        seed.LeaderCoins = Coins(returningLeader);
        returningLeader.Player.Disconnect();
        await World.Until(() => !returningLeader.IsConnected);
        CopyRestartData(Api, PackagedJournalSeed.DirectoryPath);
        if (backupHandoff != null && archived != null)
        {
            var savePath = ((ServerMain)Api.World).Config.WorldConfig.SaveFileLocation;
            string data = Path.GetDirectoryName(Api.GetOrCreateDataPath("ModConfig"))!;
            var backup = new PackagedBackupRehearsalSeed(data, savePath, seed.World, seed.Creditor, seed.Bill, seed.Coffer,
                seed.Position.X, seed.Position.Y, seed.Position.Z, seed.Leader, seed.LeaderCoins, seed.Balances, archived.Value.Id, archived.Value.Location);
            File.WriteAllText(backupHandoff, JsonSerializer.Serialize(backup));
        }
    }

    private async Task<(string Id, JournalArchiveLocation Location)> ArchivePaymentForBackup(JournalRuntime host, ITestPlayer leader)
    {
        string payment = host.ReadAudit(history => history.First(commit => commit.Request.Action == "ledger.payment-attempt"
            && commit.Events.Any(entry => entry.Payload is FundingCommitted)).Request.TransactionId);
        host.PrepareCheckpoint();
        await World.Until(() => !host.IsCheckpointing, timeoutTicks: 3000);
        // Advance the archive retention cutoff for the fixture without changing the server clock.
        var archive = host.Archive(RuntimeFixture.As(leader), DateTimeOffset.UtcNow.AddDays(host.ArchiveLimits.RetentionDays + 1), preview: false).Result;
        var location = Assert.IsType<JournalArchiveLocation>(archive.File);
        var document = new JournalArchives(seed.World, JournalArchiveFiles.ForWorld(Api)).Read(location);
        Assert.Contains(document.Commits, row => row.Commit.Request.TransactionId == payment);
        return (payment, location);
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 180000)]
    public async Task S02_PackagedRestartRestoresReceiptsCofferAndHeldTaxExactlyOnce()
    {
        Assert.Null(Environment.GetEnvironmentVariable(FactionFrameworkModSystem.BackendVariable));
        var host = Ready();
        Assert.Equal(new byte[] { 1 }, Api.WorldManager.SaveGame.GetData(EconomyStartupSelection.JournalOwnerKey));
        Assert.Equal(seed.World, host.Read().WorldId);
        foreach (var (uid, total) in seed.Balances) Assert.Equal(total, Balance(host, new(PartyKind.Player, uid)));
        Assert.Equal(seed.Buyer, Mod.Parcels!.Find(seed.Parcel).OwnerId);
        Assert.Single(Mod.Parcels.Find(seed.Parcel).OwnershipHistory, e => e.TransactionId == seed.Sale);
        Assert.Equal(3, host.Read().Transaction(seed.Bill)!.Currencies[Currency].AvailableHeld);
        Assert.Equal(Online, host.Read().Coffers.Count(c => !c.Invalidated));
        var leader = await Join(0);
        Assert.Equal(seed.Leader, leader.Player.PlayerUID);
        Assert.Equal(seed.LeaderCoins, Coins(leader));
        var faction = Mod.Factions!.GetFactions().Single(f => f.Id == seed.Creditor);
        Assert.True(faction.NativeGroupId.HasValue && Api.Groups.PlayerGroupsById.ContainsKey(faction.NativeGroupId.Value));
        await leader.TeleportTo(seed.Position.AddCopy(-1, 0, 0));
        await World.Until(() => Api.World.BlockAccessor.GetBlockEntity(seed.Position) != null, timeoutTicks: 3000);
        var coffer = Assert.IsType<BlockEntityEconomyCoffer>(Api.World.BlockAccessor.GetBlockEntity(seed.Position));
        Assert.Equal(seed.Coffer, coffer.CofferId);
        Assert.False(LidOpen(coffer));
        using var capture = new EconomyBenchmarkScenarios.ViewCapture(Api);
        host.Coffers!.OpenCoffer(leader.Player, coffer.Pos, coffer.CofferId);
        Assert.False(capture.View(leader).Close);
        Assert.True(LidOpen(coffer));
        host.Coffers.CloseAt(coffer.Pos);
        Assert.True(capture.View(leader).Close);
        Assert.False(LidOpen(coffer));
        long before = host.Read().Sequence;
        await Say(leader, seed.WalletConfirmation, "Payment already completed");
        Assert.Equal(before, host.Read().Sequence);
        await Say(leader, $"/ledger freeze faction:{seed.Creditor} false \"Deliver rehearsal dues\"", "unfrozen");
        await World.Until(() => host.Read().Transaction(seed.Bill)!.Currencies[Currency].Delivered == 3, timeoutTicks: 3000);
        Assert.Equal(3, Balance(host, new(PartyKind.Faction, seed.Creditor)));
        var scheduler = Mod.Parcels.TaxScheduler!;
        await World.Until(() => scheduler.Synchronize() || host.BillingCalendar!.PendingBilling?.Phase == BillingPhase.FinancialState, timeoutTicks: 3000);
        await World.SaveNow();
        await World.Until(() => scheduler.Synchronize() && host.BillingCalendar!.PendingBilling == null, timeoutTicks: 3000);
        await Say(leader, $"/faction taxlog \"{Settlement}\" membership incoming", "Payment received");
        Assert.Single(host.ReadAudit(history => history.SelectMany(c => c.Events).Where(e => e.Payload is HeldDelivered).ToArray(), seed.Bill));
    }

    private async Task<ITestPlayer> Join(int index)
    {
        var player = await World.JoinPlayer($"Rehearse{index:00}");
        Api.Permissions.SetRole(player.Player, index == 0 ? "admin" : "suplayer");
        if (index != 0) Api.Permissions.DenyPrivilege(player.Player.PlayerUID, Privilege.controlserver);
        return player;
    }

    private void CheckCofferAssets()
    {
        var block = Assert.IsType<BlockEconomyCoffer>(Api.World.GetBlock(new AssetLocation(EconomyService.CofferCode)));
        var shapePath = block.Shape.Base.Clone().WithPathPrefixOnce("shapes/").WithPathAppendixOnce(".json");
        var shape = Assert.IsType<Shape>(Shape.TryGet(Api, shapePath));
        var lid = Assert.Single(shape.Animations, animation => animation.Code == "lidopen");
        Assert.Equal(EnumEntityActivityStoppedHandling.Rewind, lid.OnActivityStopped);
        Assert.Equal(EnumEntityAnimationEndHandling.Hold, lid.OnAnimationEnd);
        var texture = new AssetLocation(shape.Textures["coffer-texturedraftv1"].ToString())
            .WithPathPrefixOnce("textures/").WithPathAppendixOnce(".png");
        Assert.NotNull(Api.Assets.TryGet(texture));
        Assert.Null(Api.Assets.TryGet(new AssetLocation(block.Code.Domain, "blocktypes/coffer_wip.json")));
    }

    private static bool LidOpen(BlockEntityEconomyCoffer block)
    {
        var attributes = new TreeAttribute();
        block.ToTreeAttributes(attributes);
        return attributes.GetBool("lidOpen");
    }

    private static void SendCofferAction(BlockEntityEconomyCoffer block, ITestPlayer player, CofferRequest request)
        => block.OnReceivedClientPacket(player.Player, BlockEntityEconomyCoffer.ActionPacket, JsonSerializer.SerializeToUtf8Bytes(request));

    private async Task<BlockEntityEconomyCoffer> PlaceCoffer(ITestPlayer owner, int index)
    {
        var pos = new BlockPos(Api.WorldManager.MapSizeX / 2 + 512 + 6 * (index % 8), 130,
            Api.WorldManager.MapSizeZ / 2 + 512 + 6 * (index / 8), 0);
        await owner.TeleportTo(pos.AddCopy(-1, 0, 0));
        var accessor = Api.World.BlockAccessor;
        await World.Until(() => accessor.GetChunkAtBlockPos(pos) != null, timeoutTicks: 3000);
        var support = Api.World.GetBlock(new AssetLocation("game:rock-granite"));
        Assert.NotNull(support);
        int granite = support.BlockId;
        accessor.SetBlock(granite, pos.AddCopy(-1, -1, 0));
        accessor.SetBlock(granite, pos.DownCopy());
        accessor.SetBlock(0, pos);
        var slot = Assert.Single(InventoryPaymentFixture.Slots(owner.Player), item => item.Itemstack?.Block is BlockEconomyCoffer);
        var block = Assert.IsType<BlockEconomyCoffer>(slot.Itemstack!.Block);
        Assert.True(block.DoPlaceBlock(Api.World, owner.Player, new BlockSelection { Position = pos, Face = BlockFacing.UP }, slot.Itemstack));
        slot.Itemstack = null;
        slot.MarkDirty();
        return Assert.IsType<BlockEntityEconomyCoffer>(accessor.GetBlockEntity(pos));
    }

    private async Task SavePlayers(IEnumerable<ITestPlayer> players)
    {
        foreach (var player in players) player.Player.Disconnect();
        await World.Until(() => players.All(player => !player.IsConnected));
        await World.Ticks(3);
        await World.SaveNow();
        var server = (ServerMain)Api.World;
        await World.Until(() => !server.PlayerDataManager.playerDataDirty && !server.PlayerDataManager.playerGroupsDirty, timeoutTicks: 3000);
        CopyRestartData(Api, PackagedJournalSeed.DirectoryPath);
    }

    internal static void CopyRestartData(ICoreServerAPI api, string seedDirectory)
    {
        foreach (string part in new[] { "ModConfig", "Playerdata", "FactionFrameworkJournalInventory", "FactionFrameworkJournalCatalogue" })
        {
            string native = api.GetOrCreateDataPath(part);
            foreach (string file in Directory.EnumerateFiles(native, "*.json", SearchOption.AllDirectories))
            {
                string target = Path.Combine(seedDirectory, part, Path.GetRelativePath(native, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: true);
            }
        }
        string data = Path.GetDirectoryName(api.GetOrCreateDataPath("ModConfig"))!;
        foreach (string name in new[] { "playerdata.json", "playergroups.json" })
        {
            string file = Path.Combine(data, name);
            if (File.Exists(file)) File.Copy(file, Path.Combine(seedDirectory, name), overwrite: true);
        }
        Assert.All(ConfigurationDefaults.Files, name => Assert.True(File.Exists(Path.Combine(seedDirectory, "ModConfig", name)), name));
    }

    private static string Confirmation(string reply, string prefix) => Assert.Single(reply.Split('\n'), line => line.StartsWith(prefix, StringComparison.Ordinal)).Trim();
    private static Party Player(ITestPlayer player) => new(PartyKind.Player, player.Player.PlayerUID);
    private static int Coins(ITestPlayer player) => InventoryPaymentFixture.Slots(player.Player)
        .Where(slot => slot.Itemstack?.Collectible.Code.ToString() == "game:gear-rusty").Sum(slot => slot.StackSize);
    private static long Balance(JournalRuntime runtime, Party owner) => runtime.Read().Balance(runtime.Read().Ledger(owner)!.Id, Currency);
    private static void Good(FactionOperationResult result) => Assert.True(result.Succeeded, result.Message);
}
