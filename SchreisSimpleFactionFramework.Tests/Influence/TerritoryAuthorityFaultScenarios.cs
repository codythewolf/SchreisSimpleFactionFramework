
using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Xunit;
namespace SchreisSimpleFactionFramework.Tests;
public sealed partial class InfluenceScenarios
{
    private sealed class AuthorityWriteFault : IDisposable
    {
        private readonly RegisterWriteFault fault;
        private readonly bool before, unknown;
        private int stage;
        internal bool OriginFaulted { get; private set; }
        internal bool RestorationFaulted { get; private set; }
        internal AuthorityWriteFault(bool beforeWrite, bool uncertain)
        {
            before = beforeWrite; unknown = uncertain;
            fault = new RegisterWriteFault(Before, After);
        }
        private static bool Consumed(byte[] bytes) => JsonSerializer.Deserialize<ParcelWorldData>(bytes)!.Authority.Authorizations.Any(g => g.State == "consumed");
        private void Before(string key, byte[] bytes)
        {
            if (key != ParcelService.DataKey) return;
            if (stage == 1 && unknown) { RestorationFaulted = true; throw new IOException("Injected authority restoration failure"); }
            if (stage == 0 && before && Consumed(bytes)) { stage = 1; OriginFaulted = true; throw new IOException("Injected authority before-write failure"); }
        }
        private void After(string key, byte[] bytes)
        {
            if (key == ParcelService.DataKey && stage == 0 && !before && Consumed(bytes))
            { stage = 1; OriginFaulted = true; throw new IOException("Injected authority accepted-write failure"); }
        }
        public void Dispose() { stage = 2; fault.Dispose(); }
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=180000)]
    public async Task AuthorityKnownStoreFailuresRestoreFeeAndApprovalWhileUncertaintyRetainsAcceptedProof()
    {
        using var selection=new SelectedMarker();var gov=await Ordinary("FaultRuleGov");var owner=await Ordinary("FaultRuleOwner");await Found(gov,"town","Fault Governor");await Found(owner,"town","Fault Foreign");Configure(new(){Reach=16,Founding=[]});Place(gov);Commit(gov,"Fault Governor",Preview(gov,"Fault Governor","found"));LandFees();Currencies();Good(Mod.Wilderness!.Configure(Admin,["fees","coins","2","0"]));Hold(owner,"game:gear-rusty",10);string id=ClaimSelection(owner,"Fault Land","Fault Foreign");Policy(gov,"Fault Governor","grant","faction","Fault Foreign","acquire","selection:"+id);
        foreach (bool before in new[] { true, false })
        {
            string token = ClaimPreview(owner);
            using (var fault = new AuthorityWriteFault(before, false))
            {
                var result = Mod.Wilderness.Claim(As(owner), ["confirm", token]);
                Assert.True(fault.OriginFaulted, "Expected the configured native write failure to fire.");
                Assert.False(fault.RestorationFaulted);
                Assert.False(result.Succeeded); Assert.False(result.RequiresRecovery, result.Message);
            }
            Assert.Empty(Mod.Parcels!.Snapshot().Parcels);
            Assert.Equal("unused", Authority.Inspect(Admin).Authorizations.Single().State);
            Assert.Equal(10, owner.Player.InventoryManager.ActiveHotbarSlot.StackSize);
            Assert.Empty(World.Api.World.Claims.All);
        }
        string final = ClaimPreview(owner);
        using (var fault = new AuthorityWriteFault(false, true))
        {
            var result = Mod.Wilderness.Claim(As(owner), ["confirm", final]);
            Assert.True(fault.OriginFaulted); Assert.True(fault.RestorationFaulted);
            Assert.True(result.RequiresRecovery, result.Message);
        }
        Assert.Equal(8,owner.Player.InventoryManager.ActiveHotbarSlot.StackSize);var accepted=JsonSerializer.Deserialize<ParcelWorldData>(World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey))!;Assert.Equal("consumed",accepted.Authority.Authorizations.Single().State);Assert.Contains(final,accepted.CompletedPurchaseTransactionIds);Assert.Single(accepted.Parcels);Assert.Throws<RecoveryRequiredException>(()=>Authority.Inspect(Admin));
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task AuthorityExpiryRejectsCommitAndDoesNotConsumeOrCharge()
    {
        using var selection=new SelectedMarker();var gov=await Ordinary("ExpireRuleGov");var owner=await Ordinary("ExpireRuleOwner");await Found(gov,"town","Expiry Governor");await Found(owner,"town","Expiry Foreign");Configure(new(){Reach=16,Founding=[]});Place(gov);Commit(gov,"Expiry Governor",Preview(gov,"Expiry Governor","found"));LandFees();string id=ClaimSelection(owner,"Expiring Land","Expiry Foreign");Policy(gov,"Expiry Governor","grant","faction","Expiry Foreign","acquire","selection:"+id,"1h");string token=ClaimPreview(owner);var date=DateTimeOffset.UtcNow;
        var current=Mod.Authority!;current.Dispose();using var timed=new ParcelAuthorityService(World.Api,Mod.Factions!,Mod.FactionTypes!,Mod.Parcels!,()=>date.AddHours(2));timed.Start();Assert.False(Mod.Wilderness!.Claim(As(owner),["confirm",token]).Succeeded);Assert.Equal("unused",timed.Inspect(Admin).Authorizations.Single().State);Assert.Empty(Mod.Parcels!.Snapshot().Parcels);NoEngineErrors();
    }
    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task AuthoritySourceGateRejectsReentrantFactionChangeDuringNativeProjection()
    {
        var leader=await Ordinary("GateRuleOwner");await Found(leader,"town","Gate Governor");using(var guard=Mod.Factions!.TerritoryGate.Projection()){var policy=Find("Gate Governor")!.EstablishmentPolicy.Copy();policy.AllowForeignNeutralFactions=true;var result=Mod.Factions.SetEstablishmentPolicy(As(leader),Find("Gate Governor")!.Id,policy,0);Assert.False(result.Succeeded);Assert.False(Find("Gate Governor")!.EstablishmentPolicy.AllowForeignNeutralFactions);}Policy(leader,"Gate Governor","neutral","true");Assert.True(Find("Gate Governor")!.EstablishmentPolicy.AllowForeignNeutralFactions);NoEngineErrors();
    }

    [AtlasScenario(FreshWorld=true,TimeoutMs=120000)]
    public async Task AuthorityLegacyWorldsMigrateWithExactBackupsAndTrackOnceWhileCorruptionRemainsBlocked()
    {
        using var selection=new SelectedMarker();var gov=await Ordinary("MigrateRuleGov");var owner=await Ordinary("MigrateRuleOwn");await Found(gov,"town","Migrated Governor");Configure(new(){Reach=16,Founding=[]});Place(gov);Commit(gov,"Migrated Governor",Preview(gov,"Migrated Governor","found"));LandFees();string id=ClaimSelection(owner,"Migrated Land",null);Good(Mod.Wilderness!.Claim(As(owner),["confirm",ClaimPreview(owner)]));
        const string rootKey="schreissimplefactions:factiondata";var faction=System.Text.Json.Nodes.JsonNode.Parse(World.Api.WorldManager.SaveGame.GetData(rootKey))!;faction["SchemaVersion"]=8;faction.AsObject().Remove("Territory");foreach(var f in faction["Factions"]!.AsArray())f!.AsObject().Remove("EstablishmentPolicy");byte[] factionLegacy=JsonSerializer.SerializeToUtf8Bytes(faction);
        var parcel=System.Text.Json.Nodes.JsonNode.Parse(World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey))!;parcel["SchemaVersion"]=1;parcel.AsObject().Remove("Authority");parcel.AsObject().Remove("Taxes");byte[] parcelLegacy=JsonSerializer.SerializeToUtf8Bytes(parcel);World.Api.WorldManager.SaveGame.StoreData(rootKey,factionLegacy);World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey,parcelLegacy);Mod.Factions!.Load();Assert.True(Mod.Factions.IsLoaded,Mod.Factions.LoadError);Mod.Parcels!.Load();Assert.True(Mod.Parcels.IsLoaded,Mod.Parcels.LoadError);var data=Authority.Inspect(Admin);Assert.Equal("tracked",data.Parcels[id].Continuity.Single().Provenance);Assert.Equal(factionLegacy,World.Api.WorldManager.SaveGame.GetData(rootKey+":backup-v8"));Assert.Equal(parcelLegacy,World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey+":backup-v1"));var unchanged=JsonSerializer.Serialize(data);Mod.Factions.Load();Mod.Parcels.Load();Assert.Equal(unchanged,JsonSerializer.Serialize(Authority.Inspect(Admin)));
        byte[] good=World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey);var corrupt=System.Text.Json.Nodes.JsonNode.Parse(good)!;corrupt["Authority"]!["Parcels"]![id]!["Continuity"]![0]!["GameDays"]=999;byte[] bad=JsonSerializer.SerializeToUtf8Bytes(corrupt);World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey,bad);Mod.Parcels.Load();Assert.False(Mod.Parcels.IsLoaded);Assert.Equal(bad,World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey));World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey,good);Mod.Parcels.Load();Assert.True(Mod.Parcels.IsLoaded,Mod.Parcels.LoadError);Good(Authority.Reconcile());
    }
}
