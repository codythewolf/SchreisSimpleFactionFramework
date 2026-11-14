using System.Text.Json;
using System.Text.Json.Nodes;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class ParcelTaxTests
{
    [Theory]
    [InlineData(49, 0)]
    [InlineData(50, 1)]
    [InlineData(105, 1)]
    [InlineData(250, 3)]
    public void RoundsOnceAtTheBillTotal(int area, int expected)
    {
        Assert.Equal(expected, new ParcelTaxTerms("coins", 0, 0.01m).Assess(area));
    }

    [Fact]
    public void RejectsInvalidRatesAndAmountsBeyondCurrencyLimit()
    {
        Assert.Throws<InvalidOperationException>(() => new ParcelTaxTerms("coins", 0, 0.001m).Assess(1));
        Assert.Throws<InvalidOperationException>(() => new ParcelTaxTerms("coins", -1, 0).Assess(1));
        Assert.Throws<InvalidOperationException>(() => new ParcelTaxTerms("coins", CurrencyMath.MaxValue, 1).Assess(1));
    }

    [Fact]
    public void CalendarClampsOnlyTheEffectiveDayAndPreservesMonthCadence()
    {
        var schedule = new ParcelTaxSchedule(3, 20);
        long anchor = schedule.Anchor(16, 18);
        Assert.Equal(0, anchor);
        Assert.Equal(17, schedule.Cutoff(anchor, 18));
        Assert.Equal(71, schedule.Cutoff(anchor + schedule.Months, 18));
        Assert.Equal(19, schedule.Cutoff(anchor, 25));
        Assert.Equal(1, schedule.Anchor(17, 18));
    }

    [Fact]
    public void CycleRetainsItsFootprintAndIssuesOnceAcrossSerialization()
    {
        var parcel = MakeParcel();
        var cycle = ParcelTaxCycle.Open(parcel, Guid.NewGuid().ToString("N"), new("coins", 20, 2), 10, 20);
        var register = new ParcelTaxData { Cycles = [cycle] };
        parcel.Subplots.Add(ParcelSubplot.Between(10, 0, 19, 9));
        Assert.Equal(100, cycle.Area);
        Assert.Throws<InvalidOperationException>(() => register.Issue(cycle.Id, 19.9));
        var original = register.Issue(cycle.Id, 20);
        Assert.NotNull(original);
        Assert.Equal(220, original.Amount);
        register = JsonSerializer.Deserialize<ParcelTaxData>(JsonSerializer.Serialize(register))!;
        register.Validate();
        Assert.Equal(original, register.Issue(cycle.Id, 21));
        Assert.Single(register.Obligations);
    }

    [Fact]
    public void ZeroChargeCycleRetainsProcessingEvidenceWithoutDebt()
    {
        var cycle = ParcelTaxCycle.Open(MakeParcel(), Guid.NewGuid().ToString("N"), new("coins", 0, 0), 10, 20);
        var register = new ParcelTaxData { Cycles = [cycle] };
        Assert.Null(register.Issue(cycle.Id, 20));
        Assert.Null(register.Issue(cycle.Id, 21));
        Assert.Empty(register.Obligations);
        Assert.Equal(cycle.Id, Assert.Single(register.ZeroChargeCycles));
        register.Validate();
    }

    [Fact]
    public void MigrationKeepsAuthorityAndRejectsUnexpectedLegacyTaxData()
    {
        var node = JsonSerializer.SerializeToNode(new ParcelWorldData())!;
        node.AsObject().Remove("Taxes");
        node["SchemaVersion"] = 2;
        string authority = node["Authority"]!.ToJsonString();
        Assert.Equal(2, ParcelService.UpgradeParcelRegister(node));
        Assert.Equal(authority, node["Authority"]!.ToJsonString());
        var migrated = node.Deserialize<ParcelWorldData>()!;
        migrated.Validate(100, 100);
        Assert.Empty(migrated.Taxes.Policies);
        node["SchemaVersion"] = 2;
        Assert.Throws<InvalidOperationException>(() => ParcelService.UpgradeParcelRegister(node));
    }

    private static ParcelRecord MakeParcel() => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        OwnerKind = "player",
        OwnerId = "payer",
        Subplots = [ParcelSubplot.Between(0, 0, 9, 9)]
    };
}
