using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class StressProfilingScenarios
{
    [AtlasScenario(FreshWorld=true,TimeoutMs=7200000)] public Task Registry01_Trees_Single()=>Run(1,1,"registry-matrix");
    [AtlasScenario(FreshWorld=true,TimeoutMs=7200000)] public Task Registry02_Trees_ThreeCoins()=>Run(1,2,"registry-matrix");
    [AtlasScenario(FreshWorld=true,TimeoutMs=7200000)] public Task Registry03_Trees_ThreeCurrencies()=>Run(1,3,"registry-matrix");
    [AtlasScenario(FreshWorld=true,TimeoutMs=7200000)] public Task Registry04_Independent_Single()=>Run(2,1,"registry-matrix");
    [AtlasScenario(FreshWorld=true,TimeoutMs=7200000)] public Task Registry05_Independent_ThreeCoins()=>Run(2,2,"registry-matrix");
    [AtlasScenario(FreshWorld=true,TimeoutMs=7200000)] public Task Registry06_Independent_ThreeCurrencies()=>Run(2,3,"registry-matrix");
    [AtlasScenario(FreshWorld=true,TimeoutMs=7200000)] public Task Registry07_WideTree_Single()=>Run(3,1,"registry-matrix");
    [AtlasScenario(FreshWorld=true,TimeoutMs=7200000)] public Task Registry08_WideTree_ThreeCoins()=>Run(3,2,"registry-matrix");
    [AtlasScenario(FreshWorld=true,TimeoutMs=7200000)] public Task Registry09_WideTree_ThreeCurrencies()=>Run(3,3,"registry-matrix");
    [AtlasScenario(FreshWorld=true,TimeoutMs=7200000)] public Task Registry10_HistoryScale()=>Run(1,3,"registry-history");
    [AtlasScenario(FreshWorld=true,TimeoutMs=7200000)] public Task Registry11_BillingPaid()=>Run(3,1,"registry-billing-paid-live");
    [AtlasScenario(FreshWorld=true,TimeoutMs=7200000)] public Task Registry12_BillingInsufficient()=>Run(3,1,"registry-billing-insufficient-live");
    [AtlasScenario(FreshWorld=true,TimeoutMs=7200000)] public Task Registry13_BillingHeld()=>Run(3,1,"registry-billing-held-live");
    [AtlasScenario(FreshWorld=true,TimeoutMs=7200000)] public Task Registry14_RetentionCycles()=>Run(1,3,"registry-cycles");

    [AtlasScenario(FreshWorld=true,TimeoutMs=7200000)] public Task Registry15_BillingPaidArchived()=>Run(3,1,"registry-billing-paid-archived");
    [AtlasScenario(FreshWorld=true,TimeoutMs=7200000)] public Task Registry16_BillingPaidMixed()=>Run(3,1,"registry-billing-paid-mixed");
    [AtlasScenario(FreshWorld=true,TimeoutMs=7200000)] public Task Registry17_BillingInsufficientArchived()=>Run(3,1,"registry-billing-insufficient-archived");
    [AtlasScenario(FreshWorld=true,TimeoutMs=7200000)] public Task Registry18_BillingInsufficientMixed()=>Run(3,1,"registry-billing-insufficient-mixed");
    [AtlasScenario(FreshWorld=true,TimeoutMs=7200000)] public Task Registry19_BillingHeldArchived()=>Run(3,1,"registry-billing-held-archived");
    [AtlasScenario(FreshWorld=true,TimeoutMs=7200000)] public Task Registry20_BillingHeldMixed()=>Run(3,1,"registry-billing-held-mixed");

    private static Caller RegistryAdmin=>new(){Type=EnumCallerType.Console,CallerPrivileges=[Privilege.controlserver]};
    private sealed record RegistryCheckpoint(byte[] Factions,byte[] Parcels);
    private RegistryCheckpoint CaptureRegistry()=>new(World.Api.WorldManager.SaveGame.GetData(FactionService.FactionDataKey).ToArray(),
        World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey).ToArray());
    private void RestoreRegistry(RegistryCheckpoint checkpoint)
    {
        foreach(var c in coffers)Eco.CloseAt(c.Block.Pos);
        World.Api.WorldManager.SaveGame.StoreData(FactionService.FactionDataKey,checkpoint.Factions.ToArray());
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey,checkpoint.Parcels.ToArray());
        Mod.Factions!.Load();Assert.True(Mod.Factions.IsLoaded,Mod.Factions.LoadError);
        Mod.Parcels!.Load();Assert.True(Mod.Parcels.IsLoaded,Mod.Parcels.LoadError);
        Eco.Initialize();Eco.Ready();Good(Mod.Parcels.ReconcileProtection());
    }
    private void ArchiveSettings(int batch)
    {
        var config=World.Api.LoadModConfig<EconomyConfig>(EconomyService.ConfigName)!;
        config.HistoryArchiveEnabled=false;config.HistoryArchiveBatchSize=batch;
        World.Api.StoreModConfig(config,EconomyService.ConfigName);Good(Eco.ReloadConfig(RegistryAdmin));
    }
    private void AgedHistory(int count,List<ITestPlayer> players,bool mixed=false)
    {
        SetHistory(count,players);
        var world=Mod.Factions!.InfluenceSnapshot();
        int n=0;
        foreach(var t in world.Economy.Transactions.Where(t=>t.Reason.StartsWith("synthetic profile history",StringComparison.Ordinal)))
            t.FinalizedUtc=mixed&&n++%2==0?DateTimeOffset.UtcNow.ToString("O"):Epoch.ToString("O");
        World.Api.WorldManager.SaveGame.StoreData(FactionService.FactionDataKey,JsonSerializer.SerializeToUtf8Bytes(world));
        Mod.Factions.Load();Assert.True(Mod.Factions.IsLoaded,Mod.Factions.LoadError);Eco.Ready();
    }
    private async Task RegistryFocus(string focus,List<ITestPlayer> players)
    {
        ArchiveSettings(256);
        if(focus.StartsWith("registry-billing-",StringComparison.Ordinal))
        {
            string[] parts=focus.Split('-');string mode=parts[2],state=parts[3];
            AgedHistory(1000,players,mixed:state=="mixed");
            if(state=="mixed")AddReviewWork();
            if(state!="live")ArchiveAll("billing/"+mode+"/"+state);
            int start=samples.Count;Billing(mode,players);
            for(int i=start;i<samples.Count;i++)samples[i]=samples[i] with {Workload="registry/billing/"+mode+"/"+state+"/"+samples[i].Workload};
            RegistrySize("billing/"+mode+"/"+state);await RegistrySave("billing/"+mode+"/"+state);
            return;
        }
        if(focus=="registry-cycles"){await RetentionCycles(players);return;}
        await PrepareCoffers(players,mixed:true);
        AgedHistory(1000,players);var original=CaptureRegistry();
        SeedMixedRegistry(players);var mixedBase=CaptureRegistry();RestoreRegistry(original);
        int[] sizes=[1000];
        if(focus=="registry-history")
        {
            AgedHistory(1000,players);var e=Eco.Data();
            int total=JsonSerializer.SerializeToUtf8Bytes(e).Length;
            int count=e.Transactions.Count(t=>t.Reason.StartsWith("synthetic profile history",StringComparison.Ordinal));
            e.Transactions.RemoveAll(t=>t.Reason.StartsWith("synthetic profile history",StringComparison.Ordinal));
            int fixedBytes=JsonSerializer.SerializeToUtf8Bytes(e).Length;
            int near=(int)((58L*1024*1024-fixedBytes)*count/(total-fixedBytes))/2*2;
            sizes=[1000,10000,near];
        }
        foreach(int online in new[]{24,16})
        {
            if(online==16)await Disconnect(players.Skip(16).Take(8).ToArray());
            foreach(int size in sizes)
            {
                RestoreRegistry(original);AgedHistory(size,players);var checkpoint=CaptureRegistry();
                foreach(string state in new[]{"live","archived","mixed"})
                {
                    Progress($"registry-{online}-{size}-{state}");
                    RestoreRegistry(state=="mixed"?mixedBase:checkpoint);
                    if(state=="mixed")AgedHistory(size,players,mixed:true);
                    if(state!="live")ArchiveAll($"{online}/{size}/{state}");
                    string prefix=$"registry/{online}/{size}/{state}/";
                    await RegistryMetrics(prefix,online,players);
                    if(focus=="registry-history"&&online==24&&state=="live"&&size==sizes[^1])RegistryGuard();
                }
            }
        }
    }
    private void AddReviewWork()
    {
        var data=Eco.Data();
        for(int i=0;i<32;i++)
            data.Transactions.Add(new(){Id=Id(),Actor="server",Operation="profiling-unresolved",State=i%2==0?TransactionState.Pending:TransactionState.Review,
                Utc=Epoch.ToString("O"),Reason="Synthetic unresolved marker; no ledger or inventory side effects."});
        Good(Eco.Commit(data,"administrator-adjustment","server",[],"profiling recovery markers"));
    }
    private void SeedMixedRegistry(List<ITestPlayer> players)
    {
        var root=Mod.Factions!.GetFactions().First(f=>f.ParentResidenceId==null&&f.TypeId!="association");
        string tag=Currency.Snapshot().Currencies.Keys.First();
        var commands=new MembershipTaxCommands(World.Api,Mod.Factions,Mod.Parcels!,Currency);
        Good(commands.Handle(RegistryAdmin,root.Id,["draft",tag,"5"]));Good(commands.Handle(RegistryAdmin,root.Id,["enable"]));
        long first=Mod.Factions.InfluenceSnapshot().MembershipTaxes.Active[root.Id].NextCutoff;
        RegistryCross(first);
        var cycles=Mod.Factions.InfluenceSnapshot().MembershipTaxes.Cycles;
        var poor=cycles.First(c=>c.PlayerUid!=players[0].Player.PlayerUID&&c.PlayerUid!=players[1].Player.PlayerUID);
        var data=Eco.Data();data.Ledgers.Single(l=>l.OwnerKind=="player"&&l.OwnerId==poor.PlayerUid).Currencies.Single(c=>c.Tag==tag).Coins.Clear();
        Good(Eco.Commit(data,"administrator-adjustment","server",[],"profiling one unpaid membership debtor"));
        Good(Eco.Freeze(RegistryAdmin,"faction:"+root.Id,true,"profiling held incoming funds"));RegistryCross(cycles[0].DueDay);
        AddReviewWork();
        var funded=Eco.Data();Assert.Contains(funded.TaxPayments,p=>p.Held);
        Assert.Contains(funded.Transactions,t=>t.Operation=="tax-charge"&&t.State==TransactionState.Pending);
        phases.Add(new{MixedFixture=true,Held=funded.TaxPayments.Count(p=>p.Held),Unpaid=funded.Transactions.Count(t=>t.Operation=="tax-charge"&&t.State==TransactionState.Pending),Review=16,PendingMarkers=16});
    }
    private void RegistryCross(long boundary, bool requireSettled = true)
    {
        var calendar=Assert.IsType<Vintagestory.Common.GameCalendar>(World.Api.World.Calendar);
        calendar.Add((float)((boundary-0.02-calendar.TotalDays)*calendar.HoursPerDay));
        calendar.Start();calendar.Tick();
        double advance=Math.Max(0.05,boundary-calendar.TotalDays+0.05);
        float speed=(float)(advance*calendar.HoursPerDay*3600/(0.018*calendar.CalendarSpeedMul));
        calendar.SetTimeSpeedModifier("registry-profiling",speed);
        try{calendar.Start();var timer=Stopwatch.StartNew();while(timer.ElapsedMilliseconds<20)Thread.SpinWait(100);calendar.Tick();Assert.True(calendar.TotalDays>=boundary);}
        finally{calendar.RemoveTimeSpeedModifier("registry-profiling");}
        if (requireSettled) DrainUnpacedBilling();
    }
    private void ArchiveAll(string label)
    {
        var before=Eco.Data();string holdings=JsonSerializer.Serialize(before.Ledgers);
        var eligible=before.Transactions.Where(t=>t.Reason.StartsWith("synthetic profile history",StringComparison.Ordinal)
            &&DateTimeOffset.Parse(t.FinalizedUtc!)<DateTimeOffset.UtcNow.AddDays(-30)).Select(t=>t.Id).ToHashSet();
        var pinned=before.Transactions.Where(t=>t.State is TransactionState.Pending or TransactionState.Review or TransactionState.Held).Select(t=>t.Id).ToHashSet();
        int pass=0;ArchiveSettings(256);
        while(Eco.Data().Transactions.Any(t=>eligible.Contains(t.Id)))
        {
            Assert.True(++pass<256,"Archival failed to drain its bounded fixture");
            int batch=pass==1?256:1024;ArchiveSettings(batch);
            Progress(label+"-archive-batch-"+pass);
            MeasureOnce($"registry/{label}/archive-batch-{batch}",()=>Good(Eco.ArchiveHistory(RegistryAdmin)));
        }
        var after=Eco.Data();Assert.Equal(holdings,JsonSerializer.Serialize(after.Ledgers));
        Assert.All(pinned,id=>Assert.Contains(after.Transactions,t=>t.Id==id));
        Assert.True(eligible.IsSubsetOf(after.ArchivedTransactions.Select(r=>r.Summary.Id).ToHashSet()));
        phases.Add(new{Archive=label,Passes=pass,Archived=eligible.Count,Pinned=pinned.Count,BeforeBytes=JsonSerializer.SerializeToUtf8Bytes(before).Length,AfterBytes=JsonSerializer.SerializeToUtf8Bytes(after).Length});
    }
    private async Task RegistryMetrics(string prefix,int online,List<ITestPlayer> players)
    {
        RegistrySize(prefix);
        string holdings=JsonSerializer.Serialize(Eco.Data().Ledgers);
        Measure(prefix+"reload-services",()=>{Mod.Factions!.Load();Assert.True(Mod.Factions.IsLoaded,Mod.Factions.LoadError);Eco.Initialize();Eco.Ready();},3);
        Assert.Equal(holdings,JsonSerializer.Serialize(Eco.Data().Ledgers));
        int start=samples.Count;
        await OnlinePhase(players,online);
        for(int i=start;i<samples.Count;i++)samples[i]=samples[i] with {Workload=prefix+samples[i].Workload};
        foreach(string tag in Currency.Snapshot().Currencies.Keys.Skip(1))
        {
            long total=Total(tag);
            Measure(prefix+"extra-currency-payment/"+tag,()=>Good(Eco.Pay(As(players[0]),"me","player:"+players[1].Player.PlayerUID,tag,1)),3);
            Assert.Equal(total,Total(tag));
        }
        var history=Eco.Data();var ids=history.TransactionEvidence.Where(t=>t.Operation=="payment"&&t.Utc.StartsWith("2026-01-01",StringComparison.Ordinal)).Select(t=>t.Id).ToArray();
        Assert.NotEmpty(ids);
        var archived=history.ArchivedTransactions.Where(r=>r.Summary.Operation=="payment"&&r.Summary.Utc.StartsWith("2026-01-01",StringComparison.Ordinal)).Select(r=>r.Summary.Id).ToArray();
        var queried=archived.Length>0?archived:ids;string target=queried[queried.Length/2];
        MeasureOnce(prefix+"audit-first-lookup",()=>Assert.NotNull(Eco.Transaction(target)));
        Measure(prefix+"audit-repeated-lookup",()=>Assert.NotNull(Eco.Transaction(target)),3);
        var page=queried.Take(20).ToArray();Measure(prefix+"history-page-20",()=>Assert.Equal(page.Length,Eco.History(Eco.Data(),page).Count),3);
        if(online==24)await RegistrySave(prefix);
        NoEngineErrors();
    }
    private void RegistrySize(string label)
    {
        var e=Eco.Data();
        phases.Add(new{RegistryState=label,LiveTransactions=e.Transactions.Count,Receipts=e.ArchivedTransactions.Count,Batches=e.ArchiveBatches.Count,
            EconomyBytes=JsonSerializer.SerializeToUtf8Bytes(e).Length,FactionBytes=World.Api.WorldManager.SaveGame.GetData(FactionService.FactionDataKey).Length,
            ParcelBytes=World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey).Length,ArchiveBytes=e.ArchiveBatches.Sum(b=>b.Bytes),
            Pending=e.Transactions.Count(t=>t.State==TransactionState.Pending),Review=e.Transactions.Count(t=>t.State==TransactionState.Review),Held=e.TaxPayments.Count(p=>p.Held)});
    }
    private void RegistryGuard()
    {
        var candidate=Eco.Data();long revision=candidate.Revision;string holdings=JsonSerializer.Serialize(candidate.Ledgers);
        candidate.Transactions.Add(new(){Id=Id(),Actor="server",Operation="profiling-oversized",Reason=new string('x',8*1024*1024)});
        int bytes=JsonSerializer.SerializeToUtf8Bytes(candidate).Length;Assert.True(bytes>64*1024*1024);
        var result=Mod.Factions!.CommitEconomy(candidate);Assert.False(result.Succeeded);Assert.Contains("64 MiB",result.Message);
        var after=Eco.Data();Assert.Equal(revision,after.Revision);Assert.Equal(holdings,JsonSerializer.Serialize(after.Ledgers));
        phases.Add(new{RegistryStorageGuard=true,RejectedBytes=bytes,RevisionUnchanged=true,HoldingsUnchanged=true});
    }
    private async Task RegistrySave(string label)
    {
        await World.SaveNow();var times=new List<double>();
        for(int i=0;i<3;i++){var timer=Stopwatch.StartNew();await World.SaveNow();times.Add(timer.Elapsed.TotalMilliseconds);}
        phases.Add(new{NativeSave=label,Milliseconds=times,Allocation="Not measured across async continuation",Scope="Atlas SaveNow completion; native world/player/chunk work included; no fsync claim"});
    }
    private async Task RetentionCycles(List<ITestPlayer> players)
    {
        for(int cycle=1;cycle<=10;cycle++)
        {
            Progress("retention-cycle-"+cycle);AgedHistory(1000,players);ArchiveAll("cycle-"+cycle);RegistrySize("cycle-"+cycle);
            if(cycle is 1 or 5 or 10)
            {
                Measure("registry/cycle-"+cycle+"/ledger-read",()=>GC.KeepAlive(Eco.Describe(As(players[0]),"me")),7);
                long total=Total("single");Measure("registry/cycle-"+cycle+"/payment",()=>Good(Eco.Pay(As(players[0]),"me","player:"+players[1].Player.PlayerUID,"single",1)),3);
                Assert.Equal(total,Total("single"));await RegistrySave("cycle-"+cycle);
            }
            Assert.Equal(cycle*1000,Eco.Data().ArchivedTransactions.Count(r=>r.Summary.Operation=="payment"&&r.Summary.Utc.StartsWith("2026-01-01",StringComparison.Ordinal)));
        }
        NoEngineErrors();
    }
}
