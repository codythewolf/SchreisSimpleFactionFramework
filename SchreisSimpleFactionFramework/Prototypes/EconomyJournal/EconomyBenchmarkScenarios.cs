using System.Diagnostics;
using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.Common;
using Vintagestory.Server;
using Xunit;
using static EconomyJournalPrototype.EconomyBenchmarkFixture;

namespace EconomyJournalPrototype;

[Trait("Category", "MatchedEconomyBenchmark")]
[TestCaseOrderer("EconomyJournalPrototype.StageOrderer", "EconomyJournal.Prototype.Tests")]
public sealed class EconomyBenchmarkScenarios : EconomyBenchmarkScenarioBase
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 3_600_000)]
    public Task S01_LegacyMixedWorkload() => Run(false);

    [AtlasScenario(RestartWorld = true, TimeoutMs = 480_000)]
    public Task S02_LegacyRestartAndReplay() => Restart(false);

    [AtlasScenario(FreshWorld = true, TimeoutMs = 3_600_000)]
    public Task S03_JournalMixedWorkload() => Run(true);

    [AtlasScenario(RestartWorld = true, TimeoutMs = 480_000)]
    public Task S04_JournalRestartAndReplay() => Restart(true);
}

public abstract class EconomyBenchmarkScenarioBase : AtlasScenarioBase
{
    private sealed record Settings(int Layout, int Profile, int Online, int History, int Windows, int PaymentsPerWindow, bool NativeAutosave,
        string BillingCheckpoint, int MaxJournalPages, int CheckpointRecordsPerStep, JournalBillingPublication BillingPublication)
    {
        internal static Settings Packaged { get; } = new(1, 3, 24, 35690, 6, 10, true, "off", 1536, 128,
            JournalBillingPublication.RequestNativeSave);

        internal static Settings Read()
        {
            int Get(string key, int fallback) => int.TryParse(Environment.GetEnvironmentVariable("SSFF_MATCHED_" + key), out int value) ? value : fallback;
            string publication = Environment.GetEnvironmentVariable("SSFF_MATCHED_BILLING_PUBLICATION") ?? "image";
            var settings = new Settings(Get("LAYOUT", 1), Get("CURRENCIES", 3), Get("ONLINE", 24), Get("HISTORY", 1000),
                Get("WINDOWS", 3), Get("PAYMENTS", 10), Get("AUTOSAVE", 1) == 1,
                Environment.GetEnvironmentVariable("SSFF_MATCHED_BILLING_CHECKPOINT") ?? "off", Get("MAX_JOURNAL_PAGES", 1024),
                Get("CHECKPOINT_RECORDS_PER_STEP", 128), publication switch
                {
                    "image" => JournalBillingPublication.SaveImage,
                    "native" => JournalBillingPublication.NativeAutosave,
                    "request" => JournalBillingPublication.RequestNativeSave,
                    _ => throw new InvalidOperationException("Unknown billing publication mode.")
                });
            Assert.InRange(settings.Layout, 1, 3);
            Assert.InRange(settings.Profile, 1, 3);
            Assert.InRange(settings.Online, 16, 24);
            Assert.InRange(settings.History, 0, 35690);
            Assert.Equal(0, settings.History % 2);
            Assert.InRange(settings.Windows, 2, 12);
            Assert.InRange(settings.PaymentsPerWindow, 2, 30);
            Assert.Contains(settings.BillingCheckpoint, new[] { "off", "control", "early", "measure" });
            Assert.InRange(settings.MaxJournalPages, 1024, 4096);
            Assert.InRange(settings.CheckpointRecordsPerStep, 128, 4096);
            if (settings.BillingCheckpoint != "off") Assert.False(settings.NativeAutosave);
            if (settings.BillingPublication != JournalBillingPublication.SaveImage) Assert.True(settings.NativeAutosave);
            return settings;
        }
    }

    private sealed record Payment(int From, int To, string Currency, long Amount, string Id);
    private sealed record Sale(string Parcel, string Buyer, string Receipt);
    private sealed record HeldTax(string Id, long Amount);
    private sealed record PlayerSeed(string World, int History, long Sequence, string[] PlayerIds);
    private sealed record ArchiveSample(int ArchivedTransactions, int Files, long FileBytes, int NativePages);
    private sealed record Chest(int Player, string Id, int X, int Y, int Z)
    {
        internal BlockPos Pos => new(X, Y, Z, 0);
    }
    private sealed record Saved(string World, long Revision, string InitialBalances, string Balances, string Influence, Sale Sale, Chest[] Chests, Payment[] Payments,
        HeldTax[] HeldBills, string Creditor, long DueDay, string PrimaryTag, Party[] Owners, string SeedPath, string? ArchivedTransaction);
    private sealed record ActionSample(string Operation, double DispatchMs, double BodyMs, double FollowingTaskMs,
        long ThreadAllocatedBytes, TickMeasurement Ticks);
    private sealed record CutoffSample(double TriggerMs, double CompleteMs, double ObservationMs, double? FirstRestrictionMs, double? RestrictionClearedMs,
        int NativeSaveCallbacks, double? FirstSaveMs, double BusyTickMaxMs, int Upkeep, int Membership, int Parcel, long HeldAmount,
        double? ProbeStartMs, double? FinancialStateMs, double? DatabaseCommitMs, double? DatabaseWriteMs,
        int? BillingSaveRequests, double? SaveRequestMs);
    private sealed record LeadSample(double StartMs, double EndMs, double BusyTickMaxMs, int CheckpointsCompleted, int Payments);

    private static readonly Dictionary<(bool Journal, bool Packaged), Saved> checkpoints = [];
    private readonly List<ActionSample> samples = [];
    private ICoreServerAPI Api => World.Api;
    protected static string PackagedSeedDirectory => Path.Combine(Path.GetDirectoryName(typeof(EconomyBenchmarkScenarioBase).Assembly.Location)!, "PackagedBenchmarkSeeds");
    private static string PackagedServerSeed => Path.Combine(PackagedSeedDirectory, "serverdata");
    private static string PackagedRestartSeed => Path.Combine(PackagedSeedDirectory, "restartdata");

