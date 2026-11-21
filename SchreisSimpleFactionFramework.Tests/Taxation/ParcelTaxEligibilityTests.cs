using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class ParcelTaxEligibilityTests
{
    [Fact]
    public void OwnershipTransferKeepsEligibilityAndChangesAtCutoffAreLater()
    {
        var (world, parcel, _, outbox, cycle) = Setup();
        parcel.OwnershipHistory.Add(new() { OwnerKind = "player", OwnerId = "buyer", GameTotalDays = 14 });
        parcel.OwnershipHistory.Add(new() { OwnerKind = "unowned", GameTotalDays = 20 });
        Assert.Equal(ParcelTaxEligibilityEvidence.Verified, new ParcelTaxEligibilityReader(world, outbox, 21).Verify(cycle));

        parcel.OwnershipHistory[^1].GameTotalDays = 19;
        Assert.Equal(ParcelTaxEligibilityEvidence.Ineligible, new ParcelTaxEligibilityReader(world, outbox, 21).Verify(cycle));
    }

    [Theory]
    [InlineData(15, false)]
    [InlineData(20, true)]
    [InlineData(21, true)]
    public void ReplayFindsAuthorityLossEvenIfAuthorityWasRestored(int lostDay, bool staysEligible)
    {
        var (world, parcel, current, outbox, cycle) = Setup();
        var inactive = current.Copy();
        string influence = inactive.SoIs.Keys.Single();
        inactive.SoIs[influence] = inactive.SoIs[influence] with { Active = false };
        outbox.Capture(current, inactive, lostDay);
        outbox.Capture(inactive, current, lostDay + 1);
        Assert.True(ParcelAuthorityEngine.Reconcile(world.Authority, [parcel], outbox, 24));
        Assert.Equal(cycle.CreditorId, ParcelAuthorityResolver.Resolve(world.Authority.Parcels[parcel.Id], world.Authority.Source).GovernorId);
        Assert.Equal(staysEligible ? ParcelTaxEligibilityEvidence.Verified : ParcelTaxEligibilityEvidence.Ineligible, new ParcelTaxEligibilityReader(world, outbox, 24).Verify(cycle));
    }

    [Fact]
    public void MissingOrRewrittenEvidenceCannotAuthorizeBilling()
    {
        var (world, parcel, _, outbox, cycle) = Setup();
        Assert.Equal(ParcelTaxEligibilityEvidence.Incomplete, new ParcelTaxEligibilityReader(world, outbox, 19).Verify(cycle));
        Assert.Equal(ParcelTaxEligibilityEvidence.Incomplete, new ParcelTaxEligibilityReader(world, outbox, 21)
            .Verify(cycle with { OpeningEvidence = null }));
        Assert.Throws<InvalidOperationException>(() => (cycle with
        {
            OpeningEvidence = cycle.OpeningEvidence! with { OwnershipEventCount = 1 }
        }).Validate());
        parcel.OwnershipHistory[1].OwnerId = "rewritten";
        Assert.Equal(ParcelTaxEligibilityEvidence.Incomplete, new ParcelTaxEligibilityReader(world, outbox, 21).Verify(cycle));
    }

    [Fact]
    public void AShapeChangeDuringTheCycleNeedsRestructuringEvidence()
    {
        var (world, parcel, _, outbox, cycle) = Setup();
        ParcelAuthorityEngine.Audit(world.Authority, "parcel-footprint", "admin", parcel.Id, 15, new { });
        Assert.Equal(ParcelTaxEligibilityEvidence.Incomplete, new ParcelTaxEligibilityReader(world, outbox, 21).Verify(cycle));
        world.Authority.Events[^1].GameDays = 21;
        Assert.Equal(ParcelTaxEligibilityEvidence.Verified, new ParcelTaxEligibilityReader(world, outbox, 21).Verify(cycle));
    }

    [Fact]
    public void SourceReplayUsesExpandedLandOnlyForGovernanceAndRequiresTheCompletionMarker()
    {
        var (world, parcel, source, outbox, cycle) = Setup();
        var before = world.Authority.Parcels[parcel.Id];
        var added = ParcelSubplot.Between(10, 0, 19, 9);
        parcel.Subplots.Add(added);
        string operationId = Guid.NewGuid().ToString("N");
        parcel.BoundaryHistory.Add(new()
        {
            Id = operationId, TransactionId = operationId, Operation = "expansion",
            AreaBefore = 100, AreaAfter = 200, GameTotalDays = 13, AddedSubplotIds = [added.Id]
        });
        world.CompletedPurchaseTransactionIds.Add(operationId);
        long clock = ++world.Authority.Clock;
        var after = ParcelInfluenceHistory.Update(parcel.Id, parcel.Subplots.Select(TerritoryRectangle.From),
            world.Authority.Source, [before], clock, 13);
        world.Authority.Parcels[parcel.Id] = after;
        ParcelAuthorityEngine.Audit(world.Authority, "parcel-footprint", "server", parcel.Id, 13, new
        {
            TaxExpansionOperationId = operationId, Before = new[] { before }, After = after, AuthorityClock = clock
        });

        var moved = source.Copy();
        string influence = moved.SoIs.Keys.Single();
        moved.SoIs[influence] = moved.SoIs[influence] with { Bounds = new(10, 0, 19, 9) };
        outbox.Capture(source, moved, 15);
        ParcelAuthorityEngine.Reconcile(world.Authority, [parcel], outbox, 21);

        var reader = new ParcelTaxEligibilityReader(world, outbox, 21);
        Assert.Equal(ParcelTaxEligibilityEvidence.Verified, reader.Verify(cycle));
        Assert.Equal(100, cycle.Area);
        world.CompletedPurchaseTransactionIds.Clear();
        Assert.Equal(ParcelTaxEligibilityEvidence.Incomplete, reader.Verify(cycle));
    }

    [Fact]
    public void MissingReplayCursorIsRecoveryRequired()
    {
        var (world, _, state, outbox, _) = Setup();
        var empty = new TerritorySourceState();
        outbox.Capture(state, empty, 15);
        Assert.Throws<RecoveryRequiredException>(() => new ParcelTaxEligibilityReader(world, outbox, 21));
    }

    [Theory]
    [InlineData(19, false)]
    [InlineData(20, true)]
    [InlineData(21, true)]
    public void ParcelMaintenanceReplaysTerritorialPolicyAtItsEffectiveCutoff(int enableDay, bool charge)
    {
        var (world, parcel, _, outbox, territorial) = Setup();
        const string maintenance = ParcelTaxData.MaintenanceCreditor;
        var opening = ParcelTaxEligibilityReader.CaptureOpening(world, parcel, maintenance, 10);
        var cycle = world.Taxes.StartCycle(parcel, maintenance, new("coins", 1, 0), 10, 20, opening);
        var policy = new ParcelTaxPolicy(new("coins", 0, 0), new(1, 1), "server", enableDay);
        world.Taxes.EnablePolicy(territorial.CreditorId, policy, enableDay, 9);
        ParcelAuthorityEngine.Audit(world.Authority, ParcelTaxEligibilityReader.PolicyEvent, "server",
            territorial.CreditorId, enableDay, new { Enabled = true });

        // The completed cycle is judged by the actual cutoff, even if the policy is now active.
        Assert.Equal(charge ? ParcelTaxEligibilityEvidence.Verified : ParcelTaxEligibilityEvidence.Ineligible,
            new ParcelTaxEligibilityReader(world, outbox, 22).Verify(cycle));
        Assert.False(world.Taxes.MatchesBillingPolicy(maintenance, territorial.CreditorId));
        Assert.True(world.Taxes.MatchesBillingPolicy(maintenance, null));
    }
    private static (ParcelWorldData World, ParcelRecord Parcel, TerritorySourceState Source,
        TerritoryOutboxData Outbox, ParcelTaxCycle Cycle) Setup()
    {
        string id = Guid.NewGuid().ToString("N");
        string influence = Guid.NewGuid().ToString("N");
        var source = new TerritorySourceState();
        source.Factions.Add(id, new(id, "town", FactionCategory.Residence, null, [], new()));
        source.SoIs.Add(influence, new(influence, id, 0, new(0, 0, 9, 9), true));
        var outbox = new TerritoryOutboxData();
        outbox.Capture(new(), source, 1);
        var parcel = new ParcelRecord
        {
            Id = Guid.NewGuid().ToString("N"), OwnerKind = "player", OwnerId = "seller",
            Subplots = [ParcelSubplot.Between(0, 0, 9, 9)],
            OwnershipHistory =
            [
                new() { OwnerKind = "unowned", GameTotalDays = 2 },
                new() { OwnerKind = "player", OwnerId = "seller", GameTotalDays = 3 }
            ]
        };
        var world = new ParcelWorldData { Parcels = [parcel] };
        ParcelAuthorityEngine.Reconcile(world.Authority, world.Parcels, outbox, 4);
        var opening = ParcelTaxEligibilityReader.CaptureOpening(world, parcel, id, 10);
        var cycle = world.Taxes.StartCycle(parcel, id, new("coins", 1, 0.01m), 10, 20, opening);
        return (world, parcel, source, outbox, cycle);
    }
}

