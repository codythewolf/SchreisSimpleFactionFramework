using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using FactionFramework.EconomyJournal;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class ProductionContractProfilingTests
{
    [Fact, Trait("Category", "ContractProfiling")]
    public void ProfileCheckpointContractsAtTheAgreedHistorySizes()
    {
        var results = new List<object>();
        foreach (int count in new[] { 1000, 10000, 35690 })
        {
            var snapshot = ContractFixture.Scale(count);
            var timer = Stopwatch.StartNew(); JournalCheckpointValidation.Validate(snapshot); double validateMs = timer.Elapsed.TotalMilliseconds;
            long allocated = GC.GetAllocatedBytesForCurrentThread(); timer.Restart();
            var prepared = JournalPersistence.PrepareCheckpoint(snapshot); double prepareMs = timer.Elapsed.TotalMilliseconds;
            long preparationBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
            var pages = ContractFixture.Pages(prepared); timer.Restart();
            var loaded = JournalPersistence.Load(ContractFixture.World, prepared.CopyManifest(), key => pages.GetValueOrDefault(key));
            double loadMs = timer.Elapsed.TotalMilliseconds;
            Assert.Equal(count, loaded.Checkpoint.Transactions.Length); Assert.Equal(count, loaded.Checkpoint.Requests.Length);
            Assert.Equal(100, loaded.Checkpoint.Accounts.Sum(a => a.Coins.Values.Sum(c => c.Quantity * c.UnitValue)));
            results.Add(new { History = count, ValidateMs = validateMs, PrepareMs = prepareMs, LoadMs = loadMs,
                PreparedBytes = pages.Values.Sum(p => (long)p.Length) + prepared.CopyManifest().Length,
                PreparationAllocationBytes = preparationBytes, Pages = pages.Count });
        }
        string output = Environment.GetEnvironmentVariable("SSFF_CONTRACT_OUTPUT")
            ?? Path.Combine(Path.GetDirectoryName(typeof(ProductionContractProfilingTests).Assembly.Location)!, "TestResults");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "contract-checkpoint-profile.json"), JsonSerializer.Serialize(new {
            MeasuredUtc = DateTimeOffset.UtcNow, Scope = "Synchronous contract preparation/load with two accounts and completed transfer summaries; not production payments, native saves or the final incremental writer.",
            Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription, Results = results
        }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