    protected async Task<string> PreparePackagedSeed()
    {
        Assert.Null(Api.ModLoader.GetModSystem<FactionFrameworkModSystem>());
        var settings = Settings.Packaged;
        ((ServerMain)Api.World).Config.MaxClients = settings.Online;
        var ids = new List<string>();
        for (int offset = 0; offset < 64; offset += settings.Online)
        {
            var batch = new List<ITestPlayer>();
            for (int i = offset; i < Math.Min(offset + settings.Online, 64); i++)
            {
                var player = await World.JoinPlayer($"Profile{i:00}");
                Ordinary(player, Api);
                batch.Add(player);
                ids.Add(player.Player.PlayerUID);
            }
            foreach (var player in batch) player.Player.Disconnect();
            await World.Until(() => Api.World.AllOnlinePlayers.Length == 0, timeoutTicks: 3000);
        }
        Good(ConfigurationInitialization.Initialize(Api));
        var fixture = new EconomyBenchmarkFixture(Api, ids, settings.Layout, settings.Profile);
        var (_, factions, _) = SeedRegisters(fixture, seedNativeGroups: true);
        using var synchronization = new FactionSynchronizationService(Api, factions);
        synchronization.Initialize();
        Assert.False(synchronization.HasPendingSynchronization);
        var owners = Owners(ids, factions.InfluenceSnapshot());
        var world = Api.WorldManager.SaveGame.SavegameIdentifier;
        Console.WriteLine($"[packaged economy] Preparing {settings.History:N0} retained transfers for {ids.Count} known players");
        using (var native = new WorldSaveJournalStore(Api))
        {
            BenchmarkJournal.PrepareHistory(Api, factions, native, owners, fixture.Catalogue(), owners[0], owners[1], fixture.PrimaryTag, settings.History);
            await World.SaveNow();
            Assert.False(native.HasUnpublishedData);
        }
        var nativePlayers = ((ServerMain)Api.World).PlayerDataManager;
        await World.Until(() => !nativePlayers.playerDataDirty && !nativePlayers.playerGroupsDirty, timeoutTicks: 3000);
        TransferSeed(PackagedServerSeed, restore: false);
        var manifest = JournalPersistence.DecodeManifest(world, Api.WorldManager.SaveGame.GetData(JournalPersistence.RootKey));
        File.WriteAllText(Path.Combine(PackagedSeedDirectory, "players.json"), JsonSerializer.Serialize(new PlayerSeed(world, settings.History, manifest.LastSequence, ids.ToArray())));
        return Assert.Single(Directory.EnumerateFiles(Api.GetOrCreateDataPath("Saves"), "*.vcdbs"));
    }

    private static PlayerSeed ReadSeed() => JsonSerializer.Deserialize<PlayerSeed>(File.ReadAllText(Path.Combine(PackagedSeedDirectory, "players.json")))!;

