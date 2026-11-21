using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class ParcelTaxReleaseTests
{
    [Fact]
    public void ReleaseUsesRemainingRecordedFootprintAndRetainsOriginalBill()
    {
        var original = ParcelSubplot.Between(0, 0, 9, 9);
        var parcel = new ParcelRecord { Id = Guid.NewGuid().ToString("N"), OwnerKind = "player", OwnerId = "payer", Subplots = [original] };
        var taxes = new ParcelTaxData();
        var cycle = taxes.StartCycle(parcel, Guid.NewGuid().ToString("N"), new("coins", 20, 2), 10, 20);
        var bill = taxes.Issue(cycle.Id, 20)!;

        Assert.Empty(taxes.PreviewRelease(parcel.Id, new(10, 0, 14, 9)).Adjustments);
        var released = new TerritoryRectangle(0, 0, 3, 9);
        var preview = taxes.PreviewRelease(parcel.Id, released);
        taxes.RecordRelease(parcel.Id, Guid.NewGuid().ToString("N"), "payer", 21, preview);
        Assert.Equal(220, bill.Amount);
        Assert.Equal(140, taxes.OutstandingAmount(bill));
        Assert.Empty(taxes.PreviewRelease(parcel.Id, released).Adjustments);
        Assert.Equal(20, Assert.Single(taxes.PreviewRelease(parcel.Id, new(4, 0, 9, 9)).Adjustments).After);

        var whole = taxes.PreviewRelease(parcel.Id, null);
        taxes.RecordRelease(parcel.Id, Guid.NewGuid().ToString("N"), "payer", 22, whole);
        var loaded = JsonSerializer.Deserialize<ParcelTaxData>(JsonSerializer.Serialize(taxes))!;
        loaded.Validate();
        Assert.Equal(bill, Assert.Single(loaded.Obligations));
        Assert.Equal(0, loaded.OutstandingAmount(bill));
        Assert.Empty(loaded.PreviewRelease(parcel.Id, null).Adjustments);
    }

    [Fact]
    public void OpenCycleCanRoundToZeroAfterRelease()
    {
        var parcel = new ParcelRecord
        {
            Id = Guid.NewGuid().ToString("N"), OwnerKind = "player", OwnerId = "payer",
            Subplots = [ParcelSubplot.Between(0, 0, 1, 0)]
        };
        var taxes = new ParcelTaxData();
        var cycle = taxes.StartCycle(parcel, Guid.NewGuid().ToString("N"), new("coins", 0, 0.25m), 10, 20);
        var preview = taxes.PreviewRelease(parcel.Id, new(1, 0, 1, 0));
        Assert.Equal(1, Assert.Single(preview.Adjustments).Before);
        taxes.RecordRelease(parcel.Id, Guid.NewGuid().ToString("N"), "payer", 15, preview);
        Assert.Null(taxes.Issue(cycle.Id, 20));
        Assert.Equal(cycle.Id, Assert.Single(taxes.ZeroChargeCycles));
        taxes.Validate();
    }
}

