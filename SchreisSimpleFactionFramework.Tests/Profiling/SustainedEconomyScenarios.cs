using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class SustainedProfileSeed : IDisposable
{
    public static string SeedPath { get; } = Path.Combine(FixtureConfiguration.OutputDirectory, "SustainedProfileSeeds");
    public SustainedProfileSeed()
    {
        Directory.CreateDirectory(SeedPath); Clear();
        Directory.CreateDirectory(Path.Combine(SeedPath, "ModConfig"));
        FixtureConfiguration.CopyDefaults(Path.Combine(FixtureConfiguration.OutputDirectory, "Fixtures", "ModConfig", "factionframework.json"), Path.Combine(SeedPath, "ModConfig", "factionframework.json"));
    }
    public void Dispose() => Clear();
    private static void Clear()
    {
        string root = Path.GetFullPath(SeedPath) + Path.DirectorySeparatorChar;
        foreach (string file in Directory.EnumerateFiles(SeedPath, "*", SearchOption.AllDirectories))
        {
            if (!Path.GetFullPath(file).StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unsafe stability seed path.");
            File.Delete(file);
        }
    }
}

// These two opt-in stages share one world. All other profiling scenarios remain fresh worlds.
[AtlasDataFiles("SustainedProfileSeeds")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer", "SchreisSimpleFactionFramework.Tests")]
public sealed partial class StressProfilingScenarios : IClassFixture<SustainedProfileSeed>
{
    private static bool PreparationOnly => Environment.GetEnvironmentVariable("SSFF_BILLING_PREPARATION_ONLY") == "1";
    private static bool StabilityPilot => Environment.GetEnvironmentVariable("SSFF_STABILITY_PILOT") == "1";
    private static SustainedCheckpoint? sustainedCheckpoint;
    private readonly List<object> sustainedQueue = new();
    private readonly List<object> sustainedMemory = new();
    private readonly List<object> sustainedWindows = new();
    private readonly List<ReplayPayment> sustainedReplays = new();
    private sealed record ReplayPayment(string Id, string Payer, string Recipient, string Currency, long Amount);
    private sealed record SavedCoffer(string Id, string Player, int X, int Y, int Z);
    private sealed record SustainedCheckpoint(string WorldId, string HoldingsHash, long Revision, string[] Transactions,
        ReplayPayment[] Replays, SavedCoffer[] Coffers, long[] Totals, int IssuedUpkeep, long IssuedMembership, int ParcelBills);

    [AtlasScenario(FreshWorld = true, TimeoutMs = 7200000)]
    public Task Sustained01_MixedWorkloadAndSave() => Run(1, 3, "sustained");

    [AtlasScenario(RestartWorld = true, TimeoutMs = 900000)]
    public async Task Sustained02_RestartRetainsFundsCoffersAndExactlyOncePayments()
    {
        var expected = sustainedCheckpoint ?? throw new InvalidOperationException("Run both sustained stages together.");
        caseName = "sustained-restart"; Progress("restart-ready");
        ((Vintagestory.Server.ServerMain)World.Api.World).Config.MaxClients = 64;
        var data = Eco.Data();
        Assert.Equal(expected.WorldId, World.Api.WorldManager.SaveGame.SavegameIdentifier);
        Assert.Equal(expected.HoldingsHash, EconomyArchiveHash.Of(data.Ledgers));
        Assert.Equal(expected.Revision, data.Revision);
        Assert.Equal(expected.Transactions, data.Transactions.Select(t => t.Id).Concat(data.ArchivedTransactions.Select(t => t.Summary.Id)).Order().ToArray());
        Assert.Equal(expected.IssuedUpkeep, Mod.Factions!.InfluenceSnapshot().Influence.Upkeep.Cycles.Count(c => c.Issued));
        Assert.Equal(expected.IssuedMembership, Mod.Factions.InfluenceSnapshot().MembershipTaxes.Issued);
        Assert.Equal(expected.ParcelBills, Mod.Parcels!.AuthoritySnapshot().Taxes.Obligations.Count);
        var joined = new Dictionary<string, ITestPlayer>();
        for (int i = 0; i < 24; i++)
        {
            var p = await World.JoinPlayer($"Profile{i:00}"); joined[p.Player.PlayerUID] = p;
            Assert.False(p.Player.HasPrivilege(Vintagestory.API.Server.Privilege.controlserver));
        }
        using (var capture = new CofferCapture(World.Api))
        {
            foreach (var saved in expected.Coffers)
            {
                var p = joined[saved.Player]; var pos = new BlockPos(saved.X, saved.Y, saved.Z, 0);
                await World.Until(() => World.Api.World.BlockAccessor.GetBlockEntity(pos) is BlockEntityEconomyCoffer, timeoutTicks: 3000);
                Assert.Equal(saved.Id, ((BlockEntityEconomyCoffer)World.Api.World.BlockAccessor.GetBlockEntity(pos)!).CofferId);
                Eco.OpenCoffer(p.Player, pos, saved.Id);
                Assert.False(capture.Views[p.Player.PlayerUID].Close);
                Eco.CloseAt(pos);
            }
        }
        long revision = Eco.Read().Revision;
        foreach (var replay in expected.Replays)
        {
            Assert.NotNull(Eco.Transaction(replay.Id));
            Good(Eco.Pay(As(joined[replay.Payer]), "me", "player:" + replay.Recipient, replay.Currency, replay.Amount, replay.Id));
        }
        Assert.Equal(revision, Eco.Read().Revision);
        Assert.Equal(expected.HoldingsHash, EconomyArchiveHash.Of(Eco.Data().Ledgers));
        Assert.Equal(expected.Totals, CurrencyTotals());
        Eco.Data().Validate(); Assert.True(Mod.Parcels.TaxScheduler!.Synchronize());
        NoEngineErrors();
        WriteSustained("restart", new { Completed = true, Pilot = StabilityPilot, PreparationOnly = PreparationOnly, expected.WorldId, expected.Revision,
            Replayed = expected.Replays.Length, Coffers = expected.Coffers.Length, FundsUnchanged = true, IssuanceUnchanged = true });
        Progress("restart-complete");
    }

    private async Task SustainedFocus(List<ITestPlayer> players)
    {
        ArchiveSettings(1024);
        int windows = StabilityPilot || PreparationOnly ? 2 : 6, perWindow = PreparationOnly ? 1 : StabilityPilot ? 3 : 10;
        int history = StabilityPilot ? 1000 : 35690;
        await PrepareCoffers(players);
        int stone = (World.Api.World.GetBlock(new AssetLocation("game:rock-granite")) ?? throw new InvalidOperationException("Missing fixture platform block game:rock-granite.")).BlockId;
        foreach (var (player, block) in coffers)
        {
            // Keep otherwise ordinary test players in native interaction range while simulation advances.
            for (int x = -2; x <= 1; x++) for (int z = -1; z <= 1; z++)
                World.Api.World.BlockAccessor.SetBlock(stone, block.Pos.AddCopy(x, -1, z));
            player.Player.Entity.Pos.Motion.Set(0, 0, 0);
        }
        ConfigureSustainedBilling();
        var billingConfig = World.Api.LoadModConfig<EconomyConfig>(EconomyService.ConfigName);
        billingConfig.BillingBatchAttempts = 32; billingConfig.BillingBatchIntervalMilliseconds = 1000;
        World.Api.StoreModConfig(billingConfig, EconomyService.ConfigName); Good(Eco.ReloadConfig(RegistryAdmin));
        using var billingProbe = new BillingProbe();
        AgedHistory(history, players);
        long[] totals = CurrencyTotals();
        long serverStart = Eco.Data().Ledgers.Single(l => l.OwnerKind == "server").Currencies.Single(c => c.Tag == "single").Value;
        bool completed = false; var elapsed = Stopwatch.StartNew();
        using var capture = new CofferCapture(World.Api);
        try
        {
            foreach (var c in coffers) Eco.OpenCoffer(c.Player.Player, c.Block.Pos, c.Block.CofferId);
            Assert.Equal(24, capture.Views.Count);
            foreach (string state in new[] { "live", "archived" })
            {
                if (state == "archived") { Progress("stability-archive"); ArchiveAll("stability"); }
                Memory(state + "/start", fullGc: true);
                for (int window = 0; window < windows; window++)
                {
                    Progress($"stability-{state}-window-{window}");
                    int firstSample = samples.Count, packets = capture.Packets;
                    for (int p = 0; p < perWindow; p++)
                    {
                        int at = (window * perWindow + p) % 24;
                        var payer = players[at]; var recipient = players[(at + 1) % 24];
                        string tag = new[] { "single", "coins", "dollars" }[p % 3];
                        string id = Guid.NewGuid().ToString("N"); FactionOperationResult? result = null;
                        await Queued(state + "/payment", () => result = Eco.Pay(As(payer), "me", "player:" + recipient.Player.PlayerUID, tag, 1, id));
                        Good(result!);
                        if (p == 0 || window == 0 && p < 3) sustainedReplays.Add(new(id, payer.Player.PlayerUID, recipient.Player.PlayerUID, tag, 1));
                        if (!StabilityPilot) await Task.Delay(1000);
                        await World.Ticks(2);
                    }
                    var coffer = coffers[window % coffers.Count];
                    Assert.True(coffer.Player.Player.InventoryManager.MouseItemSlot.Empty);
                    long before = Eco.Read().LedgerSnapshot(Eco.Read().LedgerId("player", coffer.Player.Player.PlayerUID)!)!.Currencies.Single(c => c.Tag == "single").Value;
                    await Queued(state + "/coffer-withdraw", () => CofferWheel(coffer, capture, -1));
                    Assert.Equal(1, coffer.Player.Player.InventoryManager.MouseItemSlot.StackSize);
                    await Queued(state + "/coffer-deposit", () => CofferWheel(coffer, capture, 1));
                    Assert.True(coffer.Player.Player.InventoryManager.MouseItemSlot.Empty);
                    Assert.Equal(before, Eco.Read().LedgerSnapshot(Eco.Read().LedgerId("player", coffer.Player.Player.PlayerUID)!)!.Currencies.Single(c => c.Tag == "single").Value);
                    if (window == windows / 2)
                    {
                        long due = Mod.Factions!.InfluenceSnapshot().Influence.Upkeep.Cycles.Where(c => !c.Issued && c.Closure == null).Min(c => c.DueDay);
                        Progress("stability-" + state + "-monthly-cutoff");
                        await ProfileBatchedCutoff(state, due, players, billingProbe);
                        var world = Mod.Factions.InfluenceSnapshot(); var economy = Eco.Data();
                        Assert.Equal(103, world.Influence.Upkeep.Cycles.Count(c => c.Issued && c.DueDay == due));
                        Assert.Equal(103, economy.TaxPayments.Count(t => t.Upkeep && world.Influence.Upkeep.Cycles.Any(c => c.Id == t.CycleId && c.DueDay == due)));
                        Assert.All(world.Influence.Records, r => Assert.True(r.Active));
                        Assert.Contains(economy.TaxPayments, p => p.Membership);
                        Assert.Contains(economy.TaxPayments, p => p.IsParcelCharge);
                        Assert.DoesNotContain(economy.TaxPayments, p => p.Held);
                        phases.Add(new { SustainedBilling = state, DueDay = due, Membership = world.MembershipTaxes.Issued,
                            Parcel = Mod.Parcels!.AuthoritySnapshot().Taxes.Obligations.Count, Upkeep = economy.TaxPayments.Count(p => p.Upkeep) });
                    }
                    var saveTime = Stopwatch.StartNew(); await World.SaveNow();
                    phases.Add(new { SustainedSave = state, Window = window, Milliseconds = saveTime.Elapsed.TotalMilliseconds, Scope = "Native save completion, not filesystem fsync" });
                    var ticks = await World.MeasureTicks(StabilityPilot ? 5 : 60);
                    Assert.True(ticks.Passes > 0);
                    phases.Add(new { SustainedIdleTicks = state, Window = window, Measurement = ticks });
                    Assert.Equal(24, World.Api.World.AllOnlinePlayers.Length);
                    Assert.All(coffers, c => Assert.False(capture.Views[c.Player.Player.PlayerUID].Close));
                    Assert.True(capture.Packets > packets);
                    AssertConservation(totals, serverStart);
                    var payments = samples.Skip(firstSample).Where(s => s.Workload == state + "/payment").ToArray();
                    sustainedWindows.Add(new { State = state, Window = window, Payments = payments.Length,
                        MedianMs = Percentile(payments.Select(p => p.Milliseconds), .5), MaxMs = payments.Max(p => p.Milliseconds),
                        AllocatedMedianBytes = Percentile(payments.Select(p => (double)p.AllocatedBytes), .5), Packets = capture.Packets - packets });
                    Memory(state + "/window-" + window, fullGc: window == windows - 1 || window == windows / 2 - 1);
                    WriteSustained("running", new { Completed = false, Pilot = StabilityPilot, PreparationOnly = PreparationOnly, Seconds = elapsed.Elapsed.TotalSeconds,
                        Windows = sustainedWindows, Queue = sustainedQueue, Memory = sustainedMemory });
                    NoEngineErrors();
                }
            }
            foreach (var c in coffers) Eco.CloseAt(c.Block.Pos);
            await Disconnect(players.Take(24).ToArray()); await FlushNativeFiles();
            var final = Eco.Data(); var factions = Mod.Factions!.InfluenceSnapshot();
            sustainedCheckpoint = new(World.Api.WorldManager.SaveGame.SavegameIdentifier, EconomyArchiveHash.Of(final.Ledgers), final.Revision,
                final.Transactions.Select(t => t.Id).Concat(final.ArchivedTransactions.Select(t => t.Summary.Id)).Order().ToArray(), sustainedReplays.ToArray(),
                coffers.Select(c => new SavedCoffer(c.Block.CofferId, c.Player.Player.PlayerUID, c.Block.Pos.X, c.Block.Pos.Y, c.Block.Pos.Z)).ToArray(),
                CurrencyTotals(), factions.Influence.Upkeep.Cycles.Count(c => c.Issued), factions.MembershipTaxes.Issued, Mod.Parcels!.AuthoritySnapshot().Taxes.Obligations.Count);
            File.WriteAllText(Path.Combine(SustainedProfileSeed.SeedPath, "expected.json"), JsonSerializer.Serialize(sustainedCheckpoint));
            foreach (string part in new[] { "ModConfig", "Playerdata", "FactionFrameworkCurrency", "FactionFrameworkEconomyArchives" })
            {
                string source = World.Api.GetOrCreateDataPath(part);
                foreach (string file in Directory.EnumerateFiles(source, "*.json", SearchOption.AllDirectories))
                {
                    string target = Path.Combine(SustainedProfileSeed.SeedPath, part, Path.GetRelativePath(source, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target, true);
                }
            }
            completed = true;
        }
        finally
        {
            WriteSustained("final", new { Completed = completed, Pilot = StabilityPilot, PreparationOnly = PreparationOnly, Seconds = elapsed.Elapsed.TotalSeconds, History = history,
                Windows = sustainedWindows, Queue = sustainedQueue, BillingBatches = billingProbe.Batches, BillingCutoffs = batchedCutoffs, Memory = sustainedMemory, LedgerTotals = CurrencyTotals(), Replays = sustainedReplays,
                Limits = new[] { "Controlled Atlas ticks and headless packet capture; no rendered client/network gameplay or overnight leak claim.",
                    "Monthly cutoff includes many transactions; it is not a single payment sample.", "Periodic full GC diagnostics perturb subsequent allocation/GC behavior.",
                    "Correctness assertions do not establish an acceptable upper bound for live server pauses." } });
        }
    }

    private void ConfigureSustainedBilling()
    {
        var members = new MembershipTaxCommands(World.Api, Mod.Factions!, Mod.Parcels!, Currency);
        foreach (var faction in Mod.Factions!.GetFactions())
        {
            Good(members.Handle(RegistryAdmin, faction.Id, ["draft", "single", "1"]));
            Good(members.Handle(RegistryAdmin, faction.Id, ["enable"]));
        }
        var root = Mod.Factions.GetFactions().First(f => f.ParentResidenceId == null && f.TypeId != "association");
        var parcels = new ParcelTaxCommands(World.Api, Mod.Factions, Mod.Parcels!, Currency);
        Good(parcels.Handle(RegistryAdmin, root.Id, ["draft", "single", "2", "0.01"]));
        Good(parcels.Handle(RegistryAdmin, root.Id, ["enable"]));
        Assert.True(Mod.Parcels!.TaxScheduler!.Synchronize());
        long first = Mod.Factions.InfluenceSnapshot().Influence.Upkeep.Schedules.Values.Min(s => s.Cutoff);
        RegistryCross(first);
        Assert.Equal(103, Mod.Factions.InfluenceSnapshot().Influence.Upkeep.Cycles.Count(c => !c.Issued && c.Closure == null));
    }

    private async Task Queued(string workload, Action action)
    {
        long requested = Stopwatch.GetTimestamp(), start = 0, end = 0, probe = 0, allocated = 0;
        int g0 = 0, g1 = 0, g2 = 0, thread = 0; Exception? failure = null; bool ran = false, answered = false;
        World.Api.Event.EnqueueMainThreadTask(() =>
        {
            start = Stopwatch.GetTimestamp(); allocated = GC.GetAllocatedBytesForCurrentThread();
            g0 = GC.CollectionCount(0); g1 = GC.CollectionCount(1); g2 = GC.CollectionCount(2); thread = Environment.CurrentManagedThreadId;
            try { action(); } catch (Exception error) { failure = error; }
            finally
            {
                end = Stopwatch.GetTimestamp(); allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
                g0 = GC.CollectionCount(0) - g0; g1 = GC.CollectionCount(1) - g1; g2 = GC.CollectionCount(2) - g2; ran = true;
            }
        }, "ssff-stability-action");
        World.Api.Event.EnqueueMainThreadTask(() => { probe = Stopwatch.GetTimestamp(); answered = true; }, "ssff-stability-probe");
        var ticks = await World.MeasureTicks(5);
        Assert.True(ran && answered, "Native queue did not execute both tasks.");
        if (failure != null) throw new InvalidOperationException("Queued workload failed: " + workload, failure);
        double ms = Stopwatch.GetElapsedTime(start, end).TotalMilliseconds;
        samples.Add(new(workload, ms, allocated, g0, g1, g2));
        sustainedQueue.Add(new { Workload = workload, BodyMs = ms, DispatchMs = Stopwatch.GetElapsedTime(requested, start).TotalMilliseconds,
            FollowingProbeMs = Stopwatch.GetElapsedTime(requested, probe).TotalMilliseconds, Thread = thread, Ticks = ticks });
    }

    private static void CofferWheel((ITestPlayer Player, BlockEntityEconomyCoffer Block) c, CofferCapture capture, int wheel)
    {
        var view = capture.Views[c.Player.Player.PlayerUID];
        c.Block.OnReceivedClientPacket(c.Player.Player, BlockEntityEconomyCoffer.ActionPacket,
            JsonSerializer.SerializeToUtf8Bytes(new CofferRequest { Action = "click", Session = view.Session, Revision = view.Revision,
                Slot = 0, Button = (int)EnumMouseButton.Wheel, Wheel = wheel }));
    }

    private long[] CurrencyTotals() => new[] { "single", "coins", "dollars" }.Select(Total).ToArray();
    private void AssertConservation(long[] original, long serverStart)
    {
        var data = Eco.Data(); long credited = data.TaxPayments.Where(p => p.Upkeep).Sum(p => p.Amount);
        Assert.Equal(original, CurrencyTotals());
        Assert.Equal(serverStart + credited, data.Ledgers.Single(l => l.OwnerKind == "server").Currencies.Single(c => c.Tag == "single").Value);
        data.Validate();
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private object StateCounts()
    {
        var d = Eco.Data(); return new { d.Revision, Live = d.Transactions.Count, Receipts = d.ArchivedTransactions.Count,
            Payments = d.TaxPayments.Count, Bytes = World.Api.WorldManager.SaveGame.GetData(FactionService.FactionDataKey).Length };
    }
    private void Memory(string point, bool fullGc)
    {
        var counts = StateCounts(); long heap = GC.GetTotalMemory(fullGc); using var process = Process.GetCurrentProcess(); process.Refresh();
        sustainedMemory.Add(new { Point = point, FullGc = fullGc, ManagedBytes = heap, WorkingSetBytes = process.WorkingSet64,
            PrivateBytes = process.PrivateMemorySize64, Gen0 = GC.CollectionCount(0), Gen1 = GC.CollectionCount(1), Gen2 = GC.CollectionCount(2), Counts = counts });
    }
    private void WriteSustained(string suffix, object value)
    {
        string root = Environment.GetEnvironmentVariable("SSFF_PROFILE_OUTPUT") ?? Path.Combine(FixtureConfiguration.OutputDirectory, "TestResults", "Profiling");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "sustained-" + (PreparationOnly ? "preparation-" : StabilityPilot ? "pilot-" : "") + suffix + ".json"),
            JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
    }
}
