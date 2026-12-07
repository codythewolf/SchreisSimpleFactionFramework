using System.Text.Json;
using System.Text.Json.Nodes;
using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class InfluenceScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParcelTaxDraftCommandAndEstimatePreserveAnInactivePolicyAcrossLoad()
    {
        using var selection = new SelectedMarker();
        var governor = await Ordinary("TaxDraftGov");
        var payer = await Ordinary("TaxDraftPayer");
        await Found(governor, "town", "Tax Draft Town");
        Configure(new() { Reach = 16, Founding = [] });
        Place(governor);
        Commit(governor, "Tax Draft Town", Preview(governor, "Tax Draft Town", "found"));
        LandFees();
        Currencies();
        string parcel = ClaimSelection(payer, "Tax Draft Field", null);
        Good(Mod.Wilderness!.Claim(As(payer), ["confirm", ClaimPreview(payer)]));

        await payer.Say("/faction tax \"Tax Draft Town\" draft coins 99 0.25 3 last");
        Assert.Empty(Mod.Parcels!.Snapshot().Taxes.Policies);
        await governor.Say("/faction tax \"Tax Draft Town\" draft coins 10 0.25 3 last");
        var policy = Assert.Single(Mod.Parcels.Snapshot().Taxes.Policies).Value;
        Assert.Equal(0.25m, policy.Terms.PerBlock);
        Assert.Equal(new BillingSchedule(3, 0), policy.Schedule);
        await governor.Say("/faction tax \"Tax Draft Town\" draft coins 10 0.251 3 last");
        Assert.Equal(policy, Assert.Single(Mod.Parcels.Snapshot().Taxes.Policies).Value);

        var handler = new ParcelTaxCommands(World.Api, Mod.Factions!, Mod.Parcels, Mod.Currencies!);
        var estimate = handler.Handle(As(governor), "Tax Draft Town", ["estimate", parcel]);
        Good(estimate);
        Assert.Contains("4 blocks", estimate.Message);
        Assert.Contains(Mod.Currencies!.FormatAmount("coins", 11), estimate.Message);
        Mod.Parcels.Load();
        var saved = Mod.Parcels.Snapshot();
        Assert.Equal(policy, Assert.Single(saved.Taxes.Policies).Value);
        Assert.Empty(saved.Taxes.Cycles);
        Assert.Empty(saved.Taxes.Obligations);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public void ClosedDevelopmentParcelSchemaOneIsRejectedWithoutRewritingIt()
    {
        Mod.Parcels!.Save();
        var save = World.Api.WorldManager.SaveGame;
        var legacy = JsonNode.Parse(save.GetData(ParcelService.DataKey))!;
        legacy.AsObject().Remove("Format");
        legacy.AsObject().Remove("Authority");
        legacy.AsObject().Remove("Taxes");
        byte[] original = JsonSerializer.SerializeToUtf8Bytes(legacy);
        save.StoreData(ParcelService.DataKey, original);
        var error = Assert.Throws<RecoveryRequiredException>(() => EconomyStartupSelection.Read(World.Api, "legacy"));
        Assert.Contains("Closed-development saves are unsupported", error.Message);
        Mod.Parcels.Load();
        Assert.False(Mod.Parcels.IsLoaded);
        Mod.Parcels.Save();
        Assert.Equal(original, save.GetData(ParcelService.DataKey));
        Assert.Null(save.GetData(ParcelService.DataKey + ":backup-v1"));
    }
}
