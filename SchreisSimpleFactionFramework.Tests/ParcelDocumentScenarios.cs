using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;
[AtlasDataFiles("Fixtures/ModConfig", TargetPath="ModConfig")]
public sealed class ParcelDocumentScenarios : StabilityScenarioBase
{
    private FactionFrameworkModSystem Mod=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private ParcelService Parcels=>Mod.Parcels!;
    private ParcelDocumentService Documents=>Mod.Documents!;
    private static Caller CallerFor(ITestPlayer p)=>new(){Player=p.Player,Type=EnumCallerType.Player};
    private static void Good(FactionOperationResult r)=>Assert.True(r.Succeeded,r.Message);
    private IEnumerable<ItemSlot> Slots(ITestPlayer p)=>new[]{GlobalConstants.hotBarInvClassName,GlobalConstants.backpackInvClassName}.SelectMany(n=>p.Player.InventoryManager.GetOwnInventory(n)).Where(s=>s!=null&&s is not ItemSlotBackpack);
    private ItemStack[] Copies(ITestPlayer p)=>Slots(p).Where(s=>!s.Empty&&s.Itemstack!.Attributes.HasAttribute(ParcelDocumentService.AttributeKey)).Select(s=>s.Itemstack!.Clone()).ToArray();
    private static void Hold(ITestPlayer p,ItemStack stack){p.Player.InventoryManager.ActiveHotbarSlot.Itemstack=stack.Clone();p.Player.InventoryManager.ActiveHotbarSlot.MarkDirty();}
    private string Register(string name="Document Estate",int x=100){string id=Guid.NewGuid().ToString("N");Good(Parcels.Register(id,name,0,[ParcelSubplot.Between(x,100,x+1,101)],"test-admin"));return id;}
    private async Task Assign(ITestPlayer admin,string id,string target)
    {int start=admin.Client.ChatLines().Count();await admin.Say($"/parcel owner {id} {target}");await admin.Say(admin.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel owner confirm ",StringComparison.Ordinal)));}
    private async Task<string> Personal(ITestPlayer admin,ITestPlayer owner){string id=Register();await Assign(admin,id,"player "+owner.Player.PlayerName);return id;}
    private static string Token(FactionOperationResult r,string prefix){Good(r);return r.Message.Split('\n').Single(s=>s.StartsWith(prefix,StringComparison.Ordinal)).Split(' ')[^1];}

    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task CopiesArePublicReferencesAndPossessionNeverGrantsAuthority()
    {
        var admin=await World.JoinPlayer("DocAdmin");var owner=await Ordinary("DocOwner");var stranger=await Ordinary("DocStranger");string id=await Personal(admin,owner);string before=JsonSerializer.Serialize(Parcels.Find(id));
        await owner.Say("/parcel document issue \"Document Estate\"");await owner.Say($"/parcel document issue {id}");var copies=Copies(owner);Assert.Equal(2,copies.Length);Assert.NotEqual(copies[0].Attributes.GetString(ParcelDocumentService.AttributeKey),copies[1].Attributes.GetString(ParcelDocumentService.AttributeKey));Assert.Equal(before,JsonSerializer.Serialize(Parcels.Find(id)));
        Hold(stranger,copies[0]);Assert.Contains("current reference",Documents.Inspect(CallerFor(stranger)).Message);int start=stranger.Client.ChatLines().Count();await stranger.Say("/parcel document inspect");await stranger.Say("/parcel info @held");Assert.Contains(stranger.Client.ChatLines().Skip(start),s=>s.Contains("ID="+id));await stranger.Say("/parcel rename @held Stolen");await stranger.Say("/parcel rules @held set me player DocStranger build");Assert.Equal(before,JsonSerializer.Serialize(Parcels.Find(id)));Assert.False(Documents.Issue(CallerFor(stranger),"@held").Succeeded);
        stranger.Player.WorldData.CurrentGameMode=EnumGameMode.Survival;Assert.Equal(EnumWorldAccessResponse.LandClaimed,World.Api.World.Claims.TestAccess(stranger.Player,new BlockPos(100,60,100,0),EnumBlockAccessFlags.BuildOrBreak));Good(Documents.Issue(CallerFor(admin),id));NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task DelegationRequiresDirectMembershipAndCurrentExactOrMinimumRankGrant()
    {
        var admin=await World.JoinPlayer("DocRankAdmin");var leader=await Ordinary("DocLeader");var member=await Ordinary("DocMember");await Found(leader,"province","Doc Province");await Found(leader,"town","Doc Town","Doc Province");await Join(leader,member,"Doc Town");
        await leader.Say("/faction parcelpolicy \"Doc Province\" create Clerks");await leader.Say("/faction parcelpolicy \"Doc Province\" set Clerks clerk exactrank member unset IssueDocuments");await leader.Say("/faction parcelpolicy \"Doc Province\" default Clerks");string id=Register();await Assign(admin,id,"faction \"Doc Province\"");Assert.Equal(ParcelManagementPermission.IssueDocuments,Assert.Single(Assert.Single(Parcels.Find(id).PrivilegeRules).Management));Assert.False(Documents.Issue(CallerFor(member),id).Succeeded);
        await Join(leader,member,"Doc Province");Good(Documents.Issue(CallerFor(member),id));await leader.Say($"/parcel rules {id} remove clerk");Assert.False(Documents.Issue(CallerFor(member),id).Succeeded);await leader.Say($"/parcel rules {id} set clerk minrank 100 unset IssueDocuments");Good(Documents.Issue(CallerFor(member),id));await member.Say("/faction leave \"Doc Province\"");Assert.False(Documents.Issue(CallerFor(member),id).Succeeded);Good(Documents.Issue(CallerFor(leader),id));NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task TransfersAwayAndBackStayOutdatedAndReleaseNeverResolvesAReusedName()
    {
        var admin=await World.JoinPlayer("DocChangeAdmin");var owner=await Ordinary("DocChangeOwner");var other=await Ordinary("DocOther");string id=await Personal(admin,owner);Good(Documents.Issue(CallerFor(owner),id));var copy=Assert.Single(Copies(owner));Hold(owner,copy);await Assign(admin,id,"player DocOther");Assert.Contains("outdated reference",Documents.Inspect(CallerFor(owner)).Message);Assert.False(Documents.Issue(CallerFor(owner),"@held").Succeeded);await Assign(admin,id,"player DocChangeOwner");Assert.Contains("outdated reference",Documents.Inspect(CallerFor(owner)).Message);Assert.Equal(id,Documents.Resolve(CallerFor(owner),"@held"));
        string token=Token(Mod.Boundaries!.ReleaseAll(CallerFor(owner),[id]),"/parcel releaseall confirm ");Good(Mod.Boundaries.ReleaseAll(CallerFor(owner),["confirm",token]));string replacement=Register();Assert.NotEqual(id,replacement);Assert.Contains("no longer registered",Documents.Inspect(CallerFor(owner)).Message);Assert.Throws<InvalidOperationException>(()=>Documents.Resolve(CallerFor(owner),"@held"));Assert.False(Documents.Issue(CallerFor(owner),"@held").Succeeded);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task MalformedForeignAndOrdinaryParchmentCannotResolveOrIssueCopies()
    {
        var admin=await World.JoinPlayer("DocBadAdmin");var owner=await Ordinary("DocBadOwner");string id=await Personal(admin,owner);Good(Documents.Issue(CallerFor(owner),id));var original=Assert.Single(Copies(owner));var bad=original.Clone();bad.Attributes.SetString(ParcelDocumentService.AttributeKey,"{");Hold(owner,bad);Assert.False(Documents.Inspect(CallerFor(owner)).Succeeded);Assert.Throws<JsonException>(()=>Documents.Resolve(CallerFor(owner),"@held"));
        var metadata=JsonSerializer.Deserialize<ParcelDocumentReference>(original.Attributes.GetString(ParcelDocumentService.AttributeKey))!;metadata.WorldId=new string('0',64);bad=original.Clone();bad.Attributes.SetString(ParcelDocumentService.AttributeKey,JsonSerializer.Serialize(metadata));Hold(owner,bad);Assert.Contains("another world",Documents.Inspect(CallerFor(owner)).Message);Assert.False(Documents.Issue(CallerFor(owner),"@held").Succeeded);
        metadata.Version=2;metadata.WorldId=JsonSerializer.Deserialize<ParcelDocumentReference>(original.Attributes.GetString(ParcelDocumentService.AttributeKey))!.WorldId;bad.Attributes.SetString(ParcelDocumentService.AttributeKey,JsonSerializer.Serialize(metadata));Hold(owner,bad);Assert.False(Documents.Inspect(CallerFor(owner)).Succeeded);Hold(owner,new ItemStack(World.Api.World.GetItem(new AssetLocation("game:paper-parchment")),1));Assert.False(Documents.Inspect(CallerFor(owner)).Succeeded);Assert.False(Documents.Issue(new Caller{Type=EnumCallerType.Console},id).Succeeded);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task FullInventoryRejectsWithoutChangesAndOnlyAdminsIssueUnownedRegisteredParcels()
    {
        var admin=await World.JoinPlayer("DocRoomAdmin");var owner=await Ordinary("DocRoomOwner");string id=await Personal(admin,owner);foreach(var slot in Slots(owner)){slot.Itemstack=new ItemStack(World.Api.World.GetItem(new AssetLocation("game:ingot-copper")),64);slot.MarkDirty();}var before=Slots(owner).Select(s=>CurrencyInventoryPlan.Encode(s.Itemstack)).ToArray();Assert.False(Documents.Issue(CallerFor(owner),id).Succeeded);Assert.Equal(before,Slots(owner).Select(s=>CurrencyInventoryPlan.Encode(s.Itemstack)).ToArray());Assert.Empty(Copies(owner));owner.Player.InventoryManager.ActiveHotbarSlot.Itemstack=null;Good(Documents.Issue(CallerFor(owner),id));
        string unowned=Register("Unowned Record",110);Good(Documents.Issue(CallerFor(admin),unowned));Assert.False(Documents.Issue(CallerFor(owner),unowned).Succeeded);Good(Parcels.Create("Draft",0,admin.Player.PlayerUID,out var draft));Assert.False(Documents.Issue(CallerFor(admin),draft!.Id).Succeeded);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task RenameAndBoundaryChangesOutdateCopiesButAccessRulesDoNot()
    {
        var admin=await World.JoinPlayer("DocShapeAdmin");var owner=await Ordinary("DocShapeOwner");string id=await Personal(admin,owner);Good(Documents.Issue(CallerFor(owner),id));var copy=Assert.Single(Copies(owner));Hold(owner,copy);Good(Parcels.ParcelRulesCommand(CallerFor(owner),id,["set","visitor","player","DocShapeAdmin","use"]));Assert.Contains("current reference",Documents.Inspect(CallerFor(owner)).Message);await owner.Say("/parcel rename @held Renamed");Assert.Equal("Renamed",Parcels.Find(id).Name);Assert.Contains("outdated reference",Documents.Inspect(CallerFor(owner)).Message);Good(Documents.Issue(CallerFor(owner),id));var newest=Copies(owner).Single(c=>c.Attributes.GetString(ParcelDocumentService.AttributeKey)!=copy.Attributes.GetString(ParcelDocumentService.AttributeKey));Hold(owner,newest);Good(Parcels.AddSubplot(id,ParcelSubplot.Between(102,100,103,101),"test-admin"));Assert.Contains("outdated reference",Documents.Inspect(CallerFor(owner)).Message);NoEngineErrors();
    }
}

