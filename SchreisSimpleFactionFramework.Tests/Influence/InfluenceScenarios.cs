using System.Text.Json;
using HarmonyLib;
using Vintagestory.Server;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Xunit;
namespace SchreisSimpleFactionFramework.Tests;
[AtlasDataFiles("Fixtures/ModConfig",TargetPath="ModConfig")]
public sealed partial class InfluenceScenarios : StabilityScenarioBase
{
    private FactionFrameworkModSystem Mod=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private InfluenceService Soi=>Mod.Influence!;
    private static Caller Admin=>new(){Type=EnumCallerType.Console,CallerPrivileges=[Privilege.controlserver]};
    private static Caller As(ITestPlayer p)=>new(){Type=EnumCallerType.Player,Player=p.Player};
    private static void Good(FactionOperationResult r)=>Assert.True(r.Succeeded,r.Message);
    private InfluenceWorldData Data=>Soi.Inspect(Admin);
    private static string Token(FactionOperationResult r){Good(r);return r.Message.Split('\n').Single(s=>s.StartsWith("/faction soi ",StringComparison.Ordinal)).Split(' ')[^1];}
    private string Preview(ITestPlayer p,string faction,params string[] args)=>Token(Soi.Handle(As(p),faction,args));
    private void Commit(ITestPlayer p,string faction,string token)=>Good(Soi.Handle(As(p),faction,["confirm",token]));
    private void Configure(InfluenceSettings settings,string type="town")
    {var cfg=World.Api.LoadModConfig<FactionConfig>("factionframework.json");cfg.Types[type].Influence=settings;World.Api.StoreModConfig(cfg,"factionframework.json");Assert.True(Mod.FactionTypes!.Load());}
    private void Hold(ITestPlayer p,string code,int count){var slot=p.Player.InventoryManager.ActiveHotbarSlot;slot.Itemstack=count==0?null:new ItemStack(World.Api.World.GetItem(new AssetLocation(code)),count);slot.MarkDirty();}
    internal sealed class SelectedMarker : IDisposable
    {
        private readonly Harmony harmony=new("factionframework.influence-test-selection");
        public static readonly Dictionary<string,BlockSelection> Selections=new();
        public SelectedMarker(){Selections.Clear();harmony.Patch(typeof(ServerPlayer).GetProperty("CurrentBlockSelection")!.GetMethod!,postfix:new HarmonyMethod(typeof(SelectedMarker).GetMethod(nameof(Selected))!));}
        public static void Selected(ServerPlayer __instance,ref BlockSelection __result){if(Selections.TryGetValue(__instance.PlayerUID,out var selected))__result=selected;}
        public void Dispose(){Selections.Clear();harmony.UnpatchAll(harmony.Id);}
    }
    private InfluenceMarker Place(ITestPlayer p,int x=100,int z=100,int y=10,BlockFacing? wall=null,string? blockCode=null)
    {
        int originX=x-100+(int)World.Api.World.DefaultSpawnPosition.X,originZ=z-100+(int)World.Api.World.DefaultSpawnPosition.Z;var support=new BlockPos(originX,y,originZ);var stone=World.Api.World.GetBlock(new AssetLocation("game:rock-granite"));Assert.NotNull(stone);World.Api.World.BlockAccessor.SetBlock(stone.BlockId,support);
        var outward=wall??BlockFacing.UP;var marker=support.AddCopy(outward);World.Api.World.BlockAccessor.SetBlock(0,marker);var block=World.Api.World.GetBlock(new AssetLocation(blockCode??"game:sign-ground-north"));Assert.NotNull(block);
        p.Player.Entity.Pos.X=originX+2.5;p.Player.Entity.Pos.Y=y;p.Player.Entity.Pos.Z=originZ+2.5;
        string error="";Assert.True(block.TryPlaceBlock(World.Api.World,p.Player,new ItemStack(block),new(){Position=marker,Face=outward,DidOffset=true,HitPosition=new(.5,.5,.5)},ref error),error);
        p.Player.Entity.BlockSelection=new(){Position=marker,Face=outward,Block=World.Api.World.BlockAccessor.GetBlock(marker),HitPosition=new(.5,.5,.5)};
        SelectedMarker.Selections[p.Player.PlayerUID]=p.Player.Entity.BlockSelection;return InfluenceMarker.Resolve(World.Api,p.Player,new InfluenceSettings());
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task FoundationsUseSupportingOriginAndOwnedCountEvenWhenDisabled()
    {
        using var selection=new SelectedMarker();var p=await Ordinary("SoiFounder");await Found(p,"town","Influence Town");Hold(p,"game:gear-rusty",10);var marker=Place(p);string token=Preview(p,"Influence Town","found","First");Assert.Empty(Data.Records);Assert.Equal(10,p.Player.InventoryManager.ActiveHotbarSlot.StackSize);Commit(p,"Influence Town",token);var first=Assert.Single(Data.Records);Assert.Equal(marker.X,first.X);Assert.Equal(marker.Z,first.Z);Assert.Equal(9,p.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        World.Api.World.BlockAccessor.SetBlock(0,new BlockPos(marker.MarkerX,marker.MarkerY,marker.MarkerZ));World.Api.World.BlockAccessor.SetBlock(0,new BlockPos(marker.X,marker.Y,marker.Z));Assert.Single(Data.Records);
        Commit(p,"Influence Town",Preview(p,"Influence Town","disable",first.Id));Assert.False(Data.Records.Single().Active);Place(p,120);Commit(p,"Influence Town",Preview(p,"Influence Town","found"));Assert.Equal(7,p.Player.InventoryManager.ActiveHotbarSlot.StackSize);Assert.Equal(2,Data.Records.Count);
        Commit(p,"Influence Town",Preview(p,"Influence Town","activate",first.Id));Assert.Equal(first.FoundedSequence,Data.Records.Single(r=>r.Id==first.Id).FoundedSequence);Place(p,100,y:20);Assert.False(Soi.Handle(As(p),"Influence Town",["found"]).Succeeded);Good(Soi.Handle(As(p),"Influence Town",["confirm",token]));Assert.Equal(7,p.Player.InventoryManager.ActiveHotbarSlot.StackSize);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task NativeWallPlacementResolvesActualSupportForAllOrientationsAndPlaques()
    {
        using var selection=new SelectedMarker();var p=await Ordinary("SoiWall");int x=100;
        foreach(var direction in BlockFacing.HORIZONTALS){var marker=Place(p,x,100,10,direction);Assert.Equal((int)World.Api.World.DefaultSpawnPosition.X+x-100,marker.X);Assert.Equal((int)World.Api.World.DefaultSpawnPosition.Z,marker.Z);x+=5;}
        var plaque=Place(p,140,100,10,BlockFacing.EAST,"game:plaque-fancy-copper-wall-north");Assert.Equal((int)World.Api.World.DefaultSpawnPosition.X+40,plaque.X);Assert.Equal((int)World.Api.World.DefaultSpawnPosition.Z,plaque.Z);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task PermissionAliasIsDirectAndPublicInspectionDoesNotRevealManagementData()
    {
        using var selection=new SelectedMarker();var leader=await Ordinary("SoiLeader");var member=await Ordinary("SoiOfficer");var stranger=await Ordinary("SoiStranger");await Found(leader,"town","Private Town");await Join(leader,member,"Private Town");Hold(member,"game:gear-rusty",10);Place(member);Assert.False(Soi.Handle(As(member),"Private Town",["found"]).Succeeded);
        await leader.Say("/faction setrank \"Private Town\" SoiOfficer officer");await leader.Say("/faction rank \"Private Town\" permission officer manageSOI true");Commit(member,"Private Town",Preview(member,"Private Town","found"));string id=Data.Records.Single().Id;
        Assert.False(Soi.Handle(As(stranger),"Private Town",["config"]).Succeeded);Assert.Contains("O=0: 1; O=1: 2; O=2: 3",Soi.Handle(As(member),"Private Town",["config"]).Message);Good(Soi.Handle(As(stranger),"Private Town",["info",id]));Assert.DoesNotContain("State reason",Soi.Handle(As(stranger),"Private Town",["info",id]).Message);Assert.Contains("State reason",Soi.Handle(As(member),"Private Town",["info",id]).Message);Assert.False(Soi.Handle(As(member),"Private Town",["grants"]).Succeeded);Assert.False(Soi.Handle(As(member),"Private Town",["history"]).Succeeded);await leader.Say("/faction rank \"Private Town\" permission officer ReadAudit true");Assert.Contains("found",Soi.Handle(As(member),"Private Town",["history"]).Message);Assert.False(Soi.Handle(As(stranger),"Private Town",["history"]).Succeeded);
        string token=Preview(member,"Private Town","disable",id);await leader.Say("/faction rank \"Private Town\" permission officer DisableSoI false");Assert.False(Soi.Handle(As(member),"Private Town",["confirm",token]).Succeeded);Assert.True(Data.Records.Single().Active);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task LegacyAgeTracksOnceAndMissingNewRegisterPreservesBytes()
    {
        var p=await Ordinary("SoiAge");await Found(p,"town","Age Town");Assert.Equal("founded",Find("Age Town")!.Age!.Source);string key="schreissimplefactions:factiondata";var node=JsonSerializer.SerializeToNode(JsonSerializer.Deserialize<FactionWorldData>(World.Api.WorldManager.SaveGame.GetData(key)))!;node["SchemaVersion"]=7;node.AsObject().Remove("Territory");node.AsObject().Remove("Influence");foreach(var f in node["Factions"]!.AsArray())f!.AsObject().Remove("Age");byte[] old=JsonSerializer.SerializeToUtf8Bytes(node);World.Api.WorldManager.SaveGame.StoreData(key,old);Mod.Factions!.Load();Assert.True(Mod.Factions.IsLoaded,Mod.Factions.LoadError);Assert.Equal(old,World.Api.WorldManager.SaveGame.GetData(key+":backup-v7"));var age=Find("Age Town")!.Age!;Assert.Equal("tracked",age.Source);Mod.Factions.Load();Assert.Equal(age.SinceGameDays,Find("Age Town")!.Age!.SinceGameDays);Good(Soi.Handle(Admin,"Age Town",["age","0","Verified test date"]));Assert.Equal("corrected",Find("Age Town")!.Age!.Source);NoEngineErrors();
    }
}
