using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.Common;
using Xunit;
using Caller = Vintagestory.API.Common.Caller;

namespace EconomyJournalPrototype;

public sealed class LandAliasScenarios : AtlasScenarioBase
{
    private (FactionTypeService Types, FactionService Factions, ParcelService Parcels, CurrencyService Currency) Open()
    {
        var api = World.Api;
        Good(ConfigurationInitialization.Initialize(api));
        var types = new FactionTypeService(api, new FactionRequirementService(api));
        Assert.True(types.Load());
        var factions = new FactionService(api, types);
        factions.Load();
        Assert.True(factions.IsLoaded, factions.LoadError);
        var parcels = new ParcelService(api, factions: factions);
        parcels.Load();
        Assert.True(parcels.IsLoaded, parcels.LoadError);
        var currency = new CurrencyService(api, types, factions);
        Good(currency.Load());
        return (types, factions, parcels, currency);
    }

    private static string Good(FactionOperationResult result)
    {
        Assert.True(result.Succeeded, result.Message);
        return result.Message;
    }

    private static void Move(ITestPlayer player, int x, int z)
    {
        player.Player.Entity.Pos.X = x + 0.5;
        player.Player.Entity.Pos.Z = z + 0.5;
    }

    private static void Enable(Func<Caller, string[], FactionOperationResult> configure, FactionOperationResult load)
    {
        Good(load);
        Good(configure(RuntimeFixture.Admin, ["free"]));
        Good(configure(RuntimeFixture.Admin, ["enable", "true"]));
    }