public sealed partial class InfluenceScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParcelTaxExpansionPreservesOpeningAreaAndIssuesExactlyOnce()
    {
        using var selection = new SelectedMarker();
        var governor = await Ordinary("VerifyTaxGov");
        var payer = await Ordinary("VerifyTaxPayer");
        await Found(governor, "town", "Verified Town");
        Configure(new() { Reach = 16, Founding = [] });
        Place(governor);
        Commit(governor, "Verified Town", Preview(governor, "Verified Town", "found"));
        LandFees();
        string parcelId = ClaimSelection(payer, "Verified Field", null);
        Good(Mod.Wilderness!.Claim(As(payer), ["confirm", ClaimPreview(payer)]));

        var parcels = Mod.Parcels!;
        var snapshot = parcels.Snapshot();
        long opens = (long)Math.Floor(World.Api.World.Calendar.TotalDays) + 1;
        string faction = Find("Verified Town")!.Id;
        var parcel = snapshot.Parcels.Single(p => p.Id == parcelId);
        var opening = ParcelTaxEligibilityReader.CaptureOpening(snapshot, parcel, faction, opens);
        var cycle = snapshot.Taxes.StartCycle(parcel, faction, new("coins", 1, 0.25m), opens, opens + 1, opening);
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(snapshot));
        parcels.Load();
        Assert.Throws<InvalidOperationException>(() => parcels.ProcessVerifiedTaxCutoffs(cycle.DueDay));
        // Simulate progression into the cycle and use the normal expansion workflow.
        var calendar = World.Api.World.Calendar;
        calendar.Add((float)((opens + 0.25 - calendar.TotalDays) * calendar.HoursPerDay));
        var boundaries = Mod.Boundaries!;
        Good(boundaries.Expand(As(payer), ["select", parcelId]));
        Position(payer, 4, 2);
        Good(boundaries.Expand(As(payer), ["start"]));
        Position(payer, 5, 3);
        Good(boundaries.Expand(As(payer), ["end"]));
        Good(boundaries.Expand(As(payer), ["add"]));
        string token = Confirmation(boundaries.Expand(As(payer), ["preview"]), "/parcel expand confirm ");
        Good(boundaries.Expand(As(payer), ["confirm", token]));
        Assert.Equal(8, parcels.Find(parcelId).Area);
        Assert.Equal(4, Assert.Single(parcels.Snapshot().Taxes.Cycles).Area);
        Assert.Empty(parcels.Snapshot().Taxes.ClosedCycles);

        // The live scheduler will supply the observation horizon.
        calendar.Add(72);
        Assert.Equal(1, parcels.ProcessVerifiedTaxCutoffs(cycle.DueDay));
        var bill = Assert.Single(parcels.Snapshot().Taxes.Obligations);
        Assert.Equal(cycle.Id, bill.CycleId);
        Assert.Equal(2, bill.Amount);
        parcels.Load();
        Assert.Equal(0, parcels.ProcessVerifiedTaxCutoffs(cycle.DueDay));
        Assert.Equal(bill, Assert.Single(parcels.Snapshot().Taxes.Obligations));
        NoEngineErrors();
    }
}