    protected async Task Run(bool journal, bool packaged = false)
    {
        string backendName = packaged ? "packaged-journal" : journal ? "journal" : "legacy";
        var settings = packaged ? Settings.Packaged : Settings.Read();
        var setup = Stopwatch.StartNew();
        ConfigureNativeServer(packaged, packaged ? settings.Online : 64);
        var players = new List<ITestPlayer>();
        for (int i = 0; i < (packaged ? settings.Online : 64); i++) players.Add(await World.JoinPlayer($"Profile{i:00}"));
        foreach (var player in players) Ordinary(player, Api);
        string[] playerIds = packaged ? ReadSeed().PlayerIds : players.Select(Player).Select(player => player.Id).ToArray();
        Assert.Equal(64, playerIds.Length);
        Assert.Equal(playerIds.Take(players.Count), players.Select(Player).Select(player => player.Id));
        var fixture = new EconomyBenchmarkFixture(Api, playerIds, settings.Layout, settings.Profile);
        var catalogue = fixture.Catalogue();
        var pacing = Pacing();
        var calendar = Assert.IsType<GameCalendar>(Api.World.Calendar);
        var mod = packaged ? PackagedMod() : null;
        string? storageCase = packaged ? Environment.GetEnvironmentVariable("SSFF_PACKAGED_STORAGE_CASE") : null;
        bool expectArchive = storageCase is "archive" or "backup";
        if (expectArchive)
        {
            var host = mod!.StartupJournal!;
            Assert.True(host.AutomaticArchives);
            string directory = ArchiveDirectory(host.Read().WorldId);
            await World.Until(() => Directory.EnumerateFiles(directory, "*.json").Any(), timeoutTicks: 2600);
            await World.SaveNow();
            Assert.NotEmpty(ArchivedTransactions());
        }
        var (types, factions, parcels) = mod == null ? SeedRegisters(fixture) : (mod.FactionTypes!, mod.Factions!, mod.Parcels!);
        var factionData = factions.InfluenceSnapshot();
        var parcelData = parcels.Snapshot();
        using var authority = packaged ? null : new ParcelAuthorityService(Api, factions, types, parcels);
        if (authority != null)
        {
            authority.Start();
            Good(authority.Reconcile());
            parcels.ReconcileAtStartup();
        }
        var owners = Owners(playerIds, factionData);
        if (journal && !packaged)
        {
            using var native = new WorldSaveJournalStore(Api);
            BenchmarkJournal.PrepareHistory(Api, factions, native, owners, catalogue, Player(players[0]), Player(players[1]), fixture.PrimaryTag, settings.History);
            await World.SaveNow();
            Assert.False(native.HasUnpublishedData);
        }
        using var legacyBackend = journal ? null : new BenchmarkLegacy(Api, factions, parcels, types);
        using var journalBackend = mod != null ? new BenchmarkJournal(mod.StartupJournal!)
            : journal ? new BenchmarkJournal(Api, factions, parcels, fixture.Catalogue, pacing, fresh: false,
                settings.MaxJournalPages, settings.CheckpointRecordsPerStep, settings.BillingPublication) : null;
        IEconomyBenchmarkBackend backend = journal ? journalBackend! : legacyBackend!;
        if (mod != null)
        {
            var seed = ReadSeed();
            Assert.Equal(seed.World, Api.WorldManager.SaveGame.SavegameIdentifier);
            Assert.Equal(seed.History, settings.History);
            Assert.Equal(seed.Sequence, backend.Revision);
            AssertNativeGroups(factionData);
        }
        legacyBackend?.Seed(owners, players[0], players[1], fixture.PrimaryTag, settings.History);
        var tags = catalogue.Currencies.Keys.ToArray();
        foreach (var owner in owners)
            foreach (var tag in tags)
                Assert.Equal(QuantityPerCoin * catalogue.Currencies[tag].Items.Sum(entry => entry.BaseUnits!.Value), backend.Balance(owner, tag));
        long[] Totals() => tags.Select(tag => owners.Sum(owner => backend.Balance(owner, tag))).ToArray();
        string initialBalances = BalanceHash(backend, owners, tags);
        long[] initialTotals = Totals();
        var factionCount = factionData.Factions.Count;
        var parcelCount = parcelData.Parcels.Count;
        var soiCount = factionData.Influence.Records.Count;
        Assert.Equal(settings.Layout switch { 1 => 43, 2 => 24, _ => 21 }, factionCount);
        if (settings.Layout == 1) { Assert.Equal(326, parcelCount); Assert.Equal(103, soiCount); }
        foreach (var offline in players.Skip(settings.Online)) offline.Player.Disconnect();
        await World.Until(() => Api.World.AllOnlinePlayers.Length == settings.Online, timeoutTicks: 3000);

        using var capture = new ViewCapture(Api);
        var blocks = new List<BlockEntityEconomyCoffer>();
        for (int i = 0; i < settings.Online; i++)
        {
            var block = await PlaceCoffer(players[i], i, packaged);
            backend.Bind(players[i], tags[i % tags.Length], block.Pos);
            backend.Open(players[i], block);
            Assert.False(capture.View(players[i]).Close);
            blocks.Add(block);
        }
        using var clock = packaged ? null : new ParcelTaxClockCommands(Api, parcels);
        var scheduler = BillingScheduler(parcels, backend, clock);
        Assert.True(scheduler.Ready);
        var governor = factionData.Factions.First(f => f.ParentResidenceId == null && f.TypeId != "association");
        var creditor = factionData.Factions.FirstOrDefault(f => f.TypeId == "association") ?? factionData.Factions.Last();
        foreach (var faction in factionData.Factions)
            factions.EditMembershipTaxes(t => t.Enable(faction.Id, new(fixture.PrimaryTag, 1, new(), new(1, 1)), calendar.TotalDays, calendar.DaysPerMonth));
        parcels.SaveTaxPolicy(governor.Id, new(new(fixture.PrimaryTag, 2, 0.01m), new(1, 1), governor.LeaderUid, calendar.TotalDays));
        parcels.SetTaxPolicyEnabled(governor.Id, true);
        Assert.True(scheduler.Synchronize());
        long opening = Assert.IsType<long>(factions.NextUpkeepCutoff());
        JournalBillingCalendarScenarios.Cross(calendar, opening);
        long due = Assert.Single(factions.InfluenceSnapshot().Influence.Upkeep.Cycles.Select(c => c.DueDay).Distinct());
        Assert.Equal(soiCount, factions.InfluenceSnapshot().Influence.Upkeep.Cycles.Count);
        // A funded bill for this creditor remains held across restart.
        var payee = new Party(PartyKind.Faction, creditor.Id);
        backend.Freeze(payee, true);

        using var saves = new SaveEvents(Api);
        await World.SaveNow();
        using var probe = journal && settings.BillingCheckpoint != "off" ? new JournalBillingCheckpointProbe() : null;
        double setupMs = setup.Elapsed.TotalMilliseconds;
        var run = Stopwatch.StartNew();
        Console.WriteLine($"[matched economy] {backendName} setup complete, entering {settings.Windows} windows");
        var payments = new List<Payment>();
        var windowSaves = new List<double>();
        CutoffSample? cutoff = null;
        ArchiveSample? archive = null;
        LeadSample? lead = null;
        Sale? sold = null;
        for (int window = 0; window < settings.Windows; window++)
        {
            for (int i = 0; i < settings.PaymentsPerWindow; i++)
            {
                int index = (window * settings.PaymentsPerWindow + i) % settings.Online;
                string tag = tags[i % tags.Length];
                var payment = new Payment(index, (index + 1) % settings.Online, tag, tag == "dollars" ? 137 : tag == "coins" ? 13 : 1, fixture.NextId());
                await Queued("ledger-payment/" + tag, () => Replay(backend, players, payment));
                if (i == 0 || window == 0 && i < 3) payments.Add(payment);
            }
            var block = blocks[window * tags.Length % blocks.Count];
            var user = players[blocks.IndexOf(block)];
            Assert.True(user.Player.InventoryManager.MouseItemSlot.Empty);
            long before = backend.Balance(Player(user), fixture.PrimaryTag);
            await Queued("coffer-withdraw", () => Wheel(backend, capture, user, block.Pos, -1));
            Assert.Equal(1, user.Player.InventoryManager.MouseItemSlot.StackSize);
            await Queued("coffer-deposit", () => Wheel(backend, capture, user, block.Pos, 1));
            Assert.True(user.Player.InventoryManager.MouseItemSlot.Empty);
            Assert.Equal(before, backend.Balance(Player(user), fixture.PrimaryTag));

            if (window == 0)
            {
                var seller = players[1];
                var buyer = players[0];
                var lot = parcelData.Parcels.First(p => p.OwnerId == seller.Player.PlayerUID);
                string saleTag = tags.Last();
                Good(parcels.SetSale(RuntimeFixture.As(seller), lot.Id, new() { Id = fixture.NextId(), SellerUid = seller.Player.PlayerUID,
                    SellerKind = "player", Price = new() { CurrencyId = saleTag, BaseUnits = 13 } }));
                long sellerBefore = backend.Balance(Player(seller), saleTag);
                await Queued("parcel-sale", () => sold = new(lot.Id, buyer.Player.PlayerUID, backend.Buy(buyer, lot.Id)));
                Assert.Equal(sellerBefore + 13, backend.Balance(Player(seller), saleTag));
                Assert.Equal(buyer.Player.PlayerUID, parcels.Find(lot.Id).OwnerId);
            }
            if (window == settings.Windows / 2)
            {
                if (packaged && !string.IsNullOrEmpty(storageCase)) archive = ReadArchiveSample(journalBackend!.Host);
                if (probe != null && settings.BillingCheckpoint is "control" or "early")
                {
                    int leadPayments = 0;
                    lead = await ProfileLead(journalBackend!, calendar, due, probe, settings.BillingCheckpoint == "early", () =>
                    {
                        int i = 2 + leadPayments++;
                        Replay(backend, players, new(i, i + 1, tags[^1], 1, fixture.NextId()));
                    });
                }
                Console.WriteLine($"[matched economy] {backendName} entering cutoff {due}");
                var duringBilling = tags.Length > 1 ? new Payment(0, 1, tags[1], 1, fixture.NextId()) : null;
                Action? unrelatedCoffer = packaged ? () =>
                {
                    var user = players[1];
                    long before = backend.Balance(Player(user), tags[1]);
                    Wheel(backend, capture, user, blocks[1].Pos, -1);
                    Assert.Equal(1, user.Player.InventoryManager.MouseItemSlot.StackSize);
                    Wheel(backend, capture, user, blocks[1].Pos, 1);
                    Assert.True(user.Player.InventoryManager.MouseItemSlot.Empty);
                    Assert.Equal(before, backend.Balance(Player(user), tags[1]));
                } : null;
                Func<bool>? restrictedAccount = packaged ? () => IsRestricted(journalBackend!.Host, Player(players[0]), fixture.PrimaryTag) : null;
                cutoff = await Collect(backend, scheduler, factions, parcels, calendar, due, saves, settings.NativeAutosave, journal, payee.Id,
                    duringBilling == null ? null : () => Replay(backend, players, duringBilling), probe, journalBackend?.NativeBillingSave,
                    unrelatedCoffer, restrictedAccount);
                if (duringBilling != null) payments.Add(duringBilling);
            }
            var timer = Stopwatch.StartNew();
            await World.SaveNow();
            windowSaves.Add(timer.Elapsed.TotalMilliseconds);
            Assert.Equal(settings.Online, Api.World.AllOnlinePlayers.Length);
            Assert.All(players.Take(settings.Online), p => Assert.False(capture.View(p).Close));
        }
        var issuedBills = factions.MembershipTaxSnapshot().Cycles.Where(c => c.DueDay == due && c.IssuanceOrder != null).Select(c => c.Id)
            .Concat(parcels.Snapshot().Taxes.Cycles.Where(c => c.DueDay == due).Select(c => c.Id));
        var held = issuedBills.Select(id => new HeldTax(id, backend.Payment(id).Held)).Where(bill => bill.Amount > 0).ToArray();
        if (packaged) Assert.Equal(355, cutoff!.Upkeep + cutoff.Membership + cutoff.Parcel);
        Assert.Equal(cutoff!.HeldAmount, held.Sum(bill => bill.Amount));
        var finalTotals = Totals();
        Assert.Equal(initialTotals[Array.IndexOf(tags, fixture.PrimaryTag)] - cutoff!.HeldAmount, finalTotals[Array.IndexOf(tags, fixture.PrimaryTag)]);
        foreach (string tag in tags.Where(tag => tag != fixture.PrimaryTag))
            Assert.Equal(initialTotals[Array.IndexOf(tags, tag)], finalTotals[Array.IndexOf(tags, tag)]);
        foreach (var block in blocks) backend.Close(block.Pos);
        string world = Api.WorldManager.SaveGame.SavegameIdentifier;
        string seedPath = packaged ? PackagedRestartSeed : Path.Combine(Path.GetTempPath(), "ssff-matched-restart", Guid.NewGuid().ToString("N"));
        string? archivedTransaction = expectArchive ? ArchivedTransactions().First() : null;
        var persisted = new Saved(world, backend.Revision, initialBalances, BalanceHash(backend, owners, tags), InfluenceHash(factions), sold!,
            blocks.Select((block, i) => new Chest(i, block.CofferId, block.Pos.X, block.Pos.Y, block.Pos.Z)).ToArray(),
            payments.ToArray(), held, creditor.Id, due, fixture.PrimaryTag, owners, seedPath, archivedTransaction);
        foreach (var player in players.Take(settings.Online)) player.Player.Disconnect();
        await World.Until(() => Api.World.AllOnlinePlayers.Length == 0, timeoutTicks: 3000);
        await World.SaveNow();
        await World.Until(() => !((ServerMain)Api.World).PlayerDataManager.playerDataDirty, timeoutTicks: 3000);
        TransferSeed(seedPath, restore: false);
        Assert.True(File.Exists(Path.Combine(seedPath, "ModConfig", ConfigurationDefaults.Factions)));
        if (packaged)
        {
            long savedSequence = JournalPersistence.DecodeManifest(world, Api.WorldManager.SaveGame.GetData(JournalPersistence.RootKey)).LastSequence;
            persisted = persisted with { Revision = savedSequence };
        }
        checkpoints[(journal, packaged)] = persisted;
        Write(backendName, new { Backend = backendName, Settings = settings, SetupMs = setupMs, WorkloadMs = run.Elapsed.TotalMilliseconds,
            Factions = factionCount, Parcels = parcelCount, ActiveSoIsAtStart = soiCount,
            ActiveSoIsAtEnd = factions.InfluenceSnapshot().Influence.Records.Count(record => record.Active), InitialBalances = initialBalances,
            EndBalances = persisted.Balances, EndInfluence = persisted.Influence, InitialTotals = initialTotals, EndTotals = finalTotals,
            Samples = samples, NativeSavesMs = windowSaves,
            Cutoff = cutoff, CofferViewPackets = capture.Packets, HeldBills = held, Lead = lead, CheckpointProfile = probe?.Report(), StorageCase = storageCase, ArchiveAtCutoff = archive });
        if (journal && !packaged && checkpoints.TryGetValue((false, false), out var legacy))
        {
            Assert.Equal(legacy.InitialBalances, persisted.InitialBalances);
            Assert.Equal(legacy.Balances, persisted.Balances);
            Assert.Equal(legacy.HeldBills.Select(bill => bill.Amount).Order(), persisted.HeldBills.Select(bill => bill.Amount).Order());
        }
        Console.WriteLine($"[matched economy] {backendName} workload complete");
    }

