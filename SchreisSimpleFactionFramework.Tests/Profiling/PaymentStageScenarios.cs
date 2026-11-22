using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class StressProfilingScenarios
{
    [AtlasScenario(FreshWorld=true,TimeoutMs=7200000)]public Task Stage00_Pilot()=>Run(1,3,"stages-pilot");
    [AtlasScenario(FreshWorld=true,TimeoutMs=7200000)]public Task Stage01_Live()=>Run(1,3,"stages-live");
    [AtlasScenario(FreshWorld=true,TimeoutMs=7200000)]public Task Stage02_Archived()=>Run(1,3,"stages-archived");
    private async Task PaymentStagesFocus(string focus,List<ITestPlayer> players)
    {
        ArchiveSettings(1024);
        int[] sizes=focus=="stages-pilot"?[1000]:[1000,10000,35690];
        var checkpoint=CaptureRegistry();
        foreach(int count in sizes)
        {
            Progress("stages-"+count+"-setup");RestoreRegistry(checkpoint);AgedHistory(count,players);
            if(focus=="stages-archived")ArchiveAll("stages/"+count);
            var current=Eco.Data();int bytes=JsonSerializer.SerializeToUtf8Bytes(current).Length;
            int worldBytes=World.Api.WorldManager.SaveGame.GetData(FactionService.FactionDataKey).Length;
            long total=Total("single"),revision=current.Revision;
            Action pay=()=>Good(Eco.Pay(As(players[0]),"me","player:"+players[1].Player.PlayerUID,"single",1));
            Progress("stages-"+count+"-baseline-before");
            Measure("stages/"+count+"/baseline-before",pay,3);
            var captures=new List<IReadOnlyList<PaymentStageProbe.StageSample>>();
            List<string> patched;Dictionary<string,int> sites;
            using(var probe=new PaymentStageProbe())
            {
                patched=new(probe.PatchedMethods);sites=new(probe.Sites);
                pay(); // Excluded patched/JIT warmup, capture disabled.
                for(int i=0;i<3;i++)
                {
                    Progress("stages-"+count+"-capture-"+i);
                    var sample=probe.Capture(pay);captures.Add(sample);
                    Assert.Equal(2,sample.Single(s=>s.Stage=="publish.StoreData").Calls);
                    Assert.Equal(2,sample.Single(s=>s.Stage=="commit.economy").Calls);
                    Assert.Equal(6,sample.Single(s=>s.Stage=="copy.economy").Calls);
                    Assert.DoesNotContain(sample,s=>s.Stage=="proof.checksum");
                    Assert.Equal(2,sample.Single(s=>s.Stage=="snapshot.economy").Calls);
                    Assert.Equal(5,sample.Single(s=>s.Stage=="validate.economy").Calls);
                    Assert.DoesNotContain(sample,s=>s.Stage=="json.Serialize.FactionWorldData");
                    Assert.DoesNotContain(sample,s=>s.Stage=="json.Serialize.EconomyWorldData"||s.Stage=="json.Deserialize.EconomyWorldData");
                    Assert.Equal(2,sample.Single(s=>s.Stage=="json.SerializeToUtf8Bytes.FactionWorldData").Calls);
                    Assert.Equal(2,sample.Single(s=>s.Stage=="restore.world-bytes").Calls);
                    Assert.Equal(4,sample.Single(s=>s.Stage=="json.MeasureUtf8.EconomyWorldData").Calls);
                    Assert.DoesNotContain(sample,s=>s.Stage=="json.SerializeToUtf8Bytes.EconomyWorldData");
                    double whole=sample.Single(s=>s.Stage=="payment.total").InclusiveMs;
                    Assert.InRange(Math.Abs(sample.Sum(s=>s.SelfMs)-whole),0,0.001);
                    Assert.All(sample,s=>Assert.True(s.SelfMs>=0&&s.SelfBytes>=0,s.Stage));
                }
            }
            Progress("stages-"+count+"-baseline-after");Measure("stages/"+count+"/baseline-after",pay,3);
            var result=Eco.Data();Assert.Equal(total,Total("single"));Assert.Equal(revision+24,result.Revision);
            phases.Add(new{PaymentStages=count,State=focus,EconomyBytes=bytes,WorldBytes=worldBytes,LiveTransactions=current.Transactions.Count,Receipts=current.ArchivedTransactions.Count,
                PatchedMethods=patched,CallSites=sites,Captures=captures,
                Summary=captures.SelectMany(s=>s).GroupBy(s=>s.Stage).Select(g=>new{Stage=g.Key,Calls=g.Select(s=>s.Calls).ToArray(),InclusiveMedianMs=Percentile(g.Select(s=>s.InclusiveMs),0.5),SelfMedianMs=Percentile(g.Select(s=>s.SelfMs),0.5),InclusiveMedianBytes=Percentile(g.Select(s=>(double)s.InclusiveBytes),0.5),SelfMedianBytes=Percentile(g.Select(s=>(double)s.SelfBytes),0.5)})});
            byte[] saved = World.Api.WorldManager.SaveGame.GetData(FactionService.FactionDataKey).ToArray();
            int coldWrites = 0;
            Progress("stages-"+count+"-cold-load-and-initialize");
            using (var capture = new RegisterWriteFault((key, _) => { if (key == FactionService.FactionDataKey) coldWrites++; }, (_, _) => { }))
                Measure("stages/"+count+"/cold-load-and-initialize", () =>
                {
                    Mod.Factions!.Load(); Assert.True(Mod.Factions.IsLoaded, Mod.Factions.LoadError);
                    Eco.Initialize(); Eco.Ready();
                }, 3);
            Assert.Equal(0, coldWrites); Assert.Equal(saved, World.Api.WorldManager.SaveGame.GetData(FactionService.FactionDataKey));
            Assert.Equal(result.Revision, Eco.Read().Revision);
            NoEngineErrors();await World.Ticks(1);
        }
        if (focus == "stages-archived")
        {
            Progress("proof-witness-managed-heap");
            var cold = ColdProofProbe(Eco.Data());
            long before = GC.GetTotalMemory(forceFullCollection: true);
            foreach (var receipt in cold.ArchivedTransactions) Assert.True(receipt.VerifyProof());
            long after = GC.GetTotalMemory(forceFullCollection: true);
            phases.Add(new { ProofWitnessHeapProbe = cold.ArchivedTransactions.Count, BeforeManagedBytes = before,
                AfterManagedBytes = after, ObservedRetainedDifferenceBytes = after - before,
                Scope = "Process-wide managed heap delta after full GC; detached cold receipts warmed after all latency samples. Native/background noise and unmeasured native memory remain." });
            GC.KeepAlive(cold);
        }
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static EconomyWorldData ColdProofProbe(EconomyWorldData data)
        => JsonSerializer.Deserialize<EconomyWorldData>(JsonSerializer.Serialize(data))!;

}
