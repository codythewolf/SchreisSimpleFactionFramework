using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Vintagestory.Common;
using Xunit;

namespace EconomyJournalPrototype;

public sealed class PackagedTerritoryMapScenarios : AtlasScenarioBase
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public void BoundarySettingsRoundTripThroughGameConfigWithIndependentLayers()
    {
        var settings = new TerritoryMapSettings(World.Api);
        var draft = settings.Current.Copy();
        draft.Parcels.ShowBoundaries = false;
        draft.Parcels.ShowMapNames = false;
        draft.Parcels.ShowMinimapNames = true;
        draft.Parcels.Colour = " #03aA9f ";
        draft.Parcels.LineWidthInHalfPixels = 5;
        draft.Parcels.LineOpacity = 54;
        draft.Influence.FillOpacity = 66;
        Assert.True(settings.Current.Parcels.ShowBoundaries);
        Assert.True(settings.TrySave(draft));

        // Editing the draft after saving must not mutate the currently displayed preferences.
        draft.Parcels.LineOpacity = 22;
        Assert.Equal(54, settings.Current.Parcels.LineOpacity);

        var reloaded = new TerritoryMapSettings(World.Api).Current;
        Assert.False(reloaded.Parcels.ShowBoundaries);
        Assert.False(reloaded.Parcels.ShowNames(fullMap: true));
        Assert.True(reloaded.Parcels.ShowNames(fullMap: false));
        Assert.Equal("#03AA9F", reloaded.Parcels.Colour);
        Assert.Equal(0x03AA9F, reloaded.Parcels.CustomRgb);
        Assert.Equal(2.5f, reloaded.Parcels.LineWeight(1));
        Assert.Equal(54, reloaded.Parcels.LineOpacity);
        Assert.Equal(66, reloaded.Influence.FillOpacity);
        Assert.True(reloaded.Influence.ShowBoundaries);
        Assert.Null(reloaded.Influence.CustomRgb);
        Assert.True(reloaded.Influence.ShowNames(fullMap: true));

        Assert.True(settings.TrySave(new()));
        var reset = new TerritoryMapSettings(World.Api).Current;
        Assert.Equal(12, reset.Influence.FillOpacity);
        Assert.True(reset.Parcels.ShowBoundaries);
        Assert.False(reset.Parcels.ShowNames(fullMap: false));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task PublicMapProjectsOnlyTheRequestedViewAndPreservesTerritoryBoundaries()
    {
        var viewer = await World.JoinPlayer("MapViewer");
        var neighbor = await World.JoinPlayer("MapNeighbor");
        var game = World.Api;
        game.Permissions.SetRole(viewer.Player, "suplayer");
        game.Permissions.RevokePrivilege(viewer.Player.PlayerUID, Privilege.controlserver, false);
        game.Permissions.DenyPrivilege(viewer.Player.PlayerUID, Privilege.controlserver);
        Assert.False(viewer.Player.HasPrivilege(Privilege.controlserver));
        Assert.True(viewer.Player.HasPrivilege(Privilege.chat));
        var provider = game.ModLoader.GetModSystem<FactionFrameworkModSystem>();
        var map = Assert.IsType<TerritoryMapService>(provider.MapService);
        var parcels = Assert.IsType<ParcelService>(provider.Parcels);
        var factions = Assert.IsType<FactionService>(provider.Factions);

        var ring = new[]
        {
            ParcelSubplot.Between(100, 100, 104, 100), ParcelSubplot.Between(100, 104, 104, 104),
            ParcelSubplot.Between(100, 101, 100, 103), ParcelSubplot.Between(104, 101, 104, 103)
        };
        string parcel = RuntimeFixture.Id();
        Good(parcels.Register(parcel, "Courtyard", 0, ring, viewer.Player.PlayerUID));
        Good(parcels.Register(RuntimeFixture.Id(), "Far Parcel", 0, [ParcelSubplot.Between(150, 150, 151, 151)], viewer.Player.PlayerUID));
        var query = new TerritoryMapQuery { Kind = TerritoryMapKind.Parcels, View = new(99, 99, 106, 106), Sequence = 1 };
        var update = Assert.IsType<TerritoryMapUpdate>(map.GetUpdate(viewer.Player, query));
        Assert.Equal(1, update.Sequence);
        var courtyard = Assert.Single(SerializerUtil.Deserialize<TerritoryMapSnapshot>(update.Payload).Areas);
        Assert.Equal(parcel, courtyard.Id);
        Assert.Equal("Courtyard", courtyard.Name);
        Assert.Equal(16, courtyard.Parts.Sum(p => p.Area));
        Assert.Equal(8, courtyard.Edges.Count);
        Assert.DoesNotContain(courtyard.Parts, p => p.Contains(102.5, 102.5));
        Assert.False(courtyard.Hits(102.5, 102.5, .1));
        Assert.True(courtyard.Hits(105.05, 103, .1));
        Assert.Contains(courtyard.Edges, e => e.X1 == 101 && e.X2 == 101 && e.Z1 == 101 && e.Z2 == 104);

        query.KnownHash = update.Hash;
        Assert.Null(map.GetUpdate(viewer.Player, query));
        query.View = new(102, 99, 103, 106);
        var strip = Assert.Single(Read(query).Areas);
        Assert.Equal(2, strip.Parts.Sum(p => p.Area));
        Assert.All(strip.Edges, e => Assert.Equal(e.Z1, e.Z2));
        query.Dimension = 1;
        Assert.Empty(Read(query).Areas);
        query.Dimension = 0;
        game.World.Config.SetBool("allowMap", false);
        Assert.Empty(Read(query).Areas);
        game.World.Config.SetBool("allowMap", true);
        game.Permissions.DenyPrivilege(viewer.Player.PlayerUID, Privilege.chat);
        Assert.False(viewer.Player.HasPrivilege(Privilege.chat));
        Assert.Empty(Read(query).Areas);

        string north = RuntimeFixture.Id(), south = RuntimeFixture.Id();
        Good(factions.AddFaction(new() { Id = north, Name = "North", TypeId = "settlement",
            LeaderUid = viewer.Player.PlayerUID, MemberUids = [viewer.Player.PlayerUID] }));
        Good(factions.AddFaction(new() { Id = south, Name = "South", TypeId = "settlement",
            LeaderUid = neighbor.Player.PlayerUID, MemberUids = [neighbor.Player.PlayerUID] }));
        var calendar = Assert.IsType<GameCalendar>(game.World.Calendar);
        JournalBillingCalendarScenarios.AddInfluence(factions, north, calendar, 100);
        JournalBillingCalendarScenarios.AddInfluence(factions, north, calendar, 106);
        string inactiveId = JournalBillingCalendarScenarios.AddInfluence(factions, north, calendar, 85);
        JournalBillingCalendarScenarios.AddInfluence(factions, south, calendar, 111);
        var candidate = factions.InfluenceSnapshot();
        candidate.Influence.Records.Single(z => z.Id == inactiveId).Active = false;
        candidate.Influence.Revision++;
        Good(factions.CommitInfluence(candidate));

        var soi = new TerritoryMapQuery { Kind = TerritoryMapKind.Influence, View = new(75, 90, 130, 110) };
        var projected = Read(soi, neighbor.Player);
        Assert.Equal(2, projected.Areas.Count);
        var mergedNorth = Assert.Single(projected.Areas, a => a.Id == north);
        Assert.Equal(4, mergedNorth.Edges.Count);
        Assert.Equal(22 * 16, Assert.Single(mergedNorth.Parts).Area);
        Assert.DoesNotContain(mergedNorth.Parts, p => p.Contains(85, 100));
        Assert.Equal(2, projected.Areas.Count(a => a.Hits(106, 100, 0)));

        var state = factions.InfluenceSnapshot();
        state.Influence.Records.Single(s => s.FactionId == south).Active = false;
        state.Influence.Revision++;
        Good(factions.CommitInfluence(state));
        Assert.Equal(north, Assert.Single(Read(soi, neighbor.Player).Areas).Id);

        TerritoryMapSnapshot Read(TerritoryMapQuery request, IServerPlayer? player = null)
        {
            var packet = Assert.IsType<TerritoryMapUpdate>(map.GetUpdate(player ?? viewer.Player, request));
            return SerializerUtil.Deserialize<TerritoryMapSnapshot>(packet.Payload);
        }
    }

    private static void Good(FactionOperationResult result) => Assert.True(result.Succeeded, result.Message);
}
