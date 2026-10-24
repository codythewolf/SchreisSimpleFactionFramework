using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class PromotionRuleTests
{
    [Fact]
    public void NativeUtcMinutePrecisionNeverQualifiesEarly()
    {
        Assert.True(FactionPromotionRules.TryFirstJoin("2026-10-19 6:39 PM", out long first));
        Assert.Equal(new DateTimeOffset(2026, 10, 19, 18, 40, 0, TimeSpan.Zero).ToUnixTimeSeconds(), first);
        Assert.False(FactionPromotionRules.HasElapsed(first, 1, first + 59));
        Assert.True(FactionPromotionRules.HasElapsed(first, 1, first + 60));
        Assert.False(FactionPromotionRules.TryFirstJoin("unknown", out _));
        Assert.False(FactionPromotionRules.HasElapsed(first, 0, first - 1));
    }
}
