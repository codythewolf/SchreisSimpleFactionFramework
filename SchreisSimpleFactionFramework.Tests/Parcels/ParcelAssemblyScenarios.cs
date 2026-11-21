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
public sealed class ParcelAssemblyScenarios : StabilityScenarioBase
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




    private string Register(string name,params ParcelSubplot[] plots)
    {string id=Guid.NewGuid().ToString("N");Good(Parcels.Register(id,name,0,plots,"test-admin"));return id;}
    private async Task Assign(ITestPlayer admin,string id,string target)
    {int start=admin.Client.ChatLines().Count();await admin.Say($"/parcel owner {id} {target}");await admin.Say(admin.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel owner confirm ",StringComparison.Ordinal)));}
    private async Task<string> Personal(ITestPlayer admin,ITestPlayer owner,string name,int x)
    {string id=Register(name,ParcelSubplot.Between(x,100,x+1,101));await Assign(admin,id,"player "+owner.Player.PlayerName);return id;}
    private string Preview(ITestPlayer p,string survivor,params string[] donors)=>PreviewWith(Boundaries,p,survivor,donors);
    private static string PreviewWith(ParcelBoundaryService service,ITestPlayer p,string survivor,params string[] donors)=>Token(service.Assemble(CallerFor(p),new[]{survivor}.Concat(donors).ToArray()),"/parcel assemble confirm ");
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task MultiParcelAssemblyRetainsSurvivorIdentityAndRightsAcrossAllIncorporatedLand()
    {
        var admin=await Configure();var owner=await Ordinary("MergeOwner");var guest=await Ordinary("MergeGuest");Wallet(owner);
        string survivor=await Personal(admin,owner,"Estate",100),bridge=await Personal(admin,owner,"Bridge",102),far=await Personal(admin,owner,"Far Field",104);
        await owner.Say($"/parcel rules {survivor} set guest player MergeGuest use");await owner.Say($"/parcel rules {bridge} set guest player MergeGuest build");
        var before=Parcels.Find(survivor);var ids=Parcels.Snapshot().Parcels.SelectMany(p=>p.Subplots.Select(s=>s.Id)).Order().ToArray();Good(Boundaries.Expand(CallerFor(owner),["select",far]));
        int start=owner.Client.ChatLines().Count();await owner.Say("/parcel assemble Estate \"Far Field\" Bridge");var lines=owner.Client.ChatLines().Skip(start).ToArray();string confirm=lines.SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel assemble confirm ",StringComparison.Ordinal));Assert.Contains(lines,s=>s.Contains("Rules being REPLACED"));Assert.Equal(3,Parcels.Snapshot().Parcels.Count);await owner.Say(confirm);
        var merged=Assert.Single(Parcels.Snapshot().Parcels);Assert.Equal(survivor,merged.Id);Assert.Equal("Estate",merged.Name);Assert.Equal(12,merged.Area);Assert.Equal(ids,merged.Subplots.Select(s=>s.Id).Order());Assert.Equal(before.OwnerId,merged.OwnerId);Assert.Equal(before.CreatedGameTotalDays,merged.CreatedGameTotalDays);Assert.Equal(JsonSerializer.Serialize(before.OwnershipHistory),JsonSerializer.Serialize(merged.OwnershipHistory));Assert.Equal(JsonSerializer.Serialize(before.PrivilegeRules),JsonSerializer.Serialize(merged.PrivilegeRules));
        var change=Assert.Single(merged.AssemblyHistory);Assert.Equal(4,change.AreaBefore);Assert.Equal(12,change.AreaAfter);Assert.Equal(2,change.Absorbed.Count);Assert.Throws<InvalidOperationException>(()=>Parcels.Find(bridge));Assert.Throws<InvalidOperationException>(()=>Parcels.Find(far));Assert.Single(World.Api.World.Claims.All);Assert.False(Boundaries.Expand(CallerFor(owner),["info"]).Succeeded);
        guest.Player.WorldData.CurrentGameMode=EnumGameMode.Survival;foreach(int x in new[]{100,102,104}){Assert.Equal(EnumWorldAccessResponse.Granted,World.Api.World.Claims.TestAccess(guest.Player,new BlockPos(x,60,100,0),EnumBlockAccessFlags.Use));Assert.Equal(EnumWorldAccessResponse.LandClaimed,World.Api.World.Claims.TestAccess(guest.Player,new BlockPos(x,60,100,0),EnumBlockAccessFlags.BuildOrBreak));}
        await owner.Say(confirm);Assert.Single(Parcels.Snapshot().Parcels);Assert.Equal(20,Balance(owner));Assert.Empty(Currency.Journal.Transactions);await owner.Say($"/parcel changes {survivor}");Assert.Contains(owner.Client.ChatLines(),s=>s.Contains("survivor="+survivor)&&s.Contains(far));Parcels.Save();Parcels.Load();Assert.Single(Parcels.Find(survivor).AssemblyHistory);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task DifferentOwnershipAlwaysRejectsEvenForAdministratorsAndCommonFactionLeaders()
    {
        var admin=await Configure();var alice=await Ordinary("MergeAlice");var bob=await Ordinary("MergeBob");string a=await Personal(admin,alice,"Alice Land",100),b=await Personal(admin,bob,"Bob Land",102),free=Register("Free",ParcelSubplot.Between(104,100,105,101));
        Assert.False(Boundaries.Assemble(CallerFor(admin),[a,b]).Succeeded);Assert.False(Boundaries.Assemble(CallerFor(admin),[a,free]).Succeeded);
        await Found(alice,"province","Merge Province");await Found(alice,"town","Merge Town","Merge Province");string p=Register("Province Land",ParcelSubplot.Between(200,100,201,101)),t=Register("Town Land",ParcelSubplot.Between(202,100,203,101));await Assign(admin,p,"faction \"Merge Province\"");await Assign(admin,t,"faction \"Merge Town\"");
        Assert.False(Boundaries.Assemble(CallerFor(alice),[p,t]).Succeeded);Assert.False(Boundaries.Assemble(CallerFor(admin),[p,t]).Succeeded);Assert.Equal(5,Parcels.Snapshot().Parcels.Count);Assert.Equal(5,World.Api.World.Claims.All.Count);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task DisconnectedCornerOnlyDuplicateSelfAndDraftSelectionsRejectWithoutChanges()
    {
        var admin=await Configure();string a=Register("Base",ParcelSubplot.Between(100,100,101,101)),far=Register("Distant",ParcelSubplot.Between(110,100,111,101)),corner=Register("Corner",ParcelSubplot.Between(102,102,103,103));Good(Parcels.Create("Draft",0,admin.Player.PlayerUID,out var draft));string before=JsonSerializer.Serialize(Parcels.Snapshot());
        foreach(var args in new[]{new[]{a,far},new[]{a,corner},new[]{a,a},new[]{a,"Base"},new[]{a,far,far},new[]{a,draft!.Id},new[]{a,"missing"},new[]{a}})Assert.False(Boundaries.Assemble(CallerFor(admin),args).Succeeded);
        Assert.Equal(before,JsonSerializer.Serialize(Parcels.Snapshot()));Assert.Equal(3,World.Api.World.Claims.All.Count);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task UnownedRingAssemblyPreservesHoleClearsAllOffersAndInvalidatesPurchasePreviews()
    {
        var admin=await Configure();var buyer=await Ordinary("MergeBuyer");Wallet(buyer);string bottom=Register("Bottom",ParcelSubplot.Between(100,104,104,104)),top=Register("Top",ParcelSubplot.Between(100,100,104,100)),left=Register("Left",ParcelSubplot.Between(100,101,100,103)),right=Register("Right",ParcelSubplot.Between(104,101,104,103));
        foreach(string id in new[]{bottom,top,left,right}){await admin.Say($"/parcel offer {id} price coins 1");await admin.Say($"/parcel offer {id} enable true");}
        var purchases=new ParcelPurchaseService(World.Api,Parcels,Mod.Factions!,Currency);string purchase=Token(purchases.Buy(CallerFor(buyer),[top]),"/parcel buy confirm ");Assert.False(Boundaries.Assemble(CallerFor(buyer),[bottom,top,left,right]).Succeeded);
        Good(Boundaries.Assemble(CallerFor(admin),["confirm",Preview(admin,bottom,top,left,right)]));var merged=Assert.Single(Parcels.Snapshot().Parcels);Assert.Equal("unowned",merged.OwnerKind);Assert.Null(merged.PurchaseOffer);Assert.Equal(16,merged.Area);Assert.Empty(World.Api.World.Claims.Get(new BlockPos(102,60,102,0)));Assert.True(Assert.Single(World.Api.World.Claims.All).AllowTraverseEveryone);Assert.False(purchases.Buy(CallerFor(buyer),["confirm",purchase]).Succeeded);Assert.Equal(20,Balance(buyer));NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task DelegationIsRequiredOnEveryParcelAndDonorManagementAndPolicyAreDiscarded()
    {
        var admin=await Configure();var leader=await Ordinary("MergeLeader");var member=await Ordinary("MergeMember");await Found(leader,"province","Merge Province");await Found(leader,"town","Merge Child","Merge Province");await Join(leader,member,"Merge Child");
        string a=Register("Survivor",ParcelSubplot.Between(100,100,101,101)),b=Register("Donor",ParcelSubplot.Between(102,100,103,101));foreach(string id in new[]{a,b})await Assign(admin,id,"faction \"Merge Province\"");
        await leader.Say("/faction parcelpolicy \"Merge Province\" create Keep");await leader.Say("/faction parcelpolicy \"Merge Province\" set Keep assemblers minrank 100 unset AssembleParcel");await leader.Say($"/parcel policy {a} apply Keep");await leader.Say($"/parcel rules {b} set other exactrank member unset ExpandParcel,ReleaseParcel,SubdivideParcel");var c=CallerFor(member);Assert.False(Boundaries.Assemble(c,[a,b]).Succeeded);
        await Join(leader,member,"Merge Province");Assert.False(Boundaries.Assemble(c,[a,b]).Succeeded);await leader.Say("/faction parcelpolicy \"Merge Province\" create Discard");await leader.Say("/faction parcelpolicy \"Merge Province\" set Discard other exactrank member unset AssembleParcel,RenameParcel");await leader.Say($"/parcel policy {b} apply Discard");string token=Preview(member,a,b);
        await leader.Say($"/parcel rules {b} remove other");Assert.False(Boundaries.Assemble(c,["confirm",token]).Succeeded);await leader.Say($"/parcel policy {b} refresh");token=Preview(member,a,b);await member.Say("/faction leave \"Merge Province\"");Assert.False(Boundaries.Assemble(c,["confirm",token]).Succeeded);await Join(leader,member,"Merge Province");var before=Parcels.Find(a);
        Good(Boundaries.Assemble(c,["confirm",Preview(member,a,b)]));var merged=Assert.Single(Parcels.Snapshot().Parcels);Assert.Equal(before.LastAppliedPolicyId,merged.LastAppliedPolicyId);Assert.Equal(JsonSerializer.Serialize(before.PrivilegeRules),JsonSerializer.Serialize(merged.PrivilegeRules));Assert.False(Parcels.RenameParcel(c,a,"Unauthorized").Succeeded);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task AllRecordsAreRecheckedAndExpiredDisconnectedOrForeignTokensCannotCommit()
    {
        var admin=await Configure();var owner=await Ordinary("MergeStale");var other=await Ordinary("MergeOther");string a=await Personal(admin,owner,"A",100),b=await Personal(admin,owner,"B",102);var c=CallerFor(owner);string token=Preview(owner,a,b);
        Assert.False(Boundaries.Assemble(CallerFor(other),["confirm",token]).Succeeded);await owner.Say($"/parcel rename {b} Changed");Assert.False(Boundaries.Assemble(c,["confirm",token]).Succeeded);
        token=Preview(owner,a,b);await Assign(admin,b,"player MergeOther");Assert.False(Boundaries.Assemble(c,["confirm",token]).Succeeded);await Assign(admin,b,"player MergeStale");
        var clock=DateTimeOffset.UtcNow;using var service=new ParcelBoundaryService(World.Api,Parcels,Currency,new ParcelPurchaseService(World.Api,Parcels,Mod.Factions!,Currency),()=>clock);token=PreviewWith(service,owner,a,b);clock=clock.AddSeconds(61);Assert.False(service.Assemble(c,["confirm",token]).Succeeded);
        token=Preview(owner,a,b);var intrusion=LandClaim.CreateClaim("Intrusion",1);intrusion.Areas.Add(new Cuboidi(102,0,100,104,World.Api.WorldManager.MapSizeY,102));World.Api.World.Claims.Add(intrusion);Assert.False(Boundaries.Assemble(c,["confirm",token]).Succeeded);World.Api.World.Claims.Remove(intrusion);
        token=Preview(owner,a,b);await Disconnect(owner);owner=await Ordinary("MergeStale");Assert.False(Boundaries.Assemble(CallerFor(owner),["confirm",token]).Succeeded);Assert.Equal(2,Parcels.Snapshot().Parcels.Count);Assert.All(Parcels.Snapshot().Parcels,p=>Assert.Empty(p.AssemblyHistory));NoEngineErrors();
    }
    private sealed class NativeFaults(ILandClaimAPI inner) : ILandClaimAPI
    {
        public int RemoveCalls,FailRemoveAt,AddCalls,FailAddAt;public bool AfterRemove,Failed,FailCleanup,SilentCleanup;private LandClaim? broken;
        public List<LandClaim> All=>inner.All;
        public LandClaim[] Get(BlockPos p)=>inner.Get(p);
        public EnumWorldAccessResponse TestAccess(IPlayer p,BlockPos b,EnumBlockAccessFlags f)=>inner.TestAccess(p,b,f);
        public bool TryAccess(IPlayer p,BlockPos b,EnumBlockAccessFlags f)=>inner.TryAccess(p,b,f);
        public bool Remove(LandClaim c)
        {
            if(Failed&&FailCleanup&&ReferenceEquals(c,broken)){if(SilentCleanup)return false;throw new InvalidOperationException("Injected assembly cleanup failure");}
            bool fail=++RemoveCalls==FailRemoveAt;if(fail&&!AfterRemove)throw new InvalidOperationException("Injected pre-removal failure");bool result=inner.Remove(c);if(fail)throw new InvalidOperationException("Injected post-removal failure");return result;
        }
        public void Add(LandClaim c){inner.Add(c);if(++AddCalls==FailAddAt){broken=c;Failed=true;throw new InvalidOperationException("Injected merged claim failure");}}
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=180000)]
    public async Task EveryNativePhaseAndPersistenceFailureRestoresAllOriginalRecordsAndClaims()
    {
        var admin=await Configure();var owner=await Ordinary("MergeFailure");string a=await Personal(admin,owner,"A",100),b=await Personal(admin,owner,"B",102),c=await Personal(admin,owner,"C",104);var originals=World.Api.World.Claims.All.ToArray();var bytes=World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey);
        foreach(var fault in new[]{(1,false,0),(1,true,0),(2,false,0),(2,true,0),(3,false,0),(3,true,0),(0,false,1)})
        {
            var wrapper=new NativeFaults(World.Api.World.Claims){FailRemoveAt=fault.Item1,AfterRemove=fault.Item2,FailAddAt=fault.Item3};var isolated=new ParcelService(World.Api,wrapper,Mod.Factions);isolated.Load();using var isolatedAuthority=AttachAuthority(isolated);using var service=new ParcelBoundaryService(World.Api,isolated,Currency,new ParcelPurchaseService(World.Api,isolated,Mod.Factions!,Currency));
            Assert.False(service.Assemble(CallerFor(owner),["confirm",PreviewWith(service,owner,a,b,c)]).Succeeded);Assert.Equal(bytes,World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey));Assert.Equal(3,isolated.Snapshot().Parcels.Count);Assert.All(isolated.Snapshot().Parcels,p=>Assert.Empty(p.AssemblyHistory));Assert.Equal(originals.OrderBy(p=>p.Description),World.Api.World.Claims.All.OrderBy(p=>p.Description));foreach(int x in new[]{100,102,104})Assert.Single(World.Api.World.Claims.Get(new BlockPos(x,60,100,0)));
        }
        var records=new[]{Parcels.Find(a),Parcels.Find(b),Parcels.Find(c)};var combined=JsonSerializer.Deserialize<ParcelRecord>(JsonSerializer.Serialize(records[0]))!;combined.Subplots=records.SelectMany(p=>p.Subplots).ToList();var native=new ParcelNativeProtection(World.Api,World.Api.World.Claims);
        Assert.Throws<InvalidOperationException>(()=>native.Remove(records[1],()=>native.Remove(records[2],()=>native.Apply(records[0],combined,()=>throw new InvalidOperationException("Injected final persistence failure")))));Assert.Equal(bytes,World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey));Assert.Equal(originals.OrderBy(p=>p.Description),World.Api.World.Claims.All.OrderBy(p=>p.Description));NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=180000)]
    public async Task UncertainThrownAndSilentCleanupBlocksAllAffectedParcels()
    {
        var admin=await Configure();var owner=await Ordinary("MergeUncertain");string a=await Personal(admin,owner,"A",100),b=await Personal(admin,owner,"B",102),c=await Personal(admin,owner,"C",104);var originals=World.Api.World.Claims.All.ToArray();
        foreach(bool silent in new[]{false,true})
        {
            var wrapper=new NativeFaults(World.Api.World.Claims){FailAddAt=1,FailCleanup=true,SilentCleanup=silent};var isolated=new ParcelService(World.Api,wrapper,Mod.Factions);isolated.Load();using var isolatedAuthority=AttachAuthority(isolated);using var service=new ParcelBoundaryService(World.Api,isolated,Currency,new ParcelPurchaseService(World.Api,isolated,Mod.Factions!,Currency));Assert.False(service.Assemble(CallerFor(owner),["confirm",PreviewWith(service,owner,a,b,c)]).Succeeded);
            Assert.Equal(3,isolated.Snapshot().Parcels.Count);Assert.Throws<RecoveryRequiredException>(()=>isolated.EnsurePurchaseReady());owner.Player.WorldData.CurrentGameMode=EnumGameMode.Survival;
            foreach(int x in new[]{100,102,104}){string claimant="";Assert.Equal(EnumWorldAccessResponse.LandClaimed,isolated.CheckOwnerAccess(owner.Player,new BlockSelection{Position=new BlockPos(x,60,100,0)},EnumBlockAccessFlags.BuildOrBreak,ref claimant,null!,EnumWorldAccessResponse.Granted));}
            foreach(var claim in World.Api.World.Claims.All.Where(p=>!originals.Contains(p)).ToArray())World.Api.World.Claims.Remove(claim);foreach(var old in originals)if(!World.Api.World.Claims.All.Contains(old))World.Api.World.Claims.Add(old);Good(Parcels.ReconcileProtection());
        }
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=180000)]
    public async Task CombinedSubplotAndNativeVolumeLimitsAreCheckedBeforeMutation()
    {
        var admin=await Configure();string a=Register("Many A",Enumerable.Range(0,128).Select(i=>ParcelSubplot.Between(200+i,100,200+i,100)).ToArray()),b=Register("Many B",Enumerable.Range(0,129).Select(i=>ParcelSubplot.Between(328+i,100,328+i,100)).ToArray());Assert.False(Boundaries.Assemble(CallerFor(admin),[a,b]).Succeeded);Assert.Equal(2,Parcels.Snapshot().Parcels.Count);
        string largeA=Register("Large A",ParcelSubplot.Between(1000,1000,3047,3047)),largeB=Register("Large B",ParcelSubplot.Between(3048,1000,5095,3047));var before=JsonSerializer.Serialize(Parcels.Snapshot());var result=Boundaries.Assemble(CallerFor(admin),[largeA,largeB]);Assert.False(result.Succeeded);Assert.Contains("volume",result.Message);Assert.Equal(before,JsonSerializer.Serialize(Parcels.Snapshot()));Assert.Equal(4,World.Api.World.Claims.All.Count);NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParcelTaxDebtBlocksRestructuringPreviewAndStaleConfirmation()
    {
        var admin = await Configure();
        var owner = await Ordinary("MergeTaxOwner");
        string source = await Owned(admin, owner, ParcelSubplot.Between(100, 100, 101, 101),
            ParcelSubplot.Between(102, 100, 103, 101));
        string neighbor = await Personal(admin, owner, "Tax Neighbor", 104);
        string moved = Parcels.Find(source).Subplots[^1].Id;
        var caller = CallerFor(owner);
        string split = Token(Boundaries.Subdivide(caller, [source, "Offcut", moved]), "/parcel subdivide confirm ");
        string merge = Preview(owner, source, neighbor);

        var snapshot = Parcels.Snapshot();
        var parcel = snapshot.Parcels.Single(p => p.Id == source);
        var tax = snapshot.Taxes.StartCycle(parcel, Guid.NewGuid().ToString("N"), new("coins", 1, 0), 1, 2);
        snapshot.Taxes.Issue(tax.Id, 2);
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(snapshot));
        Parcels.Load();

        foreach (var result in new[]
        {
            Boundaries.Subdivide(caller, ["confirm", split]),
            Boundaries.Assemble(caller, ["confirm", merge]),
            Boundaries.Subdivide(caller, [source, "Offcut", moved]),
            Boundaries.Assemble(caller, [source, neighbor]),
            Boundaries.Assemble(caller, [neighbor, source])
        })
        {
            Assert.False(result.Succeeded);
            Assert.Contains("unpaid taxes", result.Message);
        }
        Assert.Equal(8, Parcels.Find(source).Area);
        Assert.Equal(4, Parcels.Find(neighbor).Area);
        Assert.Equal(2, World.Api.World.Claims.All.Count);
        Assert.Equal(1, Parcels.Snapshot().Taxes.OutstandingAmount(Assert.Single(snapshot.Taxes.Obligations)));
        NoEngineErrors();
    }

}
