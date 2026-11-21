using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class ParcelTaxClockTests
{
    [Fact]
    public void InterruptedClockChangeBlocksIssuanceAfterReload()
    {
        var data = new ParcelTaxData();
        var parcel = MakeParcel();
        string governor = Guid.NewGuid().ToString("N");
        var cycle = data.StartCycle(parcel, governor, new("coins", 20, 0), 5, 10);
        var intent = data.BeginClockChange("admin", 8);
        data = JsonSerializer.Deserialize<ParcelTaxData>(JsonSerializer.Serialize(data))!;
        data.Validate();
        Assert.Throws<RecoveryRequiredException>(() => data.Issue(cycle.Id, 12));
        Assert.Throws<RecoveryRequiredException>(() => data.CloseDueCycles(12, _ => ParcelTaxEligibilityEvidence.Verified));
        Assert.Throws<RecoveryRequiredException>(() => data.StartCycle(parcel, governor, cycle.Terms, 12, 16));
        Assert.Throws<RecoveryRequiredException>(() => data.BeginClockChange("another-admin", 12));

        data.FinishClockChange(intent, 12);
        Assert.Null(data.PendingClockChange);
        Assert.Equal(12d, data.ResumeAfter);
        Assert.Equal(ParcelTaxClosureReason.ForwardJump, Assert.Single(data.ClosedCycles).Reason);
        Assert.Empty(data.Obligations);
        data.Validate();
    }

    [Fact]
    public void ACommandThatLeavesClockUnchangedDoesNotCancelCycles()
    {
        var data = new ParcelTaxData();
        var cycle = data.StartCycle(MakeParcel(), Guid.NewGuid().ToString("N"), new("coins", 20, 0), 5, 10);
        var intent = data.BeginClockChange("admin", 8);
        data.FinishClockChange(intent, 8);
        Assert.Null(data.PendingClockChange);
        Assert.Null(data.LastClockChange);
        Assert.Null(data.ResumeAfter);
        Assert.Empty(data.ClosedCycles);
        Assert.NotNull(data.Issue(cycle.Id, 10));
    }

    private static ParcelRecord MakeParcel() => new()
    {
        Id = Guid.NewGuid().ToString("N"), OwnerKind = "player", OwnerId = "payer",
        Subplots = [ParcelSubplot.Between(0, 0, 2, 2)]
    };
}

public sealed partial class InfluenceScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParcelTaxNativeTimeCommandRecordsDeliberateJumpAcrossReload()
    {
        using var selection = new SelectedMarker();
        var governor = await Ordinary("ClockTestGov");
        var payer = await Ordinary("ClockTestPayer");
        await Found(governor, "town", "Clock Town");
        Configure(new() { Reach = 16, Founding = [] });
        Place(governor);
        Commit(governor, "Clock Town", Preview(governor, "Clock Town", "found"));
        LandFees();
        string parcelId = ClaimSelection(payer, "Clock Field", null);
        Good(Mod.Wilderness!.Claim(As(payer), ["confirm", ClaimPreview(payer)]));
        var parcels = Mod.Parcels!;
        var snapshot = parcels.Snapshot();
        double before = World.Api.World.Calendar.TotalDays;
        long today = (long)Math.Floor(before);
        var cycle = snapshot.Taxes.StartCycle(parcels.Find(parcelId), Find("Clock Town")!.Id,
            new("coins", 20, 0), today, today + 1);
        World.Api.WorldManager.SaveGame.StoreData(ParcelService.DataKey, JsonSerializer.SerializeToUtf8Bytes(snapshot));
        parcels.Load();
        Assert.True(parcels.IsLoaded, parcels.LoadError);

        var caller = new Caller
        {
            Type = EnumCallerType.Console,
            CallerPrivileges = [Privilege.controlserver, Privilege.time]
        };
        TextCommandResult? result = null;
        World.Api.ChatCommands.ExecuteUnparsed("/time add 3 day", new() { Caller = caller, LanguageCode = "en" }, value => result = value);
        Assert.NotNull(result);
        Assert.True(World.Api.World.Calendar.TotalDays >= before + 2.99, result.StatusMessage);
        var taxes = parcels.Snapshot().Taxes;
        Assert.Null(taxes.PendingClockChange);
        Assert.NotNull(taxes.LastClockChange);
        Assert.Equal("server", taxes.LastClockChange.Intent.Actor);
        Assert.True(taxes.LastClockChange.After >= before + 2.99);
        var ended = Assert.Single(taxes.ClosedCycles);
        Assert.Equal(cycle.Id, ended.CycleId);
        Assert.Equal(ParcelTaxClosureReason.ForwardJump, ended.Reason);

        parcels.Load();
        var restored = parcels.Snapshot().Taxes;
        Assert.Equal(taxes.LastClockChange, restored.LastClockChange);
        Assert.Equal(ended, Assert.Single(restored.ClosedCycles));
        Assert.Empty(restored.Obligations);
        NoEngineErrors();
    }
}
