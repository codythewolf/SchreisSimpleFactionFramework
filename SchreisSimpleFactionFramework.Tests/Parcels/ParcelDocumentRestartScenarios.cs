using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;
public sealed class ParcelDocumentRestartSeed : IDisposable
{
    public static string SeedPath {get;}=Path.Combine(Path.GetDirectoryName(typeof(ParcelDocumentRestartSeed).Assembly.Location)!,"ParcelDocumentRestartSeeds");
    public ParcelDocumentRestartSeed()
    {
        Directory.CreateDirectory(SeedPath);Clear();Directory.CreateDirectory(Path.Combine(SeedPath,"ModConfig"));
        FixtureConfiguration.CopyDefaults(Path.Combine(Path.GetDirectoryName(typeof(ParcelDocumentRestartSeed).Assembly.Location)!,"Fixtures","ModConfig","factionframework.json"),Path.Combine(SeedPath,"ModConfig","factionframework.json"));
    }
    public void Dispose()=>Clear();
    private static void Clear()
    {
        string root=Path.GetFullPath(SeedPath)+Path.DirectorySeparatorChar;
        foreach(string file in Directory.EnumerateFiles(SeedPath,"*",SearchOption.AllDirectories))
        {if(!Path.GetFullPath(file).StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Unsafe seed path.");File.Delete(file);}
    }
}
[AtlasDataFiles("ParcelDocumentRestartSeeds")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer","SchreisSimpleFactionFramework.Tests")]
public sealed class ParcelDocumentRestartScenarios : StabilityScenarioBase,IClassFixture<ParcelDocumentRestartSeed>
{
    private FactionFrameworkModSystem Mod=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private static string parcelId="",documentJson="",ownerUid="";
    private static Caller CallerFor(ITestPlayer p)=>new(){Player=p.Player,Type=EnumCallerType.Player};
    private IEnumerable<ItemSlot> Slots(ITestPlayer p)=>new[]{GlobalConstants.hotBarInvClassName,GlobalConstants.backpackInvClassName}.SelectMany(n=>p.Player.InventoryManager.GetOwnInventory(n)).Where(s=>s!=null&&s is not ItemSlotBackpack);
    private ItemStack Copy(ITestPlayer p)=>Assert.Single(Slots(p),s=>!s.Empty&&s.Itemstack!.Attributes.HasAttribute(ParcelDocumentService.AttributeKey)).Itemstack!;
    [AtlasScenario(TimeoutMs=180000)]
    public async Task S01_SaveIssuedPhysicalDocumentAndParcel()
    {
        var admin=await World.JoinPlayer("DocRestAdmin");var owner=await Ordinary("DocRestOwner");ownerUid=owner.Player.PlayerUID;parcelId=Guid.NewGuid().ToString("N");Assert.True(Mod.Parcels!.Register(parcelId,"Document Restart",0,[ParcelSubplot.Between(100,100,101,101)],"test-admin").Succeeded);int start=admin.Client.ChatLines().Count();await admin.Say($"/parcel owner {parcelId} player DocRestOwner");await admin.Say(admin.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel owner confirm ",StringComparison.Ordinal)));var result=Mod.Documents!.Issue(CallerFor(owner),parcelId);Assert.True(result.Succeeded,result.Message);documentJson=Copy(owner).Attributes.GetString(ParcelDocumentService.AttributeKey);
        await Disconnect(admin,owner);await FlushNativeFiles();
        foreach(string part in new[]{"ModConfig","Playerdata"}){string source=World.Api.GetOrCreateDataPath(part);foreach(string file in Directory.EnumerateFiles(source,"*.json",SearchOption.AllDirectories)){string target=Path.Combine(ParcelDocumentRestartSeed.SeedPath,part,Path.GetRelativePath(source,file));Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target,true);}}
        NoEngineErrors();
    }
    [AtlasScenario(RestartWorld=true,TimeoutMs=180000)]
    public async Task S02_RestartPreservesDocumentInventoryAndCurrentReference()
    {
        Assert.Equal(ownerUid,Mod.Parcels!.Find(parcelId).OwnerId);var owner=await Ordinary("DocRestOwner");Assert.Equal(documentJson,Copy(owner).Attributes.GetString(ParcelDocumentService.AttributeKey));var copy=Copy(owner).Clone();owner.Player.InventoryManager.ActiveHotbarSlot.Itemstack=copy;owner.Player.InventoryManager.ActiveHotbarSlot.MarkDirty();Assert.Contains("current reference",Mod.Documents!.Inspect(CallerFor(owner)).Message);Assert.Equal(parcelId,Mod.Documents.Resolve(CallerFor(owner),"@held"));var result=Mod.Documents.Issue(CallerFor(owner),"@held");Assert.True(result.Succeeded,result.Message);Assert.Equal(2,Slots(owner).Count(s=>!s.Empty&&s.Itemstack!.Attributes.HasAttribute(ParcelDocumentService.AttributeKey)));NoEngineErrors();
    }
}