    private async Task<LeadSample> ProfileLead(BenchmarkJournal backend, GameCalendar calendar, long due,
        JournalBillingCheckpointProbe probe, bool early, Action payment)
    {
        await Queued("pre-cutoff-clock", () => JournalBillingCalendarScenarios.Cross(calendar, due - 1));
        Assert.Null(backend.Billing.PendingBilling);
        Assert.Null(backend.Billing.PendingCutoff);
        long start = Stopwatch.GetTimestamp();
        int before = probe.CompletedCheckpoints, paid = 0;
        await Queued("pre-cutoff-start", () => { if (early) Assert.True(backend.PrepareCheckpoint()); });
        double maxBusy = samples[^1].Ticks.BusyTime.MaxMs;
        for (int i = 0; i < 7; i++)
        {
            TimeSpan targetTime = TimeSpan.FromSeconds(i * 20);
            while (Stopwatch.GetElapsedTime(start) < targetTime)
                maxBusy = Math.Max(maxBusy, (await World.MeasureTicks(20)).BusyTime.MaxMs);
            await Queued("pre-cutoff-ledger-payment", payment);
            maxBusy = Math.Max(maxBusy, samples[^1].Ticks.BusyTime.MaxMs);
            paid++;
        }
        while (Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(145))
            maxBusy = Math.Max(maxBusy, (await World.MeasureTicks(20)).BusyTime.MaxMs);
        Assert.True(calendar.TotalDays < due, "The observation window reached the scheduled cutoff.");
        Assert.Null(backend.Billing.PendingBilling);
        Assert.Null(backend.Billing.PendingCutoff);
        if (early) Assert.True(!probe.CheckpointRunning && probe.CompletedCheckpoints > before, "The early checkpoint needs more lead time.");
        return new(probe.Time(start), probe.Time(Stopwatch.GetTimestamp()), maxBusy, probe.CompletedCheckpoints - before, paid);
    }

