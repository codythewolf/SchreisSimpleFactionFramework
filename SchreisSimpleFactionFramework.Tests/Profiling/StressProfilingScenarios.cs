using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

// Compiled only with -p:RunStressProfiling=true. No shipped configuration or runtime hooks change.
[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
[Trait("Category", "Profiling")]
public sealed partial class StressProfilingScenarios : StabilityScenarioBase
{
    private FactionFrameworkModSystem Mod => World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private CurrencyService Currency => Field<CurrencyService>(Mod, "currency");
    private EconomyService Eco => Mod.Economy!;
    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    private static Caller As(ITestPlayer p) => new() { Player = p.Player, Type = EnumCallerType.Player };
    private static void Good(FactionOperationResult r) => Assert.True(r.Succeeded, r.Message);
    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private int sequence;
    private string Id() => (++sequence).ToString("x32");
    private readonly List<ProfileSample> samples = new();
    private readonly List<object> phases = new();
    private readonly List<(ITestPlayer Player,BlockEntityEconomyCoffer Block)> coffers = new();
    private readonly List<object> counters = new();
    private string caseName="";
    private void Progress(string phase)
    {
        string folder=Environment.GetEnvironmentVariable("SSFF_PROFILE_OUTPUT")??Path.Combine(FixtureConfiguration.OutputDirectory,"TestResults","Profiling");Directory.CreateDirectory(folder);
        File.AppendAllText(Path.Combine(folder,"progress.jsonl"),JsonSerializer.Serialize(new{Case=caseName,Phase=phase,Utc=DateTimeOffset.UtcNow})+Environment.NewLine);
    }

    [AtlasScenario(FreshWorld=true, TimeoutMs=1800000)] public Task Matrix01_Trees_Single() => Run(1,1);
    [AtlasScenario(FreshWorld=true, TimeoutMs=1800000)] public Task Matrix02_Trees_ThreeCoins() => Run(1,2);
    [AtlasScenario(FreshWorld=true, TimeoutMs=1800000)] public Task Matrix03_Trees_ThreeCurrencies() => Run(1,3);
    [AtlasScenario(FreshWorld=true, TimeoutMs=1800000)] public Task Matrix04_Independent_Single() => Run(2,1);
    [AtlasScenario(FreshWorld=true, TimeoutMs=1800000)] public Task Matrix05_Independent_ThreeCoins() => Run(2,2);
    [AtlasScenario(FreshWorld=true, TimeoutMs=1800000)] public Task Matrix06_Independent_ThreeCurrencies() => Run(2,3);
    [AtlasScenario(FreshWorld=true, TimeoutMs=1800000)] public Task Matrix07_WideTree_Single() => Run(3,1);
    [AtlasScenario(FreshWorld=true, TimeoutMs=1800000)] public Task Matrix08_WideTree_ThreeCoins() => Run(3,2);
    [AtlasScenario(FreshWorld=true, TimeoutMs=1800000)] public Task Matrix09_WideTree_ThreeCurrencies() => Run(3,3);

    [AtlasScenario(FreshWorld=true, TimeoutMs=1800000)] public Task Focus01_HistoryGeometry() => Run(1,3,"history");
    [AtlasScenario(FreshWorld=true, TimeoutMs=1800000)] public Task Focus02_BillingPaid() => Run(3,1,"paid");
    [AtlasScenario(FreshWorld=true, TimeoutMs=1800000)] public Task Focus03_BillingInsufficient() => Run(3,1,"insufficient");
    [AtlasScenario(FreshWorld=true, TimeoutMs=1800000)] public Task Focus04_BillingHeld() => Run(3,1,"held");
    [AtlasScenario(FreshWorld=true, TimeoutMs=1800000)] public Task Focus05_MixedCurrencyPayments() => Run(2,3,"currencies");
    private async Task Run(int layout, int currencies,string? focus=null)
    {
        caseName=$"layout-{layout}-currency-{currencies}-{focus??"matrix"}";Progress("setup-start");
        var setup = Stopwatch.StartNew();
        ((Vintagestory.Server.ServerMain)World.Api.World).Config.MaxClients = 64;
        var players = new List<ITestPlayer>();
        for (int i=0;i<64;i++) players.Add(await World.JoinPlayer($"Profile{i:00}"));
        var random = new Random(220711 + layout);
        var config = new FactionConfig { SchemaVersion=1 };
        foreach (string type in new[]{"root","middle","leaf","independent","association"})
            config.Types[type] = new() { DisplayName=type, MaxMembers=128,
                Category=type=="association"?FactionCategory.Association:FactionCategory.Residence,
                AllowedParentTypeIds=type=="middle"?["root"]:type=="leaf"?["middle"]:[],
                Influence=new() { Reach=192,MaximumOwned=6,Founding=[],Relocation=[],Upkeep=(focus is "paid" or "insufficient" or "held" or "sustained" || focus?.StartsWith("registry-billing-",StringComparison.Ordinal)==true) ? new("single",5,new(1,1)):null } };
        World.Api.StoreModConfig(config, "factionframework.json"); Mod.FactionTypes!.Load();
        var world = new FactionWorldData { SchemaVersion=1 };
        FactionRecord Node(string type, FactionRecord? parent=null)
        {
            int n=world.Factions.Count;
            var f = new FactionRecord { Id=Id(),Name=$"Profile Faction {n:00}",TypeId=type,
                LeaderUid=players[n].Player.PlayerUID,ParentResidenceId=parent?.Id,
                Age=new() { SinceGameDays=0,Source="founded" } };
            f.MemberUids.Add(f.LeaderUid); world.Factions.Add(f); return f;
        }
        if(layout==1)
        {
            for(int a=0;a<3;a++){var root=Node("root");for(int b=0;b<3;b++){var mid=Node("middle",root);for(int c=0;c<3;c++)Node("leaf",mid);}}
            for(int a=0;a<4;a++)Node("association");
        }
        else if(layout==2){for(int a=0;a<8;a++)Node("independent");for(int a=0;a<16;a++)Node("association");}
        else{var root=Node("root");for(int a=0;a<4;a++){var mid=Node("middle",root);for(int b=0;b<4;b++)Node("leaf",mid);}}
        var residences=world.Factions.Where(f=>f.TypeId!="association").ToArray();
        var leaves=residences.Where(f=>!residences.Any(c=>c.ParentResidenceId==f.Id)).ToArray();
        // Each owner has a primary residence in its own branch. Additional people are balanced across leaves.
        for(int i=0;i<64;i++)
        {
            var primary=residences.FirstOrDefault(f=>f.LeaderUid==players[i].Player.PlayerUID)??leaves[i%leaves.Length];
            if(!primary.MemberUids.Contains(players[i].Player.PlayerUID))primary.MemberUids.Add(players[i].Player.PlayerUID);
        }
        foreach(var f in residences.Where(f=>f.ParentResidenceId!=null))
        {
            var parent=world.Factions.Single(p=>p.Id==f.ParentResidenceId);
            if(!parent.MemberUids.Contains(f.LeaderUid))parent.MemberUids.Add(f.LeaderUid);
        }
        foreach(var f in world.Factions.Where(f=>f.TypeId=="association"))
        {
            f.AffiliatedResidenceIds=residences.OrderBy(_=>random.Next()).Take(random.Next(1,Math.Min(5,residences.Length)+1)).Select(r=>r.Id).ToList();
            foreach(var p in players.Where(_=>random.NextDouble()<0.24))if(!f.MemberUids.Contains(p.Player.PlayerUID))f.MemberUids.Add(p.Player.PlayerUID);
        }
        for(int i=0;i<world.Factions.Count;i++)
        {
            var f=world.Factions[i];
            await players[i].Say($"/group create ProfileGroup{i:00}");
            f.NativeGroupId=World.Api.Groups.PlayerGroupsById.Values.Single(g=>g.Name==$"ProfileGroup{i:00}").Uid;
            f.RankData=FactionRankData.Create(f,true); f.RankData.EntryRankId="member";
            foreach(string uid in f.MemberUids)f.MemberSinceUnixSeconds[uid]=Epoch.ToUnixTimeSeconds();
        }
                foreach(var player in players)
        {
            World.Api.Permissions.SetRole(player.Player,"suplayer");
            World.Api.Permissions.RevokePrivilege(player.Player.PlayerUID,Privilege.controlserver,false);
            World.Api.Permissions.DenyPrivilege(player.Player.PlayerUID,Privilege.controlserver);
            Assert.False(player.Player.HasPrivilege(Privilege.controlserver));
        }
        ConfigureCurrency(currencies);
        double day=World.Api.World.Calendar.TotalDays;
        int originX=World.Api.WorldManager.MapSizeX/2,originZ=World.Api.WorldManager.MapSizeZ/2;
        foreach(var f in world.Factions)
        {
            int n=world.Factions.IndexOf(f);
            int count=f.TypeId is "root" or "independent"?random.Next(5,7):f.TypeId=="middle"?random.Next(3,5):f.TypeId=="association"?random.Next(1,7):random.Next(1,3);
            for(int i=0;i<count;i++)
            {
                var soi=new InfluenceRecord { Id=Id(),FactionId=f.Id,Name=$"Influence {i}",X=originX+32*(n%6)+i*8,Y=100,Z=originZ+32*(n/6),Reach=192,
                    FoundedGameDays=day,FoundedSequence=++world.Influence.Sequence,Active=true,StateReason="founded" };
                world.Influence.Records.Add(soi);
                world.Influence.Operations.Add(new(){Id=Id(),Kind="found",FactionId=f.Id,InfluenceId=soi.Id,Actor=f.LeaderUid,Utc=Epoch,GameDays=day,
                    Details=JsonSerializer.Serialize(new{Payment=JsonSerializer.Serialize(new InfluencePaymentEvidence()),Grant=(string?)null,Fixture=true})});
            }
        }
        world.Influence.Revision=1;
        world.Territory.Capture(new(),TerritorySourceState.Capture(world,Mod.FactionTypes),day,"server","profiling fixture");
        world.Economy=Eco.Data();
        World.Api.WorldManager.SaveGame.StoreData(FactionService.FactionDataKey,JsonSerializer.SerializeToUtf8Bytes(world));
        Mod.Factions!.Load(); Assert.True(Mod.Factions.IsLoaded);
        Good(Field<FactionSynchronizationService>(Mod,"synchronization").Reconcile());
        // Fund every participating ledger through the authoritative transaction service in one setup commit.
        var economy=Eco.Data();
        foreach(var owner in players.Select(p=>("player",p.Player.PlayerUID)).Concat(world.Factions.Select(f=>("faction",f.Id))).Append(("server","server")))
        {
            var ledger=new EconomyLedger {Id=Id(),OwnerKind=owner.Item1,OwnerId=owner.Item2};
            foreach(var (tag,definition) in Currency.Snapshot().Currencies)
                foreach(var entry in definition.Items)Eco.Add(ledger,tag,entry,Currency.CreateStack(entry),100000);
            economy.Ledgers.Add(ledger);
        }
        Good(Eco.Commit(economy,"administrator-adjustment","server",economy.Ledgers.Select(l=>l.Id),"profiling fixture seed"));
        SetHistory(1000,players);
        var parcels=new ParcelWorldData(); int parcelIndex=0;
        void Parcel(string kind,string owner,int subplots)
        {
            int x=originX-240+(parcelIndex%32)*18,z=originZ-240+(parcelIndex/32)*18;
            var record=new ParcelRecord{Id=Id(),Name=$"Profile Parcel {parcelIndex++:000}",OwnerKind=kind,OwnerId=owner,CreatedGameTotalDays=day,
                NativeOwnerAccessUid=kind=="player"?owner:world.Factions.Single(f=>f.Id==owner).LeaderUid,NativeProtectionLinked=true};
            for(int s=0;s<subplots;s++){var plot=ParcelSubplot.Between(x+s*2,z,x+s*2+1,z+7);plot.Id=Id();record.Subplots.Add(plot);}
            record.OwnershipHistory.Add(new(){ActorUid="server",GameTotalDays=day});
            record.OwnershipHistory.Add(new(){ActorUid="server",GameTotalDays=day,OwnerKind=kind,OwnerId=owner});parcels.Parcels.Add(record);
        }
        for(int i=0;i<64;i++)for(int p=0;p<i%5;p++)Parcel("player",players[i].Player.PlayerUID,random.Next(1,5));
        foreach(var f in world.Factions)
        {
            int count=f.TypeId is "root" or "independent"?random.Next(12,17):f.TypeId=="middle"?random.Next(6,11):f.TypeId=="association"?random.Next(1,9):random.Next(1,5);
            for(int p=0;p<count;p++)Parcel("faction",f.Id,random.Next(1,5));
        }
        ParcelAuthorityEngine.Reconcile(parcels.Authority,parcels.Parcels,world.Territory,day,parcels.Taxes);parcels.Authority.Seal(day);
        parcels.Validate(World.Api.WorldManager.MapSizeX,World.Api.WorldManager.MapSizeZ);
        var protection=new ParcelNativeProtection(World.Api,World.Api.World.Claims);
        foreach(var parcel in parcels.Parcels)World.Api.World.Claims.Add(protection.Project(parcel));
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey,JsonSerializer.SerializeToUtf8Bytes(parcels));Mod.Parcels!.Load();
        Assert.True(Mod.Parcels.IsLoaded);Good(Mod.Authority!.Reconcile());Mod.Parcels.ReconcileAtStartup();Eco.Initialize();
        ValidateFixture(world,parcels,layout);
        await Disconnect(players.Skip(24).ToArray());setup.Stop();Progress("fixture-ready");bool completed=false;
        try
        {
            if(focus!=null)
            {
                Progress("focus-start");
                if(focus=="sustained")await SustainedFocus(players);
                else if(focus.StartsWith("stages",StringComparison.Ordinal))await PaymentStagesFocus(focus,players);
                else if(focus.StartsWith("registry",StringComparison.Ordinal))await RegistryFocus(focus,players);
                else if(focus=="history")ExtendedHistoryAndGeometry(players);
                else if(focus=="currencies")await MixedCurrencies(players);
                else Billing(focus,players);
                NoEngineErrors();completed=true;return;
            }
            await PrepareCoffers(players);
            Progress("online-24-start");await OnlinePhase(players,24);
            await Disconnect(players.Skip(16).Take(8).ToArray());
            Progress("online-16-start");await OnlinePhase(players,16);NoEngineErrors();completed=true;
        }
        finally
        {
            WriteReport(layout,currencies,setup.Elapsed.TotalSeconds,world,parcels,focus,completed);Progress(completed?"complete":"failed");
        }
        NoEngineErrors();
    }

    private void ConfigureCurrency(int profile)
    {
        string[] codes=["gear-rusty","gear-temporal","ingot-copper","ingot-tin","ingot-iron","ingot-gold","ingot-silver","ingot-lead","ingot-zinc","ingot-bismuth"];
        int code=0;
        Good(Currency.Edit(c=>
        {
            c.SchemaVersion=1;c.Currencies.Clear();c.FoundingCosts.Clear();
            void Add(string tag,long[] values,string[] names)
            {
                var definition=new CurrencyDefinition{DisplayName=tag,BaseUnitName="unit",BaseUnitPluralName="units",Enabled=true,NextItemIndex=values.Length+1};
                for(int i=0;i<values.Length;i++)definition.Items.Add(new(){Id=(i+1).ToString(),DisplayName=names[i],PluralDisplayName=names[i]+"s",ItemCode="game:"+codes[code++],BaseUnits=values[i]});
                c.Currencies[tag]=definition;
            }
            if(profile is 1 or 3)Add("single",[1],["Gear"]);
            if(profile is 2 or 3)Add("coins",[1,8,32],["Copper","Silver","Gold"]);
            if(profile==3)Add("dollars",[1,5,10,25,100,200],["Penny","Nickel","Dime","Quarter","Loonie","Toonie"]);
        }));
    }

    private void ValidateFixture(FactionWorldData w,ParcelWorldData p,int layout)
    {
        Assert.Equal(layout==1?43:layout==2?24:21,w.Factions.Count);
        Assert.Equal(126,p.Parcels.Count(r=>r.OwnerKind=="player"));
        Assert.All(w.Factions,f=>Assert.InRange(w.Influence.Records.Count(s=>s.FactionId==f.Id),1,6));
        Assert.Equal(p.Parcels.Count,World.Api.World.Claims.All.Count(c=>ParcelNativeProtection.IsManaged(c)));
        Assert.All(w.Factions,f=>Assert.True(FactionRanks.Full(f,f.LeaderUid)));
        Assert.Equal(w.Territory.Replay().Fingerprint(),p.Authority.Source.Fingerprint());
    }

    // Synthetic retained history alternates valid transfers, preserving the final holdings exactly.
    // This is setup data, not a claim that the service executed thousands of payments.
    private void SetHistory(int count,List<ITestPlayer> players)
    {
        var w=Mod.Factions!.InfluenceSnapshot();var e=w.Economy;
        e.Transactions.RemoveAll(t=>t.Reason.StartsWith("synthetic profile history",StringComparison.Ordinal));
        var a=e.Ledgers.Single(l=>l.OwnerId==players[0].Player.PlayerUID);
        var b=e.Ledgers.Single(l=>l.OwnerId==players[1].Player.PlayerUID);
        string tag=a.Currencies[0].Tag;
        var ac=a.Currencies[0].Coins.Single(c=>c.UnitValue==1);var bc=b.Currencies[0].Coins.Single(c=>c.UnitValue==1);
        long av=ac.Quantity,bv=bc.Quantity;
        for(int i=0;i<count;i++)
        {
            var from=i%2==0?a:b;var to=i%2==0?b:a;var fc=i%2==0?ac:bc;var tc=i%2==0?bc:ac;
            long fb=i%2==0?av:bv,tb=i%2==0?bv:av;
            e.Transactions.Add(new(){Id=Id(),Utc=Epoch.AddSeconds(i).ToString("O"),Actor=from.OwnerId,Operation="payment",Reason="synthetic profile history",State=TransactionState.Posted,LedgerIds=[from.Id,to.Id],
                Changes=[Change(from,fc,fb,fb-1),Change(to,tc,tb,tb+1)],Legs=[new("ledger:"+from.Id,tag,-1),new("ledger:"+to.Id,tag,1)]});
            if(i%2==0){av--;bv++;}else{bv--;av++;}
        }
        EconomyChange Change(EconomyLedger l,EconomyCoin c,long before,long after)=>new(){LedgerId=l.Id,Currency=tag,GroupId=c.Id,EntryId=c.EntryId,BeforeEntryId=c.EntryId,Template=c.Template,BeforeTemplate=c.Template,Before=before,After=after,UnitValue=1,BeforeUnitValue=1};
        Assert.Equal(ac.Quantity,av);Assert.Equal(bc.Quantity,bv);e.Validate();
        World.Api.WorldManager.SaveGame.StoreData(FactionService.FactionDataKey,JsonSerializer.SerializeToUtf8Bytes(w));Mod.Factions.Load();Assert.True(Mod.Factions.IsLoaded);
    }

    private async Task OnlinePhase(List<ITestPlayer> players,int online)
    {
        Assert.Equal(online,World.Api.World.AllOnlinePlayers.Length);
        string prefix=$"online-{online}/";
        Measure(prefix+"faction-snapshot",()=>GC.KeepAlive(Mod.Factions!.InfluenceSnapshot()));
        Measure(prefix+"economy-snapshot",()=>GC.KeepAlive(Eco.Data()));
        Measure(prefix+"membership-model",()=>GC.KeepAlive(Mod.Factions!.MembershipModel()));
        Measure(prefix+"authority-no-change",()=>Good(Mod.Authority!.Reconcile()));
        Measure(prefix+"membership-maintenance",()=>Good(Mod.InfluenceMaintenance!.Reconcile()));
        Measure(prefix+"native-group-reconcile",()=>Good(Field<FactionSynchronizationService>(Mod,"synchronization").Reconcile()));
        Measure(prefix+"ledger-read",()=>GC.KeepAlive(Eco.Describe(As(players[0]),"me")));
        string tag=Currency.Snapshot().Currencies.Keys.First();
        Measure(prefix+"ledger-payment",()=>Good(Eco.Pay(As(players[0]),"me","player:"+players[1].Player.PlayerUID,tag,1)),3);
        phases.Add(new{Online=online,Transactions=Eco.Data().Transactions.Count,EconomyBytes=JsonSerializer.SerializeToUtf8Bytes(Eco.Data()).Length});
                Action refresh=typeof(EconomyService).GetMethod("RefreshCoffers",BindingFlags.Instance|BindingFlags.NonPublic)!.CreateDelegate<Action>(Eco);
        using(var capture=new CofferCapture(World.Api))
        {
            foreach(int viewers in new[]{0,8,online})
            {
                foreach(var coffer in coffers)Eco.CloseAt(coffer.Block.Pos);
                foreach(var coffer in coffers.Take(viewers))Eco.OpenCoffer(coffer.Player.Player,coffer.Block.Pos,coffer.Block.CofferId);
                var sessions=(System.Collections.IDictionary)typeof(EconomyService).GetField("cofferSessions",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(Eco)!;
                Assert.Equal(viewers,sessions.Count);
                int packets=capture.Packets;
                Measure(prefix+$"coffer-refresh-{viewers}",refresh,3);
                Assert.Equal(viewers,sessions.Count);Assert.Equal(packets,capture.Packets); // unchanged views send no replacement packets
                if(viewers==online)
                {
                    long before=Total(tag);
                    Measure(prefix+$"payment-with-{viewers}-viewers",()=>Good(Eco.Pay(As(players[0]),"me","player:"+players[1].Player.PlayerUID,tag,1)),3);
                    Assert.Equal(before,Total(tag));Assert.Equal(viewers,sessions.Count);Assert.True(capture.Packets>packets);
                    Assert.All(coffers.Take(viewers),c=>Assert.False(capture.Views[c.Player.Player.PlayerUID].Close));
                }
            }
            foreach(var coffer in coffers)Eco.CloseAt(coffer.Block.Pos);
        }
        using(var instrument=new ProfileCounters())
        {
            counters.Add(new{Workload=prefix+"ledger-read",Counts=instrument.Capture(()=>GC.KeepAlive(Eco.Describe(As(players[0]),"me")))});
            counters.Add(new{Workload=prefix+"ledger-payment",Counts=instrument.Capture(()=>Good(Eco.Pay(As(players[0]),"me","player:"+players[1].Player.PlayerUID,tag,1)))});
            counters.Add(new{Workload=prefix+"authority-no-change",Counts=instrument.Capture(()=>Good(Mod.Authority!.Reconcile()))});
        }
        await World.Ticks(1);
    }

            private async Task MixedCurrencies(List<ITestPlayer> players)
    {
        await PrepareCoffers(players,true);
        foreach(string tag in Currency.Snapshot().Currencies.Keys)
        {
            long amount=tag=="dollars"?137:tag=="coins"?13:1;
            long before=Total(tag);
            Measure("mixed-currencies/ledger-payment/"+tag,()=>Good(Eco.Pay(As(players[0]),"me","player:"+players[1].Player.PlayerUID,tag,amount)),3);
            Assert.Equal(before,Total(tag));
        }
        using(var capture=new CofferCapture(World.Api))
        {
            foreach(var coffer in coffers)Eco.OpenCoffer(coffer.Player.Player,coffer.Block.Pos,coffer.Block.CofferId);
            Action refresh=typeof(EconomyService).GetMethod("RefreshCoffers",BindingFlags.Instance|BindingFlags.NonPublic)!.CreateDelegate<Action>(Eco);
            int packets=capture.Packets;
            Measure("mixed-currencies/coffer-refresh-24",refresh,3);Assert.Equal(packets,capture.Packets);
            foreach(string tag in Currency.Snapshot().Currencies.Keys)
            {
                long before=Total(tag),amount=tag=="dollars"?137:tag=="coins"?13:1;
                Measure("mixed-currencies/payment-with-24-viewers/"+tag,()=>Good(Eco.Pay(As(players[0]),"me","player:"+players[1].Player.PlayerUID,tag,amount)),3);
                Assert.Equal(before,Total(tag));
            }
            Assert.All(coffers,c=>Assert.False(capture.Views[c.Player.Player.PlayerUID].Close));
            foreach(var coffer in coffers)Eco.CloseAt(coffer.Block.Pos);
        }
        phases.Add(new{MixedCofferCurrencies=Eco.Data().Coffers.GroupBy(c=>c.Currency).ToDictionary(g=>g.Key,g=>g.Count())});
    }

    private void ExtendedHistoryAndGeometry(List<ITestPlayer> players)
    {
        // Geometry varies first, with the same 1,000-entry history; then history varies independently.
        var original=Mod.Parcels!.AuthoritySnapshot();
        foreach(var p in original.Parcels)
        {
            int x=p.Subplots.Min(s=>s.MinX),z=p.Subplots.Min(s=>s.MinZ);p.Subplots.Clear();
            for(int a=0;a<5;a++)for(int b=0;b<5;b++)if(a==0||a==4||b==0||b==4)
            {var subplot=ParcelSubplot.Between(x+a*2,z+b*2,x+a*2+1,z+b*2+1);subplot.Id=Id();p.Subplots.Add(subplot);}
            Assert.Equal(16,p.Subplots.Count);Assert.DoesNotContain(p.Subplots,s=>s.Contains(x+4,z+4));
        }
        original.Authority=new();
        ParcelAuthorityEngine.Reconcile(original.Authority,original.Parcels,Mod.Factions!.InfluenceSnapshot().Territory,World.Api.World.Calendar.TotalDays,original.Taxes);
        original.Authority.Seal(World.Api.World.Calendar.TotalDays);original.Validate(World.Api.WorldManager.MapSizeX,World.Api.WorldManager.MapSizeZ);
        Measure("geometry-16-with-holes/validate",()=>original.Validate(World.Api.WorldManager.MapSizeX,World.Api.WorldManager.MapSizeZ),3);
        Measure("geometry-16-with-holes/authority-rebuild",()=>
        {
            var authority=new ParcelAuthorityWorldData();
            Assert.True(ParcelAuthorityEngine.Reconcile(authority,original.Parcels,Mod.Factions.InfluenceSnapshot().Territory,World.Api.World.Calendar.TotalDays));
            Assert.Equal(original.Parcels.Count,authority.Parcels.Count);
        },3);
        phases.Add(new{GeometryParcels=original.Parcels.Count,GeometrySubplots=original.Parcels.Sum(p=>p.Subplots.Count),HoleParcels=original.Parcels.Count});
        int nearCount=0;
        foreach(int target in new[]{10000,0})
        {
            int size=target==0?nearCount:target;
            Progress("history-"+size);SetHistory(size,players);
            int bytes=JsonSerializer.SerializeToUtf8Bytes(Eco.Data()).Length;
            Assert.InRange(bytes,1,64*1024*1024);
            if(target==0)Assert.InRange(bytes,55*1024*1024,64*1024*1024);
            if(target==10000)nearCount=(int)((60L*1024*1024-bytes)*10000/bytes+10000)/2*2;
            string prefix=$"history-{size}/";
            Measure(prefix+"economy-snapshot",()=>GC.KeepAlive(Eco.Data()),3);
            Measure(prefix+"authority-no-change",()=>Good(Mod.Authority!.Reconcile()),3);
            Measure(prefix+"ledger-read",()=>GC.KeepAlive(Eco.Describe(As(players[0]),"me")),3);
            long total=Total("single");
            Measure(prefix+"ledger-payment",()=>Good(Eco.Pay(As(players[0]),"me","player:"+players[1].Player.PlayerUID,"single",1)),3);
            Assert.Equal(total,Total("single"));
            using(var instrument=new ProfileCounters())counters.Add(new{Workload=prefix+"ledger-read",Counts=instrument.Capture(()=>GC.KeepAlive(Eco.Describe(As(players[0]),"me")))});
            phases.Add(new{History=size,ActualTransactions=Eco.Data().Transactions.Count,EconomyBytes=bytes});
            if(target==0)
            {
                var oversized=Eco.Data();
                oversized.Transactions.Add(new(){Id=Id(),Utc=Epoch.ToString("O"),Actor="server",Operation="profiling-evidence",Reason=new string('x',10*1024*1024),State=TransactionState.Posted});
                long beforeRevision=Eco.Data().Revision;
                var rejected=Mod.Factions.CommitEconomy(oversized);Assert.False(rejected.Succeeded);
                Assert.Contains("64 MiB",rejected.Message);
                Assert.Equal(beforeRevision,Eco.Data().Revision);
                phases.Add(new{StorageGuard="Oversized register rejected without changing revision",RejectedBytes=JsonSerializer.SerializeToUtf8Bytes(oversized).Length});
            }
        }
    }

    private void Billing(string mode,List<ITestPlayer> players)
    {
        var admin=new Caller{Type=EnumCallerType.Console,CallerPrivileges=[Privilege.controlserver]};
        var factions=Mod.Factions!.GetFactions();var root=factions.Single(f=>f.ParentResidenceId==null);
        var memberCommands=new MembershipTaxCommands(World.Api,Mod.Factions,Mod.Parcels!,Currency);
        foreach(var f in factions){Good(memberCommands.Handle(admin,f.Id,["draft","single","1"]));Good(memberCommands.Handle(admin,f.Id,["enable"]));}
        var taxCommands=new ParcelTaxCommands(World.Api,Mod.Factions,Mod.Parcels!,Currency);
        Good(taxCommands.Handle(admin,root.Id,["draft","single","2","0.01"]));Good(taxCommands.Handle(admin,root.Id,["enable"]));
        Assert.True(Mod.Parcels!.TaxScheduler!.Synchronize());
        var calendar=Assert.IsType<Vintagestory.Common.GameCalendar>(World.Api.World.Calendar);
        long first=Mod.Factions.InfluenceSnapshot().Influence.Upkeep.Schedules.Values.Min(s=>s.Cutoff);
        Cross(first);
        var open=Mod.Factions.InfluenceSnapshot();var openParcels=Mod.Parcels.AuthoritySnapshot();
        Assert.NotEmpty(open.MembershipTaxes.Cycles);Assert.NotEmpty(open.Influence.Upkeep.Cycles);Assert.NotEmpty(openParcels.Taxes.Cycles);
        Assert.All(open.Influence.Upkeep.Cycles,c=>Assert.Equal(first,c.OpenDay));
        long due=open.Influence.Upkeep.Cycles[0].DueDay;
        if(mode=="insufficient")
        {
            var register=Eco.Data();foreach(var ledger in register.Ledgers.Where(l=>l.OwnerKind!="server"))foreach(var holding in ledger.Currencies)holding.Coins.Clear();
            Good(Eco.Commit(register,"administrator-adjustment","server",register.Ledgers.Select(l=>l.Id),"profiling insufficient funds fixture"));
        }
        if(mode=="held")Good(Eco.Freeze(admin,"faction:"+root.Id,true,"profiling unavailable creditor"));
        calendar.Add((float)((due-0.02-calendar.TotalDays)*calendar.HoursPerDay));
        Progress("monthly-cutoff-"+mode);MeasureOnce("monthly-cutoff/"+mode,()=>Tick(due));Progress("monthly-cutoff-finished");
        var after=Mod.Factions.InfluenceSnapshot();var registerAfter=Eco.Data();var parcelAfter=Mod.Parcels.AuthoritySnapshot();
        Assert.NotEmpty(parcelAfter.Taxes.Obligations);
        Assert.True(after.MembershipTaxes.Issued>0);Assert.Contains(after.Influence.Upkeep.Cycles,c=>c.Issued);
        if(mode=="paid"){Assert.All(after.Influence.Records,s=>Assert.True(s.Active));Assert.NotEmpty(registerAfter.TaxPayments);Assert.DoesNotContain(registerAfter.TaxPayments,t=>t.Held);}
        if(mode=="insufficient"){Assert.DoesNotContain(after.Influence.Records,s=>s.Active);Assert.Empty(registerAfter.TaxPayments);}
        if(mode=="held")
        {
            Assert.Contains(registerAfter.TaxPayments,t=>t.Held);
            MeasureOnce("held-delivery/unfreeze",()=>{Good(Eco.Freeze(admin,"faction:"+root.Id,false,"profiling restored creditor"));DrainUnpacedBilling();});
            Assert.DoesNotContain(Eco.Data().TaxPayments,t=>t.Held);
        }
        phases.Add(new{BillingMode=mode,OpenedDay=first,DueDay=due,MembershipCycles=open.MembershipTaxes.Cycles.Count,ParcelCycles=openParcels.Taxes.Cycles.Count,UpkeepCycles=open.Influence.Upkeep.Cycles.Count,
            IssuedMembership=after.MembershipTaxes.Issued,ParcelBills=parcelAfter.Taxes.Obligations.Count,FundedPayments=registerAfter.TaxPayments.Count,HeldPayments=registerAfter.TaxPayments.Count(t=>t.Held),InactiveSoIs=after.Influence.Records.Count(s=>!s.Active),Transactions=registerAfter.Transactions.Count});
        void Cross(long boundary){calendar.Add((float)((boundary-0.02-calendar.TotalDays)*calendar.HoursPerDay));Tick(boundary);}
        void Tick(long boundary)
        {
            calendar.Start();calendar.Tick();
            double advance=Math.Max(0.05,boundary-calendar.TotalDays+0.05);
            float speed=(float)(advance*calendar.HoursPerDay*3600/(0.018*calendar.CalendarSpeedMul));calendar.SetTimeSpeedModifier("stress-profiling",speed);
            try{calendar.Start();var timer=Stopwatch.StartNew();while(timer.ElapsedMilliseconds<20)Thread.SpinWait(100);calendar.Tick();Assert.True(calendar.TotalDays>=boundary);}
            finally{calendar.RemoveTimeSpeedModifier("stress-profiling");}
            DrainUnpacedBilling();
        }
    }
    private void MeasureOnce(string name,Action action)
    {
        long allocated=GC.GetAllocatedBytesForCurrentThread();int g0=GC.CollectionCount(0),g1=GC.CollectionCount(1),g2=GC.CollectionCount(2);long start=Stopwatch.GetTimestamp();action();
        samples.Add(new(name,Stopwatch.GetElapsedTime(start).TotalMilliseconds,GC.GetAllocatedBytesForCurrentThread()-allocated,GC.CollectionCount(0)-g0,GC.CollectionCount(1)-g1,GC.CollectionCount(2)-g2));
    }
    private long Total(string tag)=>Eco.Data().Ledgers.Sum(l=>l.Currencies.First(c=>c.Tag==tag).Value);
    private async Task PrepareCoffers(List<ITestPlayer> players,bool mixed=false)
    {
        string tag=Currency.Snapshot().Currencies.Keys.First();
        int originX=World.Api.WorldManager.MapSizeX/2,originZ=World.Api.WorldManager.MapSizeZ/2;
        for(int i=0;i<24;i++)
        {
            var p=players[i];var pos=new BlockPos(originX+24+(i%6)*5,100,originZ+40+(i/6)*5,0);
            p.Player.Entity.Pos.X=pos.X-1;p.Player.Entity.Pos.Y=pos.Y;p.Player.Entity.Pos.Z=pos.Z;
            var block=World.Api.World.GetBlock(new AssetLocation(EconomyService.CofferCode))!;
            Assert.True(block.DoPlaceBlock(World.Api.World,p.Player,new(){Position=pos,Face=BlockFacing.UP},new ItemStack(block,1)));
            Good(Eco.BindCoffer(As(p),"me",mixed?Currency.Snapshot().Currencies.Keys.ElementAt(i%Currency.Snapshot().Currencies.Count):tag,pos));
            coffers.Add((p,Assert.IsType<BlockEntityEconomyCoffer>(World.Api.World.BlockAccessor.GetBlockEntity(pos))));
        }
        await World.Ticks(1);
    }
    private sealed class CofferCapture : IDisposable
    {
        private readonly Harmony harmony=new("ssff.opt-in-profiling.views");
        private static CofferCapture? active;
        internal int Packets;
        internal readonly Dictionary<string,CofferView> Views=new();
        internal CofferCapture(ICoreServerAPI api)
        {
            active=this;
            harmony.Patch(api.Network.GetType().GetMethod("SendBlockEntityPacket",[typeof(IServerPlayer),typeof(BlockPos),typeof(int),typeof(byte[])])!,postfix:new HarmonyMethod(typeof(CofferCapture).GetMethod(nameof(Capture))!));
        }
        public static void Capture(IServerPlayer __0,int __2,byte[] __3)
        {
            if(active==null||__2!=BlockEntityEconomyCoffer.ViewPacket)return;
            active.Packets++;active.Views[__0.PlayerUID]=JsonSerializer.Deserialize<CofferView>(__3)!;
        }
        public void Dispose(){harmony.UnpatchAll(harmony.Id);active=null;}
    }

    private void Measure(string name,Action action,int repeats=7)
    {
        action(); // warmup, including a real movement for mutating cases; excluded from samples
        for(int i=0;i<repeats;i++)
        {
            long allocated=GC.GetAllocatedBytesForCurrentThread();int g0=GC.CollectionCount(0),g1=GC.CollectionCount(1),g2=GC.CollectionCount(2);
            long start=Stopwatch.GetTimestamp();action();double ms=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            samples.Add(new(name,ms,GC.GetAllocatedBytesForCurrentThread()-allocated,GC.CollectionCount(0)-g0,GC.CollectionCount(1)-g1,GC.CollectionCount(2)-g2));
        }
    }
    private void WriteReport(int layout,int currencies,double setup,FactionWorldData w,ParcelWorldData p,string? focus,bool completed)
    {
        string folder=Environment.GetEnvironmentVariable("SSFF_PROFILE_OUTPUT")??Path.Combine(FixtureConfiguration.OutputDirectory,"TestResults","Profiling");Directory.CreateDirectory(folder);
        var result=new{Layout=layout,CurrencyProfile=currencies,Focus=focus,Completed=completed,Seed=220711+layout,Players=64,SetupSeconds=setup,Factions=w.Factions.Count,Parcels=p.Parcels.Count,Subplots=p.Parcels.Sum(p=>p.Subplots.Count),SoIs=w.Influence.Records.Count,
            MeasuredUtc=DateTimeOffset.UtcNow,Build="Release",ClockFrequency=Stopwatch.Frequency,Processor=Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"),Architecture=System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),ServerGC=System.Runtime.GCSettings.IsServerGC,Runtime=System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,OS=System.Runtime.InteropServices.RuntimeInformation.OSDescription,ProcessorCount=Environment.ProcessorCount,Server=World.Api.World.GetType().Assembly.GetName().Version?.ToString(),
            Phases=phases,Counters=counters,Samples=samples,Summary=samples.GroupBy(s=>s.Workload).Select(g=>new{Workload=g.Key,Count=g.Count(),MedianMs=Percentile(g.Select(s=>s.Milliseconds),0.5),P95Ms=Percentile(g.Select(s=>s.Milliseconds),0.95),MaxMs=g.Max(s=>s.Milliseconds),MedianAllocatedBytes=Percentile(g.Select(s=>(double)s.AllocatedBytes),0.5),Gen0=g.Sum(s=>s.Gen0),Gen1=g.Sum(s=>s.Gen1),Gen2=g.Sum(s=>s.Gen2)})};
        File.WriteAllText(Path.Combine(folder,$"layout-{layout}-currency-{currencies}{(focus==null?"":"-"+focus)}.json"),JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}));
    }
    private static double Percentile(IEnumerable<double> samples,double p){var sorted=samples.Order().ToArray();return sorted[(int)Math.Ceiling((sorted.Length-1)*p)];}
    private sealed record ProfileSample(string Workload,double Milliseconds,long AllocatedBytes,int Gen0,int Gen1,int Gen2);
}
