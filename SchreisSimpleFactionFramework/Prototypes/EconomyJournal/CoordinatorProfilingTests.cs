using System.Diagnostics;
using System.Text.Json;
using FactionFramework.EconomyJournal;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class CoordinatorProfilingTests
{
    [Fact, Trait("Category", "CoordinatorProfiling")]
    public void MeasureRealReducerAndIncrementalWriterAcrossRetainedHistorySizes()
    {
        var results = new List<object>();
        foreach (int count in new[] { 1000, 10000, 35690 })
        {
            var store = new CoordinatorStore(); var snapshot = ContractFixture.Scale(count);
            var prepared = JournalPersistence.PrepareCheckpoint(snapshot);
            foreach (var page in prepared.CopyPages()) store.WriteImmutable(page.Key, page.Value);
            // This cold shape fixture omits full pre-checkpoint audit detail. Preserve
            // an explicit unavailable historical-prefix reference, rather than invent history.
            string hash = new('C', 64);
            var prefix = new StoredPage(JournalPersistence.Prefix + "page:" + hash, hash, 1, JournalBlockKind.History, 1, count, 1);
            store.CompareExchangeRoot(null, JournalPersistence.EncodeManifest(prepared.Manifest with { HistoryHead = prefix }));
            var policy = new CoordinatorPolicy(); var bank = JournalCoordinator.Open(store, policy, ContractFixture.World);
            var times = new List<double>(); var allocations = new List<long>();
            for (int i = 0; i < 120; i++)
            {
                string id = Guid.NewGuid().ToString("N"); bool back = i % 2 != 0;
                var request = CoordinatorFixture.Request(id, "pay", back ? "bob" : "alice", "{\"amount\":1}");
                var terms = CoordinatorFixture.Terms(JournalTransactionKind.Transfer, 1, back ? ContractFixture.Bob : ContractFixture.Alice,
                    back ? ContractFixture.Alice : ContractFixture.Bob);
                var movement = CoordinatorFixture.Move(bank, id, 1, back ? CoordinatorFixture.B : CoordinatorFixture.A, back ? CoordinatorFixture.A : CoordinatorFixture.B);
                long before = GC.GetAllocatedBytesForCurrentThread(); var timer = Stopwatch.StartNew();
                bank.Submit(request, 0, [new TransactionOpened(terms), new FundingCommitted(movement, false, null)], ContractFixture.Now);
                times.Add(timer.Elapsed.TotalMilliseconds); allocations.Add(GC.GetAllocatedBytesForCurrentThread() - before);
            }
            Assert.Equal(100, bank.Read().Balance(CoordinatorFixture.A, "coins")); Assert.Equal(0, bank.Read().Balance(CoordinatorFixture.B, "coins"));
            var old = new JournalRequest(ContractFixture.Id(100000), ContractFixture.Id(1000), "alice", "pay", "{\"amount\":7}");
            long sequence = bank.Read().Sequence; bank.Submit(old, 0, [], ContractFixture.Now); Assert.Equal(sequence, bank.Read().Sequence);
            var steps = new List<double>(); var begin = Stopwatch.StartNew(); Assert.True(bank.BeginCheckpoint()); double beginMs = begin.Elapsed.TotalMilliseconds;
            long checkpointAllocation = GC.GetAllocatedBytesForCurrentThread(); bool complete;
            do { var timer = Stopwatch.StartNew(); complete = bank.StepCheckpoint(); steps.Add(timer.Elapsed.TotalMilliseconds); } while (!complete);
            checkpointAllocation = GC.GetAllocatedBytesForCurrentThread() - checkpointAllocation;
            var load = Stopwatch.StartNew(); bank = JournalCoordinator.Open(store, new CoordinatorPolicy(), ContractFixture.World); double loadMs = load.Elapsed.TotalMilliseconds;
            Assert.Equal(sequence, bank.Read().Sequence); Assert.Equal(100, bank.Read().Balance(CoordinatorFixture.A, "coins"));
            JournalCheckpointValidation.Validate(bank.Snapshot());
            results.Add(new { History = count, Payments = times.Count, PaymentMs = new { Median = Percentile(times, .5), P95 = Percentile(times, .95), Max = times.Max() },
                PaymentAllocationBytes = new { Median = Percentile(allocations.Select(v => (double)v).ToList(), .5), Max = allocations.Max() },
                CheckpointBeginMs = beginMs, CheckpointSteps = steps.Count, CheckpointServiceMs = steps.Sum(), CheckpointStepMaxMs = steps.Max(),
                CheckpointAllocationBytes = checkpointAllocation, ReloadMs = loadMs, RootBytes = store.Read(JournalPersistence.RootKey)!.Length,
                CheckpointBytes = bank.Manifest.CheckpointPages.Sum(p => (long)p.Bytes), RetainedSyntheticPrefixHasAuditDetail = false });
        }
        string output = Environment.GetEnvironmentVariable("SSFF_COORDINATOR_OUTPUT")
            ?? Path.Combine(Path.GetDirectoryName(typeof(CoordinatorProfilingTests).Assembly.Location)!, "TestResults");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "coordinator-profile.json"), JsonSerializer.Serialize(new { MeasuredUtc = DateTimeOffset.UtcNow,
            Scope = "Real reducer and writer with synthetic two-account cold history; not full gameplay, native save or billing performance.",
            Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription, Results = results }, new JsonSerializerOptions { WriteIndented = true }));
    }
    private static double Percentile(List<double> values, double fraction)
    { var ordered = values.Order().ToArray(); return ordered[(int)Math.Ceiling(fraction * ordered.Length) - 1]; }
}
