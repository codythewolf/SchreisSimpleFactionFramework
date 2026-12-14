using Atlas.XUnit;
using FactionFramework;
using FactionFramework.Api;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;
using static EconomyJournalPrototype.JournalEconomyCommandScenarios;

namespace EconomyJournalPrototype;

public sealed class PackagedIntegrationApiScenarios : AtlasScenarioBase
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public void TypeEditsNotifyAfterPublicationAndRejectedChangesStaySilent()
    {
        var types = World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>().FactionTypes!;
        var observed = new List<string>();
        void Observe() => observed.Add(types.GetTypes()["region"].DisplayName);
        types.Changed += Observe;
        try
        {
            Assert.True(types.SetProperty("region", "DisplayName", "Test Region").Succeeded);
            Assert.Equal(new[] { "Test Region" }, observed);
            Assert.False(types.SetProperty("region", "CharterTitle", "{missingTag}").Succeeded);
            Assert.Single(observed);
            Assert.True(types.Reload().Succeeded);
            Assert.Equal(new[] { "Test Region", "Test Region" }, observed);
        }
        finally { types.Changed -= Observe; }
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ServerApiExposesFactionStandingParcelsAndConfiguredCurrency()
    {
        var game = World.Api;
        var provider = game.ModLoader.GetModSystem<FactionFrameworkModSystem>();
        IFactionFrameworkServerApi integration = Assert.IsAssignableFrom<IFactionFrameworkServerApi>(provider.ServerApi);
        Assert.Equal(1, integration.ApiVersion);
        Assert.True(integration.IsReady, provider.JournalStartupError);
        Assert.Equal("Unknown player", PlayerDisplayName.Resolve(game, "unknown-test-uid"));
        Assert.Equal("Server", PlayerDisplayName.Actor(game, "server"));
        Assert.Equal("System", PlayerDisplayName.Actor(game, "system"));
        Assert.Null(integration.FindFaction("Absent"));
        Assert.Null(integration.FindMembership("Absent", "some-uid"));
        Assert.Null(integration.FindParcel("Absent"));
        Assert.Null(integration.FindCurrency("absent"));
        Assert.Equal(new CurrencyInfo("gears", "Rusty Gears", true, "gear", "gears"), integration.FindCurrency("gears"));

        await Task.Run(() =>
        {
            Assert.False(integration.IsReady);
            Assert.Throws<InvalidOperationException>(() => integration.FindCurrency("gears"));
        });

        var leader = await World.JoinPlayer("ApiLeader");
        var member = await World.JoinPlayer("ApiMember");
        Assert.Equal(member.Player.PlayerUID, PlayerDisplayName.RequireUid(game, "ApiMember"));
        Assert.Equal(member.Player.PlayerUID, PlayerDisplayName.RequireUid(game, member.Player.PlayerUID));
        Assert.Throws<InvalidOperationException>(() => PlayerDisplayName.RequireUid(game, "NoSuchPlayer"));
        game.Permissions.SetRole(leader.Player, "admin");
        game.Permissions.SetRole(member.Player, "suplayer");
        var slot = leader.Player.InventoryManager.ActiveHotbarSlot;
        slot.Itemstack = new ItemStack(game.World.GetItem(new AssetLocation("game:gear-rusty")), 10);
        slot.MarkDirty();
        await Say(leader, "/faction create region \"API Region\"", "You founded");
        await Say(leader, "/faction createchild settlement \"API Town\" \"API Region\"", "You founded");

        var region = Assert.IsType<FactionInfo>(integration.FindFaction("api region"));
        var town = Assert.IsType<FactionInfo>(integration.FindFaction("API Town"));
        Assert.Equal(town, integration.FindFaction(town.Id));
        Assert.Equal(region.Id, town.ParentResidenceId);
        Assert.Equal(FactionCategory.Residence, town.Category);
        Assert.Equal(FactionRankKind.Leader, integration.FindMembership(town.Id, leader.Player.PlayerUID)!.DirectRank!.Kind);
        Assert.False(integration.FindMembership(town.Id, member.Player.PlayerUID)!.IsEffectiveMember);
        await Say(leader, "/faction invite ApiMember \"API Town\"", "Invitation saved");
        await member.Say("/faction accept \"API Town\"");

        string uid = member.Player.PlayerUID;
        var initial = integration.FindMembership(town.Id, uid)!;
        Assert.True(initial.IsDirectMember);
        Assert.Equal(FactionRankKind.Initiate, initial.DirectRank!.Kind);
        Assert.False(initial.ReceivesFactionBenefits);
        var inherited = integration.FindMembership(region.Id, uid)!;
        Assert.True(inherited.IsEffectiveMember);
        Assert.False(inherited.IsDirectMember);
        Assert.False(inherited.ReceivesFactionBenefits);
        Assert.Null(inherited.DirectRank);

        var assigned = provider.Factions!.AssignRank(leader.Player, town.Name, member.Player.PlayerName, "member");
        Assert.True(assigned.Succeeded, assigned.Message);
        Assert.Equal(FactionRankKind.Member, integration.FindMembership(town.Id, uid)!.DirectRank!.Kind);
        Assert.True(integration.FindMembership(region.Id, uid)!.ReceivesFactionBenefits);
        Assert.Equal(FactionRankKind.Initiate, initial.DirectRank.Kind);
        Assert.False(inherited.ReceivesFactionBenefits);

        string parcelId = Guid.NewGuid().ToString("N");
        int x = game.WorldManager.MapSizeX / 2 + 50, z = game.WorldManager.MapSizeZ / 2 + 50;
        var parcel = provider.Parcels!.RegisterWilderness(parcelId, "API Parcel", 0, [ParcelSubplot.Between(x, z, x + 2, z + 3)],
            "faction", town.Id, leader.Player.PlayerUID, leader.Player.PlayerUID, Guid.NewGuid().ToString("N"));
        Assert.True(parcel.Succeeded, parcel.Message);
        long? sequence = provider.StartupJournal?.Read().Sequence;
        var registered = Assert.IsType<ParcelInfo>(integration.FindParcel("api parcel"));
        Assert.Equal(ParcelOwnerKind.Faction, registered.OwnerKind);
        Assert.Equal(town.Id, registered.OwnerId);
        Assert.Equal(12, registered.Area);
        Assert.Equal(parcelId, integration.FindParcel(parcelId)!.Id);
        Assert.Equal(parcelId, integration.FindParcelAt(0, x + 2, z + 3)!.Id);
        Assert.Null(integration.FindParcelAt(0, x + 3, z + 3));
        Assert.Null(integration.FindParcelAt(1, x, z));
        Assert.Equal(sequence, provider.StartupJournal?.Read().Sequence);

        string leaderUid = leader.Player.PlayerUID;
        var info = await Say(member, "/faction info \"API Town\"", "Leader: ApiLeader");
        Assert.DoesNotContain(leaderUid, info);
        var roster = await Say(member, "/faction members \"API Town\"", "ApiLeader — Leader");
        Assert.DoesNotContain(leaderUid, roster);
        var parcelInfo = await Say(member, "/parcel info \"API Parcel\"", "Registered by: ApiLeader");
        Assert.Contains("Latest actor: ApiLeader", parcelInfo);
        Assert.DoesNotContain(leaderUid, parcelInfo);
        var history = await Say(member, "/parcel history \"API Parcel\"", "Actor: ApiLeader");
        Assert.DoesNotContain(leaderUid, history);
        await leader.Say("/parcel rules \"API Parcel\" set visitor player ApiMember use");
        var rules = await Say(leader, "/parcel rules \"API Parcel\" list", "visitor: player ApiMember");
        Assert.DoesNotContain(uid, rules);
        Assert.Equal(uid, Assert.Single(provider.Parcels.Find(parcelId).PrivilegeRules).PlayerUid);
        slot.Itemstack = new ItemStack(game.World.GetItem(new AssetLocation("game:gear-rusty")), 2);
        slot.MarkDirty();
        await leader.Say("/ledger deposit me gears 1");
        var ledger = await Say(leader, "/ledger info me", "Owner: player:ApiLeader");
        Assert.DoesNotContain(leaderUid, ledger);
        Assert.Contains("Quantity: 1", ledger);

        leader.Player.Disconnect();
        await World.Until(() => !leader.IsConnected);
        Assert.Equal("ApiLeader", game.PlayerData.GetPlayerDataByUid(leaderUid)?.LastKnownPlayername);
        var offlineInfo = await Say(member, "/faction info \"API Town\"", "Leader: ApiLeader");
        Assert.DoesNotContain(leaderUid, offlineInfo);
        var offlineParcel = await Say(member, "/parcel info \"API Parcel\"", "Registered by: ApiLeader");
        Assert.DoesNotContain(leaderUid, offlineParcel);
    }
}