public sealed partial class InfluenceScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParcelTaxReleaseReassessesAndWaivesThroughCommands()
    {
        using var selection = new SelectedMarker();
        var governor = await Ordinary("ReleaseTaxGov");
        var payer = await Ordinary("ReleaseTaxPayer");
        await Found(governor, "town", "Release Tax Town");
        Configure(new() { Reach = 16, Founding = [] });
        Place(governor);
        Commit(governor, "Release Tax Town", Preview(governor, "Release Tax Town", "found"));
        LandFees();
        string id = ClaimSelection(payer, "Release Tax Field", null);
        Good(Mod.Wilderness!.Claim(As(payer), ["confirm", ClaimPreview(payer)]));
        var parcels = Mod.Parcels!;
        var boundaries = Mod.Boundaries!;
        Good(boundaries.Expand(As(payer), ["select", id]));
        Position(payer, 4, 2);
        Good(boundaries.Expand(As(payer), ["start"]));
        Position(payer, 5, 3);
        Good(boundaries.Expand(As(payer), ["end"]));
        Good(boundaries.Expand(As(payer), ["add"]));
        string expansion = Confirmation(boundaries.Expand(As(payer), ["preview"]), "/parcel expand confirm ");
        Good(boundaries.Expand(As(payer), ["confirm", expansion]));

        var snapshot = parcels.Snapshot();
        var parcel = snapshot.Parcels.Single(p => p.Id == id);
        string subplot = parcel.Subplots[1].Id;
        string faction = Find("Release Tax Town")!.Id;
        var calendar = World.Api.World.Calendar;
        long opens = (long)Math.Floor(calendar.TotalDays) + 1;
        var terms = new ParcelTaxTerms("coins", 1, 0.25m);
        var first = snapshot.Taxes.StartCycle(parcel, faction, terms, opens, opens + 1,
            ParcelTaxEligibilityReader.CaptureOpening(snapshot, parcel, faction, opens));
        var second = snapshot.Taxes.StartCycle(parcel, faction, terms, opens + 1, opens + 2,
            ParcelTaxEligibilityReader.CaptureOpening(snapshot, parcel, faction, opens + 1));
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(snapshot));
        parcels.Load();
        calendar.Add((float)((opens + 1.25 - calendar.TotalDays) * calendar.HoursPerDay));

        string stale = Confirmation(boundaries.Release(As(payer), [id, subplot]), "/parcel release confirm ");
        Assert.Equal(1, parcels.ProcessVerifiedTaxCutoffs(first.DueDay));
        Assert.False(boundaries.Release(As(payer), ["confirm", stale]).Succeeded);
        Assert.Equal(8, parcels.Find(id).Area);

        string release = Confirmation(boundaries.Release(As(payer), [id, subplot]), "/parcel release confirm ");
        Good(boundaries.Release(As(payer), ["confirm", release]));
        Assert.Equal(4, parcels.Find(id).Area);
        var afterPartial = parcels.Snapshot().Taxes;
        Assert.Equal(3, Assert.Single(afterPartial.Obligations).Amount);
        Assert.Equal(2, afterPartial.OutstandingAmount(Assert.Single(afterPartial.Obligations)));
        Assert.Equal(2, Assert.Single(afterPartial.Releases).Adjustments.Count);
        Assert.Empty(afterPartial.ClosedCycles);

        calendar.Add(72);
        Assert.Equal(1, parcels.ProcessVerifiedTaxCutoffs(second.DueDay));
        var afterIssue = parcels.Snapshot();
        Assert.Equal(2, afterIssue.Taxes.Obligations.Single(o => o.CycleId == second.Id).Amount);
        long next = (long)Math.Floor(calendar.TotalDays) + 1;
        var third = afterIssue.Taxes.StartCycle(parcels.Find(id), faction, terms, next, next + 1);
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(afterIssue));
        parcels.Load();
        calendar.Add((float)((next + 0.25 - calendar.TotalDays) * calendar.HoursPerDay));

        string whole = Confirmation(boundaries.ReleaseAll(As(payer), [id]), "/parcel releaseall confirm ");
        Good(boundaries.ReleaseAll(As(payer), ["confirm", whole]));
        parcels.Load();
        var final = parcels.Snapshot();
        Assert.Empty(final.Parcels);
        Assert.Equal(third.Id, Assert.Single(final.Taxes.ClosedCycles).CycleId);
        Assert.Equal(ParcelTaxClosureReason.ParcelReleased, Assert.Single(final.Taxes.ClosedCycles).Reason);
        Assert.Equal(2, final.Taxes.Releases.Count);
        Assert.Equal(2, final.Taxes.Obligations.Count);
        Assert.All(final.Taxes.Obligations, bill => Assert.Equal(0, final.Taxes.OutstandingAmount(bill)));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParcelTaxRestructuringCarriesSeparateSharesAcrossSplitReleaseAndAssembly()
    {
        using var selection = new SelectedMarker();
        var governor = await Ordinary("CarryTaxGov");
        var payer = await Ordinary("CarryTaxPayer");
        await Found(governor, "town", "Carry Tax Town");
        Configure(new() { Reach = 16, Founding = [] });
        Place(governor);
        Commit(governor, "Carry Tax Town", Preview(governor, "Carry Tax Town", "found"));
        LandFees();
        string id = ClaimSelection(payer, "Carry Tax Field", null);
        Good(Mod.Wilderness!.Claim(As(payer), ["confirm", ClaimPreview(payer)]));

        var parcels = Mod.Parcels!;
        var boundaries = Mod.Boundaries!;
        Good(boundaries.Expand(As(payer), ["select", id]));
        foreach (int x in new[] { 4, 5 })
        {
            Position(payer, x, 2);
            Good(boundaries.Expand(As(payer), ["start"]));
            Position(payer, x, 3);
            Good(boundaries.Expand(As(payer), ["end"]));
            Good(boundaries.Expand(As(payer), ["add"]));
        }
        string expand = Confirmation(boundaries.Expand(As(payer), ["preview"]), "/parcel expand confirm ");
        Good(boundaries.Expand(As(payer), ["confirm", expand]));

        var snapshot = parcels.Snapshot();
        var parcel = snapshot.Parcels.Single(p => p.Id == id);
        string faction = Find("Carry Tax Town")!.Id;
        var calendar = World.Api.World.Calendar;
        long opens = (long)Math.Floor(calendar.TotalDays) + 1;
        var cycle = snapshot.Taxes.StartCycle(parcel, faction, new("coins", 99, 0.25m), opens, opens + 1,
            ParcelTaxEligibilityReader.CaptureOpening(snapshot, parcel, faction, opens));
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(snapshot));
        parcels.Load();
        calendar.Add((float)((opens + 0.25 - calendar.TotalDays) * calendar.HoursPerDay));

        string split = Confirmation(boundaries.Subdivide(As(payer), [id, "Carry Offcut",
            string.Join(",", parcel.Subplots.Skip(1).Select(p => p.Id))]), "/parcel subdivide confirm ");
        Good(boundaries.Subdivide(As(payer), ["confirm", split]));
        parcels.Load();
        string offcut = parcels.Find("Carry Offcut").Id;
        var divided = parcels.Snapshot().Taxes;
        Assert.Equal(51, divided.Cycles.Single(c => c.ParcelId == id && c.Carry?.SourceCycleId == cycle.Id).Amount);
        Assert.Equal(50, divided.Cycles.Single(c => c.ParcelId == offcut).Amount);

        string release = Confirmation(boundaries.Release(As(payer), [offcut, parcel.Subplots[2].Id]), "/parcel release confirm ");
        Good(boundaries.Release(As(payer), ["confirm", release]));
        string assemble = Confirmation(boundaries.Assemble(As(payer), [id, offcut]), "/parcel assemble confirm ");
        Good(boundaries.Assemble(As(payer), ["confirm", assemble]));
        parcels.Load();
        Assert.Equal(6, parcels.Find(id).Area);
        var assembled = parcels.Snapshot().Taxes;
        Assert.Equal(3, assembled.ClosedCycles.Count);
        Assert.All(assembled.ClosedCycles, closed => Assert.Equal(ParcelTaxClosureReason.Restructured, closed.Reason));
        Assert.Equal(2, assembled.RestructuringCycles([id]).Count());
        Assert.Equal(49.50m, assembled.RestructuringCycles([id]).Single(c => c.Area == 2).Carry!.AssignedShare);

        calendar.Add(72);
        Assert.Equal(2, parcels.ProcessVerifiedTaxCutoffs(cycle.DueDay));
        var billed = parcels.Snapshot().Taxes;
        Assert.Equal(new long[] { 50, 51 }, billed.Obligations.Select(b => b.Amount).Order().ToArray());
        Assert.Equal(0, parcels.ProcessVerifiedTaxCutoffs(cycle.DueDay));
        NoEngineErrors();
    }


    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParcelTaxSubdivisionCancelsOnlyTheResultOutsideItsGovernor()
    {
        using var selection = new SelectedMarker();
        var governor = await Ordinary("BorderTaxGov");
        var payer = await Ordinary("BorderTaxPayer");
        await Found(governor, "town", "Border Tax Town");
        Configure(new() { Reach = 4, Founding = [] });
        Place(governor);
        Commit(governor, "Border Tax Town", Preview(governor, "Border Tax Town", "found"));
        LandFees();
        string id = ClaimSelection(payer, "Border Tax Field", null, 2, 0);
        Good(Mod.Wilderness!.Claim(As(payer), ["confirm", ClaimPreview(payer)]));

        var parcels = Mod.Parcels!;
        var boundaries = Mod.Boundaries!;
        Good(boundaries.Expand(As(payer), ["select", id]));
        Position(payer, 4, 0);
        Good(boundaries.Expand(As(payer), ["start"]));
        Position(payer, 5, 1);
        Good(boundaries.Expand(As(payer), ["end"]));
        Good(boundaries.Expand(As(payer), ["add"]));
        string expansion = Confirmation(boundaries.Expand(As(payer), ["preview"]), "/parcel expand confirm ");
        Good(boundaries.Expand(As(payer), ["confirm", expansion]));

        var snapshot = parcels.Snapshot();
        var parcel = snapshot.Parcels.Single(p => p.Id == id);
        string faction = Find("Border Tax Town")!.Id;
        var calendar = World.Api.World.Calendar;
        long opens = (long)Math.Floor(calendar.TotalDays) + 1;
        var cycle = snapshot.Taxes.StartCycle(parcel, faction, new("coins", 99, 0.25m), opens, opens + 1,
            ParcelTaxEligibilityReader.CaptureOpening(snapshot, parcel, faction, opens));
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(snapshot));
        parcels.Load();
        calendar.Add((float)((opens + 0.25 - calendar.TotalDays) * calendar.HoursPerDay));

        string split = Confirmation(boundaries.Subdivide(As(payer), [id, "Border Offcut", parcel.Subplots[1].Id]),
            "/parcel subdivide confirm ");
        Good(boundaries.Subdivide(As(payer), ["confirm", split]));
        var taxes = parcels.Snapshot().Taxes;
        var offcut = taxes.Cycles.Single(c => c.ParcelId == parcels.Find("Border Offcut").Id);
        Assert.Equal(ParcelTaxClosureReason.LostEligibility, taxes.ClosedCycles.Single(c => c.CycleId == offcut.Id).Reason);
        calendar.Add(72);
        Assert.Equal(1, parcels.ProcessVerifiedTaxCutoffs(cycle.DueDay));
        Assert.Equal(51, Assert.Single(parcels.Snapshot().Taxes.Obligations).Amount);
        NoEngineErrors();
    }

}
