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
[AtlasDataFiles("Fixtures/ModConfig",TargetPath="ModConfig")]
public sealed class ParcelGiftScenarios : StabilityScenarioBase
{
    private FactionFrameworkModSystem Mod=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private ParcelService Parcels=>Mod.Parcels!;
    private CurrencyService Currency=>Mod.Currencies!;
    private IEnumerable<ItemSlot> Slots(ITestPlayer p)=>new[]{GlobalConstants.hotBarInvClassName,GlobalConstants.backpackInvClassName}.SelectMany(n=>p.Player.InventoryManager.GetOwnInventory(n)).Where(s=>s!=null&&s is not ItemSlotBackpack);
    private long Balance(ITestPlayer p)=>Currency.Resolve("coins").Items.Sum(d=>Slots(p).Where(s=>!s.Empty&&CurrencyService.Matches(d,s.Itemstack)).Sum(s=>(long)s.StackSize*d.BaseUnits!.Value));
    private void Wallet(ITestPlayer p,int gold=1,int copper=0,int tokens=1)
    {
        var slots=Slots(p).ToArray();foreach(var slot in slots){slot.Itemstack=null;slot.MarkDirty();}
        foreach(var row in new[]{("game:gear-temporal",gold),("game:gear-rusty",copper),("game:ingot-copper",tokens)}.Where(r=>r.Item2>0).Select((r,i)=>(Row:r,Index:i)))
        {slots[row.Index].Itemstack=new ItemStack(World.Api.World.GetItem(new AssetLocation(row.Row.Item1)),row.Row.Item2);slots[row.Index].MarkDirty();}
    }
    private async Task<ITestPlayer> Configure(long fixedFee=3,long perBlock=2,bool token=true)
    {
        var admin=await World.JoinPlayer("BoundAdmin");
        var result=Currency.Edit(c=>c.Currencies["coins"]=new() {DisplayName="Crowns",Enabled=true,BaseUnitName="crown",BaseUnitPluralName="crowns",Items=[
            new(){Id="1",DisplayName="Copper Coin",PluralDisplayName="Copper Coins",ItemCode="game:gear-rusty",BaseUnits=1},
            new(){Id="3",DisplayName="Gold Coin",PluralDisplayName="Gold Coins",ItemCode="game:gear-temporal",BaseUnits=20}]});Assert.True(result.Succeeded,result.Message);
        await admin.Say($"/parcel wilderness fees coins {fixedFee} {perBlock}");
        if(token)await admin.Say("/parcel wilderness requirement game:ingot-copper 1 consume");
        await admin.Say("/parcel wilderness enable true");Assert.True(Mod.Wilderness!.Snapshot().Enabled);return admin;
    }
    private static void Move(ITestPlayer p,int x,int z){p.Player.Entity.Pos.X=x+0.5;p.Player.Entity.Pos.Z=z+0.5;}
    private ParcelBoundaryService Boundaries=>Mod.Boundaries!;
    private static Caller CallerFor(ITestPlayer p)=>new(){Player=p.Player,Type=EnumCallerType.Player};
    private static void Good(FactionOperationResult r)=>Assert.True(r.Succeeded,r.Message);
    private static string Token(FactionOperationResult r,string prefix)
    {Good(r);return r.Message.Split('\n').Single(s=>s.StartsWith(prefix,StringComparison.Ordinal)).Split(' ')[^1];}
    private async Task<string> Owned(ITestPlayer admin,ITestPlayer owner,params ParcelSubplot[] plots)
    {
        string id=Guid.NewGuid().ToString("N");Good(Parcels.Register(id,"Boundary Land",0,plots,"test-admin"));
        int start=admin.Client.ChatLines().Count();await admin.Say($"/parcel owner {id} player {owner.Player.PlayerName}");
        await admin.Say(admin.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel owner confirm ",StringComparison.Ordinal)));
        Assert.Equal(owner.Player.PlayerUID,Parcels.Find(id).OwnerId);return id;
    }
    private void Add(ITestPlayer p,ParcelBoundaryService service,int x1,int z1,int x2,int z2)
    {var c=CallerFor(p);Move(p,x1,z1);Good(service.Expand(c,["start"]));Move(p,x2,z2);Good(service.Expand(c,["end"]));Good(service.Expand(c,["add"]));}
    private void Fees(ITestPlayer admin,long fixedFee=3,long perBlock=2,bool token=true)
    {var c=CallerFor(admin);Good(Boundaries.Configure(c,["fees","coins",fixedFee.ToString(),perBlock.ToString()]));if(token)Good(Boundaries.Configure(c,["requirement","game:ingot-copper","1","consume"]));Good(Boundaries.Configure(c,["enable","true"]));}





    private ParcelGiftService Gifts=>Mod.Gifts!;
    private string Register(string name,int x=100)=>RegisterPlots(name,ParcelSubplot.Between(x,100,x+1,101));
    private string RegisterPlots(string name,params ParcelSubplot[] plots){string id=Guid.NewGuid().ToString("N");Good(Parcels.Register(id,name,0,plots,"test-admin"));return id;}
    private async Task Assign(ITestPlayer admin,string id,string target){int start=admin.Client.ChatLines().Count();await admin.Say($"/parcel owner {id} {target}");await admin.Say(admin.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel owner confirm ",StringComparison.Ordinal)));}
    private async Task<string> Personal(ITestPlayer admin,ITestPlayer owner,string name="Gift Estate",int x=100){string id=Register(name,x);await Assign(admin,id,"player "+owner.Player.PlayerName);return id;}
    private static string OfferId(FactionOperationResult result){Good(result);return result.Message.Split('\n').Single(s=>s.StartsWith("Gift offer ID: ",StringComparison.Ordinal)).Split(' ')[^1];}
    private string Offer(ITestPlayer giver,string id,string kind,string recipient,ParcelGiftService? service=null)=>OfferId((service??Gifts).Handle(CallerFor(giver),[id,kind,recipient]));
    private LandClaim Native(string id)=>Assert.Single(World.Api.World.Claims.All,c=>c.Description==ParcelNativeProtection.Marker(id));
    private void Scope(ITestPlayer p,int x,ParcelInteractionScope scope)
    {p.Player.WorldData.CurrentGameMode=EnumGameMode.Survival;foreach(var pair in new[]{(EnumBlockAccessFlags.Use,ParcelInteractionScope.Use),(EnumBlockAccessFlags.BuildOrBreak,ParcelInteractionScope.Build)})Assert.Equal(scope>=pair.Item2?EnumWorldAccessResponse.Granted:EnumWorldAccessResponse.LandClaimed,World.Api.World.Claims.TestAccess(p.Player,new BlockPos(x,60,100,0),pair.Item1));}
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task PersonalGiftNeedsRecipientConsentAndClearsOldRightsWithoutPayment()
    {
        var admin=await Configure();var giver=await Ordinary("GiftGiver");var recipient=await Ordinary("GiftReceiver");var guest=await Ordinary("GiftGuest");Wallet(giver);string id=await Personal(admin,giver);await giver.Say($"/parcel rules {id} set guest player GiftGuest build");var before=Parcels.Find(id);
        int start=giver.Client.ChatLines().Count();await giver.Say("/parcel gift \"Gift Estate\" player GiftReceiver");string offer=giver.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("Gift offer ID: ",StringComparison.Ordinal)).Split(' ')[^1];Assert.Equal(giver.Player.PlayerUID,Parcels.Find(id).OwnerId);Scope(guest,100,ParcelInteractionScope.Build);
        Assert.False(Gifts.Handle(CallerFor(guest),["accept",offer]).Succeeded);Assert.False(Gifts.Handle(CallerFor(guest),["cancel",offer]).Succeeded);Assert.False(Gifts.Handle(CallerFor(admin),["accept",offer]).Succeeded);Good(Gifts.Handle(CallerFor(recipient),["info",offer]));await recipient.Say("/parcel gift accept "+offer);
        var after=Parcels.Find(id);Assert.Equal(recipient.Player.PlayerUID,after.OwnerId);Assert.Equal(before.CreatedGameTotalDays,after.CreatedGameTotalDays);Assert.Equal(before.Area,after.Area);Assert.Equal(before.Subplots.Select(s=>s.Id),after.Subplots.Select(s=>s.Id));Assert.Empty(after.PrivilegeRules);Assert.Null(after.LastAppliedPolicyId);Assert.Equal(before.OwnershipHistory.Count+1,after.OwnershipHistory.Count);
        var history=after.OwnershipHistory[^1];Assert.Equal(offer,history.Gift!.OfferId);Assert.Equal(giver.Player.PlayerUID,history.Gift.GiverUid);Assert.Equal(recipient.Player.PlayerUID,history.ActorUid);Assert.Equal(recipient.Player.PlayerUID,Assert.Single(Native(id).PermittedPlayerUids).Key);
        Scope(giver,100,ParcelInteractionScope.None);Scope(guest,100,ParcelInteractionScope.None);Scope(recipient,100,ParcelInteractionScope.Build);Assert.False(Gifts.Handle(CallerFor(recipient),["accept",offer]).Succeeded);Assert.Equal(after.OwnershipHistory.Count,Parcels.Find(id).OwnershipHistory.Count);Assert.Equal(20,Balance(giver));Assert.Empty(Currency.Journal.Transactions);
        int priorMessages = recipient.Client.ChatLines().Count();
        await recipient.Say($"/parcel history {id}");
        string reply = string.Join("\n", recipient.Client.ChatLines().Skip(priorMessages));
        Assert.Contains($"Gift: {offer} | Offered by: {giver.Player.PlayerName}", reply);
        Assert.Contains($"Owner: player: {recipient.Player.PlayerName}", reply);
        Assert.DoesNotContain(giver.Player.PlayerUID, reply);
        Assert.DoesNotContain(recipient.Player.PlayerUID, reply);
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task FactionGiftsRequireLeadersApplyIndependentDefaultAndResetAgainForPlayerRecipients()
    {
        var admin=await Configure();var source=await Ordinary("GiftSourceLead");var target=await Ordinary("GiftTargetLead");var member=await Ordinary("GiftMember");var citizen=await Ordinary("GiftCitizen");await Found(source,"province","Gift Source");await Found(target,"town","Gift Destination");await Join(source,member,"Gift Source");await Join(target,citizen,"Gift Destination");string id=Register("Communal");await Assign(admin,id,"faction \"Gift Source\"");
        await source.Say($"/parcel rules {id} set staff exactrank member build {string.Join(',',Enum.GetNames<ParcelManagementPermission>())}");Assert.False(Gifts.Handle(CallerFor(member),[id,"player","GiftMember"]).Succeeded);
        await target.Say("/faction parcelpolicy \"Gift Destination\" create Citizens");await target.Say("/faction parcelpolicy \"Gift Destination\" set Citizens members exactrank member use");await target.Say("/faction parcelpolicy \"Gift Destination\" default Citizens");var offered=Gifts.Handle(CallerFor(source),[id,"faction","Gift Destination"]);string offer=OfferId(offered);Assert.DoesNotContain("Citizens",offered.Message);Assert.DoesNotContain("Citizens",Gifts.Handle(CallerFor(source),["info",offer]).Message);Assert.Contains("Citizens",Gifts.Handle(CallerFor(target),["info",offer]).Message);Assert.Contains("Citizens",Gifts.Handle(CallerFor(admin),["info",offer]).Message);Assert.False(Gifts.Handle(CallerFor(citizen),["accept",offer]).Succeeded);Good(Gifts.Handle(CallerFor(target),["accept",offer]));Assert.DoesNotContain(source.Client.ChatLines(),s=>s.Contains("Citizens"));
        var parcel=Parcels.Find(id);Assert.Equal(Find("Gift Destination")!.Id,parcel.OwnerId);Assert.Equal(Find("Gift Destination")!.DefaultParcelPolicyId,parcel.LastAppliedPolicyId);Assert.Empty(Assert.Single(parcel.PrivilegeRules).Management);Assert.Equal(target.Player.PlayerUID,parcel.OwnershipHistory[^1].ActorUid);Scope(citizen,100,ParcelInteractionScope.Use);Scope(member,100,ParcelInteractionScope.None);Scope(source,100,ParcelInteractionScope.None);
        await target.Say("/faction parcelpolicy \"Gift Destination\" set Citizens members exactrank member build");Scope(citizen,100,ParcelInteractionScope.Use);
        offer=Offer(target,id,"player","GiftSourceLead");Good(Gifts.Handle(CallerFor(source),["accept",offer]));Assert.Equal(source.Player.PlayerUID,Parcels.Find(id).OwnerId);Assert.Empty(Parcels.Find(id).PrivilegeRules);Assert.Null(Parcels.Find(id).LastAppliedPolicyId);Scope(citizen,100,ParcelInteractionScope.None);Scope(source,100,ParcelInteractionScope.Build);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task SingleAccountCanConsentForOwnFactionAndInvalidRecipientsOrUnownedLandReject()
    {
        var admin=await Configure();var owner=await Ordinary("GiftSolo");await Found(owner,"town","Solo Faction");string id=await Personal(admin,owner);var c=CallerFor(owner);
        foreach(var args in new[]{new[]{id,"player","GiftSolo"},new[]{id,"player","MissingPlayer"},new[]{id,"faction","Missing Faction"},new[]{id,"unowned","none"}})Assert.False(Gifts.Handle(c,args).Succeeded);
        Assert.False(Gifts.Handle(CallerFor(admin),[id,"player","GiftSolo"]).Succeeded);string offer=Offer(owner,id,"faction","Solo Faction");Assert.Equal("player",Parcels.Find(id).OwnerKind);Good(Gifts.Handle(c,["accept",offer]));var parcel=Parcels.Find(id);Assert.Equal(Find("Solo Faction")!.Id,parcel.OwnerId);Assert.Null(parcel.LastAppliedPolicyId);Assert.Empty(parcel.PrivilegeRules);Assert.Equal(owner.Player.PlayerUID,Assert.Single(Native(id).PermittedPlayerUids).Key);Assert.False(Gifts.Handle(c,[id,"faction","Solo Faction"]).Succeeded);
        string unowned=Register("Unowned",110);Assert.False(Gifts.Handle(CallerFor(admin),[unowned,"player","GiftSolo"]).Succeeded);Good(Parcels.Create("Draft",0,admin.Player.PlayerUID,out var draft));Assert.False(Gifts.Handle(CallerFor(admin),[draft!.Id,"player","GiftSolo"]).Succeeded);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task CancelDeclineReplacementExpiryAndVisibilityNeverTransferOwnership()
    {
        var admin=await Configure();var giver=await Ordinary("GiftLifeGiver");var recipient=await Ordinary("GiftLifeRecv");var other=await Ordinary("GiftLifeOther");string id=await Personal(admin,giver);var gc=CallerFor(giver);var rc=CallerFor(recipient);string first=Offer(giver,id,"player","GiftLifeRecv");
        Assert.Contains(first,Gifts.Handle(gc,["list"]).Message);Assert.Contains(first,Gifts.Handle(rc,["list"]).Message);Assert.DoesNotContain(first,Gifts.Handle(CallerFor(other),["list"]).Message);Assert.False(Gifts.Handle(CallerFor(other),["info",first]).Succeeded);Good(Gifts.Handle(CallerFor(admin),["info",first]));
        string replacement=Offer(giver,id,"player","GiftLifeOther");Assert.NotEqual(first,replacement);Assert.False(Gifts.Handle(rc,["accept",first]).Succeeded);Good(Gifts.Handle(CallerFor(other),["decline",replacement]));Assert.Contains(giver.Client.ChatLines(),s=>s.Contains(replacement)&&s.Contains("declined"));
        first=Offer(giver,id,"player","GiftLifeRecv");Good(Gifts.Handle(gc,["cancel",first]));Assert.False(Gifts.Handle(rc,["accept",first]).Succeeded);first=Offer(giver,id,"player","GiftLifeRecv");Good(Gifts.Handle(CallerFor(admin),["cancel",first]));Assert.False(Gifts.Handle(rc,["accept",first]).Succeeded);
        var clock=DateTimeOffset.UtcNow;using var service=new ParcelGiftService(World.Api,Parcels,Mod.Factions!,()=>clock);first=Offer(giver,id,"player","GiftLifeRecv",service);clock=clock.Add(ParcelGiftService.OfferLifetime).AddSeconds(1);Assert.False(service.Handle(rc,["accept",first]).Succeeded);Assert.Contains("No pending",service.Handle(gc,["list"]).Message);Assert.Equal(giver.Player.PlayerUID,Parcels.Find(id).OwnerId);Assert.Equal(2,Parcels.Find(id).OwnershipHistory.Count);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task ChangedParcelStateAndAdministratorOverridesInvalidateOffers()
    {
        var admin=await Configure();var giver=await Ordinary("GiftStaleGiver");var recipient=await Ordinary("GiftStaleRecv");var other=await Ordinary("GiftStaleOther");string id=RegisterPlots("Changing",ParcelSubplot.Between(100,100,101,101),ParcelSubplot.Between(102,100,103,101));await Assign(admin,id,"player GiftStaleGiver");var rc=CallerFor(recipient);string offer=Offer(giver,id,"player","GiftStaleRecv");await giver.Say($"/parcel rename {id} Renamed");Assert.False(Gifts.Handle(rc,["accept",offer]).Succeeded);
        offer=Offer(giver,id,"player","GiftStaleRecv");await giver.Say($"/parcel rules {id} set guest player GiftStaleOther use");Assert.False(Gifts.Handle(rc,["accept",offer]).Succeeded);
        offer=Offer(giver,id,"player","GiftStaleRecv");string release=Token(Boundaries.Release(CallerFor(giver),[id,Parcels.Find(id).Subplots[^1].Id]),"/parcel release confirm ");Good(Boundaries.Release(CallerFor(giver),["confirm",release]));Assert.False(Gifts.Handle(rc,["accept",offer]).Succeeded);
        offer=Offer(giver,id,"player","GiftStaleRecv");var native=Native(id);native.AllowUseEveryone=true;Assert.False(Gifts.Handle(rc,["accept",offer]).Succeeded);native.AllowUseEveryone=false;
        offer=Offer(giver,id,"player","GiftStaleRecv");await Assign(admin,id,"player GiftStaleOther");Assert.False(Gifts.Handle(rc,["accept",offer]).Succeeded);Assert.Equal(other.Player.PlayerUID,Parcels.Find(id).OwnerId);
        offer=Offer(other,id,"player","GiftStaleRecv");await Assign(admin,id,"player GiftStaleRecv");Assert.False(Gifts.Handle(rc,["accept",offer]).Succeeded);Assert.Equal(recipient.Player.PlayerUID,Parcels.Find(id).OwnerId);Assert.All(Parcels.Find(id).OwnershipHistory,h=>Assert.Null(h.Gift));NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task ChangedRecipientDefaultPolicyRequiresANewOffer()
    {
        var admin=await Configure();var giver=await Ordinary("GiftPolicyGiver");var leader=await Ordinary("GiftPolicyLead");await Found(leader,"town","Policy Receiver");string id=await Personal(admin,giver);string offer=Offer(giver,id,"faction","Policy Receiver");
        await leader.Say("/faction parcelpolicy \"Policy Receiver\" create Default");await leader.Say("/faction parcelpolicy \"Policy Receiver\" set Default members exactrank member use");await leader.Say("/faction parcelpolicy \"Policy Receiver\" default Default");Assert.False(Gifts.Handle(CallerFor(leader),["accept",offer]).Succeeded);
        offer=Offer(giver,id,"faction","Policy Receiver");await leader.Say("/faction parcelpolicy \"Policy Receiver\" set Default members exactrank member build");Assert.False(Gifts.Handle(CallerFor(leader),["accept",offer]).Succeeded);Assert.Equal(giver.Player.PlayerUID,Parcels.Find(id).OwnerId);
        offer=Offer(giver,id,"faction","Policy Receiver");Good(Gifts.Handle(CallerFor(leader),["accept",offer]));Assert.Equal(ParcelInteractionScope.Build,Assert.Single(Parcels.Find(id).PrivilegeRules).Interaction);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=180000)]
    public async Task EitherFactionChangingLeaderRequiresFreshConsentFromCurrentLeaders()
    {
        var admin=await Configure();var giver=await Ordinary("GiftLeadGiver");var heir=await Ordinary("GiftLeadHeir");var recipient=await Ordinary("GiftLeadRecv");var next=await Ordinary("GiftLeadNext");await Found(giver,"province","Source Faction");await Found(recipient,"town","Target Faction");await Join(giver,heir,"Source Faction");await Join(recipient,next,"Target Faction");string id=Register("Leadership");await Assign(admin,id,"faction \"Source Faction\"");
        string offer=Offer(giver,id,"faction","Target Faction");await giver.Say("/faction nominateleader GiftLeadHeir \"Source Faction\"");await heir.Say("/faction acceptleader \"Source Faction\"");Assert.Equal(heir.Player.PlayerUID,Find("Source Faction")!.LeaderUid);Assert.False(Gifts.Handle(CallerFor(recipient),["accept",offer]).Succeeded);
        Assert.False(Gifts.Handle(CallerFor(heir),[id,"faction","Target Faction"]).Succeeded);await FlushNativeFiles();await admin.Say("/factionsync");await World.Until(()=>Find("Source Faction")!.OwnershipTransition==null,timeoutTicks:2400);
        offer=Offer(heir,id,"faction","Target Faction");await recipient.Say("/faction nominateleader GiftLeadNext \"Target Faction\"");await next.Say("/faction acceptleader \"Target Faction\"");Assert.Equal(next.Player.PlayerUID,Find("Target Faction")!.LeaderUid);Assert.False(Gifts.Handle(CallerFor(recipient),["accept",offer]).Succeeded);Good(Gifts.Handle(CallerFor(next),["info",offer]));Assert.False(Gifts.Handle(CallerFor(next),["accept",offer]).Succeeded);
        await FlushNativeFiles();await admin.Say("/factionsync");await World.Until(()=>Find("Target Faction")!.OwnershipTransition==null,timeoutTicks:2400);
        offer=Offer(heir,id,"faction","Target Faction");Good(Gifts.Handle(CallerFor(next),["accept",offer]));Assert.Equal(heir.Player.PlayerUID,Parcels.Find(id).OwnershipHistory[^1].Gift!.GiverUid);Assert.Equal(next.Player.PlayerUID,Parcels.Find(id).OwnershipHistory[^1].ActorUid);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=180000)]
    public async Task OffersSurviveDisconnectsButAcceptanceStillRequiresRecipientAction()
    {
        var admin=await Configure();var giver=await Ordinary("GiftOfflineGive");var recipient=await Ordinary("GiftOfflineRecv");string giverUid=giver.Player.PlayerUID;string id=await Personal(admin,giver);string offer=Offer(giver,id,"player","GiftOfflineRecv");await Disconnect(giver);Good(Gifts.Handle(CallerFor(recipient),["accept",offer]));Assert.Equal(recipient.Player.PlayerUID,Parcels.Find(id).OwnerId);
        offer=Offer(recipient,id,"player","GiftOfflineGive");await Disconnect(recipient);giver=await Ordinary("GiftOfflineGive");Assert.Equal(giverUid,giver.Player.PlayerUID);Assert.Contains(offer,Gifts.Handle(CallerFor(giver),["list"]).Message);Assert.Contains(giver.Client.ChatLines(),s=>s.Contains("pending parcel gift"));Good(Gifts.Handle(CallerFor(giver),["accept",offer]));Assert.Equal(giverUid,Parcels.Find(id).OwnerId);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task GiftedLandStillSupportsSubdivisionAssemblyAndWholeRelease()
    {
        var admin=await Configure();var giver=await Ordinary("GiftShapeGiver");var recipient=await Ordinary("GiftShapeRecv");string id=RegisterPlots("Gift Shape",ParcelSubplot.Between(100,100,101,101),ParcelSubplot.Between(102,100,103,101));await Assign(admin,id,"player GiftShapeGiver");string offer=Offer(giver,id,"player","GiftShapeRecv");Good(Gifts.Handle(CallerFor(recipient),["accept",offer]));var c=CallerFor(recipient);
        string split=Token(Boundaries.Subdivide(c,[id,"Offcut",Parcels.Find(id).Subplots[^1].Id]),"/parcel subdivide confirm ");Good(Boundaries.Subdivide(c,["confirm",split]));Assert.Equal(offer,Parcels.Find(id).OwnershipHistory[^1].Gift!.OfferId);Assert.All(Parcels.Find("Offcut").OwnershipHistory,h=>Assert.Null(h.Gift));
        string merge=Token(Boundaries.Assemble(c,[id,"Offcut"]),"/parcel assemble confirm ");Good(Boundaries.Assemble(c,["confirm",merge]));Parcels.Save();Parcels.Load();Assert.Equal(offer,Assert.Single(Parcels.Snapshot().Parcels).OwnershipHistory[^1].Gift!.OfferId);
        string release=Token(Boundaries.ReleaseAll(c,[id]),"/parcel releaseall confirm ");Good(Boundaries.ReleaseAll(c,["confirm",release]));Assert.Empty(Parcels.Snapshot().Parcels);Assert.False(Gifts.Handle(c,["accept",offer]).Succeeded);NoEngineErrors();
    }
    private sealed class GiftFaults(ILandClaimAPI inner) : ILandClaimAPI
    {
        public int Adds;public bool FailRestore;
        public List<LandClaim> All=>inner.All;public LandClaim[] Get(BlockPos p)=>inner.Get(p);public bool Remove(LandClaim c)=>inner.Remove(c);
        public EnumWorldAccessResponse TestAccess(IPlayer p,BlockPos b,EnumBlockAccessFlags f)=>inner.TestAccess(p,b,f);public bool TryAccess(IPlayer p,BlockPos b,EnumBlockAccessFlags f)=>inner.TryAccess(p,b,f);
        public void Add(LandClaim c){Adds++;if(FailRestore&&Adds>1)throw new InvalidOperationException("Injected gift restore failure");inner.Add(c);if(Adds==1)throw new InvalidOperationException("Injected gift replacement failure");}
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=180000)]
    public async Task FailedTransfersRestoreOldOwnerAndRulesOrQuarantineUncertainRollback()
    {
        var admin=await Configure();var giver=await Ordinary("GiftFailGiver");var recipient=await Ordinary("GiftFailRecv");Wallet(giver);string id=await Personal(admin,giver);await giver.Say($"/parcel rules {id} set recipient player GiftFailRecv use");var original=Native(id);var bytes=World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey);
        foreach(bool uncertain in new[]{false,true})
        {
            var wrapper=new GiftFaults(World.Api.World.Claims){FailRestore=uncertain};var isolated=new ParcelService(World.Api,wrapper,Mod.Factions);isolated.Load();using var isolatedAuthority=AttachAuthority(isolated);using var service=new ParcelGiftService(World.Api,isolated,Mod.Factions!);string offer=Offer(giver,id,"player","GiftFailRecv",service);Assert.False(service.Handle(CallerFor(recipient),["accept",offer]).Succeeded);Assert.False(service.Handle(CallerFor(recipient),["accept",offer]).Succeeded);Assert.Equal(bytes,World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey));Assert.Equal(giver.Player.PlayerUID,isolated.Find(id).OwnerId);Assert.All(isolated.Find(id).OwnershipHistory,h=>Assert.Null(h.Gift));Assert.Single(isolated.Find(id).PrivilegeRules);
            if(uncertain){Assert.Throws<RecoveryRequiredException>(()=>isolated.EnsurePurchaseReady());giver.Player.WorldData.CurrentGameMode=EnumGameMode.Survival;string claimant="";Assert.Equal(EnumWorldAccessResponse.LandClaimed,isolated.CheckOwnerAccess(giver.Player,new BlockSelection{Position=new BlockPos(100,60,100,0)},EnumBlockAccessFlags.BuildOrBreak,ref claimant,null!,EnumWorldAccessResponse.Granted));World.Api.World.Claims.Add(original);Good(Parcels.ReconcileProtection());}else Assert.Same(original,Native(id));
        }
        Assert.Equal(20,Balance(giver));Assert.Empty(Currency.Journal.Transactions);NoEngineErrors();
    }
}
