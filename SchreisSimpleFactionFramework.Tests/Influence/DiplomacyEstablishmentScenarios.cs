using Atlas.XUnit;
using FactionFramework;
using Xunit;
namespace SchreisSimpleFactionFramework.Tests;

public sealed partial class InfluenceScenarios
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task DiplomacyAllianceEligibilityAndHostilityInvalidateAnUncommittedAcquisition()
    {
        using var selection = new SelectedMarker(); var gov = await Ordinary("DipLandGov"); var foreign = await Ordinary("DipLandForeign");
        await Found(gov, "town", "Governor"); await Found(foreign, "town", "Foreign");
        Configure(new() { Reach = 16, Founding = [] }); Place(gov); Commit(gov, "Governor", Preview(gov, "Governor", "found")); LandFees();
        string id = ClaimSelection(foreign, "Diplomatic Land", "Foreign"); Assert.False(Mod.Wilderness!.Claim(As(foreign), ["preview"]).Succeeded);
        Good(Mod.Factions!.DiplomacyCommand(As(gov), "Governor", ["alliance", "propose", "Foreign"]));
        string proposal = Mod.Factions.InfluenceSnapshot().Diplomacy.Proposals.Single().Id;
        Good(Mod.Factions.DiplomacyCommand(As(foreign), "Foreign", ["alliance", "accept", proposal]));
        string token = ClaimPreview(foreign);
        Good(Mod.Factions.DiplomacyCommand(As(gov), "Governor", ["hostility", "Foreign"]));
        Assert.False(Mod.Wilderness.Claim(As(foreign), ["confirm", token]).Succeeded);
        Assert.Empty(Mod.Parcels!.Snapshot().Parcels);
        Policy(gov, "Governor", "neutral", "true"); Assert.False(Mod.Wilderness.Claim(As(foreign), ["preview"]).Succeeded);
        Policy(gov, "Governor", "grant", "faction", "Foreign", "acquire", "selection:" + id);
        Assert.Equal(Find("Governor")!.Id, Authority.Inspect(Admin).Authorizations.Single().EnemyAuthorityRootId);
        Good(Mod.Wilderness.Claim(As(foreign), ["confirm", ClaimPreview(foreign)]));
        Assert.Equal(Find("Foreign")!.Id, Mod.Parcels.Find(id).OwnerId);
        Assert.Equal(DiplomaticStatus.Hostile, Mod.Factions.DiplomacyBetween(Find("Governor")!.Id, Find("Foreign")!.Id));
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task DiplomacyEnemyExceptionRequiresRootAndDoesNotReuseAnOrdinaryGrant()
    {
        using var selection = new SelectedMarker(); var root = await Ordinary("DipLandRoot"); var gov = await Ordinary("DipLandLocal"); var foreign = await Ordinary("DipLandBuyer");
        await Found(root, "province", "Root"); await root.Say("/faction approvechild DipLandLocal town Root"); await Found(gov, "town", "Governor", "Root"); await Found(foreign, "town", "Foreign");
        Configure(new() { Reach = 16, Founding = [] }); Place(gov); Commit(gov, "Governor", Preview(gov, "Governor", "found")); LandFees();
        string id = ClaimSelection(foreign, "Enemy Exception", "Foreign");
        Policy(gov, "Governor", "grant", "faction", "Foreign", "acquire", "selection:" + id);
        string ordinary = Authority.Inspect(Admin).Authorizations.Single().Id;
        Good(Mod.Factions!.DiplomacyCommand(As(root), "Root", ["hostility", "Foreign"]));
        Assert.False(Mod.Wilderness!.Claim(As(foreign), ["preview"]).Succeeded);
        var denied = Authority.HandleEstablishment(As(gov), "Governor", ["grant", "faction", "Foreign", "acquire", "selection:" + id]);
        Assert.False(denied.Succeeded); Assert.Contains("topmost", denied.Message);
        Policy(root, "Governor", "grant", "faction", "Foreign", "acquire", "selection:" + id);
        var special = Authority.Inspect(Admin).Authorizations.Single(g => g.Id != ordinary); Assert.Equal(Find("Root")!.Id, special.EnemyAuthorityRootId);
        var invalid = Authority.Inspect(Admin); invalid.Authorizations.Single(g => g.Id == special.Id).EnemyAuthorityRootId = "invalid";
        var parcels = Mod.Parcels!.Snapshot(); Assert.Throws<InvalidOperationException>(() => invalid.Validate(parcels.Parcels, parcels.CompletedPurchaseTransactionIds));
        Assert.Contains(special.Id, Authority.HandleEstablishment(As(root), "Governor", ["grants"]).Message);
        Good(Mod.Wilderness.Claim(As(foreign), ["confirm", ClaimPreview(foreign)]));
        Assert.Equal("unused", Authority.Inspect(Admin).Authorizations.Single(g => g.Id == ordinary).State);
        Assert.Equal("consumed", Authority.Inspect(Admin).Authorizations.Single(g => g.Id == special.Id).State);
        Good(Mod.Parcels!.ParcelRulesCommand(As(foreign), id, ["set", "allies", "diplomacy", "ally", "use"]));
        Good(Mod.Factions.DiplomacyCommand(As(root), "Root", ["peace", "propose", "Foreign"]));
        string peace = Mod.Factions.InfluenceSnapshot().Diplomacy.Proposals.Last().Id;
        Good(Mod.Factions.DiplomacyCommand(As(foreign), "Foreign", ["peace", "accept", peace]));
        Good(Mod.Factions.DiplomacyCommand(As(root), "Root", ["alliance", "propose", "Foreign"]));
        string ally = Mod.Factions.InfluenceSnapshot().Diplomacy.Proposals.Last().Id;
        Good(Mod.Factions.DiplomacyCommand(As(foreign), "Foreign", ["alliance", "accept", ally]));
        Assert.Equal(ParcelInteractionScope.Use, Mod.Parcels.Find(id).NativeInteractionAccess[gov.Player.PlayerUID]);
        Good(Mod.Factions.DiplomacyCommand(As(root), "Root", ["alliance", "end", "Foreign"]));
        Assert.DoesNotContain(gov.Player.PlayerUID, Mod.Parcels.Find(id).NativeInteractionAccess.Keys);
        NoEngineErrors();
    }
}
