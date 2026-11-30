using System.Diagnostics;
using System.Text.Json;
using Atlas.XUnit;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class JournalProfilingScenarios : AtlasScenarioBase
{
    [Trait("Category", "PrototypeProfiling")]
    [AtlasScenario(FreshWorld = true, TimeoutMs = 600000)]
    public async Task MeasureNativePublicationAcrossRetainedHistorySizes()
    {
        string world = World.Api.WorldManager.SaveGame.SavegameIdentifier;
        using var native = new SaveBufferedStore(World.Api);
        var store = new CountedStore(native);
        var accounts = Enumerable.Range(0, 64).Select(i => Account.Create("p" + i, new Coin("1", "{\"mint\":1}", 1, 1000000)));
        var engine = JournalEngine.Create(store, world, "coins", accounts, "profile");
        var reports = new List<object>(); Payment? oldest = null;
        foreach (int target in new[] { 1000, 10000, 35690 })
        {
            while (engine.Sequence < target)
            {
                var request = Request(engine.Sequence); oldest ??= request; engine.Pay(request);
                if (engine.Sequence % 2048 == 0)
                {
                    engine.BeginCheckpoint(); while (!engine.StepCheckpoint(512)) await World.Ticks(1);
                    await World.Ticks(1);
                }
            }
            var checkpointTimes = new List<double>();
            var checkpointTimer = Stopwatch.StartNew(); engine.BeginCheckpoint();
            double checkpointBeginMs = checkpointTimer.Elapsed.TotalMilliseconds;
            bool complete;
            do
            {
                var step = Stopwatch.StartNew(); complete = engine.StepCheckpoint(512); checkpointTimes.Add(step.Elapsed.TotalMilliseconds);
                if (!complete) await World.Ticks(1);
            } while (!complete);
            double checkpointElapsed = checkpointTimer.Elapsed.TotalMilliseconds;
            long bytesBefore = store.BytesWritten, writesBefore = store.Writes;
            var timings = new List<double>(); var allocations = new List<long>();
            for (int i = 0; i < 120; i++)
            {
                var request = Request(engine.Sequence);
                long before = GC.GetAllocatedBytesForCurrentThread(); var timer = Stopwatch.StartNew();
                engine.Pay(request);
                timings.Add(timer.Elapsed.TotalMilliseconds); allocations.Add(GC.GetAllocatedBytesForCurrentThread() - before);
                if (i % 16 == 15) await World.Ticks(1);
            }
            double reload;
            {
                var timer = Stopwatch.StartNew(); engine = JournalEngine.Open(store, world, "coins", "profile");
                reload = timer.Elapsed.TotalMilliseconds;
            }
            long sequence = engine.Sequence; engine.Pay(oldest!); Assert.Equal(sequence, engine.Sequence);
            Assert.Equal(target + 120, sequence); Assert.Equal(sequence, engine.ReceiptCount);
            Assert.Equal(64000000, Enumerable.Range(0, 64).Sum(i => engine.Inspect("p" + i).Value));
            var saveTimer = Stopwatch.StartNew(); await World.SaveNow(); double saveMs = saveTimer.Elapsed.TotalMilliseconds;
            reports.Add(new {
                History = target, Payments = timings.Count,
                PaymentMs = new { Median = Percentile(timings, 0.5), P95 = Percentile(timings, 0.95), Max = timings.Max() },
                AllocationBytes = new { Median = Percentile(allocations.Select(v => (double)v).ToList(), 0.5), Max = allocations.Max() },
                LogicalStoreBytesWritten = store.BytesWritten - bytesBefore, LogicalStoreWrites = store.Writes - writesBefore,
                CheckpointSteps = checkpointTimes.Count, CheckpointStepMaxMs = checkpointTimes.Max(),
                CheckpointBeginMs = checkpointBeginMs, CheckpointServiceMs = checkpointBeginMs + checkpointTimes.Sum(), CheckpointElapsedMs = checkpointElapsed,
                ReloadMs = reload, NativeSaveMs = saveMs, RootBytes = store.Read(engine.RootKey)!.Length,
                RetainedJournal = engine.InspectControl().Segments.Length, RetainedTail = engine.InspectControl().Tail.Length
            });
        }
        string output = Environment.GetEnvironmentVariable("SSFF_JOURNAL_PROFILE_OUTPUT")
            ?? Path.Combine(Path.GetDirectoryName(typeof(JournalProfilingScenarios).Assembly.Location)!, "TestResults");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "native-journal-profile.json"), JsonSerializer.Serialize(new {
            MeasuredUtc = DateTimeOffset.UtcNow, Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            Game = World.Api.World.GetType().Assembly.GetName().Version?.ToString(), Accounts = 64,
            CurrencyTypes = 1, CoinGroupsPerAccount = 1, OnlineCoffers = 0,
            Scope = "Isolated exact-coin ledger transfer with private save buffer and native save callback; not a production end-to-end benchmark.",
            IncludesForcedTermination = false, IncludesStorageRetirement = false, Results = reports
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static Payment Request(long sequence)
        => new(Guid.NewGuid().ToString("N"), "p" + sequence % 64, "p" + sequence % 64, "p" + (sequence + 1) % 64, "coins", 1);
    private static double Percentile(List<double> values, double fraction)
    { var ordered = values.Order().ToArray(); return ordered[(int)Math.Ceiling(fraction * ordered.Length) - 1]; }

    private sealed class CountedStore(IStore inner) : IStore
    {
        internal long BytesWritten;
        internal long Writes;
        public byte[]? Read(string key) => inner.Read(key);
        public void Write(string key, byte[] bytes) { inner.Write(key, bytes); BytesWritten += bytes.Length; Writes++; }
    }
}
