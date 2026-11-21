using System.Text.Json;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class BillingScheduleTests
{
    [Theory]
    [InlineData(1, 12, 24)]
    [InlineData(0, 12, 35)]
    [InlineData(20, 12, 35)]
    [InlineData(20, 8, 23)]
    public void CutoffsUseWorldMonthLengthAndClampLongDayNumbers(int day, int monthLength, long expected)
        => Assert.Equal(expected, new BillingSchedule(3, day).Cutoff(2, monthLength));

    [Theory]
    [InlineData(23.9, 2)]
    [InlineData(24, 3)]
    [InlineData(24.1, 3)]
    public void FirstOpeningIsStrictlyAfterTheEffectiveTime(double day, long month)
        => Assert.Equal(month, new BillingSchedule(3, 1).Anchor(day, 12));

    [Fact]
    public void ReplacementWaitsForTheOpenCycleAndCanOpenExactlyWhenItEnds()
    {
        var schedule = new BillingSchedule(2, 1);
        Assert.Equal(5, schedule.StartMonth(29, 12, lastOpenDueDay: 60));
        Assert.Equal(6, schedule.StartMonth(60, 12, lastOpenDueDay: 60));
        Assert.Equal(8, schedule.StartMonth(29, 12, resumeAfter: 85, lastOpenDueDay: 60));
        Assert.Equal(5, new BillingSchedule(2, 8).StartMonth(29, 12, lastOpenDueDay: 60));
        Assert.Equal(2, new BillingSchedule(2, 8).StartMonth(29, 12));
    }

    [Theory]
    [InlineData(23.9, 2)]
    [InlineData(24, 5)]
    [InlineData(59.9, 5)]
    [InlineData(60, 8)]
    [InlineData(85, 8)]
    public void SkippingPreservesTheExistingMultiMonthCadence(double day, long month)
        => Assert.Equal(month, new BillingSchedule(3, 1).SkipThrough(2, 12, day));

    [Fact]
    public void LargeAndFractionalSkipsReachTheFirstEligibleDateWithoutChangingCadence()
    {
        var random = new Random(9021);
        for (int i = 0; i < 1000; i++)
        {
            var schedule = new BillingSchedule(random.Next(1, 25), random.Next(0, 40));
            int monthLength = random.Next(1, 40);
            long start = random.Next(0, 100);
            double target = random.Next(0, 1000000) + random.NextDouble();
            long next = schedule.SkipThrough(start, monthLength, target);
            Assert.True(schedule.Cutoff(next, monthLength) > target);
            Assert.Equal(0, (next - start) % schedule.Months);
            if (next != start) Assert.True(schedule.Cutoff(next - schedule.Months, monthLength) <= target);
        }
        var annual = new BillingSchedule(12, 0);
        long large = annual.SkipThrough(7, 9, 1_000_000_000_000);
        Assert.True(annual.Cutoff(large, 9) > 1_000_000_000_000);
        Assert.Equal(0, (large - 7) % 12);
    }

    [Fact]
    public void CursorValidationRetainsParcelAnchorRulesAndRejectsInvalidCalendarsAndOverflow()
    {
        var schedule = new BillingSchedule(3, 1);
        schedule.ValidateCursor(8, 12, 2);
        Assert.Throws<InvalidOperationException>(() => schedule.ValidateCursor(7, 12, 2));
        Assert.Throws<InvalidOperationException>(() => schedule.ValidateCursor(1, 12, 2));
        Assert.Throws<InvalidOperationException>(() => schedule.ValidateCursor(-1, 12));
        Assert.Throws<InvalidOperationException>(() => schedule.ValidateCursor(1, 0));
        Assert.Throws<InvalidOperationException>(() => new BillingSchedule(0, 1).Advance(0));
        Assert.Throws<InvalidOperationException>(() => new BillingSchedule(1, -1).Cutoff(1, 12));
        Assert.Throws<InvalidOperationException>(() => schedule.SkipThrough(2, 12, double.NaN));
        Assert.Throws<InvalidOperationException>(() => schedule.StartMonth(double.PositiveInfinity, 12));
        Assert.Throws<OverflowException>(() => schedule.Advance(long.MaxValue));
        Assert.Throws<OverflowException>(() => schedule.Cutoff(long.MaxValue, 12));
    }

    [Fact]
    public void ExistingScheduleJsonKeepsTheSameFieldsInAllThreePolicyRecords()
    {
        const string parcel = """{"Policy":{"Terms":{"Currency":"coins","Fixed":5,"PerBlock":0},"Schedule":{"Months":3,"Day":0},"ConfiguredBy":"owner","ConfiguredAt":13},"AnchorMonth":2,"NextMonth":5,"DaysPerMonth":12}""";
        const string membership = """{"Policy":{"Currency":"coins","DefaultAmount":5,"RankAmounts":{"officer":2},"Schedule":{"Months":3,"Day":0}},"NextMonth":5,"DaysPerMonth":12}""";
        const string upkeep = """{"Policy":{"Currency":"coins","Amount":5,"Schedule":{"Months":3,"Day":0}},"NextMonth":5,"DaysPerMonth":12}""";
        Assert.Equal(parcel, JsonSerializer.Serialize(JsonSerializer.Deserialize<ParcelTaxActivePolicy>(parcel)));
        Assert.Equal(membership, JsonSerializer.Serialize(JsonSerializer.Deserialize<MembershipTaxSchedule>(membership)));
        Assert.Equal(upkeep, JsonSerializer.Serialize(JsonSerializer.Deserialize<InfluenceUpkeepSchedule>(upkeep)));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<BillingSchedule>("{}"));
    }
}
