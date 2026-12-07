using FactionFramework;
using Xunit;

namespace EconomyJournal.Prototype.Tests;

public sealed class ParcelMarkerInspectionTests
{
    [Fact]
    public void AReplyForTheFormerMarkerIsIgnoredWhileTheNextRequestIsThrottled()
    {
        var reading = new ParcelMarkerInspectionClient.Reading();
        var former = new ParcelMarkerView { Request = 1, Status = ParcelMarkerStatus.Locked, Name = "First parcel" };
        reading.Select("first marker");
        reading.Request = former.Request;
        Assert.True(reading.TryApply(former));

        reading.Select("second marker");
        Assert.Null(reading.View);
        Assert.False(reading.TryApply(former));
        Assert.Null(reading.View);

        var current = new ParcelMarkerView { Request = 2, Status = ParcelMarkerStatus.Locked, Name = "Second parcel" };
        reading.Request = current.Request;
        Assert.True(reading.TryApply(current));
        Assert.False(reading.TryApply(former));
        Assert.Same(current, reading.View);
    }
}
