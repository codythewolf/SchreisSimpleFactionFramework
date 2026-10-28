using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using HarmonyLib;
using Vintagestory.API.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class ReviewBatchScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task DocumentUnknownRollbackCreatesDurableInventoryReview()
    {
        var admin = await World.JoinPlayer("DocFaultAdmin"); var owner = await Ordinary("DocFaultOwner");
        string id = Register("Document Fault"); await Assign(admin, id, "player DocFaultOwner");
        var harmony = new Harmony("factionframework.reviewbatch.documentsetter");
        harmony.Patch(typeof(ItemSlot).GetProperty(nameof(ItemSlot.Itemstack))!.SetMethod!, postfix: new HarmonyMethod(typeof(ReviewBatchScenarios).GetMethod(nameof(AfterSlotWrite))!));
        try
        {
            failSlot = owner.Player.InventoryManager.ActiveHotbarSlot; failBefore = false; foreignAfterWrite = armed = true;
            var result = Mod.Documents!.Issue(As(owner), id); Assert.True(result.RequiresRecovery, result.Message);
            Assert.Equal("preserve", failSlot.Itemstack!.Attributes.GetString("foreign"));
            var review = Assert.Single(Currency.Journal.Transactions); Assert.Equal("inventoryreview", review.Kind); Assert.Equal("review", review.State);
            Assert.Contains(review.Id, result.Message); Currency.Journal.Load(); Assert.Throws<InvalidOperationException>(() => Currency.Journal.EnsureReady(owner.Player));
            Assert.False(Mod.Documents.Issue(As(owner), id).Succeeded);
        }
        finally { armed = foreignAfterWrite = false; failSlot = null; harmony.UnpatchAll(harmony.Id); }
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task PromotionUnknownWorldOutcomePreservesItemsAndRecordsInventoryReview()
    {
        var leader = await Ordinary("PromoFaultLead"); var member = await Ordinary("PromoFaultUser");
        await Found(leader, "town", "Promotion Review");
        await leader.Say("/faction rank \"Promotion Review\" entry initiate"); await Join(leader, member, "Promotion Review");
        await leader.Say("/faction promotion \"Promotion Review\" item game:gear-rusty 2 consume");
        await leader.Say("/faction promotion \"Promotion Review\" enabled true"); await member.GiveItem("game:gear-rusty", 5);
        byte[] original = World.Api.WorldManager.SaveGame.GetData(FactionKey);
        try
        {
            using (new StorageFault(this, FactionKey, restorationFails: true, candidateContains: "Promotion Review")) await member.Say("/faction submitpromotion \"Promotion Review\"");
            Assert.Equal(3, Balance(member)); Assert.False(Mod.Factions!.IsLoaded);
            var review = Assert.Single(Currency.Journal.Transactions, t => t.Kind == "inventoryreview"); Assert.Equal("review", review.State);
            var stored = JsonSerializer.Deserialize<FactionWorldData>(World.Api.WorldManager.SaveGame.GetData(FactionKey))!;
            Assert.Equal("member", FactionRanks.Rank(Assert.Single(stored.Factions), member.Player.PlayerUID).Id);
            Currency.Journal.Load(); Assert.Throws<InvalidOperationException>(() => Currency.Journal.EnsureReady(member.Player)); Assert.Equal(3, Balance(member));
        }
        finally { World.Api.WorldManager.SaveGame.StoreData(FactionKey, original); Mod.Factions!.Load(); }
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task InitialNativeLinkAfterWriteFailureRestoresUnlinkedRegisterAndRemovesProjection()
    {
        string id = Register("Legacy Link"); var data = Parcels.Snapshot();
        data.Parcels.Single(p => p.Id == id).NativeProtectionLinked = false;
        foreach (var c in World.Api.World.Claims.All.Where(c => c.Description == ParcelNativeProtection.Marker(id)).ToArray()) World.Api.World.Claims.Remove(c);
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(data)); Parcels.Load();
        using (new StorageFault(this, ParcelService.DataKey)) Assert.False(Parcels.ReconcileProtection().Succeeded);
        var stored = JsonSerializer.Deserialize<ParcelWorldData>(World.Api.WorldManager.SaveGame.GetData(ParcelService.DataKey))!;
        Assert.False(Assert.Single(stored.Parcels).NativeProtectionLinked);
        Assert.DoesNotContain(World.Api.World.Claims.All, c => c.Description == ParcelNativeProtection.Marker(id));
        Assert.False(Parcels.Find(id).NativeProtectionLinked);
        Good(Parcels.ReconcileProtection()); Assert.True(Parcels.Find(id).NativeProtectionLinked);
        Assert.Single(World.Api.World.Claims.All, c => c.Description == ParcelNativeProtection.Marker(id)); NoEngineErrors();
    }
}