    private async Task<CutoffSample> Collect(IEconomyBenchmarkBackend backend, ParcelTaxScheduler scheduler, FactionService factions,
        ParcelService parcels, GameCalendar calendar, long due, SaveEvents saves, bool nativeAutosave, bool journal, string creditor,
        Action? unrelatedPayment, JournalBillingCheckpointProbe? probe, JournalBillingNativeSave? nativeBilling,
        Action? unrelatedCoffer, Func<bool>? restrictedAccount)
    {
        int previousSaves = saves.Callbacks.Count;
        int previousWrites = nativeBilling?.LastWrite?.Count ?? 0;
        int previousRequests = nativeBilling?.Requests ?? 0;
        long start = Stopwatch.GetTimestamp();
        double? restricted = null, unrestricted = null, financial = null;
        await Queued("billing-trigger", () => JournalBillingCalendarScenarios.Cross(calendar, due));
        double trigger = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        double busy = samples[^1].Ticks.BusyTime.MaxMs;
        bool Pending() => backend.Billing.PendingBilling != null || backend.Billing.PendingCutoff != null;
        void Observe()
        {
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (backend.Billing.PendingBilling?.Phase == BillingPhase.FinancialState) financial ??= ms;
            if (restrictedAccount?.Invoke() ?? Pending()) restricted ??= ms;
            else if (restricted != null) unrestricted ??= ms;
        }
        Observe();
        double? completed = Pending() ? null : trigger;
        if (unrelatedPayment != null)
        {
            Assert.True(Pending());
            await Queued("billing-unrelated-currency", unrelatedPayment);
        }
        if (unrelatedCoffer != null)
        {
            Assert.True(restrictedAccount!(), "The affected billing account must still be restricted during the unrelated Coffer probe.");
            await Queued("billing-unrelated-coffer", unrelatedCoffer);
        }
        bool saved = false;
        while (Pending() || nativeAutosave && saves.Callbacks.Count == previousSaves)
        {
            if (journal && !nativeAutosave && !saved && backend.Billing.PendingBilling?.Phase == BillingPhase.FinancialState)
            {
                await World.SaveNow();
                saved = true;
            }
            if (Stopwatch.GetElapsedTime(start) > TimeSpan.FromMinutes(12))
                throw new TimeoutException("The billing cutoff or native autosave did not complete within the observation window.");
            if (Pending() && backend.Billing.BillingMayAdvance)
            {
                await Queued("billing-continuation", () => scheduler.Synchronize());
                busy = Math.Max(busy, samples[^1].Ticks.BusyTime.MaxMs);
            }
            else
            {
                var ticks = await World.MeasureTicks(10);
                busy = Math.Max(busy, ticks.BusyTime.MaxMs);
            }
            Observe();
            if (!Pending()) completed ??= Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        completed ??= Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Assert.Null(backend.Billing.PendingBilling);
        Assert.Null(backend.Billing.PendingCutoff);
        if (restrictedAccount != null)
        {
            Assert.NotNull(restricted);
            Assert.NotNull(unrestricted);
        }
        var membership = factions.MembershipTaxSnapshot().Cycles.Where(c => c.DueDay == due && c.IssuanceOrder != null).ToArray();
        var upkeep = factions.InfluenceSnapshot().Influence.Upkeep.Cycles.Where(c => c.DueDay == due && c.Issued).ToArray();
        var taxes = parcels.Snapshot().Taxes;
        var issued = taxes.Obligations.ToDictionary(b => b.CycleId);
        var land = taxes.Cycles.Where(c => c.DueDay == due && issued.ContainsKey(c.Id)).ToArray();
        Assert.All(membership, c => Assert.Equal(c.Amount, backend.Payment(c.Id).Funded));
        Assert.All(upkeep.Where(c => c.FactionId != creditor), c => Assert.Equal(c.Amount, backend.Payment(c.Id).Delivered));
        Assert.All(land.Where(c => issued[c.Id].OwnerAtIssue?.Id != creditor),
            c => Assert.Equal(issued[c.Id].Amount, backend.Payment(c.Id).Funded));
        long held = membership.Sum(c => backend.Payment(c.Id).Held) + land.Sum(c => backend.Payment(c.Id).Held);
        Assert.True(held > 0);
        var write = nativeBilling?.LastWrite;
        int? requests = nativeBilling?.Requests - previousRequests;
        if (nativeBilling != null) Assert.True(write?.Count > previousWrites);
        return new(trigger, completed!.Value, Stopwatch.GetElapsedTime(start).TotalMilliseconds, restricted, unrestricted, saves.Callbacks.Count - previousSaves,
            saves.Callbacks.Count > previousSaves ? Stopwatch.GetElapsedTime(start, saves.Callbacks[previousSaves]).TotalMilliseconds : null,
            busy, upkeep.Length, membership.Length, land.Length, held, probe?.Time(start), financial,
            write != null ? Stopwatch.GetElapsedTime(start, write.CommittedAt).TotalMilliseconds : null, write?.DatabaseMs,
            requests, requests > 0 ? nativeBilling?.LastRequestMs : null);
    }

    protected async Task Restart(bool journal, bool packaged = false)
    {
        Assert.True(checkpoints.TryGetValue((journal, packaged), out var saved), "Run both stages for this backend.");
        var settings = packaged ? Settings.Packaged : Settings.Read();
        ConfigureNativeServer(packaged, packaged ? settings.Online : 64);
        if (!packaged) TransferSeed(saved.SeedPath, restore: true);
        var mod = packaged ? PackagedMod() : null;
        var (types, factions, parcels) = mod == null ? LoadRegisters() : (mod.FactionTypes!, mod.Factions!, mod.Parcels!);
        var config = Api.LoadModConfig<EconomyConfig>(EconomyService.ConfigName);
        var catalogue = Api.LoadModConfig<CurrencyCatalogue>(CurrencyService.ConfigName);
        using IEconomyBenchmarkBackend backend = mod != null ? new BenchmarkJournal(mod.StartupJournal!) : journal
            ? new BenchmarkJournal(Api, factions, parcels, () => catalogue, config, fresh: false, settings.MaxJournalPages,
                settings.CheckpointRecordsPerStep, settings.BillingPublication)
            : new BenchmarkLegacy(Api, factions, parcels, types);
        Assert.Equal(saved.World, Api.WorldManager.SaveGame.SavegameIdentifier);
        var owners = saved.Owners;
        var tags = catalogue.Currencies.Keys.ToArray();
        Assert.Equal(saved.Balances, BalanceHash(backend, owners, tags));
        Assert.Equal(saved.Influence, InfluenceHash(factions));
        if (packaged) AssertNativeGroups(factions.InfluenceSnapshot());
        int startupBillingRetries = 0;
        if (mod != null)
        {
            if (saved.ArchivedTransaction is { } archived)
            {
                Assert.Contains(archived, ArchivedTransactions());
                Assert.NotEmpty(mod.StartupJournal!.ReadAudit(commits => commits.ToArray(), archived));
            }
            // Starting the packaged scheduler can immediately retry an unavailable ledger.
            // Verify those audit-only effects without accepting a replayed debit or credit.
            var startup = mod.StartupJournal!.ReadAudit(commits => commits.TakeWhile(commit => commit.Receipt.LastSequence > saved.Revision).ToArray());
            Assert.Equal(backend.Revision - saved.Revision, startup.Sum(commit => (long)commit.Events.Length));
            Assert.All(startup, commit =>
            {
                Assert.Contains(commit.Request.Action, new[] { "billing.collect", "billing.deliver" });
                Assert.Equal(RequestOutcome.Rejected, commit.Receipt.Outcome);
                Assert.IsType<AttemptRejected>(Assert.Single(commit.Events).Payload);
            });
            startupBillingRetries = startup.Length;
            Console.WriteLine($"[packaged economy] Restart recorded {startupBillingRetries} unsuccessful billing retries before reconnect");
        }
        else Assert.Equal(saved.Revision, backend.Revision);
        Assert.Equal(saved.Sale.Buyer, parcels.Find(saved.Sale.Parcel).OwnerId);
        Assert.Single(parcels.Find(saved.Sale.Parcel).OwnershipHistory, h => h.TransactionId == saved.Sale.Receipt);
        Assert.All(saved.HeldBills, bill => Assert.Equal(bill.Amount, backend.Payment(bill.Id).Held));
        using var capture = new ViewCapture(Api);
        var players = new List<ITestPlayer>();
        for (int i = 0; i < settings.Online; i++)
        {
            var player = await World.JoinPlayer($"Profile{i:00}");
            Ordinary(player, Api);
            players.Add(player);
        }
        foreach (var chest in saved.Chests)
        {
            var player = players[chest.Player];
            await player.TeleportTo(chest.Pos.AddCopy(-1, 0, 0));
            await World.Until(() => Api.World.BlockAccessor.GetBlockEntity(chest.Pos) != null, timeoutTicks: 3000);
            var block = Assert.IsType<BlockEntityEconomyCoffer>(Api.World.BlockAccessor.GetBlockEntity(chest.Pos));
            Assert.Equal(chest.Id, block.CofferId);
            backend.Open(player, block);
            Assert.False(capture.View(player).Close);
            backend.Close(chest.Pos);
        }
        long beforeReplay = backend.Revision;
        foreach (var payment in saved.Payments) Replay(backend, players, payment);
        Assert.Equal(saved.Balances, BalanceHash(backend, owners, tags));
        Assert.Equal(beforeReplay, backend.Revision);

        using var clock = packaged ? null : new ParcelTaxClockCommands(Api, parcels);
        var scheduler = BillingScheduler(parcels, backend, clock);
        var creditor = new Party(PartyKind.Faction, saved.Creditor);
        long before = owners.Sum(owner => backend.Balance(owner, saved.PrimaryTag));
        backend.Freeze(creditor, false);
        var calendar = Assert.IsType<GameCalendar>(Api.World.Calendar);
        bool HasHeld() => saved.HeldBills.Any(bill => backend.Payment(bill.Id).Held > 0);
        if (HasHeld())
            JournalBillingCalendarScenarios.Cross(calendar, saved.DueDay + 1);
        bool RecoveryPending() => HasHeld() || backend.Billing.PendingBilling != null || backend.Billing.PendingCutoff != null;
        for (int i = 0; i < 400 && RecoveryPending(); i++)
        {
            if (journal && backend.Billing.PendingBilling?.Phase == BillingPhase.FinancialState) await World.SaveNow();
            if (backend.Billing.BillingMayAdvance) await Queued("held-delivery", () => scheduler.Synchronize());
            else await World.Ticks(10);
        }
        Assert.False(RecoveryPending());
        Assert.All(saved.HeldBills, bill => Assert.Equal(bill.Amount, backend.Payment(bill.Id).Delivered));
        long delivered = saved.HeldBills.Sum(bill => bill.Amount);
        Assert.Equal(before + delivered, owners.Sum(owner => backend.Balance(owner, saved.PrimaryTag)));
        await World.SaveNow();
        Write(packaged ? "packaged-journal-restart" : journal ? "journal-restart" : "legacy-restart", new { ReplayedPayments = saved.Payments.Length,
            ReopenedCoffers = saved.Chests.Length, OwnershipReceipt = saved.Sale.Receipt, HeldBillsDelivered = saved.HeldBills.Length,
            HeldFundsDelivered = delivered, StartupBillingRetries = startupBillingRetries, ArchivedTransactionVerified = saved.ArchivedTransaction != null });
    }

    private async Task Queued(string label, Action operation)
    {
        long requested = Stopwatch.GetTimestamp(), started = 0, ended = 0, following = 0, allocation = 0;
        Exception? failure = null;
        Api.Event.EnqueueMainThreadTask(() =>
        {
            started = Stopwatch.GetTimestamp();
            long before = GC.GetAllocatedBytesForCurrentThread();
            try { operation(); }
            catch (Exception error) { failure = error; }
            finally { allocation = GC.GetAllocatedBytesForCurrentThread() - before; ended = Stopwatch.GetTimestamp(); }
        }, "ssff-matched-action");
        Api.Event.EnqueueMainThreadTask(() => following = Stopwatch.GetTimestamp(), "ssff-matched-following");
        var ticks = await World.MeasureTicks(5);
        Assert.True(started != 0 && following != 0);
        if (failure != null) throw new InvalidOperationException(label, failure);
        samples.Add(new(label, Stopwatch.GetElapsedTime(requested, started).TotalMilliseconds, Stopwatch.GetElapsedTime(started, ended).TotalMilliseconds,
            Stopwatch.GetElapsedTime(requested, following).TotalMilliseconds, allocation, ticks));
    }

    private (FactionTypeService Types, FactionService Factions, ParcelService Parcels) LoadRegisters()
    {
        var types = new FactionTypeService(Api, new FactionRequirementService(Api));
        Assert.True(types.Load());
        var factions = new FactionService(Api, types);
        factions.Load();
        Assert.True(factions.IsLoaded, factions.LoadError);
        var parcels = new ParcelService(Api, factions: factions);
        parcels.Load();
        Assert.True(parcels.IsLoaded, parcels.LoadError);
        return (types, factions, parcels);
    }

    private (FactionTypeService Types, FactionService Factions, ParcelService Parcels) SeedRegisters(EconomyBenchmarkFixture fixture, bool seedNativeGroups = false)
    {
        Api.StoreModConfig(fixture.Types(), ConfigurationDefaults.Factions);
        Api.StoreModConfig(fixture.Catalogue(), CurrencyService.ConfigName);
        Api.StoreModConfig(Pacing(), EconomyService.ConfigName);
        var (types, factions, parcels) = LoadRegisters();
        double day = Api.World.Calendar.TotalDays;
        var factionData = fixture.Factions(types, day);
        var parcelData = fixture.Parcels(factionData, day);
        if (seedNativeGroups)
        {
            var groups = Api.Groups.PlayerGroupsById;
            int groupId = groups.Keys.DefaultIfEmpty(0).Max();
            foreach (var faction in factionData.Factions)
            {
                faction.NativeGroupId = ++groupId;
                groups.Add(groupId, new() {
                    Uid = groupId, Name = FactionNativeGroupNaming.Build(groupId, faction.Name), OwnerUID = faction.LeaderUid
                });
            }
            ((ServerMain)Api.World).PlayerDataManager.playerGroupsDirty = true;
        }
        Api.WorldManager.SaveGame.StoreData(FactionService.FactionDataKey, JsonSerializer.SerializeToUtf8Bytes(factionData));
        factions.Load();
        Assert.True(factions.IsLoaded, factions.LoadError);
        var protection = new ParcelNativeProtection(Api, Api.World.Claims);
        foreach (var parcel in parcelData.Parcels) Api.World.Claims.Add(protection.Project(parcel));
        Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(parcelData));
        parcels.Load();
        Assert.True(parcels.IsLoaded, parcels.LoadError);
        return (types, factions, parcels);
    }