    private static string Add(ITestPlayer player, Func<string[], FactionOperationResult> command, int x)
    {
        Move(player, x, 100);
        string start = Good(command(["start"]));
        Move(player, x + 1, 101);
        Good(command(["end"]));
        string added = Good(command(["add"]));
        string id = start.Split(' ')[2];
        Assert.Contains(RecordAlias.Format(RecordAlias.TemporarySubplot, id), start);
        Assert.Contains(RecordAlias.Format(RecordAlias.TemporarySubplot, id), added);
        return id;
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task SharedClaimAndEstablishmentAliasesRejectReplacedSelectionsAndExpiredGrants()
    {
        var api = World.Api;
        var (types, factions, parcels, currency) = Open();
        var applicant = await World.JoinPlayer("LandAliasPlayer");
        var leader = RuntimeFixture.As(await World.JoinPlayer("LandAliasLeader"));
        var applicantCaller = RuntimeFixture.As(applicant);
        string governor = RuntimeFixture.Id();
        string leaderUid = leader.Player!.PlayerUID;
        Good(factions.AddFaction(new() { Id = governor, Name = "Alias Region", TypeId = "settlement", LeaderUid = leaderUid, MemberUids = [leaderUid] }));
        JournalBillingCalendarScenarios.AddInfluence(factions, governor, Assert.IsType<GameCalendar>(api.World.Calendar));
        var utc = DateTimeOffset.UtcNow;
        var purchases = new ParcelPurchaseService(api, parcels, factions, currency);
        using var claims = new ParcelWildernessService(api, parcels, currency, purchases);
        using var authority = new ParcelAuthorityService(api, factions, types, parcels, () => utc)
        {
            AcquisitionSelection = claims.ReadTerritorySelection
        };
        authority.Start(registerRunGame: false);
        Good(authority.Reconcile());
        Enable(claims.Configure, claims.Load());
        FactionOperationResult Claim(string[] args) => claims.Claim(applicantCaller, args);
        FactionOperationResult Grant(string[] args) => authority.HandleEstablishment(leader, governor, args);

        Good(Claim(["new", "Alias Field"]));
        string firstPlot = Add(applicant, Claim, 100);
        string firstAlias = RecordAlias.Format(RecordAlias.TemporarySubplot, firstPlot);
        var firstSelection = Assert.IsType<TerritoryLandSelection>(claims.ReadTerritorySelection(applicantCaller, "@selection"));
        string firstSelectionAlias = RecordAlias.Format(RecordAlias.LandSelection, firstSelection.Id);
        Assert.Contains(firstSelectionAlias, Good(Claim(["info"])));
        Assert.Null(claims.ReadTerritorySelection(leader, "@selection"));
        Assert.Equal(firstSelection.Id, claims.ReadTerritorySelection(leader, firstSelectionAlias.ToUpperInvariant())?.Id);
        Assert.Equal(firstSelection.Id, claims.ReadTerritorySelection(leader, "selection:" + firstSelection.Id)?.Id);

        Good(Claim(["new", "Alias Field"]));
        string replacementPlot = Add(applicant, Claim, 100);
        string replacementAlias = RecordAlias.Format(RecordAlias.TemporarySubplot, replacementPlot);
        Assert.False(Claim(["remove", firstAlias]).Succeeded);
        Assert.False(Claim(["remove", firstPlot]).Succeeded);
        Assert.Contains(replacementAlias, Good(Claim(["info"])));
        Assert.Contains("expired", Grant(["grant", "player", applicant.Player.PlayerName, "acquire", firstSelectionAlias]).Message);
        Assert.Null(claims.ReadTerritorySelection(leader, "selection:" + firstSelection.Id));

        string Issue(string selection, string duration)
        {
            var preview = Good(Grant(["grant", "player", applicant.Player.PlayerName, "acquire", selection, duration]));
            string id = preview.Split('\n')[0].Split(' ')[^1];
            string alias = RecordAlias.Format(RecordAlias.EstablishmentGrant, id);
            Assert.Contains(alias, preview);
            Assert.Contains(alias, Good(Grant(["confirm", preview.Split(' ')[^1]])));
            return id;
        }

        var current = Assert.IsType<TerritoryLandSelection>(claims.ReadTerritorySelection(applicantCaller, "@selection"));
        string currentAlias = RecordAlias.Format(RecordAlias.LandSelection, current.Id);
        string expired = Issue(currentAlias, "1m");
        string expiredAlias = RecordAlias.Format(RecordAlias.EstablishmentGrant, expired);
        utc += TimeSpan.FromSeconds(40);
        string revocation = Good(Grant(["revoke", expiredAlias]));
        utc += TimeSpan.FromSeconds(20);
        Assert.Contains("unexpired", Grant(["confirm", revocation.Split(' ')[^1]]).Message);
        Assert.Contains($"{expired}: expired | Alias: {expiredAlias}", Good(Grant(["grants"])));
        Assert.False(Grant(["revoke", expiredAlias]).Succeeded);
        Assert.False(Grant(["revoke", expired]).Succeeded);

        string byAlias = Issue(currentAlias, "2h");
        string byId = Issue("selection:" + current.Id, "2h");
        foreach (string reference in new[] { RecordAlias.Format(RecordAlias.EstablishmentGrant, byAlias), byId })
        {
            string preview = Good(Grant(["revoke", reference]));
            Good(Grant(["confirm", preview.Split(' ')[^1]]));
            Assert.False(Grant(["revoke", reference]).Succeeded);
        }
        var grants = authority.Inspect(RuntimeFixture.Admin).Authorizations;
        Assert.Equal("unused", grants.Single(grant => grant.Id == expired).State);
        Assert.All(grants.Where(grant => grant.Id != expired), grant => Assert.Equal("revoked", grant.State));
        Good(Claim(["remove", replacementAlias]));
        Assert.False(Claim(["remove", replacementAlias]).Succeeded);
        Good(Claim(["remove", Add(applicant, Claim, 100)]));
        Good(Claim(["cancel"]));
        Assert.Null(claims.ReadTerritorySelection(leader, currentAlias));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ExpansionAndSoICommandsAcceptShortAndFullReferences()
    {
        var api = World.Api;
        var (types, factions, parcels, currency) = Open();
        var player = await World.JoinPlayer("ExpansionAlias");
        var caller = RuntimeFixture.As(player);
        string uid = player.Player.PlayerUID;
        string parcel = RuntimeFixture.Id(), faction = RuntimeFixture.Id();
        Good(parcels.RegisterWilderness(parcel, "Alias expansion base", 0, [ParcelSubplot.Between(100, 100, 101, 101)],
            "player", uid, uid, "server", RuntimeFixture.Id()));
        Good(factions.AddFaction(new() { Id = faction, Name = "Alias settlement", TypeId = "settlement", LeaderUid = uid, MemberUids = [uid] }));
        var purchases = new ParcelPurchaseService(api, parcels, factions, currency);
        using var expansion = new ParcelBoundaryService(api, parcels, currency, purchases);
        Enable(expansion.Configure, expansion.Load());
        FactionOperationResult Expand(string[] args) => expansion.Expand(caller, args);

        Good(Expand(["select", parcel]));
        string subplot = Add(player, Expand, 102);
        var selection = Assert.IsType<TerritoryLandSelection>(expansion.ReadTerritorySelection(caller, "@selection"));
        string selectionAlias = RecordAlias.Format(RecordAlias.LandSelection, selection.Id);
        Assert.Contains(selectionAlias, Good(Expand(["info"])));
        Assert.Equal(selection.Id, expansion.ReadTerritorySelection(RuntimeFixture.Admin, selectionAlias)?.Id);
        Assert.Equal(selection.Id, expansion.ReadTerritorySelection(RuntimeFixture.Admin, "selection:" + selection.Id)?.Id);
        string subplotAlias = RecordAlias.Format(RecordAlias.TemporarySubplot, subplot);
        Good(Expand(["remove", subplotAlias]));
        Assert.False(Expand(["remove", subplotAlias]).Succeeded);
        Good(Expand(["remove", Add(player, Expand, 102)]));
        Good(Expand(["cancel"]));
        Good(Expand(["select", parcel]));
        Add(player, Expand, 102);
        Assert.Null(expansion.ReadTerritorySelection(RuntimeFixture.Admin, selectionAlias));
        Assert.False(Expand(["remove", subplotAlias]).Succeeded);
        Assert.Single(parcels.Find(parcel).Subplots);

        var utc = DateTimeOffset.UtcNow;
        using var economy = new EconomyService(api, factions, currency);
        using var influence = new InfluenceService(api, types, factions, parcels, currency, economy, () => utc);
        FactionOperationResult SoI(string[] args) => influence.Handle(RuntimeFixture.Admin, faction, args);
        string Issue(string duration)
        {
            string issued = Good(SoI(["grant", duration]));
            string id = issued.Split(' ')[1].TrimEnd(';');
            Assert.Contains(RecordAlias.Format(RecordAlias.SoIGrant, id), issued);
            return id;
        }

        string expired = Issue("1m"), byAlias = Issue("2h"), byId = Issue("2h");
        string expiredAlias = RecordAlias.Format(RecordAlias.SoIGrant, expired);
        string liveAlias = RecordAlias.Format(RecordAlias.SoIGrant, byAlias);
        utc += TimeSpan.FromMinutes(1);
        Assert.Contains($"{expired}: expired | Alias: {expiredAlias}", Good(SoI(["grants"])));
        Assert.False(SoI(["revokegrant", expiredAlias]).Succeeded);
        Assert.False(SoI(["revokegrant", expired]).Succeeded);
        Good(SoI(["revokegrant", liveAlias]));
        Assert.False(SoI(["revokegrant", liveAlias]).Succeeded);
        Good(SoI(["revokegrant", byId]));
        var grants = factions.InfluenceSnapshot().Influence.Grants;
        Assert.Equal("unused", grants.Single(grant => grant.Id == expired).State);
        Assert.All(grants.Where(grant => grant.Id != expired), grant => Assert.Equal("revoked", grant.State));
    }
}
