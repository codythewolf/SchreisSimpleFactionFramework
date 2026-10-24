using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
public sealed class FactionLifecycleScenarios : AtlasScenarioBase
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task TwoOrdinaryPlayersCompleteInvitationLeadershipTransferAndSeparation()
    {
        var alice = await JoinOrdinaryPlayer("FactionAlice");
        var bob = await JoinOrdinaryPlayer("FactionBob");

        await alice.GiveItem("game:gear-rusty", 1);
        await alice.Say("/faction create \"province\" \"AtlasProvince\"");
        await World.Until(() => Find("AtlasProvince") != null);
        var province = Find("AtlasProvince")!;
        Assert.Equal(alice.Player.PlayerUID, province.LeaderUid);

        await alice.GiveItem("game:gear-rusty", 1);
        await alice.Say("/faction createchild \"town\" \"AtlasTown\" AtlasProvince");
        await World.Until(() => Find("AtlasTown") != null);
        await alice.Say("/faction rank \"AtlasTown\" entry member");
        var town = Find("AtlasTown")!;
        Assert.Equal(province.Id, town.ParentResidenceId);

        await alice.Say("/faction invite \"FactionBob\" \"AtlasTown\"");
        Assert.Contains(Find("AtlasTown")!.Invitations, i => i.TargetPlayerUid == bob.Player.PlayerUID);
        await bob.Say("/faction accept \"AtlasTown\"");
        await World.Until(() => Find("AtlasTown")!.MemberUids.Contains(bob.Player.PlayerUID));
        Assert.NotNull(bob.Player.GetGroup(province.NativeGroupId!.Value));
        Assert.NotNull(bob.Player.GetGroup(town.NativeGroupId!.Value));

        await alice.Say("/faction nominateleader \"FactionBob\" \"AtlasTown\"");
        Assert.Equal(alice.Player.PlayerUID, Find("AtlasTown")!.LeaderUid);
        Assert.Equal(bob.Player.PlayerUID, Find("AtlasTown")!.LeadershipNomination?.NomineeUid);
        await alice.Say("/faction approvechildleader \"AtlasTown\"");
        await bob.Say("/faction acceptleader \"AtlasTown\"");
        await World.Until(() => Find("AtlasTown")!.LeaderUid == bob.Player.PlayerUID);
        Assert.Contains(alice.Player.PlayerUID, Find("AtlasTown")!.MemberUids);
        Assert.Equal(bob.Player.PlayerUID, World.Api.Groups.PlayerGroupsById[town.NativeGroupId.Value].OwnerUID);
        Assert.Equal(EnumPlayerGroupMemberShip.Owner, bob.Player.GetGroup(town.NativeGroupId.Value)!.Level);
        Assert.Equal(EnumPlayerGroupMemberShip.Member, alice.Player.GetGroup(town.NativeGroupId.Value)!.Level);

        // Separation must reject Alice's conflicting direct residences first.
        await World.Until(() => Find("AtlasTown")!.OwnershipTransition == null, timeoutTicks: 2400);
        await alice.Say("/faction approveseparation AtlasTown");
        await bob.Say("/faction separate \"AtlasTown\"");
        Assert.Equal(province.Id, Find("AtlasTown")!.ParentResidenceId);
        Assert.Contains(bob.Client.ChatLines(), line => line.Contains("Resolve direct memberships first", StringComparison.Ordinal));

        await alice.Say("/faction leave \"AtlasTown\"");
        Assert.DoesNotContain(alice.Player.PlayerUID, Find("AtlasTown")!.MemberUids);
        int previewStart = bob.Client.ChatLines().Count();
        await bob.Say("/faction separate \"AtlasTown\" leaveparents");
        string confirm = bob.Client.ChatLines().Skip(previewStart).SelectMany(s => s.Split('\n'))
            .Single(s => s.StartsWith("/faction separate ", StringComparison.Ordinal));
        await bob.Say(confirm);
        Assert.Null(Find("AtlasTown")!.ParentResidenceId);
        Assert.Null(bob.Player.GetGroup(province.NativeGroupId.Value));
        Assert.NotNull(bob.Player.GetGroup(town.NativeGroupId.Value));

        // Rejoin requires consent from the destination's distinct leader.
        await bob.Say("/faction parent \"AtlasTown\" AtlasProvince");
        Assert.Null(Find("AtlasTown")!.ParentResidenceId);
        await alice.Say("/faction approveparent \"AtlasTown\" AtlasProvince");
        Assert.NotNull(Find("AtlasTown")!.ParentAdmissionApproval);
        await bob.Say("/faction parent \"AtlasTown\" AtlasProvince");
        Assert.Equal(province.Id, Find("AtlasTown")!.ParentResidenceId);
        Assert.Null(Find("AtlasTown")!.ParentAdmissionApproval);
        Assert.NotNull(bob.Player.GetGroup(province.NativeGroupId.Value));
        Assert.DoesNotContain(World.BootDiagnostics, entry => entry.Level is EnumLogType.Error or EnumLogType.Fatal);
    }

    private async Task<ITestPlayer> JoinOrdinaryPlayer(string name)
    {
        var player = await World.JoinPlayer(name);
        World.Api.Permissions.SetRole(player.Player, "suplayer");
        World.Api.Permissions.RevokePrivilege(player.Player.PlayerUID, Privilege.controlserver, false);
        World.Api.Permissions.DenyPrivilege(player.Player.PlayerUID, Privilege.controlserver);
        Assert.False(player.Player.HasPrivilege(Privilege.controlserver));
        Assert.True(player.Player.HasPrivilege(Privilege.chat));
        return player;
    }

    private FactionRecord? Find(string name)
    {
        var bytes = World.Api.WorldManager.SaveGame.GetData("schreissimplefactions:factiondata");
        return bytes == null ? null : JsonSerializer.Deserialize<FactionWorldData>(bytes)!.Factions.SingleOrDefault(f => f.Name == name);
    }
}