    private static Party[] Owners(IEnumerable<string> playerIds, FactionWorldData factions) => playerIds.Select(id => new Party(PartyKind.Player, id))
        .Concat(factions.Factions.Select(f => new Party(PartyKind.Faction, f.Id))).Append(new(PartyKind.Server, "server")).ToArray();

    private FactionFrameworkModSystem PackagedMod()
    {
        var mod = Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
        Assert.NotNull(mod);
        Assert.True(mod.StartupJournal is { IsReady: true }, mod.JournalStartupError ?? "Missing packaged journal runtime.");
        Assert.Null(mod.Economy);
        Assert.Same(mod.StartupJournal!.Coffers, CofferBackends.Find(Api.World));
        return mod;
    }

    private void AssertNativeGroups(FactionWorldData data)
    {
        foreach (var faction in data.Factions)
        {
            Assert.True(faction.NativeGroupId.HasValue, faction.Name);
            Assert.True(Api.Groups.PlayerGroupsById.TryGetValue(faction.NativeGroupId.Value, out var group), faction.Name);
            Assert.Equal(faction.LeaderUid, group.OwnerUID);
        }
    }

    private static ParcelTaxScheduler BillingScheduler(ParcelService parcels, IEconomyBenchmarkBackend backend, ParcelTaxClockCommands? clock)
    {
        if (clock == null) return Assert.IsType<ParcelTaxScheduler>(parcels.TaxScheduler);
        clock.Install();
        return backend.StartBilling(clock);
    }

