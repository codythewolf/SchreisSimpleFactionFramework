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
public sealed class ParcelPurchaseScenarios : StabilityScenarioBase
{
    private FactionFrameworkModSystem Mod=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private ParcelService Parcels=>Mod.Parcels!;
    private CurrencyService Currency=>Mod.Currencies!;
    private IEnumerable<ItemSlot> Slots(ITestPlayer p)=>new[]{GlobalConstants.hotBarInvClassName,GlobalConstants.backpackInvClassName}.SelectMany(n=>p.Player.InventoryManager.GetOwnInventory(n)).Where(s=>s!=null&&s is not ItemSlotBackpack);
    private void Clear(ITestPlayer p) {foreach(var s in Slots(p)) {s.Itemstack=null;s.MarkDirty();}}
    private long Balance(ITestPlayer p)=>Currency.Resolve("coins").Items.Sum(d=>Slots(p).Where(s=>!s.Empty&&CurrencyService.Matches(d,s.Itemstack)).Sum(s=>(long)s.StackSize*d.BaseUnits!.Value));
    private async Task<ITestPlayer> Configure()
    {
        var admin=await World.JoinPlayer("BuyAdmin");await admin.Say("/currency create coins Crowns");
        foreach(var row in new[]{("game:gear-rusty",1,"Copper Coin","Copper Coins"),("game:gear-temporal",20,"Gold Coin","Gold Coins")})
        {
            var slot=admin.Player.InventoryManager.ActiveHotbarSlot;slot.Itemstack=new ItemStack(World.Api.World.GetItem(new AssetLocation(row.Item1)),1);slot.MarkDirty();
            await admin.Say("/currency capture coins");string id=Currency.Snapshot().Currencies["coins"].Items.Last().Id;
            await admin.Say($"/currency name coins {id} \"{row.Item3}\"");await admin.Say($"/currency plural coins {id} \"{row.Item4}\"");
            await admin.Say($"/currency value coins {id} {row.Item2} confirm");await admin.Say($"/currency enableitem coins {id} true");
        }
        await admin.Say("/currency units coins crown crowns");await admin.Say("/currency enable coins true");Clear(admin);return admin;
    }
    private string Register(string name="Buy Parcel",int x=100)
    {
        string id=Guid.NewGuid().ToString("N");var result=Parcels.Register(id,name,0,[ParcelSubplot.Between(x,100,x+2,102)],"test-admin");Assert.True(result.Succeeded,result.Message);return id;
    }
    private async Task Offer(ITestPlayer admin,string id,int price)
    {await admin.Say($"/parcel offer {id} price coins {price}");await admin.Say($"/parcel offer {id} enable true");Assert.True(Parcels.Find(id).PurchaseOffer!.Enabled);}
    private async Task<string> Preview(ITestPlayer player,string id,string extra="")
    {
        int start=player.Client.ChatLines().Count();await player.Say($"/parcel buy {id}{extra}");
        var lines=player.Client.ChatLines().Skip(start).ToArray();
        string? command=lines.SelectMany(s=>s.Split('\n')).SingleOrDefault(s=>s.StartsWith("/parcel buy confirm ",StringComparison.Ordinal));
        Assert.True(command!=null,string.Join("\n",lines)); return command!;
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task PurchaseChargesNamedCurrencyMakesChangeAndStoresCompletionExactlyOnce()
    {
        var admin=await Configure();var buyer=await Ordinary("BuyPlayer");string id=Register();await Offer(admin,id,14);await buyer.GiveItem("game:gear-temporal",1);
        await admin.Say("/currency cost town coins 14");await admin.Say("/factiontype show town");
        Assert.Contains(admin.Client.ChatLines(),s=>s.Contains("Currency founding cost: 14 crowns"));
        await buyer.Say("/currency amount coins 0");Assert.Contains(buyer.Client.ChatLines(),s=>s.Contains("0 crowns"));
        string gold=Currency.Snapshot().Currencies["coins"].Items.Single(i=>i.BaseUnits==20).Id;
        await buyer.Say($"/currency equivalent coins 21 {gold}");Assert.Contains(buyer.Client.ChatLines(),s=>s.Contains("1 Gold Coin and 1 crown"));
        string confirm=await Preview(buyer,id);Assert.Equal(20,Balance(buyer));Assert.Equal("unowned",Parcels.Find(id).OwnerKind);
        Assert.Contains(buyer.Client.ChatLines(),s=>s.Contains("14 crowns")&&s.Contains("6 crowns"));
        await buyer.Say(confirm);Assert.Equal(6,Balance(buyer));var parcel=Parcels.Find(id);Assert.Equal(buyer.Player.PlayerUID,parcel.OwnerId);Assert.Null(parcel.PurchaseOffer);
        var transaction=Assert.Single(Currency.Journal.Transactions);Assert.Equal("parcelpurchase",transaction.Kind);Assert.Equal("committed",transaction.State);Assert.Null(transaction.RecipientUid);
        Assert.Equal(transaction.Id,parcel.OwnershipHistory[^1].TransactionId);Assert.True(Parcels.HasCompletedPurchaseTransaction(transaction.Id));
        await buyer.Say(confirm);Assert.Equal(6,Balance(buyer));Assert.Equal(2,Parcels.Find(id).OwnershipHistory.Count);
        var native=Assert.Single(World.Api.World.Claims.All,c=>c.Description==ParcelNativeProtection.Marker(id));Assert.Equal(buyer.Player.PlayerUID,Assert.Single(native.PermittedPlayerUids).Key);
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task MissingRequirementsAndChangedOffersDoNotChargeAndRetainedCoinsCannotBeSpent()
    {
        var admin=await Configure();var buyer=await Ordinary("ReqBuyer");string id=Register();await Offer(admin,id,5);
        await admin.Say($"/parcel offer {id} requirement game:gear-rusty 1 keep");await buyer.GiveItem("game:gear-rusty",5);
        await buyer.Say($"/parcel buy {id}");Assert.Equal(5,Balance(buyer));Assert.Empty(Currency.Journal.Transactions);
        Clear(buyer);await buyer.GiveItem("game:gear-rusty",6);Assert.Equal(6,Balance(buyer));string confirm=await Preview(buyer,id);
        await admin.Say($"/parcel offer {id} price coins 6");await buyer.Say(confirm);Assert.Equal(6,Balance(buyer));Assert.Equal("unowned",Parcels.Find(id).OwnerKind);
        await admin.Say($"/parcel offer {id} price coins 5");await buyer.Say(await Preview(buyer,id));Assert.Equal(1,Balance(buyer));NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task CompetingBuyersCannotReplayOfferAndOnlyAdministratorsConfigureOffers()
    {
        var admin=await Configure();var alice=await Ordinary("CompeteAlice");var bob=await Ordinary("CompeteBob");string id=Register();
        await alice.Say($"/parcel offer {id} free");Assert.Null(Parcels.Find(id).PurchaseOffer);
        await admin.Say($"/parcel offer {id} enable true");Assert.Null(Parcels.Find(id).PurchaseOffer); // Missing explicit price cannot become free.
        await Offer(admin,id,1);await alice.GiveItem("game:gear-rusty",1);await bob.GiveItem("game:gear-rusty",1);
        string a=await Preview(alice,id),b=await Preview(bob,id);await bob.Say(a);Assert.Equal("unowned",Parcels.Find(id).OwnerKind);
        await alice.Say(a);await bob.Say(b);Assert.Equal(alice.Player.PlayerUID,Parcels.Find(id).OwnerId);Assert.Equal(1,Balance(bob));Assert.Single(Currency.Journal.Transactions);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task FactionLeaderCanBuyWithPersonalInventoryAndReceivesCopiedDefaultPolicy()
    {
        var admin=await Configure();var owner=await Ordinary("FactionBuyer");var member=await Ordinary("BuyMember");await Found(owner,"town","Buy Town");await Join(owner,member,"Buy Town");
        await owner.Say("/faction parcelpolicy \"Buy Town\" create Communal");await owner.Say("/faction parcelpolicy \"Buy Town\" set Communal citizens exactrank member use");await owner.Say("/faction parcelpolicy \"Buy Town\" default Communal");
        string id=Register();await Offer(admin,id,4);await member.GiveItem("game:gear-rusty",4);await member.Say($"/parcel buy {id} faction \"Buy Town\"");Assert.Equal("unowned",Parcels.Find(id).OwnerKind);Assert.Equal(4,Balance(member));
        await owner.GiveItem("game:gear-rusty",4);await owner.Say(await Preview(owner,id," faction \"Buy Town\""));
        var parcel=Parcels.Find(id);Assert.Equal("faction",parcel.OwnerKind);Assert.Equal(Find("Buy Town")!.Id,parcel.OwnerId);Assert.Equal(Find("Buy Town")!.DefaultParcelPolicyId,parcel.LastAppliedPolicyId);
        Assert.Equal(ParcelInteractionScope.Use,parcel.NativeInteractionAccess[member.Player.PlayerUID]);Assert.Equal(0,Balance(owner));NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task ExpiredQuotesAndRemovedInventoryRejectWithoutCharging()
    {
        var admin=await Configure();var buyer=await Ordinary("ExpiredBuyer");string id=Register();await Offer(admin,id,4);await buyer.GiveItem("game:gear-rusty",4);
        var clock=DateTimeOffset.UtcNow;var service=new ParcelPurchaseService(World.Api,Parcels,Mod.Factions!,Currency,()=>clock);var caller=new Caller {Player=buyer.Player,Type=EnumCallerType.Player};
        var quote=service.Buy(caller,[id]);Assert.True(quote.Succeeded,quote.Message);string token=quote.Message.Split('\n').Single(s=>s.StartsWith("/parcel buy confirm ",StringComparison.Ordinal)).Split(' ')[3];
        clock=clock.AddSeconds(61);Assert.False(service.Buy(caller,["confirm",token]).Succeeded);Assert.Equal(4,Balance(buyer));
        string confirm=await Preview(buyer,id);Clear(buyer);await buyer.Say(confirm);Assert.Equal("unowned",Parcels.Find(id).OwnerKind);Assert.Empty(Currency.Journal.Transactions);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task UncertainParcelOutcomeBlocksAutomaticRefundAndRequiresReview()
    {
        await Configure();var buyer=await Ordinary("UncertainBuyer");await buyer.GiveItem("game:gear-temporal",1);
        var inventory=new CurrencyInventoryPlan(World.Api.World);var cost=new CurrencyCost {CurrencyId="coins",BaseUnits=14};Currency.Prepare(inventory,buyer.Player,cost);
        string id=Guid.NewGuid().ToString("N");var saved=World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey);
        var result=Currency.Journal.Execute(id,"parcelpurchase",id,buyer.Player,null,cost,inventory,()=>
        {
            World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey,System.Text.Encoding.UTF8.GetBytes("{"));Parcels.Load(); // Intentional unreadable action evidence.
            return FactionOperationResult.Error("Injected uncertain action outcome");
        });
        Assert.False(result.Succeeded);Assert.Equal(6,Balance(buyer));Assert.Equal("review",Assert.Single(Currency.Journal.Transactions).State);
        Assert.Throws<InvalidOperationException>(()=>Currency.Journal.EnsureReady(buyer.Player));
        if(saved==null) World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey,JsonSerializer.SerializeToUtf8Bytes(new ParcelWorldData()));
        else World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey,saved);
        Parcels.Load(); // This case deliberately logs an error; review must remain latched even after evidence is restored.
        Assert.Throws<InvalidOperationException>(()=>Currency.Journal.EnsureReady(buyer.Player));
    }
    private sealed class FailOnceClaims(ILandClaimAPI inner):ILandClaimAPI
    {
        public bool FailAfterAdd;
        public bool FailEveryAdd;
        public List<LandClaim> All=>inner.All;
        public LandClaim[] Get(BlockPos pos)=>inner.Get(pos);
        public EnumWorldAccessResponse TestAccess(IPlayer p,BlockPos pos,EnumBlockAccessFlags flags)=>inner.TestAccess(p,pos,flags);
        public bool TryAccess(IPlayer p,BlockPos pos,EnumBlockAccessFlags flags)=>inner.TryAccess(p,pos,flags);
        public bool Remove(LandClaim claim)=>inner.Remove(claim);
        public void Add(LandClaim claim) {inner.Add(claim);if(FailAfterAdd||FailEveryAdd){FailAfterAdd=false;throw new InvalidOperationException("Injected native purchase failure");}}
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task RollbackFaultBlocksFurtherPurchasesAndOrdinaryNativeGrants()
    {
        await Configure();var player=await Ordinary("FaultBuyer");player.Player.WorldData.CurrentGameMode=EnumGameMode.Survival;string id=Register();
        var wrapper=new FailOnceClaims(World.Api.World.Claims);var isolated=new ParcelService(World.Api,wrapper,Mod.Factions);isolated.Load();using var isolatedAuthority=AttachAuthority(isolated);isolated.Snapshot();
        wrapper.FailEveryAdd=true;var result=isolated.AddSubplot(id,ParcelSubplot.Between(103,100,103,102),"test-admin");Assert.False(result.Succeeded);
        Assert.Throws<RecoveryRequiredException>(()=>isolated.EnsurePurchaseReady());Assert.StartsWith("blocked:",isolated.ProtectionStatus(id));
        var native=Assert.Single(World.Api.World.Claims.All,c=>c.Description==ParcelNativeProtection.Marker(id));string claimant="";
        var access=isolated.CheckOwnerAccess(player.Player,new BlockSelection {Position=new BlockPos(101,60,101,0)},EnumBlockAccessFlags.Use,ref claimant,native,EnumWorldAccessResponse.Granted);
        Assert.Equal(EnumWorldAccessResponse.LandClaimed,access);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task NativeFailureRefundsPaymentAndLeavesOfferOwnershipAndHistoryIntact()
    {
        var admin=await Configure();var buyer=await Ordinary("RollbackBuyer");string id=Register();await Offer(admin,id,14);await buyer.GiveItem("game:gear-temporal",1);
        var wrapper=new FailOnceClaims(World.Api.World.Claims);var isolated=new ParcelService(World.Api,wrapper,Mod.Factions);isolated.Load();using var isolatedAuthority=AttachAuthority(isolated);isolated.Snapshot();
        var service=new ParcelPurchaseService(World.Api,isolated,Mod.Factions!,Currency);var caller=new Caller{Player=buyer.Player,Type=EnumCallerType.Player};
        var preview=service.Buy(caller,[id]);Assert.True(preview.Succeeded,preview.Message);string token=preview.Message.Split('\n').Single(s=>s.StartsWith("/parcel buy confirm ",StringComparison.Ordinal)).Split(' ')[3];
        var before=World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey);wrapper.FailAfterAdd=true;var result=service.Buy(caller,["confirm",token]);Assert.False(result.Succeeded,result.Message);
        Assert.Equal(20,Balance(buyer));Assert.Equal(before,World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey));Assert.Equal("unowned",isolated.Find(id).OwnerKind);Assert.True(isolated.Find(id).PurchaseOffer!.Enabled);
        Assert.Single(isolated.Find(id).OwnershipHistory);Assert.Equal("rolledback",Assert.Single(Currency.Journal.Transactions).State);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task ExplicitFreeOfferCanConsumeItemsAndReferencedCurrenciesCannotBeRemoved()
    {
        var admin=await Configure();var buyer=await Ordinary("FreeBuyer");string id=Register();await Offer(admin,id,3);
        await admin.Say("/currency remove coins");Assert.True(Currency.Snapshot().Currencies.ContainsKey("coins"));
        await admin.Say($"/parcel offer {id} free");await admin.Say($"/parcel offer {id} requirement game:ingot-copper 1 consume");await buyer.GiveItem("game:ingot-copper",1);
        await buyer.Say(await Preview(buyer,id));Assert.Equal(buyer.Player.PlayerUID,Parcels.Find(id).OwnerId);Assert.DoesNotContain(Slots(buyer),s=>!s.Empty&&s.Itemstack.Item?.Code.ToString()=="game:ingot-copper");
        Assert.Null(Assert.Single(Currency.Journal.Transactions).Cost);NoEngineErrors();
    }
}
