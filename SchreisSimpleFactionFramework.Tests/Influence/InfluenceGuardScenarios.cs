using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.MathTools;
using Xunit;
namespace SchreisSimpleFactionFramework.Tests;
public sealed partial class InfluenceScenarios
{
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task ExpiredGrantAndPreviewRequireFreshConfirmationAndNeverSubstitute()
    {
        using var selection=new SelectedMarker();var p=await Ordinary("SoiExpiry");await Found(p,"town","Expiry Town");Configure(new(){Reach=8,Founding=[Rule(InfluenceRuleKind.AdminAuthorization)]});Place(p);
        var time=DateTimeOffset.UtcNow;using var service=new InfluenceService(World.Api,Mod.FactionTypes!,Mod.Factions!,Mod.Parcels!,Mod.Currencies!,Mod.Economy!,()=>time);
        Good(service.Handle(Admin,"Expiry Town",["grant","1m"]));Good(service.Handle(Admin,"Expiry Town",["grant"]));time=time.AddSeconds(30);string token=Token(service.Handle(As(p),"Expiry Town",["found"]));time=time.AddSeconds(31);Assert.Contains("grant expired",service.Handle(As(p),"Expiry Town",["confirm",token]).Message);Assert.Empty(Data.Records);Assert.All(Data.Grants,g=>Assert.Equal("unused",g.State));
        string code = ShortCode(service.Handle(As(p), "Expiry Town", ["found"]));
        time = time.AddSeconds(60);
        Assert.False(service.Handle(As(p), "Expiry Town", ["confirm", code]).Succeeded);
        Assert.Empty(Data.Records);
        code = ShortCode(service.Handle(As(p), "Expiry Town", ["found"]));
        Good(service.Handle(As(p), "Expiry Town", ["confirm", code]));
        Assert.False(service.Handle(As(p), "Expiry Town", ["confirm", code]).Succeeded);
        Assert.Single(Data.Records);Assert.Single(Data.Grants,g=>g.State=="consumed"&&g.ExpiresUtc==null);NoEngineErrors();
    }
    private static string ShortCode(FactionOperationResult result)
    {
        Good(result);
        const string prefix = "Confirm within 60 seconds by typing: ";
        string code = result.Message.Split('\n').Single(line => line.StartsWith(prefix, StringComparison.Ordinal)).Split(' ')[^1];
        Assert.StartsWith("q-", code);
        return code;
    }

    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task RelocationKeepsIdentityReachAndDisabledStateWhileForeignOriginsAndStaleConfigReject()
    {
        using var selection=new SelectedMarker();var p=await Ordinary("SoiMove");await Found(p,"town","Move Town");Configure(new(){Reach=8,Founding=[],Relocation=[Rule(InfluenceRuleKind.ItemCost,2,"game:gear-rusty")]});Hold(p,"game:gear-rusty",10);var start=Place(p);Commit(p,"Move Town",Preview(p,"Move Town","found","Home"));var original=Data.Records.Single();Commit(p,"Move Town",Preview(p,"Move Town","disable",original.Id));
        var target=Place(p,120);string parcel=Guid.NewGuid().ToString("N");Good(Mod.Parcels!.Register(parcel,"Unowned origin",0,[ParcelSubplot.Between(target.X,target.Z,target.X,target.Z)],"admin"));Assert.False(Soi.Handle(As(p),"Move Town",["relocate",original.Id]).Succeeded);Assert.Equal(start.X,Data.Records.Single().X);
        var transfer=new ParcelAdministratorTransferService(World.Api,Mod.Parcels,Mod.Factions!);var quote=transfer.Handle(Admin,[parcel,"faction",Find("Move Town")!.Id]);Good(quote);string ownerToken=quote.Message.Split('\n').Single(line=>line.StartsWith("/parcel owner confirm ",StringComparison.Ordinal)).Split(' ')[^1];Good(transfer.Handle(Admin,["confirm",ownerToken]));Commit(p,"Move Town",Preview(p,"Move Town","relocate",original.Id));Assert.Equal(target.X,Data.Records.Single().X);Assert.Equal(8,p.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        target=Place(p,140);string token=Preview(p,"Move Town","relocate",original.Id);Configure(new(){Reach=12,Founding=[],Relocation=[Rule(InfluenceRuleKind.ItemCost,2,"game:gear-rusty")]});Assert.False(Soi.Handle(As(p),"Move Town",["confirm",token]).Succeeded);Assert.Equal(8,p.Player.InventoryManager.ActiveHotbarSlot.StackSize);
        Commit(p,"Move Town",Preview(p,"Move Town","relocate",original.Id));var moved=Data.Records.Single();Assert.Equal(original.Id,moved.Id);Assert.Equal(original.FoundedGameDays,moved.FoundedGameDays);Assert.Equal(original.FoundedSequence,moved.FoundedSequence);Assert.Equal(8,moved.Reach);Assert.False(moved.Active);Assert.Equal(target.X,moved.X);Assert.Equal(6,p.Player.InventoryManager.ActiveHotbarSlot.StackSize);using var audit=System.Text.Json.JsonDocument.Parse(Data.Operations.Last(o=>o.Kind=="relocate").Details);Assert.Equal(start.X+20,audit.RootElement.GetProperty("Before").GetProperty("X").GetInt32());Assert.Equal(target.X,audit.RootElement.GetProperty("After").GetProperty("X").GetInt32());NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task CombinedFundDissolutionIncludesTerritoryAndNeedsOnlyItsOwnConfirmation()
    {
        using var selection=new SelectedMarker();var p=await Ordinary("SoiFundClose");await Found(p,"town","Close Town");Currencies();Configure(new(){Reach=8,Founding=[]});Place(p);Commit(p,"Close Town",Preview(p,"Close Town","found"));Deposit(p,"Close Town","game:gear-rusty","coins",10);var ledger=Mod.Economy!.InspectRegister(Admin).Ledgers.Single(l=>l.OwnerId==Find("Close Town")!.Id);Good(Mod.Economy.ConfigureDisposal(As(p),ledger.Id,["policy","Destroy"]));
        int start=p.Client.ChatLines().Count();await p.Say("/ledger dissolve "+ledger.Id);var lines=p.Client.ChatLines().Skip(start).ToArray();Assert.Contains(lines,s=>s.Contains("Owned SoIs removed"));string confirm=lines.SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/ledger dissolve ",StringComparison.Ordinal));await p.Say(confirm);await World.Until(()=>Find("Close Town")==null,timeoutTicks:2400);Assert.Empty(Data.Records);Assert.Contains(Data.Operations,o=>o.Kind=="dissolve");NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task MissingRegisterAndAlteredLedgerProofPreserveOriginalBytesForReview()
    {
        using var selection=new SelectedMarker();var p=await Ordinary("SoiBadProof");await Found(p,"town","Proof Town");Currencies();Configure(new(){Reach=8,Founding=[Rule(InfluenceRuleKind.CurrencyCost,2,"coins")]});Deposit(p,"Proof Town","game:gear-rusty","coins",10);Place(p);Commit(p,"Proof Town",Preview(p,"Proof Town","found","ledger","faction:Proof Town"));
        const string key="schreissimplefactions:factiondata";byte[] valid=World.Api.WorldManager.SaveGame.GetData(key);
        try
        {
            var node=System.Text.Json.Nodes.JsonNode.Parse(valid)!;node.AsObject().Remove("Influence");byte[] missing=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(node);World.Api.WorldManager.SaveGame.StoreData(key,missing);Mod.Factions!.Load();Assert.False(Mod.Factions.IsLoaded);Assert.Equal(missing,World.Api.WorldManager.SaveGame.GetData(key));
            var broken=System.Text.Json.JsonSerializer.Deserialize<FactionWorldData>(valid)!;broken.Economy.Transactions.Single(t=>t.Operation=="influence-payment").Changes.Single().Before++;byte[] altered=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(broken);World.Api.WorldManager.SaveGame.StoreData(key,altered);Mod.Factions.Load();Assert.False(Mod.Factions.IsLoaded);Assert.Equal(altered,World.Api.WorldManager.SaveGame.GetData(key));
        }
        finally { World.Api.WorldManager.SaveGame.StoreData(key,valid);Mod.Factions!.Load();Assert.True(Mod.Factions.IsLoaded,Mod.Factions.LoadError); }
    }

}
