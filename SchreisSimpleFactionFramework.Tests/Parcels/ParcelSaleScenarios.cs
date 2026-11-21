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
public sealed class ParcelSaleScenarios : StabilityScenarioBase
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






    private ParcelSaleService Sales => Mod.Sales!;
    private CurrencyLedgerService Ledger => Mod.Ledger!;
    private EconomyService Economy => Mod.Economy!;
    private static Caller Admin => new() { Type = EnumCallerType.Console, CallerPrivileges = [Privilege.controlserver] };
    private EconomyLedger? SellerLedger(ITestPlayer player) => Economy.Data().Ledgers
        .SingleOrDefault(l => l.OwnerKind == "player" && l.OwnerId == player.Player.PlayerUID);
    private long Stored(ITestPlayer player) => SellerLedger(player)?.Currencies.SingleOrDefault(c => c.Tag == "coins")?.Value ?? 0;

    private async Task Assign(ITestPlayer admin,string id,string target){int start=admin.Client.ChatLines().Count();await admin.Say($"/parcel owner {id} {target}");await admin.Say(admin.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel owner confirm ",StringComparison.Ordinal)));}
    private async Task<string> Personal(ITestPlayer admin,ITestPlayer owner,string name="Sale Estate"){string id=Guid.NewGuid().ToString("N");Good(Parcels.Register(id,name,0,[ParcelSubplot.Between(100,100,101,101)],"test-admin"));await Assign(admin,id,"player "+owner.Player.PlayerName);return id;}
    private void List(ITestPlayer seller,string id,long value=14)=>Good(Sales.List(CallerFor(seller),[id,"coins",value.ToString()]));
    private string Preview(ITestPlayer buyer,string id,params string[] extra)=>Token(Sales.Buy(CallerFor(buyer),new[]{id}.Concat(extra).ToArray()),"/parcel buy confirm ");
    private void Fill(ITestPlayer player){foreach(var s in Slots(player)){s.Itemstack=new ItemStack(World.Api.World.GetItem(new AssetLocation("game:ingot-copper")),64);s.MarkDirty();}}
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task OfflineSalePostsOneLedgerCreditBeforeSellerLogsIn()
    {
        var admin = await Configure();
        var seller = await Ordinary("SaleOfflineSell");
        var buyer = await Ordinary("SaleOfflineBuy");
        Wallet(seller, gold: 0, tokens: 0);
        Wallet(buyer, tokens: 0);
        string sellerUid = seller.Player.PlayerUID;
        string id = await Personal(admin, seller);
        await seller.Say("/parcel sale \"Sale Estate\" coins 14");
        var before = Parcels.Find(id);
        Assert.NotNull(before.SaleOffer);
        await Disconnect(seller);

        string token = Preview(buyer, id);
        Good(Sales.Buy(CallerFor(buyer), ["confirm", token]));
        Assert.Equal(6, Balance(buyer));
        Assert.Equal(14, Stored(seller));
        var parcel = Parcels.Find(id);
        Assert.Equal(buyer.Player.PlayerUID, parcel.OwnerId);
        Assert.Null(parcel.SaleOffer);
        Assert.Equal(before.CreatedGameTotalDays, parcel.CreatedGameTotalDays);
        Assert.Equal(before.Subplots[0].Id, parcel.Subplots[0].Id);
        var credit = Assert.Single(Parcels.Credits());
        Assert.Equal("paid", credit.PayoutState);
        Assert.Equal(sellerUid, credit.RecipientUid);
        Assert.Equal(credit.Id, parcel.OwnershipHistory[^1].TransactionId);
        Assert.Equal(credit.Id, Assert.Single(Currency.Journal.Transactions).Id);

        Good(Sales.Buy(CallerFor(buyer), ["confirm", token]));
        seller = await Ordinary("SaleOfflineSell");
        Ledger.ReconcileLedgerCredits();
        Assert.Equal(0, Balance(seller));
        Assert.Equal(14, Stored(seller));
        Assert.Equal(6, Balance(buyer));
        var posting = Assert.Single(Economy.Data().Transactions, t => t.Id == credit.Id);
        Assert.Equal(TransactionState.Posted, posting.State);
        Assert.Contains(new TransactionLeg("ledger:" + SellerLedger(seller)!.Id, "coins", 14), posting.Legs);
        Assert.Single(Currency.Journal.Transactions);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task FullSellerInventoryDoesNotInterfereWithLedgerDelivery()
    {
        var admin = await Configure();
        var seller = await Ordinary("SaleFullSeller");
        var buyer = await Ordinary("SaleFullBuyer");
        Fill(seller);
        Wallet(buyer, gold: 2, tokens: 0);
        string id = await Personal(admin, seller);
        List(seller, id, 21);
        var before = Slots(seller).Select(s => CurrencyInventoryPlan.Encode(s.Itemstack)).ToArray();

        Good(Sales.Buy(CallerFor(buyer), ["confirm", Preview(buyer, id)]));
        Assert.Equal(19, Balance(buyer));
        Assert.Equal(before, Slots(seller).Select(s => CurrencyInventoryPlan.Encode(s.Itemstack)));
        Assert.Equal(21, Stored(seller));
        Assert.Equal("paid", Assert.Single(Parcels.Credits()).PayoutState);
        Assert.Single(Currency.Journal.Transactions);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task CompletedSaleHistoryKeepsHistoricalCurrencyNames()
    {
        var admin = await Configure();
        var seller = await Ordinary("SalePaidSeller");
        var buyer = await Ordinary("SalePaidBuyer");
        var other = await Ordinary("SalePaidOther");
        Wallet(seller, gold: 0, tokens: 0);
        Wallet(buyer, tokens: 0);
        string id = await Personal(admin, seller);
        List(seller, id, 20);
        Good(Sales.Buy(CallerFor(buyer), ["confirm", Preview(buyer, id)]));
        Assert.Equal(20, Stored(seller));
        Assert.Equal(0, Balance(buyer));
        var credit = Assert.Single(Parcels.Credits());
        Assert.Equal("paid", credit.PayoutState);
        Assert.False(Ledger.Inspect(CallerFor(other), [credit.Id]).Succeeded);
        Good(Ledger.Inspect(CallerFor(admin), [credit.Id]));
        Good(Ledger.Inspect(CallerFor(buyer), [credit.Id]));

        var group = Assert.Single(SellerLedger(seller)!.Currencies.Single().Coins);
        Good(Economy.Withdraw(CallerFor(seller), "me", "coins", group.Id, group.Quantity));
        await admin.Say("/parcel wilderness free");
        Good(Currency.Edit(c => c.Currencies.Remove("coins")));
        Assert.Contains("20 crowns", Ledger.Inspect(CallerFor(seller), [credit.Id]).Message);
        Parcels.Save();
        Parcels.Load();
        Assert.Equal("paid", Assert.Single(Parcels.Credits()).PayoutState);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task HeldProceedsUseCurrentDenominationsAfterCurrencyIsEnabled()
    {
        var admin = await Configure();
        var seller = await Ordinary("SaleValueSeller");
        var buyer = await Ordinary("SaleValueBuyer");
        Wallet(seller, gold: 0, tokens: 0);
        Wallet(buyer, tokens: 0);
        string id = await Personal(admin, seller, "Value");
        List(seller, id);
        string ledger = "player:" + seller.Player.PlayerUID;
        Good(Economy.Freeze(Admin, ledger, true, "Hold sale proceeds"));
        Good(Sales.Buy(CallerFor(buyer), ["confirm", Preview(buyer, id)]));

        string saleId = Assert.Single(Parcels.Credits()).Id;
        Assert.Equal(TransactionState.Held, Economy.FindSale(saleId)!.State);
        Good(Economy.Freeze(Admin, ledger, false, "Allow sale proceeds"));
        Good(Currency.Edit(c =>
        {
            c.Currencies["coins"].Enabled = false;
            c.Currencies["coins"].Items.Single(i => i.Id == "3").BaseUnits = 10;
        }));
        Ledger.ReconcileLedgerCredits();
        Assert.Equal(TransactionState.Held, Economy.FindSale(saleId)!.State);
        Assert.Equal(0, Stored(seller));

        Good(Currency.Edit(c => c.Currencies["coins"].Enabled = true));
        Ledger.ReconcileLedgerCredits();
        Assert.Equal(14, Stored(seller));
        var coins = SellerLedger(seller)!.Currencies.Single().Coins;
        Assert.Contains(coins, c => c.EntryId == "3" && c.Quantity == 1 && c.UnitValue == 10);
        Assert.Contains(coins, c => c.EntryId == "1" && c.Quantity == 4);
        Assert.Equal(0, Balance(seller));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task StalePriceCurrencyAndGiftTransfersInvalidatePurchaseWithoutCharging()
    {
        var admin=await Configure();var seller=await Ordinary("SaleStaleSell");var buyer=await Ordinary("SaleStaleBuy");var recipient=await Ordinary("SaleStaleRecv");Wallet(buyer,tokens:0);string id=await Personal(admin,seller);Assert.False(Sales.List(CallerFor(buyer),[id,"coins","14"]).Succeeded);Assert.False(Sales.List(CallerFor(admin),[id,"coins","14"]).Succeeded);List(seller,id);Assert.False(Sales.Buy(CallerFor(seller),[id]).Succeeded);
        string token=Preview(buyer,id);List(seller,id,15);Assert.False(Sales.Buy(CallerFor(buyer),["confirm",token]).Succeeded);token=Preview(buyer,id);Good(Currency.Edit(c=>c.Currencies["coins"].DisplayName="New Crowns"));Assert.False(Sales.Buy(CallerFor(buyer),["confirm",token]).Succeeded);
        token=Preview(buyer,id);Good(Sales.List(CallerFor(seller),[id,"cancel"]));Assert.False(Sales.Buy(CallerFor(buyer),["confirm",token]).Succeeded);List(seller,id);token=Preview(buyer,id);string gift=Mod.Gifts!.Handle(CallerFor(seller),[id,"player","SaleStaleRecv"]).Message.Split('\n').Single(s=>s.StartsWith("Gift offer ID: ",StringComparison.Ordinal)).Split(' ')[^1];Good(Mod.Gifts.Handle(CallerFor(recipient),["accept",gift]));Assert.False(Sales.Buy(CallerFor(buyer),["confirm",token]).Succeeded);Assert.Null(Parcels.Find(id).SaleOffer);Assert.Empty(Parcels.Credits());Assert.Empty(Currency.Journal.Transactions);Assert.Equal(20,Balance(buyer));NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task FactionBuyerNeedsLeaderAndFreshDefaultPolicyAndReceivesNewAccess()
    {
        var admin=await Configure();var seller=await Ordinary("SaleGuildSeller");var leader=await Ordinary("SaleGuildLeader");var member=await Ordinary("SaleGuildMember");await Found(leader,"town","Buyer Guild");await Join(leader,member,"Buyer Guild");Wallet(leader,tokens:0);Wallet(member,tokens:0);Wallet(seller,gold:0,tokens:0);string id=await Personal(admin,seller);List(seller,id);Assert.False(Sales.Buy(CallerFor(member),[id,"faction","Buyer Guild"]).Succeeded);string token=Preview(leader,id,"faction","Buyer Guild");
        await leader.Say("/faction parcelpolicy \"Buyer Guild\" create Default");await leader.Say("/faction parcelpolicy \"Buyer Guild\" set Default members exactrank member use");await leader.Say("/faction parcelpolicy \"Buyer Guild\" default Default");Assert.False(Sales.Buy(CallerFor(leader),["confirm",token]).Succeeded);Good(Sales.Buy(CallerFor(leader),["confirm",Preview(leader,id,"faction","Buyer Guild")]));Assert.Equal(Find("Buyer Guild")!.Id,Parcels.Find(id).OwnerId);Assert.NotNull(Parcels.Find(id).LastAppliedPolicyId);Assert.Equal(ParcelInteractionScope.Use,Assert.Single(Parcels.Find(id).PrivilegeRules).Interaction);Good(Sales.List(CallerFor(leader),[id,"coins","1"]));Good(Sales.List(CallerFor(leader),[id,"cancel"]));Assert.Equal(14,Stored(seller));Assert.Equal(6,Balance(leader));NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=180000)]
    public async Task ExpiredDisconnectedAndCompetingQuotesCannotSpendTwice()
    {
        var admin=await Configure();var seller=await Ordinary("SaleRaceSeller");var alice=await Ordinary("SaleRaceAlice");var bob=await Ordinary("SaleRaceBob");Wallet(alice,tokens:0);Wallet(bob,tokens:0);string id=await Personal(admin,seller);List(seller,id);await Disconnect(seller);
        var clock=DateTimeOffset.UtcNow;using var service=new ParcelSaleService(World.Api,Parcels,Mod.Factions!,Currency,Ledger,()=>clock);string expired=Token(service.Buy(CallerFor(alice),[id]),"/parcel buy confirm ");clock=clock.AddSeconds(61);Assert.False(service.Buy(CallerFor(alice),["confirm",expired]).Succeeded);
        string stale=Preview(alice,id);await Disconnect(alice);alice=await Ordinary("SaleRaceAlice");Assert.False(Sales.Buy(CallerFor(alice),["confirm",stale]).Succeeded);string a=Preview(alice,id),b=Preview(bob,id);Assert.False(Sales.Buy(CallerFor(bob),["confirm",a]).Succeeded);Good(Sales.Buy(CallerFor(alice),["confirm",a]));Assert.False(Sales.Buy(CallerFor(bob),["confirm",b]).Succeeded);Assert.Equal(6,Balance(alice));Assert.Equal(20,Balance(bob));Assert.Single(Parcels.Credits());Assert.Single(Currency.Journal.Transactions);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task UnavailableWorldEvidenceRequiresReviewAndNeverRefundsIndependently()
    {
        await Configure();
        var buyer = await Ordinary("SaleReviewBuyer");
        Wallet(buyer, tokens: 0);
        byte[]? before = World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey);
        var terms = new CurrencyCredit
        {
            Id = Guid.NewGuid().ToString("N"), ParcelId = Guid.NewGuid().ToString("N"), ListingId = Guid.NewGuid().ToString("N"),
            BuyerUid = buyer.Player.PlayerUID, RecipientUid = "seller", CurrencyTag = "coins", BaseUnits = 14,
            CurrencySnapshot = JsonSerializer.Serialize(Currency.Resolve("coins")), CreatedUtc = DateTimeOffset.UtcNow.ToString("O")
        };
        var plan = new CurrencyInventoryPlan(World.Api.World);
        var cost = new CurrencyCost { CurrencyId = "coins", BaseUnits = 14 };
        Currency.Prepare(plan, buyer.Player, cost);

        var result = Mod.ParcelPayments!.Execute(CallerFor(buyer), null, terms.Id, "parcelsale", terms.ParcelId, cost, plan, () =>
        {
            World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, System.Text.Encoding.UTF8.GetBytes("{"));
            Parcels.Load();
            return FactionOperationResult.Error("Injected unavailable financial world");
        }, credit: terms);
        Assert.True(result.RequiresRecovery);
        Assert.Equal(6, Balance(buyer));
        Assert.Equal("review", Assert.Single(Currency.Journal.Transactions).State);
        var sale = Economy.FindSale(terms.Id)!;
        Assert.Equal(TransactionState.Pending, sale.State);
        Assert.Contains("unavailable", sale.Outcome, StringComparison.OrdinalIgnoreCase);
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, before ?? JsonSerializer.SerializeToUtf8Bytes(new ParcelWorldData()));
        Parcels.Load();
        Assert.Throws<InvalidOperationException>(() => Currency.Journal.EnsureReady(buyer.Player));
        Assert.Empty(Parcels.Credits());
    }

    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task MismatchedFundingNeverPaysAndLedgerReportsReview()
    {
        var admin = await Configure();
        var seller = await Ordinary("SaleMismatchSell");
        var buyer = await Ordinary("SaleMismatchBuy");
        Wallet(buyer, tokens: 0);
        string id = await Personal(admin, seller);
        List(seller, id);
        string ledger = "player:" + seller.Player.PlayerUID;
        Good(Economy.Freeze(Admin, ledger, true, "Hold proceeds"));
        Good(Sales.Buy(CallerFor(buyer), ["confirm", Preview(buyer, id)]));

        var funding = Assert.Single(Currency.Journal.Transactions);
        string reference = funding.ReferenceId!;
        funding.ReferenceId = Guid.NewGuid().ToString("N");
        Good(Economy.Freeze(Admin, ledger, false, "Allow proceeds"));
        Ledger.ReconcileLedgerCredits();
        Assert.Equal(0, Stored(seller));
        Assert.Equal("pending", Assert.Single(Parcels.Credits()).PayoutState);
        Assert.Contains("disagree", Ledger.Inspect(CallerFor(admin), [funding.Id]).Message);

        funding.ReferenceId = reference;
        Ledger.ReconcileLedgerCredits();
        Assert.Equal(14, Stored(seller));
        Assert.Equal("paid", Assert.Single(Parcels.Credits()).PayoutState);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task RecoveryPersistsReviewWhenCommittedFinancialWorldEvidenceIsUnavailable()
    {
        var admin=await Configure();var seller=await Ordinary("SaleEvidenceSell");var buyer=await Ordinary("SaleEvidenceBuy");Wallet(buyer,tokens:0);string id=await Personal(admin,seller);List(seller,id);await Disconnect(seller);Good(Sales.Buy(CallerFor(buyer),["confirm",Preview(buyer,id)]));byte[] saved=World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey)!;World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey,System.Text.Encoding.UTF8.GetBytes("{"));Parcels.Load();Currency.Journal.Load();Assert.Throws<RecoveryRequiredException>(()=>Currency.Journal.EnsureReady(buyer.Player));Assert.Equal("review",Assert.Single(Currency.Journal.Transactions).State);Assert.Equal(6,Balance(buyer));Assert.Equal(TransactionState.Posted, Economy.FindSale(Assert.Single(Currency.Journal.Transactions).Id)!.State);World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey,saved);Parcels.Load();Assert.Equal("paid",Assert.Single(Parcels.Credits()).PayoutState);Assert.Throws<InvalidOperationException>(()=>Currency.Journal.EnsureReady(buyer.Player));
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task UncertainRegisterGuardPreventsLaterOperationsFromOverwritingEvidence()
    {
        var admin=await Configure();var seller=await Ordinary("SaleGuardSeller");var buyer=await Ordinary("SaleGuardBuyer");string id=await Personal(admin,seller);List(seller,id);byte[] before=World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey)!;
        var faults=(Dictionary<string,string>)typeof(ParcelService).GetField("rollbackFaults",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(Parcels)!;faults["world-register"]="Injected uncertain register rollback";
        Assert.False(Mod.Gifts!.Handle(CallerFor(seller),[id,"player","SaleGuardBuyer"]).Succeeded);Assert.False(Sales.List(CallerFor(seller),[id,"coins","2"]).Succeeded);Assert.False(Parcels.Register(Guid.NewGuid().ToString("N"),"Blocked",0,[ParcelSubplot.Between(110,100,111,101)],"test-admin").Succeeded);Assert.False(Parcels.ReconcileProtection().Succeeded);Parcels.Save();Assert.Equal(before,World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey));Parcels.Load();Assert.Equal(seller.Player.PlayerUID,Parcels.Find(id).OwnerId);NoEngineErrors();
    }
    private sealed class FailClaims(ILandClaimAPI inner):ILandClaimAPI
    {public bool Fail;public List<LandClaim> All=>inner.All;public LandClaim[] Get(BlockPos p)=>inner.Get(p);public bool Remove(LandClaim c)=>inner.Remove(c);public EnumWorldAccessResponse TestAccess(IPlayer p,BlockPos b,EnumBlockAccessFlags f)=>inner.TestAccess(p,b,f);public bool TryAccess(IPlayer p,BlockPos b,EnumBlockAccessFlags f)=>inner.TryAccess(p,b,f);public void Add(LandClaim c){inner.Add(c);if(Fail){Fail=false;throw new InvalidOperationException("Injected sale failure");}}}
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task NativeSaleFailureRefundsBuyerAndNeverCreatesASellerCredit()
    {
        var admin=await Configure();var seller=await Ordinary("SaleFailSeller");var buyer=await Ordinary("SaleFailBuyer");Wallet(buyer,tokens:0);string id=await Personal(admin,seller);List(seller,id);var wrapper=new FailClaims(World.Api.World.Claims);var isolated=new ParcelService(World.Api,wrapper,Mod.Factions);isolated.Load();using var isolatedAuthority=AttachAuthority(isolated);var ledger=new CurrencyLedgerService(isolated,Currency,Economy);using var sales=new ParcelSaleService(World.Api,isolated,Mod.Factions!,Currency,ledger);string token=Token(sales.Buy(CallerFor(buyer),[id]),"/parcel buy confirm ");wrapper.Fail=true;Assert.False(sales.Buy(CallerFor(buyer),["confirm",token]).Succeeded);Assert.Equal(20,Balance(buyer));Assert.Empty(isolated.Credits());Assert.Equal(seller.Player.PlayerUID,isolated.Find(id).OwnerId);Assert.NotNull(isolated.Find(id).SaleOffer);Assert.Equal("rolledback",Assert.Single(Currency.Journal.Transactions).State);NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParcelTaxStaleSaleConfirmationLeavesFundsUntouched()
    {
        var admin = await Configure();
        var seller = await Ordinary("TaxSaleSeller");
        var buyer = await Ordinary("TaxSaleBuyer");
        Wallet(buyer, tokens: 0);
        string id = await Personal(admin, seller, "Tax Sale Estate");
        List(seller, id, 14);
        string stale = Preview(buyer, id);

        var snapshot = Parcels.Snapshot();
        var parcel = snapshot.Parcels.Single(p => p.Id == id);
        var bill = snapshot.Taxes.StartCycle(parcel, Guid.NewGuid().ToString("N"), new("coins", 7, 0), 1, 2);
        snapshot.Taxes.Issue(bill.Id, 2);
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(snapshot));
        Parcels.Load();

        var rejected = Sales.Buy(CallerFor(buyer), ["confirm", stale]);
        Assert.False(rejected.Succeeded);
        Assert.Contains("tax obligations or billing cycles changed", rejected.Message);
        Assert.Equal(20, Balance(buyer));
        Assert.Empty(Currency.Journal.Transactions);
        Assert.Empty(Parcels.Credits());
        Assert.Equal(seller.Player.PlayerUID, Parcels.Find(id).OwnerId);

        var quote = Sales.Buy(CallerFor(buyer), [id]);
        string fresh = Token(quote, "/parcel buy confirm ");
        Assert.Contains("Totals by currency: 7 coins base units", quote.Message);
        Assert.Contains("Price: 14 crowns", quote.Message);
        Good(Sales.Buy(CallerFor(buyer), ["confirm", fresh]));
        Assert.Equal(6, Balance(buyer));
        Assert.Equal(buyer.Player.PlayerUID, Parcels.Find(id).OwnerId);
        var taxes = Parcels.Snapshot().Taxes;
        Assert.Equal(7, taxes.OutstandingAmount(Assert.Single(taxes.Obligations)));
        NoEngineErrors();
    }

}
