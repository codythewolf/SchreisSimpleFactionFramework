using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;
public sealed class ParcelGiftRestartSeed : IDisposable
{
    public static string SeedPath {get;}=Path.Combine(Path.GetDirectoryName(typeof(ParcelGiftRestartSeed).Assembly.Location)!,"ParcelGiftRestartSeeds");
    public ParcelGiftRestartSeed()
    {
        Directory.CreateDirectory(SeedPath);Clear();Directory.CreateDirectory(Path.Combine(SeedPath,"ModConfig"));
        FixtureConfiguration.CopyDefaults(Path.Combine(Path.GetDirectoryName(typeof(ParcelGiftRestartSeed).Assembly.Location)!,"Fixtures","ModConfig","factionframework.json"),Path.Combine(SeedPath,"ModConfig","factionframework.json"));
    }
    public void Dispose()=>Clear();
    private static void Clear()
    {
        string root=Path.GetFullPath(SeedPath)+Path.DirectorySeparatorChar;
        foreach(string file in Directory.EnumerateFiles(SeedPath,"*",SearchOption.AllDirectories))
        {if(!Path.GetFullPath(file).StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Unsafe seed path.");File.Delete(file);}
    }
}
[AtlasDataFiles("ParcelGiftRestartSeeds")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer","SchreisSimpleFactionFramework.Tests")]
public sealed class ParcelGiftRestartScenarios : StabilityScenarioBase,IClassFixture<ParcelGiftRestartSeed>
{

    private FactionFrameworkModSystem Mod=>World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private ParcelService Parcels=>Mod.Parcels!;
    private CurrencyService Currency=>Mod.Currencies!;
    private ParcelGiftService Gifts=>Mod.Gifts!;
    private static string acceptedId="",pendingId="",offerId="",pendingOffer="",giverUid="",recipientUid="",transaction="",snapshot="";
    private static Caller CallerFor(ITestPlayer p)=>new(){Player=p.Player,Type=EnumCallerType.Player};
    private static string Offer(FactionOperationResult r){Assert.True(r.Succeeded,r.Message);return r.Message.Split('\n').Single(s=>s.StartsWith("Gift offer ID: ",StringComparison.Ordinal)).Split(' ')[^1];}
    private long Balance(ITestPlayer p)=>new[]{GlobalConstants.hotBarInvClassName,GlobalConstants.backpackInvClassName}.SelectMany(n=>p.Player.InventoryManager.GetOwnInventory(n)).Where(s=>s!=null&&s is not ItemSlotBackpack&&!s.Empty).Sum(s=>s.Itemstack!.Item?.Code.ToString()=="game:gear-rusty"?(long)s.StackSize:0);
    [AtlasScenario(TimeoutMs=180000)]
    public async Task S01_SaveAcceptedGiftAndUnacceptedOfferAlongsidePaidAcquisition()
    {
        var admin=await World.JoinPlayer("GiftRestAdmin");var giver=await Ordinary("GiftRestGiver");var recipient=await Ordinary("GiftRestRecv");giverUid=giver.Player.PlayerUID;recipientUid=recipient.Player.PlayerUID;
        Assert.True(Currency.Edit(c=>c.Currencies["coins"]=new(){Enabled=true,DisplayName="Coins",Items=[new(){Id="1",DisplayName="Coin",ItemCode="game:gear-rusty",BaseUnits=1}]}).Succeeded);
        await admin.Say("/parcel wilderness fees coins 1 0");await admin.Say("/parcel wilderness enable true");await giver.GiveItem("game:gear-rusty",10);await giver.Say("/parcel claim new \"Gifted Restart\"");giver.Player.Entity.Pos.X=100.5;giver.Player.Entity.Pos.Z=100.5;await giver.Say("/parcel claim start");giver.Player.Entity.Pos.X=101.5;giver.Player.Entity.Pos.Z=101.5;await giver.Say("/parcel claim end");await giver.Say("/parcel claim add");int start=giver.Client.ChatLines().Count();await giver.Say("/parcel claim preview");await giver.Say(giver.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel claim confirm ",StringComparison.Ordinal)));
        acceptedId=Assert.Single(Parcels.Snapshot().Parcels).Id;transaction=Assert.Single(Currency.Journal.Transactions).Id;Assert.Equal(9,Balance(giver));offerId=Offer(Gifts.Handle(CallerFor(giver),[acceptedId,"player","GiftRestRecv"]));var result=Gifts.Handle(CallerFor(recipient),["accept",offerId]);Assert.True(result.Succeeded,result.Message);snapshot=JsonSerializer.Serialize(Parcels.Find(acceptedId));Assert.True(Parcels.HasCompletedPurchaseTransaction(transaction));
        pendingId=Guid.NewGuid().ToString("N");Assert.True(Parcels.Register(pendingId,"Pending Restart",0,[ParcelSubplot.Between(102,100,103,101)],"test-admin").Succeeded);start=admin.Client.ChatLines().Count();await admin.Say($"/parcel owner {pendingId} player GiftRestGiver");await admin.Say(admin.Client.ChatLines().Skip(start).SelectMany(s=>s.Split('\n')).Single(s=>s.StartsWith("/parcel owner confirm ",StringComparison.Ordinal)));pendingOffer=Offer(Gifts.Handle(CallerFor(giver),[pendingId,"player","GiftRestRecv"]));
        await Disconnect(admin,giver,recipient);await FlushNativeFiles();
        foreach(string part in new[]{"ModConfig","Playerdata","FactionFrameworkCurrency"}){string source=World.Api.GetOrCreateDataPath(part);foreach(string file in Directory.EnumerateFiles(source,"*.json",SearchOption.AllDirectories)){string target=Path.Combine(ParcelGiftRestartSeed.SeedPath,part,Path.GetRelativePath(source,file));Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target,true);}}
        NoEngineErrors();
    }
    [AtlasScenario(RestartWorld=true,TimeoutMs=180000)]
    public async Task S02_RestartRetainsAcceptedOwnershipEvidenceButDropsUnacceptedOffers()
    {
        Assert.Equal(snapshot,JsonSerializer.Serialize(Parcels.Find(acceptedId)));Assert.Equal(recipientUid,Parcels.Find(acceptedId).OwnerId);Assert.Equal(giverUid,Parcels.Find(pendingId).OwnerId);Assert.Equal(offerId,Parcels.Find(acceptedId).OwnershipHistory[^1].Gift!.OfferId);Assert.Equal(giverUid,Parcels.Find(acceptedId).OwnershipHistory[^1].Gift!.GiverUid);Assert.True(Parcels.HasCompletedPurchaseTransaction(transaction));Assert.Equal("active (owner only)",Parcels.ProtectionStatus(acceptedId));
        var giver=await Ordinary("GiftRestGiver");var recipient=await Ordinary("GiftRestRecv");Assert.Equal(giverUid,giver.Player.PlayerUID);Assert.Equal(recipientUid,recipient.Player.PlayerUID);Assert.Equal(9,Balance(giver));Assert.Equal(0,Balance(recipient));Assert.Equal("committed",Assert.Single(Currency.Journal.Transactions).State);
        Assert.Contains("No pending",Gifts.Handle(CallerFor(recipient),["list"]).Message);Assert.False(Gifts.Handle(CallerFor(recipient),["accept",pendingOffer]).Succeeded);Assert.False(Gifts.Handle(CallerFor(recipient),["accept",offerId]).Succeeded);Assert.Equal(giverUid,Parcels.Find(pendingId).OwnerId);
        string replacement=Offer(Gifts.Handle(CallerFor(giver),[pendingId,"player","GiftRestRecv"]));Assert.NotEqual(pendingOffer,replacement);var accepted=Gifts.Handle(CallerFor(recipient),["accept",replacement]);Assert.True(accepted.Succeeded,accepted.Message);Assert.Equal(recipientUid,Parcels.Find(pendingId).OwnerId);Assert.Equal(2,Parcels.Snapshot().Parcels.Count);Assert.Equal(2,World.Api.World.Claims.All.Count);Assert.Equal(9,Balance(giver));Assert.Single(Currency.Journal.Transactions);NoEngineErrors();
    }
}