    private static bool IsRestricted(JournalRuntime host, Party owner, string currency)
    {
        try { host.BillingCalendar!.RequireFundsAvailable(owner, currency); return false; }
        catch (InvalidOperationException error) when (error.Message.Contains("Billing", StringComparison.OrdinalIgnoreCase)) { return true; }
    }

    private void ConfigureNativeServer(bool packaged, int maxClients)
    {
        ((ServerMain)Api.World).Config.MaxClients = maxClients;
        if (!packaged) Api.RegisterBlockEntityClass("EconomyCoffer", typeof(BlockEntityEconomyCoffer));
    }
    private async Task<BlockEntityEconomyCoffer> PlaceCoffer(ITestPlayer player, int index, bool packaged)
    {
        var pos = new BlockPos(Api.WorldManager.MapSizeX / 2 + 512 + 6 * (index % 8), 130,
            Api.WorldManager.MapSizeZ / 2 + 512 + 6 * (index / 8), 0);
        await player.TeleportTo(pos.AddCopy(-1, 0, 0));
        await World.Until(() => Api.World.BlockAccessor.GetChunkAtBlockPos(pos) != null, timeoutTicks: 3000);
        var accessor = Api.World.BlockAccessor;
        int granite = (Api.World.GetBlock(new AssetLocation("game:rock-granite")) ?? throw new InvalidOperationException("Missing benchmark platform block.")).BlockId;
        for (int x = -2; x <= 1; x++)
            for (int z = -1; z <= 1; z++) accessor.SetBlock(granite, pos.AddCopy(x, -1, z));
        if (packaged)
        {
            var coffer = Assert.IsType<BlockEconomyCoffer>(Api.World.GetBlock(new AssetLocation("schreissimplefactionframework:coffer")));
            accessor.SetBlock(0, pos);
            Assert.True(coffer.DoPlaceBlock(Api.World, player.Player, new BlockSelection { Position = pos, Face = BlockFacing.UP }, new(coffer)));
        }
        else
        {
            accessor.SetBlock(granite, pos);
            accessor.SpawnBlockEntity("EconomyCoffer", pos);
        }
        return Assert.IsType<BlockEntityEconomyCoffer>(accessor.GetBlockEntity(pos));
    }
    private static void Wheel(IEconomyBenchmarkBackend backend, ViewCapture capture, ITestPlayer player, BlockPos pos, int wheel)
    {
        var view = capture.View(player);
        backend.CofferAction(player, pos, new() { Action = "click", Session = view.Session, Revision = view.Revision,
            Slot = 0, Button = (int)EnumMouseButton.Wheel, Wheel = wheel });
    }
    private static void Replay(IEconomyBenchmarkBackend backend, IReadOnlyList<ITestPlayer> players, Payment payment)
        => backend.Pay(players[payment.From], players[payment.To], payment.Currency, payment.Amount, payment.Id);
    private static string BalanceHash(IEconomyBenchmarkBackend backend, IEnumerable<Party> owners, string[] tags)
        => JournalPersistence.Hash(owners.OrderBy(owner => owner.Kind).ThenBy(owner => owner.Id, StringComparer.Ordinal)
            .Select(owner => new { owner.Kind, owner.Id, Totals = tags.Select(tag => backend.Balance(owner, tag)).ToArray() }).ToArray());
    private static string InfluenceHash(FactionService factions)
        => JournalPersistence.Hash(factions.InfluenceSnapshot().Influence.Records.OrderBy(record => record.Id, StringComparer.Ordinal)
            .Select(record => new { record.Id, record.Active, record.StateReason }).ToArray());
    private static EconomyConfig Pacing() => new() { BillingBatchAttempts = 32, BillingBatchIntervalMilliseconds = 1000, HistoryArchiveEnabled = false };

