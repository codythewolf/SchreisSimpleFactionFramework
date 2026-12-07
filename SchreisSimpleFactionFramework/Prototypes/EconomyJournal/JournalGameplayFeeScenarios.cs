using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.Server;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class GameplayFeeSeed : IDisposable
{
    internal static string PathFor(string part) => Path.Combine(AppContext.BaseDirectory, "GameplayFeeSeeds", part);
    public GameplayFeeSeed() => Clear();
    public void Dispose() => Clear();
    private static void Clear()
    {
        string root = Path.GetFullPath(PathFor("")) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(root);
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (!Path.GetFullPath(file).StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Invalid fee fixture path.");
            File.Delete(file);
        }
    }
}

[AtlasWorld(Mods = new[] { "Fixtures/GameplayFeeAssets" })]
[AtlasDataFiles("GameplayFeeSeeds")]
[TestCaseOrderer("EconomyJournalPrototype.StageOrderer", "EconomyJournal.Prototype.Tests")]
public sealed class JournalGameplayFeeScenarios : AtlasScenarioBase, IClassFixture<GameplayFeeSeed>
{
    private static string faction = "", ledger = "", relocation = "", soiId = "", world = "";
    private ICoreServerAPI Api => World.Api;
    private record Fixture(FactionTypeService Types, FactionRequirementService Requirements, FactionService Factions, ParcelService Parcels,
        CurrencyService Currency, JournalRuntime Journal);

