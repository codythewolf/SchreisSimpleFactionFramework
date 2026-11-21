using System.Text.Json;
using System.Text.Json.Nodes;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;
public sealed class ParcelGiftHistoryTests
{
    private static ParcelRecord Record(string gift,int x)=>new(){Id=Guid.NewGuid().ToString("N"),Name="Gift "+x,DimensionId=0,CreatedGameTotalDays=0,
        OwnerKind="player",OwnerId="recipient",NativeOwnerAccessUid="recipient",Subplots=[ParcelSubplot.Between(x,1,x+1,2)],OwnershipHistory=[
        new(){ActorUid="admin",GameTotalDays=0},new(){ActorUid="admin",GameTotalDays=1,OwnerKind="player",OwnerId="giver"},
        new(){ActorUid="recipient",GameTotalDays=2,OwnerKind="player",OwnerId="recipient",Gift=new(){OfferId=gift,GiverUid="giver"}}]};
    [Fact]
    public void LegacyOwnershipEventsRemainReadableWithoutGiftMetadata()
    {
        var world=new ParcelWorldData{Parcels=[Record(Guid.NewGuid().ToString("N"),1)]};var json=JsonNode.Parse(JsonSerializer.Serialize(world))!;
        foreach(var entry in json["Parcels"]![0]!["OwnershipHistory"]!.AsArray())entry!.AsObject().Remove("Gift");
        var legacy=JsonSerializer.Deserialize<ParcelWorldData>(json.ToJsonString())!;legacy.Validate(100,100);Assert.All(legacy.Parcels[0].OwnershipHistory,h=>Assert.Null(h.Gift));
    }
    [Fact]
    public void DuplicateAndMalformedGiftEvidenceIsRejectedInsteadOfDiscarded()
    {
        string gift=Guid.NewGuid().ToString("N");var world=new ParcelWorldData{Parcels=[Record(gift,1),Record(gift,5)]};Assert.Throws<InvalidOperationException>(()=>world.Validate(100,100));
        world.Parcels[1].OwnershipHistory[^1].Gift!.OfferId=Guid.NewGuid().ToString("N");world.Validate(100,100);
        world.Parcels[0].OwnershipHistory[^1].Gift!.GiverUid=" ";Assert.Throws<InvalidOperationException>(()=>world.Validate(100,100));
        Assert.Throws<JsonException>(()=>JsonSerializer.Deserialize<ParcelGiftEvidence>("{\"OfferId\":\""+gift+"\"}"));
    }
}
