using System.Text;
using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using HarmonyLib;
using Vintagestory.API.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class EconomyScenarios
{
    private const string FactionDataKey="schreissimplefactions:factiondata";
    private sealed class FailStore : IDisposable
    {
        private readonly RegisterWriteFault fault;
        private static bool restoreFails;
        private static string operation="";
        private static int stage;
        internal FailStore(string op, bool uncertain = false)
        {
            operation = op;
            restoreFails = uncertain;
            stage = 0;
            fault = new RegisterWriteFault((key, _) => Before(key), After);
        }

        public static void Before(string __0){if(__0==FactionDataKey&&stage==1&&restoreFails)throw new IOException("Injected restoration failure before write.");}
        public static void After(string __0,byte[] __1)
        {
            if(__0!=FactionDataKey||stage!=0)return;
            var world=JsonSerializer.Deserialize<FactionWorldData>(__1)!;
            var latest = world.Economy.Transactions.LastOrDefault();
            if (latest?.Operation != operation || latest.State != TransactionState.Posted) return;
            stage=1;throw new IOException("Injected storage failure after accepting economy write.");
        }
        public void Dispose(){stage=2;operation="";fault.Dispose();}
    }

    private static Action? nestedWrite;
    public static void AfterEconomyInventoryApply()
    {
        if (nestedWrite == null) return;
        var action=nestedWrite; nestedWrite=null; action();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task UnknownOrMismatchedStoredDefinitionsCannotBeConvertedDuringCatalogueMigration()
    {
        Coins();var p=await Ordinary("VaultBadRef");Hold(p,"game:gear-rusty",3);Good(Eco.Deposit(As(p),"me","coins"));
        byte[] valid=World.Api.WorldManager.SaveGame.GetData(FactionDataKey);string fingerprint=Currency.Fingerprint;
        try
        {
            foreach(bool unknown in new[]{false,true})
            {
                var broken=JsonSerializer.Deserialize<FactionWorldData>(valid)!;var group=broken.Economy.Ledgers.Single(l=>l.OwnerKind=="player").Currencies.Single().Coins.Single();
                if(unknown)group.EntryId="missing_legacy_entry";else group.UnitValue=2;
                World.Api.WorldManager.SaveGame.StoreData(FactionDataKey,JsonSerializer.SerializeToUtf8Bytes(broken));Mod.Factions!.Load();Assert.True(Mod.Factions.IsLoaded);
                var result=Currency.Edit(c=>c.Currencies["coins"].DisplayName="Migration must reject");Assert.False(result.Succeeded);Assert.Contains(unknown?"unknown previous":"previous catalogue",result.Message);Assert.Equal(fingerprint,Currency.Fingerprint);
                var retained=Data.Ledgers.Single(l=>l.OwnerKind=="player").Currencies.Single().Coins.Single();Assert.Equal(group.EntryId,retained.EntryId);Assert.Equal(group.UnitValue,retained.UnitValue);Assert.Equal(3,retained.Quantity);
            }
        }
        finally{World.Api.WorldManager.SaveGame.StoreData(FactionDataKey,valid);Mod.Factions!.Load();Eco.Initialize();}
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task FailedEconomyInitializationRejectsCatalogueEditsUntilExplicitRepair()
    {
        Coins();var p=await Ordinary("VaultConfig");Hold(p,"game:gear-rusty",4);Good(Eco.Deposit(As(p),"me","coins"));string before=Currency.Fingerprint;
        World.Api.StoreModConfig(new EconomyConfig{SchemaVersion=99},EconomyService.ConfigName);Eco.Initialize();
        var r=Currency.Edit(c=>c.Currencies["coins"].DisplayName="uncommitted edit");Assert.False(r.Succeeded);Assert.Equal(before,Currency.Fingerprint);Assert.Equal(4,Value(p));
        World.Api.StoreModConfig(new EconomyConfig(),EconomyService.ConfigName);var admin=await World.JoinPlayer("VaultConfigAdmin");await admin.Say("/ledger reconcilecatalogue");
        Assert.Contains("Ledger ",Eco.Describe(As(p),"me"));Assert.Equal(4,Value(p)); // Expected invalid-configuration diagnostic.
    }

    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task ReentrantDifferentLedgerChangeCannotBeOverwrittenByPreparedInventoryOperation()
    {
        Coins();var a=await Ordinary("VaultReenterA");var b=await Ordinary("VaultReenterB");
        Hold(b,"game:gear-rusty",5);Good(Eco.Deposit(As(b),"me","coins"));Eco.Describe(As(a),"me");Hold(a,"game:gear-rusty",10);
        using var harmony=new HarmonyScopeForEconomy();
        var slot=a.Player.InventoryManager.ActiveHotbarSlot;
        nestedWrite=()=>
        {
            Assert.Equal(7,slot.StackSize);
            Good(Eco.Charge(Admin,"player:VaultReenterB",new(){CurrencyId="coins",BaseUnits=1},"nested inventory callback"));
        };
        try
        {
            var result=Eco.Deposit(As(a),"me","coins",3);Assert.False(result.Succeeded);Assert.False(result.RequiresRecovery,result.Message);
            Assert.Equal(10,slot.StackSize);Assert.Empty(Ledger("player",a.Player.PlayerUID).Currencies);Assert.Equal(4,Value(b));
            Assert.Equal("rolledback",Currency.Journal.Transactions.Last().State);NoEngineErrors();
        }
        finally {nestedWrite=null;}
    }
    private sealed class HarmonyScopeForEconomy : IDisposable
    {
        private readonly Harmony harmony=new("factionframework.economy-reentrant");
        internal HarmonyScopeForEconomy()=>harmony.Patch(AccessTools.Method(typeof(CurrencyInventoryPlan), nameof(CurrencyInventoryPlan.Apply)),postfix:new HarmonyMethod(typeof(EconomyScenarios).GetMethod(nameof(AfterEconomyInventoryApply))!));
        public void Dispose()=>harmony.UnpatchAll(harmony.Id);
    }

    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task KnownDepositFailureRestoresWalletAndRegisterWithoutReplayOnReload()
    {
        Coins();var p=await Ordinary("VaultKnown");Hold(p,"game:gear-rusty",10);Eco.Describe(As(p),"me");
        using(new FailStore("deposit")){var r=Eco.Deposit(As(p),"me","coins",3);Assert.False(r.Succeeded);Assert.False(r.RequiresRecovery,r.Message);}
        Assert.Equal(10,p.Player.InventoryManager.ActiveHotbarSlot.StackSize);Assert.Empty(Ledger("player",p.Player.PlayerUID).Currencies);
        Mod.Factions!.Load();Currency.Journal.Load();Eco.Initialize();Currency.Journal.EnsureReady(p.Player);
        var receipt = Assert.Single(Currency.Journal.Transactions);
        Assert.Equal("rolledback", receipt.State);
        var transaction = Assert.Single(Data.Transactions, t => t.Id == receipt.Id);
        Assert.Equal(TransactionState.Rejected, transaction.State);
        Assert.Empty(transaction.Legs);
        Assert.Equal(10,p.Player.InventoryManager.ActiveHotbarSlot.StackSize); // Expected injected storage diagnostic.
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task UncertainDepositRetainsDeductionAndReviewEvidenceUntilKnownRecovery()
    {
        Coins();var p=await Ordinary("VaultUncertain");Hold(p,"game:gear-rusty",10);Eco.Describe(As(p),"me");
        using(new FailStore("deposit",true)){var r=Eco.Deposit(As(p),"me","coins",3);Assert.True(r.RequiresRecovery,r.Message);}
        Assert.Equal(7,p.Player.InventoryManager.ActiveHotbarSlot.StackSize);var t=Assert.Single(Currency.Journal.Transactions);Assert.Equal("review",t.State);Assert.False(Mod.Factions!.IsLoaded);
        Mod.Factions.Load();Currency.Journal.Load();Eco.Initialize();Assert.Equal(3,Value(p));Assert.Throws<InvalidOperationException>(()=>Currency.Journal.EnsureReady(p.Player));
        var posted = Assert.Single(Data.Transactions, entry => entry.Id == t.Id);
        Assert.Equal(TransactionState.Posted, posted.State);
        Assert.Contains("requires review", posted.Outcome, StringComparison.Ordinal);
        var admin=await World.JoinPlayer("VaultRecovery");await admin.Say("/ledger recover "+t.Id+" \"verified accepted deposit\"");Assert.Equal("committed",Currency.Journal.Transactions.Single().State);Assert.Equal(7,p.Player.InventoryManager.ActiveHotbarSlot.StackSize);Assert.Equal(3,Value(p));
        Assert.Empty(Assert.Single(Data.Transactions, entry => entry.Id == t.Id).Outcome);
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task CatalogueFailureLeavesDurableIntentAndReloadCompletesConversionExactlyOnce()
    {
        Coins();var p=await Ordinary("VaultCatalog");Hold(p,"game:ingot-copper",3);Good(Eco.Deposit(As(p),"me","coins"));
        using(new FailStore("catalogue-committed"))
        {
            var result=Currency.Edit(c=>c.Currencies["coins"].Items.RemoveAll(i=>i.Id=="2"));Assert.True(result.RequiresRecovery,result.Message);
        }
        Assert.NotNull(Data.CatalogueIntent);Assert.Throws<RecoveryRequiredException>(()=>Eco.Describe(As(p),"me"));
        string transactionId = Data.CatalogueIntent!.TransactionId;
        Assert.Equal(TransactionState.Pending, Assert.Single(Data.Transactions, t => t.Id == transactionId).State);
        Good(Currency.Load());Assert.Null(Data.CatalogueIntent);Assert.Equal(30,Value(p));Assert.Equal(1,Ledger("player",p.Player.PlayerUID).Currencies.Single().Coins.Single(g=>g.EntryId=="3").Quantity);Assert.Equal(10,Ledger("player",p.Player.PlayerUID).Currencies.Single().Coins.Single(g=>g.EntryId=="1").Quantity);
        Good(Currency.Load());Assert.Equal(30,Value(p));
        var conversion = Assert.Single(Data.Transactions, t => t.Id == transactionId);
        Assert.Equal(TransactionState.Posted, conversion.State);
        Assert.Contains(conversion.Changes, c => c.BeforeEntryId == "2" && c.After == 0);
        Assert.Empty(conversion.Legs); // The conversion preserved total base-unit value.
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task EmptyUnrepresentableCatalogueChangeRejectsAndFrozenAdjustmentsAreExplicit()
    {
        Coins();var p=await Ordinary("VaultAdjust");Hold(p,"game:gear-rusty",9);Good(Eco.Deposit(As(p),"me","coins"));string before=Currency.Fingerprint;
        Assert.False(Currency.Edit(c=>{c.Currencies["coins"].Enabled=false;c.Currencies["coins"].Items.Clear();}).Succeeded);Assert.Equal(before,Currency.Fingerprint);Assert.Equal(9,Value(p));
        Assert.False(Eco.Adjust(As(p),"me","coins","add","1",1,"not admin").Succeeded);
        Good(Eco.Freeze(Admin,"player:VaultAdjust",true,"investigation"));Assert.False(Eco.Pay(As(p),"me","server","coins",1).Succeeded);Assert.False(Eco.Adjust(Admin,"player:VaultAdjust","coins","add","1",1,"").Succeeded);
        Good(Eco.Adjust(Admin,"player:VaultAdjust","coins","add","1",2,"reconciled correction"));Assert.Equal(11,Value(p));Good(Eco.Freeze(Admin,"player:VaultAdjust",false,"correction complete"));
        string id=Guid.NewGuid().ToString("N");Good(Eco.Charge(As(p),"me",new(){CurrencyId="coins",BaseUnits=1},"test fee",id));Assert.False(Eco.Charge(As(p),"me",new(){CurrencyId="coins",BaseUnits=1},"test fee",id).Succeeded);Assert.Equal(10,Value(p));
        Assert.Contains(Data.Transactions,t=>t.Operation=="administrator-adjustment"&&t.Changes.Single().Before==9&&t.Changes.Single().After==11);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task DestroyAndServerTransferDoNotRequireClearingFundedLedgers()
    {
        Coins();var a=await Ordinary("VaultDestroy");var b=await Ordinary("VaultServer");
        foreach(var row in new[]{(Player:a,Name:"Destroy Town",Policy:"Destroy"),(Player:b,Name:"Server Town",Policy:"Server")})
        {
            await Found(row.Player,"town",row.Name);Hold(row.Player,"game:gear-rusty",7);Good(Eco.Deposit(As(row.Player),"faction:"+row.Name,"coins"));var l=Ledger("faction",Find(row.Name)!.Id);
            Good(Eco.ConfigureDisposal(As(row.Player),l.Id,["policy",row.Policy]));int start=row.Player.Client.ChatLines().Count();await row.Player.Say("/ledger dissolve "+l.Id);string confirm=row.Player.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/ledger dissolve ",StringComparison.Ordinal));await row.Player.Say(confirm);await World.Until(()=>Find(row.Name)==null,timeoutTicks:2400);Assert.True(Data.Ledgers.Single(x=>x.Id==l.Id).Closed);
            var posting = Assert.Single(Data.Transactions, t => t.Operation == "faction-dissolved" && t.LedgerIds.Contains(l.Id));
            Assert.Equal(TransactionState.Posted, posting.State);
            string destination = row.Policy == "Destroy"
                ? "system:destroyed" : "ledger:" + Data.Ledgers.Single(l => l.OwnerKind == "server").Id;
            Assert.Equal([new TransactionLeg("ledger:" + l.Id, "coins", -7), new TransactionLeg(destination, "coins", 7)], posting.Legs);
            Assert.Equal(row.Policy == "Destroy" ? 1 : 2, posting.LedgerIds.Count);
        }
        Assert.Equal(7,Data.Ledgers.Single(l=>l.OwnerKind=="server").Currencies.Single().Value);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task DissolutionHoldingsChangeInvalidatesPreviewAndFailedRemovalReleasesApproval()
    {
        Coins();var lead=await Ordinary("VaultStale");await Found(lead,"province","Stale Province");await Found(lead,"town","Stale Town","Stale Province");Hold(lead,"game:gear-rusty",10);Good(Eco.Deposit(As(lead),"faction:Stale Province","coins",5));var l=Ledger("faction",Find("Stale Province")!.Id);
        int start=lead.Client.ChatLines().Count();await lead.Say("/ledger dissolve "+l.Id);string confirm=lead.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/ledger dissolve ",StringComparison.Ordinal));Good(Eco.Deposit(As(lead),l.Id,"coins",1));await lead.Say(confirm);Assert.False(Find("Stale Province")!.RemovalPending);Assert.Null(Ledger("faction",Find("Stale Province")!.Id).Dissolution);
        start=lead.Client.ChatLines().Count();await lead.Say("/ledger dissolve "+l.Id);confirm=lead.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/ledger dissolve ",StringComparison.Ordinal));await lead.Say(confirm);Assert.False(Find("Stale Province")!.RemovalPending);Assert.Null(Ledger("faction",Find("Stale Province")!.Id).Dissolution);Assert.Equal(6,Ledger("faction",Find("Stale Province")!.Id).Currencies.Single().Value);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task ReleaseSchemaRejectsClosedDevelopmentAndMissingEconomyWithoutReplacingData()
    {
        Coins();var p=await Ordinary("VaultSchema");Hold(p,"game:gear-rusty",4);Good(Eco.Deposit(As(p),"me","coins"));
        var save = World.Api.WorldManager.SaveGame;
        var original = save.GetData(FactionDataKey);
        var old = System.Text.Json.Nodes.JsonNode.Parse(original)!;
        old.AsObject().Remove("Format");
        old["SchemaVersion"] = 9;
        var missing = System.Text.Json.Nodes.JsonNode.Parse(original)!;
        missing.AsObject().Remove("Economy");
        foreach (var invalid in new[] { old, missing })
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(invalid);
            save.StoreData(FactionDataKey, bytes);
            if (ReferenceEquals(invalid, old))
            {
                var error = Assert.Throws<RecoveryRequiredException>(() => EconomyStartupSelection.Read(World.Api, "legacy"));
                Assert.Contains("Closed-development saves are unsupported", error.Message);
            }
            Mod.Factions!.Load();
            Assert.False(Mod.Factions.IsLoaded);
            Mod.Factions.Save();
            Assert.Equal(bytes, save.GetData(FactionDataKey));
        }
        save.StoreData(FactionDataKey, original);
        Mod.Factions!.Load();
        Eco.Initialize();
        Assert.Equal(4, Value(p));
    }
}
