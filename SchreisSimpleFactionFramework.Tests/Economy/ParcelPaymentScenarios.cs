using System.Text.Json;
using System.Reflection;
using HarmonyLib;
using System.Runtime.ExceptionServices;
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
public sealed partial class ParcelPaymentScenarios : StabilityScenarioBase
{
    private FactionFrameworkModSystem Mod=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private ParcelService Parcels=>Mod.Parcels!;private EconomyService Eco=>Mod.Economy!;private CurrencyService Currency=>Mod.Currencies!;
    private static Caller As(ITestPlayer p)=>new(){Player=p.Player,Type=EnumCallerType.Player};
    private static Caller Admin=>new(){Type=EnumCallerType.Console,CallerPrivileges=[Privilege.controlserver]};
    private static void Good(FactionOperationResult r)=>Assert.True(r.Succeeded,r.Message);
    private static string Token(FactionOperationResult r,string command="buy"){Good(r);return r.Message.Split('\n').Single(s=>s.StartsWith("/parcel "+command+" confirm ",StringComparison.Ordinal)).Split(' ')[^1];}
    private void Coins()=>Good(Currency.Edit(c=>c.Currencies["coins"]=new(){Enabled=true,DisplayName="Crowns",Items=[new(){Id="1",ItemCode="game:gear-rusty",DisplayName="Copper",BaseUnits=1},new(){Id="3",ItemCode="game:gear-temporal",DisplayName="Gold",BaseUnits=20}]}));
    private IEnumerable<ItemSlot> Slots(ITestPlayer p)=>new[]{GlobalConstants.hotBarInvClassName,GlobalConstants.backpackInvClassName}.SelectMany(n=>p.Player.InventoryManager.GetOwnInventory(n)).Where(s=>s is not ItemSlotBackpack);
    private long Carried(ITestPlayer p)=>Slots(p).Where(s=>!s.Empty).Sum(s=>Currency.Resolve("coins").Items.Where(i=>CurrencyService.Matches(i,s.Itemstack!)).Sum(i=>(long)s.StackSize*i.BaseUnits!.Value));
    private void Hold(ITestPlayer p,string code,int count){var s=p.Player.InventoryManager.ActiveHotbarSlot;s.Itemstack=new ItemStack(World.Api.World.GetItem(new AssetLocation(code)),count);s.MarkDirty();}
    private EconomyWorldData Data=>Eco.InspectRegister(Admin);
    private long Value(string kind,string id)=>Data.Ledgers.SingleOrDefault(l=>l.OwnerKind==kind&&l.OwnerId==id)?.Currencies.SingleOrDefault(c=>c.Tag=="coins")?.Value??0;
    private static T Invoke<T>(object target,string method,params object?[] args)
    {try{return (T)target.GetType().GetMethod(method,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)!.Invoke(target,args)!;}catch(TargetInvocationException e){ExceptionDispatchInfo.Capture(e.InnerException!).Throw();throw;}}
    private string Source(Caller caller,string reference,CurrencyCost cost)=>Invoke<string>(Eco,"ParcelPaymentSource",caller,reference,cost);
    private void Reserve(Caller caller, string source, CurrencyCost cost, string token, string parcel, string kind)
    {
        var fee = new ConditionalFee(kind, parcel, [cost], source);
        var prepared = Invoke<EconomyWorldData>(Eco, "PrepareParcelFee", caller, fee, token, "unchanged");
        var coordinator = typeof(EconomyService).GetField("transactions", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Eco)!;
        Invoke<object?>(coordinator, "OpenFee", prepared, token, caller.Player!.PlayerUID, fee, "Crash test reservation");
    }
    private FactionOperationResult Execute(Caller caller,string source,string token,string kind,string parcel,CurrencyCost cost,CurrencyInventoryPlan plan,Func<FactionOperationResult> transfer)=>Invoke<FactionOperationResult>(Mod.ParcelPayments!,"Execute",caller,source,token,kind,parcel,cost,plan,transfer,null,"unchanged");
    private FactionOperationResult Transfer(string id,ParcelRecord old,ITestPlayer buyer,string token)
    {
        string uid = buyer.Player.PlayerUID;
        string taxes = Parcels.PreviewTaxTransfer(id, "player", uid).Stamp;
        return Parcels.TransferOwnership(id, ParcelService.Fingerprint(old), "player", uid, uid, uid, taxes, token);
    }
    private ParcelPurchaseService Purchases=>new(World.Api,Parcels,Mod.Factions!,Currency,payments:Mod.ParcelPayments);
    private ParcelPurchaseService? purchases;
    private ParcelPurchaseService Buy=>purchases??=Purchases;
    private string Offer(string name="Payment Land",int x=100,long price=6){string id=Guid.NewGuid().ToString("N");Good(Parcels.Register(id,name,0,[ParcelSubplot.Between(x,100,x+1,101)],"admin"));Good(Buy.Offer(Admin,id,["price","coins",price.ToString()]));Good(Buy.Offer(Admin,id,["enable","true"]));return id;}
    private void Deposit(ITestPlayer p,string target="me"){Hold(p,"game:gear-temporal",1);Good(Eco.Deposit(As(p),target,"coins"));}
    private async Task Assign(ITestPlayer owner,string id,string? faction=null){var transfer=new ParcelAdministratorTransferService(World.Api,Parcels,Mod.Factions!);var preview=transfer.Handle(Admin,[id,faction==null?"player":"faction",faction??owner.Player.PlayerUID]);Good(transfer.Handle(Admin,["confirm",Token(preview,"owner")]));await Task.CompletedTask;}
    private static void Move(ITestPlayer p,int x,int z){p.Player.Entity.Pos.X=x+.5;p.Player.Entity.Pos.Z=z+.5;}
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task PersonalSourceIsExplicitAndLedgerPaymentIsSingleUseWithChange()
    {
        Coins();var buyer=await Ordinary("ParcelPayBuyer");Deposit(buyer);string id=Offer();
        Assert.False(Buy.Buy(As(buyer),[id]).Succeeded);Assert.Equal(20,Value("player",buyer.Player.PlayerUID));
        var preview=Buy.Buy(As(buyer),[id,"ledger","me"]);Assert.Contains("Payment source: ledger",preview.Message);string token=Token(preview);Good(Buy.Buy(As(buyer),["confirm",token]));
        Assert.Equal(14,Value("player",buyer.Player.PlayerUID));Assert.Equal(0,Carried(buyer));Assert.Equal(buyer.Player.PlayerUID,Parcels.Find(id).OwnerId);Assert.Equal("complete",Assert.Single(Data.ParcelPayments).State);Good(Buy.Buy(As(buyer),["confirm",token]));Good(Mod.ParcelPayments!.Recover());Assert.Equal(14,Value("player",buyer.Player.PlayerUID));
        var acquisition = Assert.Single(Data.Transactions, t => t.Id == token);
        Assert.Equal(TransactionState.Posted, acquisition.State);
        Assert.Contains(new TransactionLeg("system:fee", "coins", 6), acquisition.Legs);
        Assert.DoesNotContain(Data.Transactions, t => t.Operation.StartsWith("parcel-payment-", StringComparison.Ordinal));
        Hold(buyer,"game:gear-temporal",1);string second=Offer("Expensive",110,30);Assert.False(Buy.Buy(As(buyer),[second,"ledger","me"]).Succeeded);Assert.False(Buy.Buy(As(buyer),[second]).Succeeded);Assert.Equal(20,Carried(buyer));Assert.Equal(14,Value("player",buyer.Player.PlayerUID));
        string third=Offer("Balance Changed",120);token=Token(Buy.Buy(As(buyer),[third,"ledger","me"]));Good(Eco.Charge(As(buyer),"me",new(){CurrencyId="coins",BaseUnits=10},"Another explicit payment"));Assert.False(Buy.Buy(As(buyer),["confirm",token]).Succeeded);Assert.Equal(4,Value("player",buyer.Player.PlayerUID));Assert.Equal(20,Carried(buyer));Assert.Equal("unowned",Parcels.Find(third).OwnerKind);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task FactionFundingPersonalAcquisitionRequiresLivePayPermission()
    {
        Coins();var leader=await Ordinary("PayLeader");var member=await Ordinary("PayMember");await Found(leader,"town","Payment Town");await Join(leader,member,"Payment Town");await leader.Say("/faction setrank \"Payment Town\" PayMember officer");Deposit(leader,"faction:Payment Town");string id=Offer();
        Assert.False(Buy.Buy(As(member),[id,"ledger","faction:Payment Town"]).Succeeded);
        await leader.Say("/faction rank \"Payment Town\" permission officer LedgerPay true");string token=Token(Buy.Buy(As(member),[id,"ledger","faction:Payment Town"]));await leader.Say("/faction rank \"Payment Town\" permission officer LedgerPay false");Assert.False(Buy.Buy(As(member),["confirm",token]).Succeeded);Assert.Empty(Data.ParcelPayments);
        await leader.Say("/faction rank \"Payment Town\" permission officer LedgerPay true");token=Token(Buy.Buy(As(member),[id,"ledger","faction:Payment Town"]));Good(Buy.Buy(As(member),["confirm",token]));Assert.Equal(member.Player.PlayerUID,Parcels.Find(id).OwnerId);Assert.Equal(14,Value("faction",Find("Payment Town")!.Id));NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task WildernessAndExpansionUseLedgerCurrencyAndCarriedItemRequirements()
    {
        Coins();var buyer=await Ordinary("PayWilderness");Deposit(buyer);var wilderness=Mod.Wilderness!;Good(wilderness.Configure(Admin,["fees","coins","2","1"]));Good(wilderness.Configure(Admin,["requirement","game:ingot-iron","1","consume"]));Good(wilderness.Configure(Admin,["enable","true"]));
        Good(wilderness.Claim(As(buyer),["new","Paid Wilderness"]));Move(buyer,100,100);Good(wilderness.Claim(As(buyer),["start"]));Move(buyer,101,101);Good(wilderness.Claim(As(buyer),["end"]));Good(wilderness.Claim(As(buyer),["add"]));Assert.False(wilderness.Claim(As(buyer),["preview","ledger","me"]).Succeeded);Assert.Empty(Data.ParcelPayments);Hold(buyer,"game:ingot-iron",1);
        string token=Token(wilderness.Claim(As(buyer),["preview","ledger","me"]),"claim");Good(wilderness.Claim(As(buyer),["confirm",token]));Assert.Equal(14,Value("player",buyer.Player.PlayerUID));Assert.True(buyer.Player.InventoryManager.ActiveHotbarSlot.Empty);
        string id=Parcels.Find("Paid Wilderness").Id;var expand=Mod.Boundaries!;Good(expand.Configure(Admin,["fees","coins","1","1"]));Good(expand.Configure(Admin,["enable","true"]));Good(expand.Expand(As(buyer),["select",id]));Move(buyer,102,100);Good(expand.Expand(As(buyer),["start"]));Move(buyer,102,101);Good(expand.Expand(As(buyer),["end"]));Good(expand.Expand(As(buyer),["add"]));token=Token(expand.Expand(As(buyer),["preview","ledger","me"]),"expand");Good(expand.Expand(As(buyer),["confirm",token]));Assert.Equal(11,Value("player",buyer.Player.PlayerUID));Assert.Equal(6,Parcels.Find(id).Area);Assert.All(Data.ParcelPayments,p=>Assert.Equal("complete",p.State));
        var fees = Data.Transactions.Where(t => t.Fee?.Kind is "wilderness" or "expansion").ToArray();
        Assert.Equal(2, fees.Length);
        Assert.All(fees, t =>
        {
            Assert.Equal(TransactionState.Posted, t.State);
            Assert.Contains(t.Legs, leg => leg.Endpoint == "system:fee");
        });
        Good(expand.Expand(As(buyer), ["confirm", token]));
        Assert.Equal(11, Value("player", buyer.Player.PlayerUID));
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task OfflineSellerReceivesLedgerProceedsExactlyOnceAndBuyerMayPayFromInventory()
    {
        Coins();var seller=await Ordinary("PaySeller");var buyer=await Ordinary("PayBuyer");string id=Offer();await Assign(seller,id);Good(Mod.Sales!.List(As(seller),[id,"coins","14"]));await Disconnect(seller);Hold(buyer,"game:gear-temporal",1);
        string token=Token(Mod.Sales.Buy(As(buyer),[id]));Good(Mod.Sales.Buy(As(buyer),["confirm",token]));Assert.Equal(6,Carried(buyer));Assert.Equal(14,Value("player",seller.Player.PlayerUID));var credit=Assert.Single(Parcels.Credits());Assert.Equal("ledger",credit.Delivery);Assert.Equal("paid",credit.PayoutState);
        Mod.Ledger!.ReconcileLedgerCredits();seller=await Ordinary("PaySeller");Mod.Ledger.ReconcileLedgerCredits();Assert.Equal(0,Carried(seller));Assert.Equal(14,Value("player",seller.Player.PlayerUID));var sale = Assert.Single(Data.Transactions, t => t.Operation == "parcelsale"); Assert.Equal(TransactionState.Posted, sale.State); Assert.Equal(0, sale.Legs.Sum(leg => leg.Delta)); Assert.DoesNotContain(Data.Transactions, t => t.Operation == "parcel-sale-proceeds");NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task FactionSellerRequiresLeaderAndProceedsBelongToFaction()
    {
        Coins();var leader=await Ordinary("PaySellLead");var member=await Ordinary("PaySellMember");var buyer=await Ordinary("PaySellBuyer");await Found(leader,"town","Seller Town");await Join(leader,member,"Seller Town");string id=Offer();await Assign(leader,id,"Seller Town");Assert.False(Mod.Sales!.List(As(member),[id,"coins","6"]).Succeeded);Good(Mod.Sales.List(As(leader),[id,"coins","6"]));Deposit(buyer);string token=Token(Mod.Sales.Buy(As(buyer),[id,"ledger","me"]));Good(Mod.Sales.Buy(As(buyer),["confirm",token]));Assert.Equal(6,Value("faction",Find("Seller Town")!.Id));Assert.Equal(0,Value("player",leader.Player.PlayerUID));Assert.Equal(14,Value("player",buyer.Player.PlayerUID));Assert.Equal("faction",Assert.Single(Parcels.Credits()).RecipientKind);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task RejectedActionRefundsReservationButUnknownOutcomeLocksItForReview()
    {
        Coins();var buyer=await Ordinary("PayRecovery");Deposit(buyer);string id=Offer();string source=Source(As(buyer),"me",new(){CurrencyId="coins",BaseUnits=6});
        var plan=new CurrencyInventoryPlan(World.Api.World);plan.Include(buyer.Player);string token=Guid.NewGuid().ToString("N");var result=Execute(As(buyer),source,token,"parcelpurchase",id,new(){CurrencyId="coins",BaseUnits=6},plan,()=>FactionOperationResult.Error("Injected ordinary rejection"));Assert.False(result.Succeeded);Assert.False(result.RequiresRecovery,result.Message);Assert.Equal(20,Value("player",buyer.Player.PlayerUID));Assert.Equal("cancelled",Assert.Single(Data.ParcelPayments).State);
        token=Guid.NewGuid().ToString("N");plan=new CurrencyInventoryPlan(World.Api.World);plan.Include(buyer.Player);result=Execute(As(buyer),source,token,"parcelpurchase",id,new(){CurrencyId="coins",BaseUnits=6},plan,()=>FactionOperationResult.RecoveryRequired("Injected uncertainty"));Assert.True(result.RequiresRecovery);Assert.Equal(14,Value("player",buyer.Player.PlayerUID));Assert.Throws<RecoveryRequiredException>(()=>Source(As(buyer),source,new(){CurrencyId="coins",BaseUnits=1}));Assert.False(Currency.Edit(c=>c.Currencies["coins"].Items[0].DisplayName="Changed").Succeeded);Assert.False(Mod.ParcelPayments!.Recover().Succeeded);
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task ReservationWithoutJournalRefundsAndCommittedActionFinalizesAfterReload()
    {
        Coins();var buyer=await Ordinary("PayRecoverDone");Deposit(buyer);string id=Offer();string source=Source(As(buyer),"me",new(){CurrencyId="coins",BaseUnits=6});string token=Guid.NewGuid().ToString("N");Reserve(As(buyer),source,new(){CurrencyId="coins",BaseUnits=6},token,id,"parcelpurchase");Good(Mod.ParcelPayments!.Recover());Assert.Equal(20,Value("player",buyer.Player.PlayerUID));Assert.Equal("cancelled",Assert.Single(Data.ParcelPayments).State);
        token=Guid.NewGuid().ToString("N");Reserve(As(buyer),source,new(){CurrencyId="coins",BaseUnits=6},token,id,"parcelpurchase");var old=Parcels.Find(id);var plan=new CurrencyInventoryPlan(World.Api.World);plan.Include(buyer.Player);
        Good(Currency.Journal.Execute(token,"parcelpurchase",token,buyer.Player,null,new(){CurrencyId="coins",BaseUnits=6},plan,()=>Transfer(id,old,buyer,token),referenceId:id,paymentLedgerId:source,evidenceOnly:true));Mod.Factions!.Load();Parcels.Load();Good(Mod.ParcelPayments!.Recover());Assert.Equal(14,Value("player",buyer.Player.PlayerUID));Assert.Equal("complete",Data.ParcelPayments.Single(p=>p.Id==token).State);Good(Mod.ParcelPayments!.Recover());Assert.Equal(14,Value("player",buyer.Player.PlayerUID));NoEngineErrors();
    }
    private sealed class PayoutMarkerFault : IDisposable
    {
        private readonly Harmony harmony=new("factionframework.payment-payout-fault");private static bool fail;
        public PayoutMarkerFault(){fail=true;harmony.Patch(AccessTools.Method(typeof(ParcelService), "SettleCredit"), prefix:new HarmonyMethod(typeof(PayoutMarkerFault).GetMethod(nameof(Before))!));}
        public static bool Before(ref FactionOperationResult __result) { if (!fail) return true; fail = false; __result = FactionOperationResult.Error("Injected payout receipt failure."); return false; }
        public void Dispose(){fail=false;harmony.UnpatchAll(harmony.Id);}
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task LedgerCreditBeforeMarkerFailureIsNotPaidTwiceAndCommandsParseQuotedSources()
    {
        Coins();var admin=await World.JoinPlayer("PayCmdAdmin");var seller=await Ordinary("PayCmdSeller");var buyer=await Ordinary("PayCmdBuyer");string id=Offer("Quoted Parcel");await Assign(seller,id);Good(Mod.Sales!.List(As(seller),[id,"coins","6"]));Deposit(buyer);
        int start=buyer.Client.ChatLines().Count();await buyer.Say("/parcel buy \"Quoted Parcel\" ledger \"me\"");string confirm=buyer.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel buy confirm ",StringComparison.Ordinal));
        using(new PayoutMarkerFault()){await buyer.Say(confirm);}
        Assert.Equal(14,Value("player",buyer.Player.PlayerUID));Assert.Equal(6,Value("player",seller.Player.PlayerUID));Assert.Equal("pending",Assert.Single(Parcels.Credits()).PayoutState);
        await admin.Say("/ledger reconcilepayments");Assert.Contains(admin.Client.ChatLines(),s=>s.Contains("reservations reconciled"));Assert.Equal("paid",Assert.Single(Parcels.Credits()).PayoutState);Assert.Equal(6,Value("player",seller.Player.PlayerUID));var sale = Assert.Single(Data.Transactions, t => t.Operation == "parcelsale"); Assert.Equal(TransactionState.Posted, sale.State); Assert.Equal(0, sale.Legs.Sum(leg => leg.Delta)); Assert.DoesNotContain(Data.Transactions, t => t.Operation == "parcel-sale-proceeds");
        int replayStart = buyer.Client.ChatLines().Count(); await buyer.Say(confirm); Assert.Contains(buyer.Client.ChatLines().Skip(replayStart), line => line.Contains("Seller ledger credited.", StringComparison.Ordinal)); Assert.Equal(14, Value("player", buyer.Player.PlayerUID)); Assert.Equal(6, Value("player", seller.Player.PlayerUID));
        string reply=Mod.Ledger!.Inspect(As(buyer),[Assert.Single(Parcels.Credits()).Id]).Message;Assert.Contains("paid",reply);NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task SaleRestoresConfirmedRejectionAndKeepsUncertainFundsReserved()
    {
        Coins();
        var seller = await Ordinary("SaleRefundSeller");
        var buyer = await Ordinary("SaleRefundBuyer");
        string parcel = Offer();
        await Assign(seller, parcel);
        Deposit(buyer);
        var cost = new CurrencyCost { CurrencyId = "coins", BaseUnits = 6 };
        string source = Source(As(buyer), "me", cost);
        string listing = Guid.NewGuid().ToString("N");
        FactionOperationResult Run(string id, FactionOperationResult result)
        {
            var terms = new CurrencyCredit
            {
                Id = id, ListingId = listing, ParcelId = parcel, BuyerUid = buyer.Player.PlayerUID,
                RecipientUid = seller.Player.PlayerUID, CurrencyTag = "coins", BaseUnits = 6, Delivery = "ledger",
                CurrencySnapshot = JsonSerializer.Serialize(Currency.Resolve("coins")),
                CreatedUtc = DateTimeOffset.UtcNow.ToString("O")
            };
            var plan = new CurrencyInventoryPlan(World.Api.World);
            plan.Include(buyer.Player);
            return Invoke<FactionOperationResult>(Mod.ParcelPayments!, "Execute", As(buyer), source, id,
                "parcelsale", parcel, cost, plan, (Func<FactionOperationResult>)(() => result), terms, "player:" + buyer.Player.PlayerUID);
        }

        string rejected = Guid.NewGuid().ToString("N");
        Assert.False(Run(rejected, FactionOperationResult.Error("Injected ownership rejection.")).Succeeded);
        var restored = Assert.Single(Data.Transactions, t => t.Id == rejected);
        Assert.Equal(TransactionState.Rejected, restored.State);
        Assert.Equal(0, restored.Legs.Where(l => l.Endpoint == "escrow:" + rejected).Sum(l => l.Delta));
        Assert.Equal(20, Value("player", buyer.Player.PlayerUID));

        string uncertain = Guid.NewGuid().ToString("N");
        Assert.True(Run(uncertain, FactionOperationResult.RecoveryRequired("Injected uncertain ownership.")).RequiresRecovery);
        Assert.Equal(TransactionState.Pending, Assert.Single(Data.Transactions, t => t.Id == uncertain).State);
        Assert.Equal(14, Value("player", buyer.Player.PlayerUID));
        Assert.Equal(seller.Player.PlayerUID, Parcels.Find(parcel).OwnerId);
        Assert.Empty(Parcels.Credits());
        Assert.False(Mod.ParcelPayments!.Recover().Succeeded);
        Assert.Equal(0, Value("player", seller.Player.PlayerUID));
    }
}
