using System.Diagnostics;
using System.Text.Json;
using Atlas.XUnit;
using FactionFramework.EconomyJournal;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class JournalArchiveProfilingScenarios : AtlasScenarioBase
{
    [Trait("Category", "ArchiveProfiling")]
    [AtlasScenario(FreshWorld = true, TimeoutMs = 600000)]
    public async Task MeasureVerifiedArchiveCreationAndBoundedNativeRetirement()
    {
        string world = World.Api.WorldManager.SaveGame.SavegameIdentifier;
        string output = Environment.GetEnvironmentVariable("SSFF_ARCHIVE_OUTPUT") ?? Path.Combine(Path.GetTempPath(), "journal-archive-profile");
        string directory = Path.Combine(output, "profile", JournalPersistence.Hash(world));
        var files = new JournalArchiveFiles(directory); var raw = new NativeJournalData(World.Api.WorldManager.SaveGame);
        using var store = new WorldSaveJournalStore(World.Api); var bank = CoordinatorFixture.Create(store, ArchiveFixture.Policy(), world: world, archiveFiles: files);
        for (int i = 0; i < 1000; i++)
        {
            bool back = i % 2 != 0; string id = Guid.NewGuid().ToString("N"); var request = CoordinatorFixture.Request(id, "pay", back ? "bob" : "alice", "{\"amount\":1}");
            var terms = CoordinatorFixture.Terms(JournalTransactionKind.Transfer, 1, back ? ContractFixture.Bob : ContractFixture.Alice, back ? ContractFixture.Alice : ContractFixture.Bob);
            bank.Submit(request, 0, [new TransactionOpened(terms), new FundingCommitted(CoordinatorFixture.Move(bank, id, 1,
                back ? CoordinatorFixture.B : CoordinatorFixture.A, back ? CoordinatorFixture.A : CoordinatorFixture.B), false, null)], ContractFixture.Now);
            if (i % 64 == 63) await World.Ticks(1);
        }
        CoordinatorFixture.Checkpoint(bank); var timer = Stopwatch.StartNew(); await World.SaveNow(); double initialSaveMs = timer.Elapsed.TotalMilliseconds;
        long beforeBytes = NativeBytes(raw); int beforePages = raw.PageKeys().Count(); string state = JournalPersistence.Hash(bank.Snapshot());
        var batches = new List<object>(); int archived = 0;
        while (true)
        {
            long allocation = GC.GetAllocatedBytesForCurrentThread(); timer.Restart(); var batch = bank.CompactHistory("admin", ArchiveFixture.OldEnough);
            double ms = timer.Elapsed.TotalMilliseconds; allocation = GC.GetAllocatedBytesForCurrentThread() - allocation;
            if (batch.Commits == 0) break;
            archived += batch.Commits; batches.Add(new { batch.Transactions, batch.Commits, batch.NativeDetailBytes, FileBytes = batch.File!.Bytes, ServiceMs = ms, AllocationBytes = allocation });
            await World.Ticks(1);
        }
        Assert.Equal(1000, archived); timer.Restart(); await World.SaveNow(); double publishSaveMs = timer.Elapsed.TotalMilliseconds;
        var cycles = new List<object>(); int retired = 0;
        for (int i = 0; i < 64; i++)
        {
            timer.Restart(); var plan = bank.PrepareRetirement("admin"); double prepare = timer.Elapsed.TotalMilliseconds;
            if (plan.Pages == 0) break;
            retired += plan.Pages; timer.Restart(); await World.SaveNow();
            cycles.Add(new { plan.Pages, plan.Bytes, PrepareMs = prepare, SaveAndCleanupMs = timer.Elapsed.TotalMilliseconds });
            Assert.Null(store.LastRetirementError);
        }
        Assert.Equal(0, bank.PrepareRetirement("admin").Pages); Assert.True(retired >= 1000);
        Assert.Equal(state, JournalPersistence.Hash(bank.Snapshot())); Assert.Equal(1002, bank.AuditHistory().Count()); CoordinatorFixture.Check(bank);
        long afterBytes = NativeBytes(raw); Assert.True(afterBytes < beforeBytes); Assert.Equal(4, Directory.GetFiles(directory, "*.json").Length);
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "journal-archive-profile.json"), JsonSerializer.Serialize(new {
            MeasuredUtc = DateTimeOffset.UtcNow, Scope = "1000 actual alternating transfers; two synthetic accounts, one currency, native saves and real flushed JSON archives. Not a full gameplay/stress comparison.",
            Transfers = 1000, ArchivedCommits = archived, NativePagesBefore = beforePages, NativePagesAfter = raw.PageKeys().Count(),
            NativeBytesBefore = beforeBytes, NativeBytesAfter = afterBytes, ArchiveFileBytes = Directory.GetFiles(directory, "*.json").Sum(p => new FileInfo(p).Length),
            InitialSaveMs = initialSaveMs, PublishArchiveSaveMs = publishSaveMs, Batches = batches, RetirementCycles = cycles,
            BalancesAndOperationalStateUnchanged = true, IncludesForcedTermination = false
        }, new JsonSerializerOptions { WriteIndented = true }));
    }
    private static long NativeBytes(IJournalNativeRetirement raw) => raw.PageKeys().Sum(k => (long)raw.Read(k)!.Length) + raw.Read(JournalPersistence.RootKey)!.Length;
}
