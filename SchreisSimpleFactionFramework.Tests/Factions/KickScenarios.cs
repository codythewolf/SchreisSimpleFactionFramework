using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
public sealed class KickScenarios : AtlasScenarioBase
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task KickRemovesOnlyDirectMembershipAndClearsNomination()
    {
        var alice = await Ordinary("KickAlice");
        var bob = await Ordinary("KickBob");
        await Found(alice, "province", "Test Province");
        await Found(alice, "town", "Test Town", "Test Province");
        await Join(alice, bob, "Test Province");
        await Join(alice, bob, "Test Town");
        await alice.Say("/faction nominateleader \"KickBob\" \"Test Province\"");
        Assert.NotNull(Find("Test Province")!.LeadershipNomination);
        await Reject(bob, "/faction kick \"KickAlice\" \"Test Province\"", "Only the target faction's leader");
        await alice.Say("/faction kick \"KickBob\" \"Test Province\"");
        Assert.DoesNotContain(bob.Player.PlayerUID, Find("Test Province")!.MemberUids);
        Assert.Contains(bob.Player.PlayerUID, Find("Test Town")!.MemberUids);
        Assert.Null(Find("Test Province")!.LeadershipNomination);
        Assert.Equal(EnumPlayerGroupMemberShip.Member, bob.Player.GetGroup(Group("Test Province"))!.Level);
        Assert.NotNull(bob.Player.GetGroup(Group("Test Town")));
        Assert.Contains(alice.Client.ChatLines(), s => s.Contains("Remaining inherited access: Test Province"));
        Assert.Contains(bob.Client.ChatLines(), s => s.Contains("Direct memberships removed from: Test Province"));
        await Reject(bob, "/faction acceptleader \"Test Province\"", "No valid leadership nomination");
        await Reject(alice, "/faction kick \"KickBob\" \"Test Province\"", "not a direct member");
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ProvinceLeaderCanKickDownThroughAnotherLeadersTown()
    {
        var alice = await Ordinary("KickAlice");
        var bob = await Ordinary("KickBob");
        var carol = await Ordinary("KickCarol");
        await Found(alice, "province", "Province");
        await alice.Say("/faction approvechild \"KickBob\" \"town\" \"Province\"");
        await Found(bob, "town", "Town", "Province");
        await Join(alice, carol, "Province");
        await Join(bob, carol, "Town");
        await Reject(carol, "/faction kickdown \"KickBob\" \"Province\"", "Only the target faction's leader");
        await alice.Say("/faction kickdown \"KickCarol\" \"Province\"");
        Assert.DoesNotContain(carol.Player.PlayerUID, Find("Province")!.MemberUids);
        Assert.DoesNotContain(carol.Player.PlayerUID, Find("Town")!.MemberUids);
        Assert.Null(carol.Player.GetGroup(Group("Province")));
        Assert.Null(carol.Player.GetGroup(Group("Town")));
        Assert.Equal(bob.Player.PlayerUID, Find("Town")!.LeaderUid);
        Assert.NotNull(bob.Player.GetGroup(Group("Province")));
        await Reject(alice, "/faction kickdown \"KickCarol\" \"Province\"", "no direct membership");
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task KickDownCanRemoveInheritedOnlyMemberAtSourceAndPreservesOtherBranches()
    {
        var alice = await Ordinary("KickAlice");
        var bob = await Ordinary("KickBob");
        var carol = await Ordinary("KickCarol");
        await Found(alice, "province", "Province");
        await Found(alice, "town", "FirstTown", "Province");
        await alice.Say("/faction approvechild \"KickCarol\" \"town\" \"Province\"");
        await Found(carol, "town", "OtherTown", "Province");
        await Join(alice, bob, "FirstTown");
        await Reject(alice, "/faction kick \"KickBob\" \"Province\"", "not a direct member");
        await alice.Say("/faction kickdown \"KickBob\" \"Province\"");
        Assert.DoesNotContain(bob.Player.PlayerUID, Find("FirstTown")!.MemberUids);
        Assert.Null(bob.Player.GetGroup(Group("Province")));
        Assert.Null(bob.Player.GetGroup(Group("FirstTown")));
        Assert.Equal(carol.Player.PlayerUID, Find("OtherTown")!.LeaderUid);
        Assert.NotNull(carol.Player.GetGroup(Group("OtherTown")));
        Assert.NotNull(carol.Player.GetGroup(Group("Province")));
        Assert.DoesNotContain(Find("Province")!.AdmissionBlocks, b => b.PlayerUid == bob.Player.PlayerUID);
        await alice.Say("/faction unblock FirstTown KickBob kick");
        // A narrower removal preserves this target's own membership above the subtree.
        await Join(alice, bob, "Province");
        await Join(alice, bob, "FirstTown");
        await alice.Say("/faction kickdown \"KickBob\" \"FirstTown\"");
        Assert.Contains(bob.Player.PlayerUID, Find("Province")!.MemberUids);
        Assert.NotNull(bob.Player.GetGroup(Group("Province")));
        Assert.Null(bob.Player.GetGroup(Group("FirstTown")));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task DescendantLeadershipBlocksWholeRemovalWithoutPartialChanges()
    {
        var alice = await Ordinary("KickAlice");
        var bob = await Ordinary("KickBob");
        await Found(alice, "province", "Province");
        await Join(alice, bob, "Province");
        await alice.Say("/faction approvechild \"KickBob\" \"town\" \"Province\"");
        await Found(bob, "town", "Town", "Province");
        await alice.Say("/faction nominateleader \"KickBob\" \"Province\"");
        byte[] before = Data();
        await Reject(alice, "/faction kickdown \"KickBob\" \"Province\"", "Transfer leadership first in: Town");
        Assert.Equal(before, Data());
        Assert.Contains(bob.Player.PlayerUID, Find("Province")!.MemberUids);
        Assert.NotNull(bob.Player.GetGroup(Group("Province")));
        Assert.Equal(EnumPlayerGroupMemberShip.Owner, bob.Player.GetGroup(Group("Town"))!.Level);
        await Reject(alice, "/faction kick \"KickAlice\" \"Province\"", "Transfer leadership first");
        var admin = await World.JoinPlayer("KickAdmin");
        await Reject(admin, "/faction kickdown \"KickBob\" \"Province\"", "Transfer leadership first");
        await Reject(alice, "/faction kick \"KickBob\" \"Province\"", "must retain parent membership");
        Assert.Contains(bob.Player.PlayerUID, Find("Province")!.MemberUids);
        Assert.Equal(bob.Player.PlayerUID, Find("Town")!.LeaderUid);
        Assert.NotNull(bob.Player.GetGroup(Group("Province")));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task AdministratorCanRemoveOfflineMemberAndPersistedNativeAccess()
    {
        var alice = await Ordinary("KickAlice");
        var bob = await Ordinary("KickBob");
        var admin = await World.JoinPlayer("KickAdmin");
        Assert.True(admin.Player.HasPrivilege(Privilege.controlserver));
        await Found(alice, "province", "Province");
        await Found(alice, "town", "Town", "Province");
        await Join(alice, bob, "Province");
        await Join(alice, bob, "Town");
        string uid = bob.Player.PlayerUID;
        int provinceGroup = Group("Province"), townGroup = Group("Town");
        bob.Player.Disconnect();
        await World.Until(() => !bob.IsConnected);
        await admin.Say("/faction kickdown \"KickBob\" \"Province\"");
        Assert.DoesNotContain(uid, Find("Province")!.MemberUids);
        Assert.DoesNotContain(uid, Find("Town")!.MemberUids);
        var stored = World.Api.PlayerData.GetPlayerDataByUid(uid);
        Assert.DoesNotContain(stored.PlayerGroupMemberships.Values, g => g.GroupUid == provinceGroup || g.GroupUid == townGroup);
        Assert.NotNull(alice.Player.GetGroup(provinceGroup));
        Assert.NotNull(alice.Player.GetGroup(townGroup));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task KickDownTraversesMultipleLevelsAndPreservesIndependentAssociation()
    {
        var admin = await World.JoinPlayer("KickAdmin");
        await admin.Say("/factiontype create realm");
        await admin.Say("/factiontype requirement set realm game:gear-rusty 1 consume");
        await admin.Say("/factiontype set province AllowedParentTypeIds realm");
        await admin.Say("/factiontype create guild");
        await admin.Say("/factiontype requirement set guild game:gear-rusty 1 consume");
        await admin.Say("/factiontype set guild Category Association");
        var alice = await Ordinary("KickAlice");
        var bob = await Ordinary("KickBob");
        await Found(alice, "realm", "Realm");
        await Found(alice, "province", "Province", "Realm");
        await Found(alice, "town", "Town", "Province");
        await Found(bob, "guild", "Guild");
        await Join(alice, bob, "Realm");
        await Join(alice, bob, "Province");
        await Join(alice, bob, "Town");
        await alice.Say("/faction kickdown \"KickBob\" \"Realm\"");
        foreach (string name in new[] { "Realm", "Province", "Town" })
        {
            Assert.DoesNotContain(bob.Player.PlayerUID, Find(name)!.MemberUids);
            Assert.Null(bob.Player.GetGroup(Group(name)));
            Assert.NotNull(alice.Player.GetGroup(Group(name)));
        }
        Assert.Contains(bob.Player.PlayerUID, Find("Guild")!.MemberUids);
        Assert.Equal(bob.Player.PlayerUID, Find("Guild")!.LeaderUid);
        Assert.Equal(EnumPlayerGroupMemberShip.Owner, bob.Player.GetGroup(Group("Guild"))!.Level);
    }

    private async Task<ITestPlayer> Ordinary(string name)
    {
        var p = await World.JoinPlayer(name);
        World.Api.Permissions.SetRole(p.Player, "suplayer");
        World.Api.Permissions.RevokePrivilege(p.Player.PlayerUID, Privilege.controlserver, false);
        World.Api.Permissions.DenyPrivilege(p.Player.PlayerUID, Privilege.controlserver);
        Assert.False(p.Player.HasPrivilege(Privilege.controlserver));
        return p;
    }
    private async Task Found(ITestPlayer p, string type, string name, string? parent = null)
    {
        await p.GiveItem("game:gear-rusty", 1);
        await p.Say(parent == null ? $"/faction create \"{type}\" \"{name}\"" : $"/faction createchild \"{type}\" \"{name}\" \"{parent}\"");
        await World.Until(() => Find(name) != null);
        await p.Say($"/faction rank \"{name}\" entry member");
    }
    private async Task Join(ITestPlayer leader, ITestPlayer member, string name)
    {
        await leader.Say($"/faction invite \"{member.Player.PlayerName}\" \"{name}\"");
        await member.Say($"/faction accept \"{name}\"");
        await World.Until(() => Find(name)!.MemberUids.Contains(member.Player.PlayerUID));
    }
    private async Task Reject(ITestPlayer p, string command, string message)
    {
        int start = p.Client.ChatLines().Count();
        await p.Say(command);
        Assert.Contains(p.Client.ChatLines().Skip(start), s => s.Contains(message, StringComparison.Ordinal));
    }
    private byte[] Data() => World.Api.WorldManager.SaveGame.GetData("schreissimplefactions:factiondata");
    private FactionRecord? Find(string name)
    {
        var data = Data();
        return data == null || data.Length == 0 ? null
            : JsonSerializer.Deserialize<FactionWorldData>(data)!.Factions.SingleOrDefault(f => f.Name == name);
    }
    private int Group(string name) => Find(name)!.NativeGroupId!.Value;
}

