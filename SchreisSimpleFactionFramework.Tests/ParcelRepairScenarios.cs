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

[AtlasDataFiles("Fixtures/ModConfig",TargetPath="ModConfig")]
public sealed class ParcelRepairScenarios : StabilityScenarioBase
{
    private ParcelService Parcels=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>().Parcels!;
    private FactionService Factions=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>().Factions!;
    private static Caller As(ITestPlayer p)=>new(){Player=p.Player,Type=EnumCallerType.Player};
    private static Caller Admin=>new(){Type=EnumCallerType.Console,CallerPrivileges=[Privilege.controlserver]};
    private static void Good(FactionOperationResult r)=>Assert.True(r.Succeeded,r.Message);
    private string Register(string name,int x=100){string id=Guid.NewGuid().ToString("N");Good(Parcels.Register(id,name,0,[ParcelSubplot.Between(x,100,x+1,101)],"test-admin"));return id;}
    private LandClaim Native(string id)=>Assert.Single(World.Api.World.Claims.All,c=>c.Description==ParcelNativeProtection.Marker(id));
    private void Missing(string id)=>Assert.True(World.Api.World.Claims.Remove(Native(id)));
    private static string Token(FactionOperationResult r){Good(r);return r.Message.Split('\n').Single(s=>s.StartsWith("/parcel repair confirm ",StringComparison.Ordinal)).Split(' ')[^1];}
    private async Task<string> Command(ITestPlayer p,string command,string prefix)
    {int start=p.Client.ChatLines().Count();await p.Say(command);string reply=string.Join("\n",p.Client.ChatLines().Skip(start));VtmlParser.Tokenize(World.Api.Logger,"<font>"+reply+"</font>");return reply.Split('\n').Single(s=>s.StartsWith(prefix,StringComparison.Ordinal));}
    private sealed class FaultClaims(ILandClaimAPI inner) : ILandClaimAPI
    {
        public bool FailBefore,FailAfter,FailRemove,IgnoreAdd;public Action? AfterAdd;
        public List<LandClaim> All=>inner.All;
        public LandClaim[] Get(BlockPos pos)=>inner.Get(pos);
        public EnumWorldAccessResponse TestAccess(IPlayer p,BlockPos pos,EnumBlockAccessFlags flags)=>inner.TestAccess(p,pos,flags);
        public bool TryAccess(IPlayer p,BlockPos pos,EnumBlockAccessFlags flags)=>inner.TryAccess(p,pos,flags);
        public void Add(LandClaim claim){if(FailBefore)throw new IOException("Injected add-before failure.");if(IgnoreAdd)return;inner.Add(claim);AfterAdd?.Invoke();if(FailAfter)throw new IOException("Injected add-after failure.");}
        public bool Remove(LandClaim claim){if(FailRemove)throw new IOException("Injected cleanup failure.");return inner.Remove(claim);}
    }
    private sealed class StoreFault : IDisposable
    {
        private readonly Harmony harmony=new("factionframework.parcel-repair-storage");private static int stage;private static bool before,uncertain;
        public StoreFault(ParcelRepairScenarios owner,bool beforeWrite=false,bool restoreFails=false){stage=0;before=beforeWrite;uncertain=restoreFails;harmony.Patch(owner.World.Api.WorldManager.SaveGame.GetType().GetMethod("StoreData",[typeof(string),typeof(byte[])])!,prefix:new HarmonyMethod(typeof(StoreFault).GetMethod(nameof(Before))!),postfix:new HarmonyMethod(typeof(StoreFault).GetMethod(nameof(After))!));}
        public static void Before(string __0,byte[] __1)
        {
            if(__0!=ParcelService.DataKey)return;
            if(stage==1&&uncertain)throw new IOException("Injected repair-register restoration failure.");
            if(stage==0&&before&&JsonSerializer.Deserialize<ParcelWorldData>(__1)!.ProtectionRepairs.Count>0){stage=1;throw new IOException("Injected repair-register failure before write.");}
        }
        public static void After(string __0,byte[] __1){if(__0==ParcelService.DataKey&&stage==0&&!before&&JsonSerializer.Deserialize<ParcelWorldData>(__1)!.ProtectionRepairs.Count>0){stage=1;throw new IOException("Injected repair-register failure after acceptance.");}}
        public void Dispose(){stage=2;harmony.UnpatchAll(harmony.Id);}
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task MissingUnownedProtectionRepairsViaCommandsWithoutChangingParcelOrFinancialHistory()
    {
        var admin=await World.JoinPlayer("RepairAdmin");var ordinary=await Ordinary("RepairVisitor");ordinary.Player.WorldData.CurrentGameMode=EnumGameMode.Survival;
        string id=Register("Owner's Test");var before=Parcels.Find(id);Missing(id);byte[] stored=World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey);
        var helper=new ParcelProtectionRepairService(World.Api,Parcels);Assert.False(helper.Handle(As(ordinary),[id]).Succeeded);
        string confirm=await Command(admin,"/parcel repair \"Owner's Test\"","/parcel repair confirm ");Assert.Equal(stored,World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey));Assert.Empty(World.Api.World.Claims.All);
        await ordinary.Say(confirm);var otherAdmin=await World.JoinPlayer("RepairOtherAdmin");await otherAdmin.Say(confirm);Assert.Empty(World.Api.World.Claims.All);await admin.Say(confirm);var claim=Native(id);Assert.True(claim.AllowTraverseEveryone);Assert.False(claim.AllowUseEveryone);Assert.Equal(World.Api.WorldManager.MapSizeY,claim.Areas.Single().MaxY);
        Assert.Equal(JsonSerializer.Serialize(before),JsonSerializer.Serialize(Parcels.Find(id)));var audit=Assert.Single(Parcels.ProtectionRepairHistory(As(admin),id));Assert.Equal(admin.Player.PlayerUID,audit.ActorUid);Assert.Equal(id,audit.ParcelId);
        Assert.Empty(Parcels.Snapshot().CompletedPurchaseTransactionIds);Assert.Empty(Parcels.Snapshot().CurrencyCredits);Assert.Equal(EnumWorldAccessResponse.LandClaimed,World.Api.World.Claims.TestAccess(ordinary.Player,new BlockPos(100,30,100),EnumBlockAccessFlags.Use));
        await admin.Say(confirm);Assert.Single(Parcels.ProtectionRepairHistory(As(admin),id));Assert.False(helper.Handle(As(admin),[id]).Succeeded);await Command(admin,"/parcel repairhistory "+id,audit.Id);await Command(admin,"/parcel info "+id,"Native protection: active");NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task RepairRejectsDraftsAlteredDuplicateAndOverlappingOrRenamedClaims()
    {
        string id=Register("Repair Conflict");var helper=new ParcelProtectionRepairService(World.Api,Parcels);var original=Native(id);
        Assert.False(helper.Handle(Admin,[id]).Succeeded);original.AllowUseEveryone=true;Assert.False(helper.Handle(Admin,[id]).Succeeded);original.AllowUseEveryone=false;
        var duplicate=original.Clone();World.Api.World.Claims.Add(duplicate);Assert.False(helper.Handle(Admin,[id]).Succeeded);World.Api.World.Claims.Remove(duplicate);
        original.Description="renamed native claim";Assert.False(helper.Handle(Admin,[id]).Succeeded);Assert.Same(original,Assert.Single(World.Api.World.Claims.All));World.Api.World.Claims.Remove(original);
        string token=Token(helper.Handle(Admin,[id]));var foreign=LandClaim.CreateClaim("Foreign owner",1);foreign.Description="Existing land";foreign.Areas.Add(new Cuboidi(100,0,100,102,World.Api.WorldManager.MapSizeY,102));World.Api.World.Claims.Add(foreign);
        Assert.False(helper.Handle(Admin,["confirm",token]).Succeeded);Assert.Same(foreign,Assert.Single(World.Api.World.Claims.All));Assert.Empty(Parcels.ProtectionRepairHistory(Admin,id));World.Api.World.Claims.Remove(foreign);
        Good(Parcels.Create("Draft Repair",0,"admin",out var draft));Assert.False(helper.Handle(Admin,[draft!.Id]).Succeeded);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task PreviewExpiresRechecksPrivilegesAndIsClearedOnDisconnect()
    {
        var admin=await World.JoinPlayer("RepairSession");string id=Register("Repair Session");Missing(id);var clock=DateTimeOffset.UtcNow;var helper=new ParcelProtectionRepairService(World.Api,Parcels,()=>clock);
        string token=Token(helper.Handle(As(admin),[id]));clock=clock.AddSeconds(61);Assert.False(helper.Handle(As(admin),["confirm",token]).Succeeded);
        token=Token(helper.Handle(As(admin),[id]));World.Api.Permissions.SetRole(admin.Player,"suplayer");World.Api.Permissions.RevokePrivilege(admin.Player.PlayerUID,Privilege.controlserver,false);World.Api.Permissions.DenyPrivilege(admin.Player.PlayerUID,Privilege.controlserver);Assert.False(helper.Handle(As(admin),["confirm",token]).Succeeded);
        var other=await World.JoinPlayer("RepairReconnect");string confirm=await Command(other,"/parcel repair "+id,"/parcel repair confirm ");await Disconnect(other);other=await World.JoinPlayer("RepairReconnect");await other.Say(confirm);Assert.Empty(World.Api.World.Claims.All);Assert.Empty(Parcels.ProtectionRepairHistory(Admin,id));NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task ChangingFactionLeadershipInvalidatesRepairAndCurrentRulesArePreserved()
    {
        var admin=await World.JoinPlayer("RepairRulesAdmin");var leader=await Ordinary("RepairLeader");var next=await Ordinary("RepairSuccessor");await Found(leader,"town","Repair Town");await Join(leader,next,"Repair Town");string id=Register("Repair Rules");
        string assignment=await Command(admin,"/parcel owner "+id+" faction \"Repair Town\"","/parcel owner confirm ");await admin.Say(assignment);Missing(id);
        var helper=new ParcelProtectionRepairService(World.Api,Parcels);string token=Token(helper.Handle(Admin,[id]));var bytes=World.Api.WorldManager.SaveGame.GetData("schreissimplefactions:factiondata");
        var world=JsonSerializer.Deserialize<FactionWorldData>(bytes)!;var f=world.Factions.Single();string old=f.LeaderUid;f.LeaderUid=next.Player.PlayerUID;f.RankData!.MemberRankIds[old]="officer";f.RankData.MemberRankIds[next.Player.PlayerUID]="leader";
        World.Api.WorldManager.SaveGame.StoreData("schreissimplefactions:factiondata",JsonSerializer.SerializeToUtf8Bytes(world));Factions.Load();Assert.True(Factions.IsLoaded);Assert.False(helper.Handle(Admin,["confirm",token]).Succeeded);Assert.Empty(World.Api.World.Claims.All);
        var before=Parcels.Find(id);token=Token(helper.Handle(Admin,[id]));Good(helper.Handle(Admin,["confirm",token]));Assert.Equal(next.Player.PlayerUID,Parcels.Find(id).NativeOwnerAccessUid);Assert.Contains(next.Player.PlayerUID,Native(id).PermittedPlayerUids.Keys);Assert.DoesNotContain(old,Native(id).PermittedPlayerUids.Keys);Assert.Equal(JsonSerializer.Serialize(before.OwnershipHistory),JsonSerializer.Serialize(Parcels.Find(id).OwnershipHistory));Assert.Equal(JsonSerializer.Serialize(before.PrivilegeRules),JsonSerializer.Serialize(Parcels.Find(id).PrivilegeRules));NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task NativeAddFailuresRestoreMissingStateAndUncertainCleanupQuarantinesRepair()
    {
        string id=Register("Repair Native Fault");Missing(id);var faulty=new FaultClaims(World.Api.World.Claims);var isolated=new ParcelService(World.Api,faulty,Factions);isolated.Load();using var isolatedAuthority=AttachAuthority(isolated);var helper=new ParcelProtectionRepairService(World.Api,isolated);
        foreach(int kind in new[]{0,1,2})
        {
            faulty.FailBefore=kind==0;faulty.FailAfter=kind==1;faulty.IgnoreAdd=kind==2;string token=Token(helper.Handle(Admin,[id]));var result=helper.Handle(Admin,["confirm",token]);Assert.False(result.Succeeded);Assert.False(result.RequiresRecovery,result.Message);Assert.Empty(World.Api.World.Claims.All);Assert.Empty(isolated.ProtectionRepairHistory(Admin,id));
        }
        faulty.FailBefore=faulty.IgnoreAdd=false;faulty.FailAfter=faulty.FailRemove=true;string quote=Token(helper.Handle(Admin,[id]));var uncertain=helper.Handle(Admin,["confirm",quote]);Assert.True(uncertain.RequiresRecovery,uncertain.Message);Assert.False(helper.Handle(Admin,[id]).Succeeded);faulty.FailRemove=false;World.Api.World.Claims.Remove(Native(id));NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task KnownRegisterFailuresRemoveRepairedClaimButUncertainWriteRetainsEvidence()
    {
        string id=Register("Repair Store Fault");Missing(id);var helper=new ParcelProtectionRepairService(World.Api,Parcels);byte[] original=World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey);
        foreach(bool before in new[]{true,false})
        {
            string token=Token(helper.Handle(Admin,[id]));using(new StoreFault(this,beforeWrite:before)){var r=helper.Handle(Admin,["confirm",token]);Assert.False(r.Succeeded);Assert.False(r.RequiresRecovery,r.Message);}Assert.Empty(World.Api.World.Claims.All);Assert.Equal(original,World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey));Assert.Empty(Parcels.ProtectionRepairHistory(Admin,id));
        }
        string uncertainToken=Token(helper.Handle(Admin,[id]));using(new StoreFault(this,restoreFails:true)){var r=helper.Handle(Admin,["confirm",uncertainToken]);Assert.True(r.RequiresRecovery,r.Message);}Native(id);Assert.Throws<RecoveryRequiredException>(()=>Parcels.Snapshot());Assert.False(helper.Handle(Admin,[id]).Succeeded);
        var accepted=JsonSerializer.Deserialize<ParcelWorldData>(World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey))!;Assert.Equal(uncertainToken,Assert.Single(accepted.ProtectionRepairs).Id);Parcels.Load();Good(Parcels.ReconcileProtection());Assert.Equal(uncertainToken,Assert.Single(Parcels.ProtectionRepairHistory(Admin,id)).Id);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task NativeCallbackCannotOverwriteAnUnrelatedCommittedParcelChange()
    {
        string id=Register("Repair Reentrant");Missing(id);var claims=new FaultClaims(World.Api.World.Claims);var isolated=new ParcelService(World.Api,claims,Factions);isolated.Load();using var isolatedAuthority=AttachAuthority(isolated);var helper=new ParcelProtectionRepairService(World.Api,isolated);
        claims.AfterAdd=()=>Good(isolated.Create("Concurrent Draft",0,"admin",out _));string token=Token(helper.Handle(Admin,[id]));var result=helper.Handle(Admin,["confirm",token]);Assert.False(result.Succeeded);Assert.False(result.RequiresRecovery,result.Message);Assert.Empty(World.Api.World.Claims.All);Assert.True(isolated.Find("Concurrent Draft").IsDraft);Assert.Empty(isolated.ProtectionRepairHistory(Admin,id));NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public Task ChangedGeometryInvalidatesPreviewWithoutRecreatingOldBoundaries()
    {
        string id = Register("Repair Geometry");
        var original = Native(id);
        Missing(id);
        var helper = new ParcelProtectionRepairService(World.Api, Parcels);
        string token = Token(helper.Handle(Admin, [id]));

        World.Api.World.Claims.Add(original);
        Good(Parcels.AddSubplot(id, ParcelSubplot.Between(102, 100, 102, 101), "test-admin"));
        Missing(id);
        var result = helper.Handle(Admin, ["confirm", token]);
        Assert.False(result.Succeeded);
        Assert.Contains("changed after preview", result.Message);
        Assert.Empty(World.Api.World.Claims.All);
        Assert.Empty(Parcels.ProtectionRepairHistory(Admin, id));

        token = Token(helper.Handle(Admin, [id]));
        Good(helper.Handle(Admin, ["confirm", token]));
        Assert.Equal(103, Native(id).Areas.Max(area => area.MaxX));
        NoEngineErrors();
        return Task.CompletedTask;
    }
}