    private ArchiveSample ReadArchiveSample(JournalRuntime host)
    {
        var files = new DirectoryInfo(ArchiveDirectory(host.Read().WorldId)).GetFiles("*.json");
        return new(ArchivedTransactions().Count, files.Length, files.Sum(file => file.Length),
            new NativeJournalData(Api.WorldManager.SaveGame).PageKeys().Count());
    }

    private string ArchiveDirectory(string world) => Api.GetOrCreateDataPath("FactionFrameworkJournalArchives/" + JournalPersistence.Hash(world));

    private HashSet<string> ArchivedTransactions()
    {
        var save = Api.WorldManager.SaveGame;
        string world = save.SavegameIdentifier;
        var manifest = JournalPersistence.DecodeManifest(world, save.GetData(JournalPersistence.RootKey));
        var transactions = new HashSet<string>(StringComparer.Ordinal);
        for (var head = manifest.HistoryHead; head != null;)
        {
            var segment = JournalPersistence.DecodeHistory(world, head, save.GetData(head.Key)!);
            foreach (var page in segment.Commits)
                if (page.Archive != null && page.TransactionId is { } id) transactions.Add(id);
            head = segment.Previous;
        }
        return transactions;
    }

    private void TransferSeed(string seedPath, bool restore)
    {
        foreach (string part in new[] { "ModConfig", "Playerdata", "FactionFrameworkCurrency", "FactionFrameworkJournalInventory",
            "FactionFrameworkJournalCatalogue", "FactionFrameworkJournalArchives" })
        {
            string world = Api.GetOrCreateDataPath(part);
            string seed = Path.Combine(seedPath, part);
            string source = restore ? seed : world, destination = restore ? world : seed;
            if (!Directory.Exists(source)) continue;
            foreach (string file in Directory.EnumerateFiles(source, "*.json", SearchOption.AllDirectories))
            {
                string target = Path.Combine(destination, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, true);
            }
        }
        if (seedPath != PackagedServerSeed && seedPath != PackagedRestartSeed) return;
        string data = Path.GetDirectoryName(Api.GetOrCreateDataPath("ModConfig"))!;
        foreach (string name in new[] { "playerdata.json", "playergroups.json" })
        {
            string file = Path.Combine(data, name);
            if (File.Exists(file)) File.Copy(file, Path.Combine(seedPath, name), overwrite: true);
        }
    }
    private static void Write(string name, object result)
    {
        string output = Environment.GetEnvironmentVariable("SSFF_MATCHED_OUTPUT") ?? Path.Combine(Path.GetTempPath(), "journal-matched-economy");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, name + ".json"), JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
    }

    private sealed class SaveEvents : IDisposable
    {
        private readonly ICoreServerAPI api;
        internal readonly List<long> Callbacks = [];
        internal SaveEvents(ICoreServerAPI api) { this.api = api; api.Event.GameWorldSave += Saved; }
        private void Saved() => Callbacks.Add(Stopwatch.GetTimestamp());
        public void Dispose() => api.Event.GameWorldSave -= Saved;
    }
    internal sealed class ViewCapture : IDisposable
    {
        private readonly Harmony harmony = new("ssff.matched-coffer-view");
        private static ViewCapture? current;
        private readonly Dictionary<string, CofferView> views = [];
        internal int Packets { get; private set; }
        internal ViewCapture(ICoreServerAPI api)
        {
            var send = api.Network.GetType().GetMethod("SendBlockEntityPacket", [typeof(IServerPlayer), typeof(BlockPos), typeof(int), typeof(byte[])])!;
            harmony.Patch(send, postfix: new HarmonyMethod(typeof(ViewCapture).GetMethod(nameof(Capture))!));
            current = this;
        }
        public static void Capture(IServerPlayer __0, int __2, byte[] __3)
        {
            if (current is not { } capture || __2 != BlockEntityEconomyCoffer.ViewPacket) return;
            capture.Packets++;
            capture.views[__0.PlayerUID] = JsonSerializer.Deserialize<CofferView>(__3)!;
        }
        internal CofferView View(ITestPlayer player) => views[player.Player.PlayerUID];
        public void Dispose() { current = null; harmony.UnpatchAll(harmony.Id); }
    }
}
