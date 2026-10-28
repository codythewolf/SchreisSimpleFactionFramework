using System.Text.Json;
using FactionFramework;
using Xunit;
namespace SchreisSimpleFactionFramework.Tests;
public sealed class ParcelRepairAuditTests
{
    [Fact]
    public void OldRegistersLoadWithEmptyRepairAuditAndDoNotRequireAnArchive()
    {
        var old=JsonSerializer.Deserialize<ParcelWorldData>("{\"SchemaVersion\":1,\"Parcels\":[]}")!;old.Validate(100,100);Assert.Empty(old.ProtectionRepairs);
        old.ProtectionRepairs.Add(new(){Id=Guid.NewGuid().ToString("N"),ParcelId=Guid.NewGuid().ToString("N"),ActorUid="server",CompletedUtc=DateTimeOffset.UtcNow.ToString("O"),GameTotalDays=1,ParcelFingerprint=new string('A',64)});
        old.Validate(100,100);Assert.Empty(old.Parcels);
    }
    [Fact]
    public void MalformedOrDuplicateRepairAuditIsRejected()
    {
        var data=new ParcelWorldData();Assert.Throws<InvalidOperationException>(()=>{data.ProtectionRepairs=null!;data.Validate(100,100);});
        var entry=new ParcelProtectionRepairEvent{Id=Guid.NewGuid().ToString("N"),ParcelId=Guid.NewGuid().ToString("N"),ActorUid="server",CompletedUtc=DateTimeOffset.UtcNow.ToString("O"),GameTotalDays=1,ParcelFingerprint="bad"};
        data.ProtectionRepairs=[entry];Assert.Throws<InvalidOperationException>(()=>data.Validate(100,100));entry.ParcelFingerprint=new string('A',64);data.Validate(100,100);
        data.ProtectionRepairs.Add(entry);Assert.Throws<InvalidOperationException>(()=>data.Validate(100,100));
    }
}