    private Fixture Open(bool fresh, bool coffers = false, bool liveCatalogue = false)
    {
        Good(ConfigurationInitialization.Initialize(Api));
        var requirements = new FactionRequirementService(Api);
        var types = new FactionTypeService(Api, requirements);
        Assert.True(types.Load());
        if (fresh)
        {
            var config = Api.LoadModConfig<FactionConfig>(ConfigurationDefaults.Factions);
            config.Types["settlement"].Requirements = [new() { ItemCode = "game:stick", Quantity = 1, Consume = true }];
            config.Types["settlement"].Influence = new()
            {
                Founding =
                [
                    Rule(InfluenceRuleKind.ItemCost, "game:stick", 1),
                    Rule(InfluenceRuleKind.CurrencyCost, "coins", 13),
                    Rule(InfluenceRuleKind.CurrencyCost, "bars", 3),
                    Rule(InfluenceRuleKind.AdminAuthorization, null, 0)
                ],
                Relocation = [Rule(InfluenceRuleKind.CurrencyCost, "coins", 5), Rule(InfluenceRuleKind.ItemCost, "game:stick", 1)]
            };
            Api.StoreModConfig(config, ConfigurationDefaults.Factions);
            Assert.True(types.Load());
            var catalogue = RuntimeFixture.Catalogue();
            catalogue.FoundingCosts["settlement"] = new() { CurrencyId = "coins", BaseUnits = 13 };
            catalogue.Currencies["bars"] = new()
            {
                Enabled = true, DisplayName = "Gold bars",
                Items = [new() { Id = "1", DisplayName = "Bar", BaseUnits = 1, ItemCode = "game:ingot-gold" }]
            };
            Api.StoreModConfig(catalogue, CurrencyService.ConfigName);
        }
        var factions = new FactionService(Api, types);
        factions.Load();
        Assert.True(factions.IsLoaded, factions.LoadError);
        var parcels = new ParcelService(Api, factions: factions);
        parcels.Load();
        Assert.True(parcels.IsLoaded, parcels.LoadError);
        var currency = new CurrencyService(Api, types, factions);
        Good(currency.Load());
        requirements.Currency = currency;
        var host = new JournalRuntime(Api, currency.Snapshot, factions.ParcelOwnerRecord,
            new(AllowFreshInitialization: fresh, AutomaticArchives: false, InventoryAdapters: true, CofferAdapters: coffers, CatalogueAdapters: liveCatalogue),
            feeFactions: factions);
        host.Load();
        Assert.True(host.IsReady, host.LoadError?.ToString());
        return new(types, requirements, factions, parcels, currency, host);
    }

#if SSFF_DEVELOPER_DIAGNOSTICS
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S01_NativeFactionRejectionRestoresAttributedItemsAndRetryIssuesOneCharter()
    {
        var fixture = Open(fresh: true);
        using var host = fixture.Journal;
        using var guard = new FactionNativeGroupCommandGuard(Api, fixture.Factions);
        guard.Register();
        var creation = new FactionCreationService(Api, fixture.Types, fixture.Factions, fixture.Requirements,
            new(Api, fixture.Types), new(Api, fixture.Factions, guard), fixture.Currency) { GameplayFees = host.GameplayFees };
        var player = await World.JoinPlayer("FeeFounder");
        Stock(player, 1, 2);
        player.Player.InventoryManager.GetOwnInventory("hotbar")![1]!.Itemstack!.Attributes.SetString("test-note", "original materials");
        var before = Images(player);
        Good(fixture.Factions.ArmCreationFailureTest(player.Player.PlayerUID));

        var rejected = await Found(creation, player);
        Assert.False(rejected.Succeeded, rejected.Message);
        Assert.False(rejected.RequiresRecovery, rejected.Message);
        Assert.Contains("newly created group was removed", rejected.Message);
        Assert.Empty(fixture.Factions.GetFactions());
        Assert.Equal(before, Images(player));
        var rolledBack = Assert.Single(FeeTransactions(host));
        Assert.Equal(OperationOutcome.NotCompleted, rolledBack.Operation!.Outcome);
        Assert.Equal(13, rolledBack.Currencies["coins"].Refunded);
        Assert.Equal(0, rolledBack.Currencies["coins"].Delivered);

        Good(await Found(creation, player));
        var record = Assert.Single(fixture.Factions.GetFactions());
        Assert.True(fixture.Factions.HasCompletedFoundingTransaction(record.Id));
        Assert.Equal(19, InventoryPaymentFixture.Value(player.Player));
        Assert.Equal(1, Count(player, "game:stick"));
        Assert.Equal(1, Count(player, "game:paper-parchment"));
        Assert.Equal(13, host.Read().Transaction(record.Id)!.Currencies["coins"].Delivered);
        Assert.False(fixture.Factions.HasLegacyFinancialRecords);
    }

#endif

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S02_MulticurrencySoIFeeConsumesGrantAndSavesInterruptedRelocation()
    {
        var fixture = Open(fresh: true);
        using var host = fixture.Journal;
        using var selection = new SelectedMarker();
        using var service = new InfluenceService(Api, fixture.Types, fixture.Factions, fixture.Parcels, fixture.Currency, host.GameplayFees!);
        var player = await World.JoinPlayer("FeeTerritory");
        world = Api.WorldManager.SaveGame.SavegameIdentifier;
        faction = RuntimeFixture.Id();
        string uid = player.Player.PlayerUID;
        Good(fixture.Factions.AddFaction(new() { Id = faction, Name = "Fee settlement", TypeId = "settlement", LeaderUid = uid, MemberUids = [uid] }));
        ledger = RuntimeFixture.Register(host, new(PartyKind.Faction, faction));
        RuntimeFixture.Issue(host, ledger, "3", 1);
        host.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), ledger, true, "fixture", ContractFixture.Now);
        host.Ledgers.Issue(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), ledger, "bars", "1", 3, "fixture", ContractFixture.Now);
        host.Ledgers.Freeze(RuntimeFixture.Admin, RuntimeFixture.Id(), RuntimeFixture.Id(), ledger, false, "fixture", ContractFixture.Now);
        Stock(player, 0, 2);
        PointAtMarker(player, 0);
        Good(service.Handle(RuntimeFixture.Admin, faction, ["grant"]));
        var caller = RuntimeFixture.As(player);
        string rejectedFounding = Token(service.Handle(caller, faction, ["found", "Original", "ledger", "faction:Fee settlement"]));
        host.GameplayFees!.Stage = phase =>
        {
            if (phase == "before-action") Api.World.BlockAccessor.SetBlock(0, SelectedMarker.Selection!.Position);
        };
        var rejected = service.Handle(caller, faction, ["confirm", rejectedFounding]);
        Assert.False(rejected.Succeeded, rejected.Message);
        Assert.False(rejected.RequiresRecovery, rejected.Message);
        var cancelled = host.Read().Transaction(rejectedFounding)!;
        Assert.Equal(OperationOutcome.NotCompleted, cancelled.Operation!.Outcome);
        Assert.Null(cancelled.Reservation);
        Assert.Equal(32, host.Read().Balance(ledger, "coins"));
        Assert.Equal(3, host.Read().Balance(ledger, "bars"));
        Assert.Equal(2, Count(player, "game:stick"));
        Assert.Equal("unused", Assert.Single(fixture.Factions.InfluenceSnapshot().Influence.Grants).State);
        Assert.Empty(fixture.Factions.InfluenceSnapshot().Influence.Records);
        host.GameplayFees.Stage = null;
        PointAtMarker(player, 0);
        string founding = Token(service.Handle(caller, faction, ["found", "Original", "ledger", "faction:Fee settlement"]));
        Good(service.Handle(caller, faction, ["confirm", founding]));
        var register = fixture.Factions.InfluenceSnapshot().Influence;
        soiId = Assert.Single(register.Records).Id;
        Assert.Equal(founding, Assert.Single(register.Grants).OperationId);
        Assert.Equal("consumed", Assert.Single(register.Grants).State);
        Assert.Equal(13, host.Read().Transaction(founding)!.Currencies["coins"].Delivered);
        Assert.Equal(3, host.Read().Transaction(founding)!.Currencies["bars"].Delivered);
        Assert.Equal(0, host.Read().Balance(ledger, "bars"));
        Assert.Equal(19, host.Read().Balance(ledger, "coins"));
        Assert.Equal(1, Count(player, "game:stick"));

        int x = PointAtMarker(player, 8);
        relocation = Token(service.Handle(caller, faction, ["relocate", soiId, "ledger", ledger]));
        host.GameplayFees!.Stage = phase =>
        {
            if (phase == "after-action") throw new IOException("Stopped after the real SoI receipt was written.");
        };
        var interrupted = service.Handle(caller, faction, ["confirm", relocation]);
        Assert.True(interrupted.RequiresRecovery, interrupted.Message);
        Assert.Equal(x, Assert.Single(fixture.Factions.InfluenceSnapshot().Influence.Records).X);
        Assert.Equal(0, Count(player, "game:stick"));
        Assert.Equal(19, host.Read().Balance(ledger, "coins"));
        Assert.NotNull(host.Read().Transaction(relocation)!.Reservation);
        Assert.False(fixture.Factions.HasLegacyFinancialRecords);

        player.Player.Disconnect();
        await World.Until(() => !player.IsConnected);
        await World.Ticks(3);
        await World.SaveNow();
        var native = (ServerMain)Api.World;
        await World.Until(() => !native.PlayerDataManager.playerDataDirty, timeoutTicks: 3000);
        TransferFiles(restore: false);
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S03_NativeRestartSettlesRelocationOnceAndReplayPreservesBalances()
    {
        TransferFiles(restore: true);
        Assert.Equal(world, Api.WorldManager.SaveGame.SavegameIdentifier);
        var fixture = Open(fresh: false);
        using var host = fixture.Journal;
        Assert.Empty(Api.World.AllOnlinePlayers);
        await World.Until(() => host.Read().Transaction(relocation)?.FinalizedUtc != null, timeoutTicks: 1000);
        Assert.Equal(14, host.Read().Balance(ledger, "coins"));
        var player = await World.JoinPlayer("FeeTerritory");
        Assert.Equal(0, Count(player, "game:stick"));
        var data = fixture.Factions.InfluenceSnapshot().Influence;
        Assert.Equal(soiId, Assert.Single(data.Records).Id);
        Assert.Single(data.Operations, action => action.Id == relocation && action.Kind == "relocate");
        Assert.Equal(5, host.Read().Transaction(relocation)!.Currencies["coins"].Delivered);
        Assert.Null(host.Read().Transaction(relocation)!.Reservation);
        using var service = new InfluenceService(Api, fixture.Types, fixture.Factions, fixture.Parcels, fixture.Currency, host.GameplayFees!);
        long sequence = host.Read().Sequence;
        Good(service.Handle(RuntimeFixture.As(player), faction, ["confirm", relocation]));
        Assert.Equal(sequence, host.Read().Sequence);
        Assert.False(fixture.Factions.HasLegacyFinancialRecords);
        await World.SaveNow();
        host.Dispose();
        using var legacy = new EconomyService(Api, fixture.Factions, fixture.Currency);
        legacy.Initialize();
        Assert.False(legacy.IsInitialized);
        Assert.Contains("replacement economy journal", Assert.Throws<RecoveryRequiredException>(legacy.Ready).Message);
        Assert.False(fixture.Factions.HasLegacyFinancialRecords);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S04_CofferCostAndRequiredItemSettleWithTheIssuedBlock()
    {
        var fixture = Open(fresh: true);
        using var host = fixture.Journal;
        var player = await World.JoinPlayer("FeeCoffer");
        Stock(player, 0, 2);
        var config = new EconomyConfig
        {
            CofferCost = new() { CurrencyId = "coins", BaseUnits = 13 },
            CofferRequirements = [new() { ItemCode = "game:stick", Quantity = 1, Consume = true }]
        };
        var before = Images(player);
        var rejected = host.GameplayFees!.AcquireCoffer(RuntimeFixture.As(player), config, ContractFixture.Now);
        Assert.False(rejected.Succeeded);
        Assert.Equal(before, Images(player));
        Assert.Empty(FeeTransactions(host));

        Stock(player, 1, 2);
        host.GameplayFees.Stage = phase =>
        {
            if (phase == "after-action") throw new IOException("Stopped after native Coffer issuance.");
        };
        var interrupted = host.GameplayFees.AcquireCoffer(RuntimeFixture.As(player), config, ContractFixture.Now);
        Assert.True(interrupted.RequiresRecovery, interrupted.Message);
        host.GameplayFees.RecoverPlayer(player.Player, ContractFixture.Now);
        host.GameplayFees.RecoverPlayer(player.Player, ContractFixture.Now);
        var coffer = Assert.Single(InventoryPaymentFixture.Slots(player.Player), slot => slot.Itemstack?.Block?.Code.ToString() == EconomyService.CofferCode);
        Assert.Equal("", coffer.Itemstack!.Attributes.GetString(EconomyService.CofferAttribute, ""));
        Assert.Equal(1, Count(player, "game:stick"));
        Assert.Equal(19, InventoryPaymentFixture.Value(player.Player));
        Assert.Equal(13, Assert.Single(FeeTransactions(host)).Currencies["coins"].Delivered);
        Assert.False(fixture.Factions.HasLegacyFinancialRecords);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S06_CofferChatChargesFeeAndBindsInspectsAndInvalidatesTheNativeAssignment()
    {
        var fixture = Open(fresh: true, coffers: true);
        using var host = fixture.Journal;
        var owner = await World.JoinPlayer("JCofferChat");
        var stranger = await World.JoinPlayer("JCofferGuest");
        foreach (var player in new[] { owner, stranger })
        {
            Api.Permissions.SetRole(player.Player, "suplayer");
            Api.Permissions.DenyPrivilege(player.Player.PlayerUID, Privilege.controlserver);
            Assert.False(player.Player.HasPrivilege(Privilege.controlserver));
        }
        Api.StoreModConfig(new EconomyConfig
        {
            CofferCost = new() { CurrencyId = "coins", BaseUnits = 13 },
            CofferRequirements = [new() { ItemCode = "game:stick", Quantity = 1, Consume = true }]
        }, EconomyService.ConfigName);
        host.RegisterEconomyCommands(reference => fixture.Factions.ReadEconomy().FactionSnapshot(reference));
        host.RegisterCofferCommands(reference => fixture.Factions.ReadEconomy().FactionSnapshot(reference));
        Stock(owner, 1, 2);
        await JournalEconomyCommandScenarios.Say(owner, "/coffer create", "Unassigned Coffer received");
        Assert.Equal(19, InventoryPaymentFixture.Value(owner.Player));
        Assert.Equal(1, Count(owner, "game:stick"));
        Assert.Equal(13, Assert.Single(FeeTransactions(host)).Currencies["coins"].Delivered);

        Api.RegisterBlockEntityClass("EconomyCoffer", typeof(BlockEntityEconomyCoffer));
        var pos = owner.Player.Entity.Pos.AsBlockPos.AddCopy(2, 0, 0);
        var cofferBlock = Api.World.GetBlock(new AssetLocation(EconomyService.CofferCode));
        Assert.NotNull(cofferBlock);
        var granted = Assert.Single(InventoryPaymentFixture.Slots(owner.Player), s => s.Itemstack?.Block?.Code.ToString() == EconomyService.CofferCode);
        Api.World.BlockAccessor.SetBlock(cofferBlock.BlockId, pos);
        Api.World.BlockAccessor.SpawnBlockEntity("EconomyCoffer", pos);
        var block = Assert.IsType<BlockEntityEconomyCoffer>(Api.World.BlockAccessor.GetBlockEntity(pos));
        block.OnBlockPlaced(Assert.IsType<ItemStack>(granted.Itemstack));
        granted.Itemstack = null;
        granted.MarkDirty();
        stranger.Player.Entity.Pos.SetFrom(owner.Player.Entity.Pos);
        using var selection = new SelectedMarker();
        SelectedMarker.Selection = new() { Position = pos, Face = BlockFacing.UP };
        await JournalEconomyCommandScenarios.Say(owner, "/coffer info", "Unassigned Coffer");
        await JournalEconomyCommandScenarios.Say(stranger, "/coffer bind player:JCofferChat coins", "direct permission");
        await JournalEconomyCommandScenarios.Say(owner, "/coffer bind me coins", "Bound Coffer");
        string original = block.CofferId;
        var ledger = host.Read().Ledger(ParcelPaymentFixture.Personal(owner))!;
        RuntimeFixture.Issue(host, ledger.Id, "1", 9);
        await JournalEconomyCommandScenarios.Say(owner, "/coffer info", ledger.Id);
        await JournalEconomyCommandScenarios.Say(stranger, "/coffer info", "direct permission");
        await JournalEconomyCommandScenarios.Say(stranger, "/coffer invalidate player:JCofferChat coins", "direct permission");

        async Task<string> Preview(string command)
        {
            string preview = await JournalEconomyCommandScenarios.Say(owner, command, "Funds remain in the ledger");
            return Assert.Single(preview.Split('\n'), line => line.StartsWith("/coffer confirm ", StringComparison.Ordinal)).Trim();
        }

        string local = await Preview("/coffer unbind");
        await JournalEconomyCommandScenarios.Say(stranger, local, "confirmation missing or expired");
        Assert.Equal(original, block.CofferId);
        await JournalEconomyCommandScenarios.Say(owner, local, "Invalidated Coffer");
        Assert.True(host.Read().Coffer(original)!.Invalidated);
        Assert.Empty(block.CofferId);
        await JournalEconomyCommandScenarios.Say(owner, "/coffer bind me coins", "Bound Coffer");
        string replacement = block.CofferId;
        Assert.NotEqual(original, replacement);
        string remotePreview = await JournalEconomyCommandScenarios.Say(owner, "/coffer invalidate me coins", "Funds remain in the ledger");
        const string shortPrefix = "Confirm within 60 seconds by typing: ";
        string remote = Assert.Single(remotePreview.Split('\n'), line => line.StartsWith(shortPrefix, StringComparison.Ordinal))[shortPrefix.Length..];
        Assert.StartsWith("/coffer confirm q-", remote);
        await JournalEconomyCommandScenarios.Say(owner, remote, "Invalidated Coffer");
        await JournalEconomyCommandScenarios.Say(owner, remote, "confirmation missing or expired");
        Assert.True(host.Read().Coffer(replacement)!.Invalidated);
        Assert.Empty(block.CofferId);
        Assert.Equal(9, host.Read().Balance(ledger.Id, "coins"));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S05_ChildFactionFoundingPostsItsFeeAndKeepsTheParentLink()
    {
        var fixture = Open(fresh: true, liveCatalogue: true);
        using var host = fixture.Journal;
        using var guard = new FactionNativeGroupCommandGuard(Api, fixture.Factions);
        guard.Register();
        var creation = new FactionCreationService(Api, fixture.Types, fixture.Factions, fixture.Requirements,
            new(Api, fixture.Types), new(Api, fixture.Factions, guard), fixture.Currency) { GameplayFees = host.GameplayFees };
        var player = await World.JoinPlayer("FeeChildLeader");
        Api.Permissions.SetRole(player.Player, "admin");
        host.RegisterEconomyCommands(reference => fixture.Factions.ReadEconomy().FactionSnapshot(reference));
        await JournalEconomyCommandScenarios.Say(player, "/currency cost settlement coins 9", "Currency catalogue applied");
        Assert.Equal(13, fixture.Currency.FoundingCost("settlement")!.BaseUnits);
        Stock(player, 1, 1);
        player.Player.InventoryManager.GetOwnInventory("hotbar")![2]!.Itemstack = new(Api.World.GetItem(new AssetLocation("game:gear-rusty")), 1);
        Good(await Found(creation, player, "region", "Fee region"));
        Good(await Found(creation, player, "settlement", "Fee child", "Fee region"));
        var records = fixture.Factions.GetFactions();
        var parent = Assert.Single(records, record => record.TypeId == "region");
        var child = Assert.Single(records, record => record.TypeId == "settlement");
        Assert.Equal(parent.Id, child.ParentResidenceId);
        Assert.Equal(1, host.Read().Transaction(parent.Id)!.Currencies["coins"].Delivered);
        Assert.Equal(9, host.Read().Transaction(child.Id)!.Currencies["coins"].Delivered);
        Assert.Equal(2, Count(player, "game:paper-parchment"));
        Assert.Equal(23, InventoryPaymentFixture.Value(player.Player));
        Assert.False(fixture.Factions.HasLegacyFinancialRecords);
    }

    private static InfluenceRule Rule(InfluenceRuleKind kind, string? reference, decimal value)
        => new() { Type = new() { Kind = kind, Reference = reference }, BaseValue = value };
    private static void Good(FactionOperationResult result) => Assert.True(result.Succeeded, result.Message);
    private static string Token(FactionOperationResult result)
    {
        Good(result);
        return result.Message.Split('\n').Single(line => line.StartsWith("/faction soi ", StringComparison.Ordinal)).Split(' ')[^1];
    }
    private async Task<FactionOperationResult> Found(FactionCreationService service, ITestPlayer player,
        string type = "settlement", string name = "Fee founders", string? parent = null)
    {
        FactionOperationResult? result = null;
        service.Create(new() { Caller = RuntimeFixture.As(player), RawArgs = new CmdArgs("") }, type, name, outcome => result = outcome, parent);
        await World.Until(() => result != null, timeoutTicks: 600);
        return result!;
    }
    private static IEnumerable<TransactionSummary> FeeTransactions(JournalRuntime host) => host.ReadAudit(commits => commits
        .SelectMany(commit => commit.Events).Where(entry => entry.Payload is TransactionOpened { Terms.Origin.Service: JournalGameplayFees.Origin })
        .Select(entry => host.Read().Transaction(entry.TransactionId)!).ToArray());
    private static string?[] Images(ITestPlayer player) => InventoryPaymentFixture.Slots(player.Player)
        .Select(slot => CurrencyInventoryPlan.Encode(slot.Itemstack)).ToArray();
    private static long Count(ITestPlayer player, string code) => InventoryPaymentFixture.Slots(player.Player)
        .Where(slot => slot.Itemstack?.Collectible.Code.ToString() == code).Sum(slot => (long)slot.StackSize);
    private void Stock(ITestPlayer player, int gold, int sticks)
    {
        InventoryPaymentFixture.Hold(Api, player.Player, gold);
        player.Player.InventoryManager.GetOwnInventory("hotbar")![1]!.Itemstack = new(Api.World.GetItem(new AssetLocation("game:stick")), sticks);
    }
    private int PointAtMarker(ITestPlayer player, int dx)
    {
        int x = (int)Api.World.DefaultSpawnPosition.X + dx, z = (int)Api.World.DefaultSpawnPosition.Z;
        var support = new BlockPos(x, 10, z);
        var marker = support.UpCopy();
        var granite = Api.World.GetBlock(new AssetLocation("game:rock-granite"));
        Assert.NotNull(granite);
        Api.World.BlockAccessor.SetBlock(granite.BlockId, support);
        Api.World.BlockAccessor.SetBlock(0, marker);
        var sign = Api.World.GetBlock(new AssetLocation("game:sign-ground-north"));
        Assert.NotNull(sign);
        player.Player.Entity.Pos.X = x + 2.5;
        player.Player.Entity.Pos.Y = 10;
        player.Player.Entity.Pos.Z = z + 2.5;
        string error = "";
        var selection = new BlockSelection { Position = marker, Face = BlockFacing.UP, DidOffset = true, HitPosition = new(.5, .5, .5), Block = sign };
        Assert.True(sign.TryPlaceBlock(Api.World, player.Player, new ItemStack(sign), selection, ref error), error);
        SelectedMarker.Selection = selection;
        return x;
    }
    private void TransferFiles(bool restore)
    {
        foreach (string part in new[] { "Playerdata", "ModConfig", "FactionFrameworkJournalInventory" })
        {
            string native = Api.GetOrCreateDataPath(part), seed = GameplayFeeSeed.PathFor(part);
            string source = restore ? seed : native, target = restore ? native : seed;
            foreach (string file in Directory.EnumerateFiles(source, "*.json", SearchOption.AllDirectories))
            {
                string destination = Path.Combine(target, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination, overwrite: true);
            }
        }
    }

    private sealed class SelectedMarker : IDisposable
    {
        internal static BlockSelection? Selection;
        private readonly Harmony harmony = new("ssff.tests.gameplay-fee-marker");
        internal SelectedMarker() => harmony.Patch(typeof(ServerPlayer).GetProperty("CurrentBlockSelection")!.GetMethod!,
            postfix: new HarmonyMethod(typeof(SelectedMarker), nameof(Read)));
        private static void Read(ref BlockSelection __result) { if (Selection != null) __result = Selection; }
        public void Dispose() { Selection = null; harmony.UnpatchAll(harmony.Id); }
    }
}
