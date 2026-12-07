using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Server;
using Xunit;
using static EconomyJournalPrototype.JournalEconomyCommandScenarios;

namespace EconomyJournalPrototype;

public sealed class PackagedParcelOwnershipConfirmationScenarios : AtlasScenarioBase
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task CommandsConfirmOnlyTheCurrentParcelAndTypedDestination()
    {
        var admin = await Administrator("OwnerConfirm");
        var otherAdmin = await Administrator("OwnerConfirmAlt");
        var target = await World.JoinPlayer("OwnerTarget");
        var mod = World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
        var parcels = mod.Parcels!;
        string faction = AddFaction(mod.Factions!, target, target.Player.PlayerName);
        string north = Register(parcels, "North \"Field\"", 100);
        string south = Register(parcels, "South Field", 110);
        const string northName = "\"North \\\"Field\\\"\"";
        const string northToPlayer = "/parcel owner confirm " + northName + " player \"OwnerTarget\"";
        const string southToFaction = "/parcel owner confirm \"South Field\" faction \"OwnerTarget\"";

        string first = await Say(admin, $"/parcel owner {north} player {target.Player.PlayerUID}", northToPlayer);
        await Say(otherAdmin, northToPlayer, "missing or expired");
        await Say(admin, $"/parcel owner {south} faction {faction}", southToFaction);
        await Say(admin, northToPlayer, "must match");
        await Say(admin, "/parcel owner confirm \"South Field\" player OwnerTarget", "must match");
        await Say(admin, "/parcel owner confirm \"South Field\" faction \"Another Faction\"", "must match");
        await Say(admin, $"/parcel owner confirm {Token(first)}", "must match");
        Assert.All(parcels.Snapshot().Parcels, p => Assert.Equal("unowned", p.OwnerKind));

        await Say(admin, southToFaction, "assigned to faction:");
        Assert.Equal(faction, parcels.Find(south).OwnerId);
        Assert.Equal(target.Player.PlayerUID, parcels.Find(south).NativeOwnerAccessUid);
        await Say(admin, southToFaction, "missing or expired");

        await Say(admin, $"/parcel owner {north} player OwnerTarget", northToPlayer);
        await Say(admin, "/parcel owner confirm \"north \\\"field\\\"\" player ownertarget", "assigned to player:");
        Assert.Equal(target.Player.PlayerUID, parcels.Find(north).OwnerId);
        await Say(admin, $"/parcel owner {north} unowned", $"confirm {northName} unowned");
        await Say(admin, $"/parcel owner confirm {northName} unowned", "assigned to unowned");
        Assert.Null(parcels.Find(north).OwnerId);

        string preview = await Say(admin, $"/parcel owner {north} player OwnerTarget", northToPlayer);
        await Say(admin, $"/parcel owner confirm {Token(preview)}", "assigned to player:");
        Assert.Equal(target.Player.PlayerUID, parcels.Find(north).OwnerId);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ExpiryAndChangedParcelOrRecipientIdentitiesRejectBothConfirmationForms()
    {
        var admin = await Administrator("OwnerIdentity");
        var leader = await World.JoinPlayer("OwnerLeader");
        var replacementLeader = await World.JoinPlayer("OtherOwnerLead");
        var mod = World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
        var factions = mod.Factions!;
        var parcels = mod.Parcels!;
        string originalFaction = AddFaction(factions, leader, "Harbor Council");
        string otherFaction = AddFaction(factions, replacementLeader, "Other Council");
        const string name = "Confirmation Field";
        string source = Register(parcels, name, 100);
        string other = Register(parcels, "Other Field", 110);
        var caller = RuntimeFixture.As(admin);
        var clock = DateTimeOffset.UtcNow;
        var service = new ParcelAdministratorTransferService(World.Api, parcels, factions, () => clock);
        string Preview(string kind, string recipient)
        {
            var preview = service.Handle(caller, [source, kind, recipient]);
            return Good(preview);
        }
        void Reject(string[] confirmation, string message)
        {
            var result = service.Handle(caller, confirmation);
            Assert.False(result.Succeeded);
            Assert.Contains(message, result.Message);
            Assert.All(parcels.Snapshot().Parcels, p => Assert.Single(p.OwnershipHistory));
        }

        Preview("faction", originalFaction);
        clock += TimeSpan.FromSeconds(60);
        Reject(["confirm", name, "faction", "Harbor Council"], "expired");
        string token = Token(Preview("faction", originalFaction));
        clock += TimeSpan.FromSeconds(60);
        Reject(["confirm", token], "expired");

        Preview("faction", originalFaction);
        Good(factions.ConfigureFaction(leader.Player, "Harbor Council", "name", "Renamed Harbor"));
        Good(factions.ConfigureFaction(replacementLeader.Player, "Other Council", "name", "Harbor Council"));
        Assert.Equal(otherFaction, Assert.Single(factions.GetFactions(), f => f.Name == "Harbor Council").Id);
        Reject(["confirm", name, "faction", "Harbor Council"], "Recipient identity changed");
        token = Token(Preview("faction", originalFaction));
        Good(factions.ConfigureFaction(leader.Player, "Renamed Harbor", "name", "New Harbor"));
        Reject(["confirm", token], "Recipient identity changed");

        token = Token(Preview("faction", originalFaction));
        Good(parcels.RenameParcel(caller, source, "Renamed Field"));
        Good(parcels.RenameParcel(caller, other, name));
        Reject(["confirm", token], "Parcel identity changed");
        Assert.Equal(other, parcels.Find(name).Id);
        Preview("faction", originalFaction);
        Good(parcels.RenameParcel(caller, source, "New Field"));
        Reject(["confirm", "Renamed Field", "faction", "New Harbor"], "Parcel identity changed");
        Reject(["confirm", "New Field", "faction", "New Harbor"], "missing or expired");
    }

    private async Task<ITestPlayer> Administrator(string name)
    {
        var player = await World.JoinPlayer(name);
        World.Api.Permissions.SetRole(player.Player, "admin");
        return player;
    }

    private static string Register(ParcelService parcels, string name, int x)
    {
        string id = RuntimeFixture.Id();
        Good(parcels.Register(id, name, 0, [ParcelSubplot.Between(x, 100, x + 1, 101)], "server"));
        return id;
    }

    private static string AddFaction(FactionService factions, ITestPlayer leader, string name)
    {
        string id = RuntimeFixture.Id(), uid = leader.Player.PlayerUID;
        Good(factions.AddFaction(new() { Id = id, Name = name, TypeId = "settlement", LeaderUid = uid, MemberUids = [uid] }));
        return id;
    }

    private static string Good(FactionOperationResult result)
    {
        Assert.True(result.Succeeded, result.Message);
        return result.Message;
    }

    private static string Token(string preview)
    {
        const string prefix = "/parcel owner confirm ";
        return Assert.Single(preview.Split('\n'), line => line.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..];
    }
}
