using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class ParcelTaxBillingTests
{
    [Fact]
    public void CatchUpBillsVerifiedCyclesInCutoffOrderAndAuditsMissingEvidence()
    {
        var data = new ParcelTaxData();
        var parcel = MakeParcel();
        string governor = NewId();
        var later = Open(data, parcel, governor, 40, 50);
        var first = Open(data, parcel, governor, 10, 20);
        var missing = Open(data, parcel, governor, 20, 30);
        var ended = Open(data, parcel, governor, 30, 40);

        Assert.Equal(4, data.CloseDueCycles(51, c => c.Id == missing.Id
            ? ParcelTaxEligibilityEvidence.Incomplete
            : c.Id == ended.Id ? ParcelTaxEligibilityEvidence.Ineligible : ParcelTaxEligibilityEvidence.Verified));
        Assert.Equal(new[] { first.Id, later.Id }, data.Obligations.Select(o => o.CycleId));
        Assert.Contains(data.ClosedCycles, c => c.CycleId == missing.Id && c.Reason == ParcelTaxClosureReason.IncompleteHistory);
        Assert.Contains(data.ClosedCycles, c => c.CycleId == ended.Id && c.Reason == ParcelTaxClosureReason.LostEligibility);
        Assert.Equal(0, data.CloseDueCycles(52, _ => throw new InvalidOperationException("Already processed.")));
        Assert.Throws<InvalidOperationException>(() => data.Issue(missing.Id, 52));
        data.Validate();
    }

    [Fact]
    public void ForwardJumpCancelsOnlyCyclesWhoseBoundaryWasCrossed()
    {
        var data = new ParcelTaxData();
        var parcel = MakeParcel();
        string governor = NewId();
        var billed = Open(data, parcel, governor, 0, 10);
        var interrupted = Open(data, parcel, governor, 10, 20);
        var longer = Open(data, MakeParcel(), governor, 10, 30);
        var bill = data.Issue(billed.Id, 10);

        data.RecordClockChange(15, 23);
        var closed = Assert.Single(data.ClosedCycles);
        Assert.Equal(interrupted.Id, closed.CycleId);
        Assert.Equal(ParcelTaxClosureReason.ForwardJump, closed.Reason);
        Assert.Throws<InvalidOperationException>(() => Open(data, parcel, governor, 23, 33));
        Open(data, parcel, governor, 24, 34);
        Assert.Equal(bill, data.Issue(billed.Id, 23));
        Assert.Equal(1, data.CloseDueCycles(30, _ => ParcelTaxEligibilityEvidence.Verified));
        Assert.Contains(data.Obligations, o => o.CycleId == longer.Id);
        data.Validate();
    }

    [Fact]
    public void RewindsKeepPriorBillsAndPersistTheHighestRestartThreshold()
    {
        var data = new ParcelTaxData();
        var parcel = MakeParcel();
        string governor = NewId();
        var issued = Open(data, parcel, governor, 0, 10);
        var running = Open(data, parcel, governor, 10, 20);
        var bill = data.Issue(issued.Id, 10);
        data.RecordClockChange(18, 6);
        data = JsonSerializer.Deserialize<ParcelTaxData>(JsonSerializer.Serialize(data))!;
        data.RecordClockChange(8, 3);
        data.Validate();

        Assert.Equal(18d, data.ResumeAfter);
        Assert.Equal(running.Id, Assert.Single(data.ClosedCycles).CycleId);
        Assert.Equal(bill, data.Issue(issued.Id, 3));
        Assert.Throws<InvalidOperationException>(() => Open(data, parcel, governor, 18, 28));
        Open(data, parcel, governor, 19, 29);
    }

    [Fact]
    public void OwnershipChangesPreserveEligibleCyclesAndRespectExactCutoff()
    {
        var data = new ParcelTaxData();
        var parcel = MakeParcel();
        string governor = NewId();
        var cycle = Open(data, parcel, governor, 10, 20);
        parcel.OwnerId = "new-owner";
        data.ObserveEligibility(parcel, governor, 12);
        Assert.Empty(data.ClosedCycles);
        data.ObserveEligibility(parcel, null, 20);
        Assert.Empty(data.ClosedCycles);
        Assert.NotNull(data.Issue(cycle.Id, 20));

        var next = Open(data, parcel, governor, 20, 30);
        parcel.OwnerKind = "unowned";
        parcel.OwnerId = null;
        data.ObserveEligibility(parcel, governor, 20);
        Assert.Equal(next.Id, Assert.Single(data.ClosedCycles).CycleId);
        Assert.Single(data.Obligations);
        data.Validate();
    }

    private static string NewId() => Guid.NewGuid().ToString("N");
    private static ParcelTaxCycle Open(ParcelTaxData data, ParcelRecord parcel, string governor, long start, long end)
        => data.StartCycle(parcel, governor, new("coins", 2, 0.25m), start, end);
    private static ParcelRecord MakeParcel() => new()
    {
        Id = NewId(), OwnerKind = "player", OwnerId = "payer", Subplots = [ParcelSubplot.Between(0, 0, 2, 2)]
    };
}

public sealed partial class InfluenceScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParcelTaxCycleEndsOnSourceAuthorityLossAndSurvivesReload()
    {
        using var selection = new SelectedMarker();
        var governor = await Ordinary("TaxCycleGov");
        var payer = await Ordinary("TaxCyclePayer");
        await Found(governor, "town", "Cycle Town");
        Configure(new() { Reach = 16, Founding = [] });
        Place(governor);
        Commit(governor, "Cycle Town", Preview(governor, "Cycle Town", "found"));
        LandFees();
        string parcelId = ClaimSelection(payer, "Cycle Field", null);
        Good(Mod.Wilderness!.Claim(As(payer), ["confirm", ClaimPreview(payer)]));

        var parcels = Mod.Parcels!;
        var snapshot = parcels.Snapshot();
        long today = (long)Math.Floor(World.Api.World.Calendar.TotalDays);
        var cycle = snapshot.Taxes.StartCycle(parcels.Find(parcelId), Find("Cycle Town")!.Id, new("coins", 20, 0), today, today + 20);
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(snapshot));
        parcels.Load();
        Assert.True(parcels.IsLoaded, parcels.LoadError);

        string soi = Assert.Single(Data.Records).Id;
        Commit(governor, "Cycle Town", Preview(governor, "Cycle Town", "disable", soi));
        var closed = Assert.Single(parcels.Snapshot().Taxes.ClosedCycles);
        Assert.Equal(cycle.Id, closed.CycleId);
        Assert.Equal(ParcelTaxClosureReason.LostEligibility, closed.Reason);
        Commit(governor, "Cycle Town", Preview(governor, "Cycle Town", "activate", soi));
        parcels.Load();
        var restored = parcels.Snapshot().Taxes;
        Assert.Equal(closed, Assert.Single(restored.ClosedCycles));
        Assert.Empty(restored.Obligations);
        NoEngineErrors();
    }
}
