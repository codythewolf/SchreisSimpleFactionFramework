using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
public sealed class DeferredMultiplayerScenarios : AtlasScenarioBase
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task InvitationsArePrivateRecipientBoundAndCanBeDeclinedOrRevoked()
    {
        var alice = await Ordinary("FactionAlice");
        var bob = await Ordinary("FactionBob");
        var carol = await Ordinary("FactionCarol");
        await Found(alice, "town", "Town");
        int bobStart = bob.Client.ChatLines().Count();
        int carolStart = carol.Client.ChatLines().Count();
        await alice.Say("/faction invite \"FactionBob\" \"Town\"");
        Assert.Contains(bob.Client.ChatLines().Skip(bobStart), s => s.Contains("You have been invited"));
        Assert.DoesNotContain(carol.Client.ChatLines().Skip(carolStart), s => s.Contains("You have been invited"));
        await Reject(carol, "/faction accept \"Town\"", "do not have an invitation");
        Assert.Single(Find("Town")!.MemberUids);
        await bob.Say("/faction decline \"Town\"");
        Assert.Empty(Find("Town")!.Invitations);
        await Reject(bob, "/faction accept \"Town\"", "do not have an invitation");
        await alice.Say("/faction invite \"FactionBob\" \"Town\"");
        Assert.Single(Find("Town")!.Invitations);
        await alice.Say("/faction revoke \"FactionBob\" \"Town\"");
        Assert.Empty(Find("Town")!.Invitations);
        await Reject(bob, "/faction accept \"Town\"", "do not have an invitation");
        Assert.Null(bob.Player.GetGroup(Find("Town")!.NativeGroupId!.Value));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task AcceptanceRechecksResidenceConflictsAndLeavesInvitationIntact()
    {
        var alice = await Ordinary("FactionAlice");
        var bob = await Ordinary("FactionBob");
        await Found(alice, "town", "FirstTown");
        await alice.Say("/faction invite \"FactionBob\" \"FirstTown\"");
        await Found(bob, "town", "OtherTown");
        await bob.Say("/faction accept \"FirstTown\"");
        Assert.DoesNotContain(bob.Player.PlayerUID, Find("FirstTown")!.MemberUids);
        Assert.Single(Find("FirstTown")!.Invitations);
        Assert.Null(bob.Player.GetGroup(Find("FirstTown")!.NativeGroupId!.Value));
        Assert.NotNull(bob.Player.GetGroup(Find("OtherTown")!.NativeGroupId!.Value));
        await bob.Say("/faction remove \"OtherTown\"");
        await World.Until(() => Find("OtherTown") == null);
        await bob.Say("/faction accept \"FirstTown\"");
        Assert.Contains(bob.Player.PlayerUID, Find("FirstTown")!.MemberUids);
        Assert.Empty(Find("FirstTown")!.Invitations);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ChildFoundingApprovalIsScopedRevocableAndConsumedOnce()
    {
        var alice = await Ordinary("FactionAlice");
        var bob = await Ordinary("FactionBob");
        var carol = await Ordinary("FactionCarol");
        await Found(alice, "province", "Province");
        await bob.GiveItem("game:gear-rusty", 1);
        await Reject(bob, "/faction createchild \"town\" \"Town\" Province", "Approval from the leader");
        Assert.Null(Find("Town"));
        await alice.Say("/faction approvechild \"FactionBob\" \"town\" \"Province\"");
        Assert.Single(Find("Province")!.ChildFoundingApprovals);
        await carol.GiveItem("game:gear-rusty", 1);
        await Reject(carol, "/faction createchild \"town\" \"WrongTown\" Province", "Approval from the leader");
        Assert.Null(Find("WrongTown"));
        await alice.Say("/faction revokechildapproval \"FactionBob\" \"town\" \"Province\"");
        Assert.Empty(Find("Province")!.ChildFoundingApprovals);
        await Reject(bob, "/faction createchild \"town\" \"Town\" Province", "Approval from the leader");
        await alice.Say("/faction approvechild \"FactionBob\" \"town\" \"Province\"");
        await Found(bob, "town", "Town", "Province");
        Assert.Empty(Find("Province")!.ChildFoundingApprovals);
        Assert.Equal(Find("Province")!.Id, Find("Town")!.ParentResidenceId);
        Assert.NotNull(bob.Player.GetGroup(Find("Province")!.NativeGroupId!.Value));
        await bob.GiveItem("game:gear-rusty", 1);
        await Reject(bob, "/faction createchild \"town\" \"SecondTown\" Province", "Approval from the leader");
        Assert.Null(Find("SecondTown"));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task LeavingDirectAncestorPreservesInheritedAccessButNotAuthority()
    {
        var alice = await Ordinary("FactionAlice");
        var bob = await Ordinary("FactionBob");
        await Found(alice, "province", "Province");
        await Found(alice, "town", "Town", "Province");
        await Join(alice, bob, "Province");
        await Join(alice, bob, "Town");
        await Reject(bob, "/faction leave", "Specify a faction name");
        Assert.Contains(bob.Player.PlayerUID, Find("Province")!.MemberUids);
        Assert.Contains(bob.Player.PlayerUID, Find("Town")!.MemberUids);
        await bob.Say("/faction leave \"Province\"");
        Assert.DoesNotContain(bob.Player.PlayerUID, Find("Province")!.MemberUids);
        int provinceGroup = Find("Province")!.NativeGroupId!.Value;
        Assert.Equal(EnumPlayerGroupMemberShip.Member, bob.Player.GetGroup(provinceGroup)!.Level);
        await Reject(bob, "/faction separate \"Town\"", "Only the child leader");
        Assert.Equal(Find("Province")!.Id, Find("Town")!.ParentResidenceId);
        string nativeName = World.Api.Groups.PlayerGroupsById[provinceGroup].Name;
        await Reject(bob, $"/group leave {nativeName}", "Use the faction commands");
        Assert.NotNull(bob.Player.GetGroup(provinceGroup));
        await bob.Say("/faction leave \"Town\"");
        Assert.Null(bob.Player.GetGroup(provinceGroup));
        Assert.Null(bob.Player.GetGroup(Find("Town")!.NativeGroupId!.Value));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task LeadershipRequiresDirectMembershipAndCurrentNomineeConsent()
    {
        var alice = await Ordinary("FactionAlice");
        var bob = await Ordinary("FactionBob");
        var carol = await Ordinary("FactionCarol");
        await Found(alice, "province", "Province");
        await Found(alice, "town", "Town", "Province");
        await Join(alice, bob, "Town");
        await Reject(alice, "/faction nominateleader \"FactionBob\" \"Province\"", "existing direct member");
        await Join(alice, carol, "Town");
        await Reject(bob, "/faction nominateleader \"FactionCarol\" \"Town\"", "Only the faction leader");
        await alice.Say("/faction nominateleader \"FactionBob\" \"Town\"");
        await alice.Say("/faction nominateleader \"FactionCarol\" \"Town\"");
        Assert.Equal(carol.Player.PlayerUID, Find("Town")!.LeadershipNomination!.NomineeUid);
        await Reject(bob, "/faction acceptleader \"Town\"", "No valid leadership nomination");
        await carol.Say("/faction cancelnomination \"Town\"");
        Assert.Null(Find("Town")!.LeadershipNomination);
        await Reject(carol, "/faction acceptleader \"Town\"", "No valid leadership nomination");
        await alice.Say("/faction nominateleader \"FactionBob\" \"Town\"");

        await alice.Say("/faction approvechildleader \"Town\"");
        await bob.Say("/faction acceptleader \"Town\"");
        Assert.Equal(bob.Player.PlayerUID, Find("Town")!.LeaderUid);
        Assert.Equal(alice.Player.PlayerUID, Find("Province")!.LeaderUid);
        Assert.Equal(EnumPlayerGroupMemberShip.Member, bob.Player.GetGroup(Find("Province")!.NativeGroupId!.Value)!.Level);
        Assert.Equal(EnumPlayerGroupMemberShip.Member, alice.Player.GetGroup(Find("Town")!.NativeGroupId!.Value)!.Level);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task LeadershipTransferInvalidatesOldLeadersInvitationsAndParentApproval()
    {
        var alice = await Ordinary("FactionAlice");
        var bob = await Ordinary("FactionBob");
        var carol = await Ordinary("FactionCarol");
        await Found(alice, "province", "Province");
        await Found(bob, "town", "Town");
        await Join(bob, carol, "Town");
        var dave = await Ordinary("FactionDave");
        await bob.Say("/faction invite \"FactionDave\" \"Town\"");
        Assert.Single(Find("Town")!.Invitations);
        await alice.Say("/faction approveparent \"Town\" Province");
        Assert.NotNull(Find("Town")!.ParentAdmissionApproval);
        await bob.Say("/faction nominateleader \"FactionCarol\" \"Town\"");
        await carol.Say("/faction acceptleader \"Town\"");
        Assert.Equal(carol.Player.PlayerUID, Find("Town")!.LeaderUid);
        Assert.Null(Find("Town")!.ParentAdmissionApproval);
        Assert.Empty(Find("Town")!.Invitations);
        await World.Until(() => Find("Town")!.OwnershipTransition == null, timeoutTicks: 2400);
        await Reject(dave, "/faction accept \"Town\"", "do not have an invitation");
        await Reject(carol, "/faction parent \"Town\" Province", "Destination approval is required");
        Assert.Null(Find("Town")!.ParentResidenceId);
        await alice.Say("/faction approveparent \"Town\" Province");
        await carol.Say("/faction parent \"Town\" Province");
        Assert.Equal(Find("Province")!.Id, Find("Town")!.ParentResidenceId);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task DissolutionProtectsParentAndCleansEveryMembersNativeAccess()
    {
        var alice = await Ordinary("FactionAlice");
        var bob = await Ordinary("FactionBob");
        await Found(alice, "province", "Province");
        await Found(alice, "town", "Town", "Province");
        await Join(alice, bob, "Town");
        int townGroup = Find("Town")!.NativeGroupId!.Value;
        int provinceGroup = Find("Province")!.NativeGroupId!.Value;
        await Reject(bob, "/faction remove \"Town\"", "Only the faction leader");
        await alice.Say("/faction remove \"Province\"");
        Assert.NotNull(Find("Province"));
        Assert.False(Find("Province")!.RemovalPending);
        // A rejected parent removal must not wedge later commands.
        await alice.Say("/faction remove \"Town\"");
        await World.Until(() => Find("Town") == null);
        Assert.False(World.Api.Groups.PlayerGroupsById.ContainsKey(townGroup));
        Assert.Null(alice.Player.GetGroup(townGroup));
        Assert.Null(bob.Player.GetGroup(townGroup));
        Assert.Null(bob.Player.GetGroup(provinceGroup));
        Assert.NotNull(alice.Player.GetGroup(provinceGroup));
        await alice.Say("/faction remove \"Province\"");
        await World.Until(() => Find("Province") == null);
        Assert.Null(alice.Player.GetGroup(provinceGroup));
        Assert.False(World.Api.Groups.PlayerGroupsById.ContainsKey(provinceGroup));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task InvitationsDoNotReserveSlotsAndInheritedMembersDoNotUseDirectCapacity()
    {
        var admin = await World.JoinPlayer("FixtureAdmin");
        Assert.True(admin.Player.HasPrivilege(Privilege.controlserver));
        await admin.Say("/factiontype set town MaxMembers 2");
        await admin.Say("/factiontype set province MaxMembers 1");
        var alice = await Ordinary("FactionAlice");
        var bob = await Ordinary("FactionBob");
        var carol = await Ordinary("FactionCarol");
        await Found(alice, "province", "Province");
        await Found(alice, "town", "Town", "Province");
        await alice.Say("/faction invite \"FactionBob\" \"Town\"");
        await alice.Say("/faction invite \"FactionCarol\" \"Town\"");
        Assert.Equal(2, Find("Town")!.Invitations.Count);
        await bob.Say("/faction accept \"Town\"");
        Assert.Equal(2, Find("Town")!.MemberUids.Count);
        Assert.Single(Find("Province")!.MemberUids);
        Assert.NotNull(bob.Player.GetGroup(Find("Province")!.NativeGroupId!.Value));
        await Reject(carol, "/faction accept \"Town\"", "member limit");
        Assert.DoesNotContain(carol.Player.PlayerUID, Find("Town")!.MemberUids);
        Assert.Single(Find("Town")!.Invitations);
        Assert.Null(carol.Player.GetGroup(Find("Town")!.NativeGroupId!.Value));
        await bob.Say("/faction leave \"Town\"");
        await carol.Say("/faction accept \"Town\"");
        Assert.Contains(carol.Player.PlayerUID, Find("Town")!.MemberUids);
        Assert.Empty(Find("Town")!.Invitations);
        Assert.Null(bob.Player.GetGroup(Find("Province")!.NativeGroupId!.Value));
        Assert.NotNull(carol.Player.GetGroup(Find("Province")!.NativeGroupId!.Value));
    }

    private async Task<ITestPlayer> Ordinary(string name)
    {
        var p = await World.JoinPlayer(name);
        World.Api.Permissions.SetRole(p.Player, "suplayer");
        World.Api.Permissions.RevokePrivilege(p.Player.PlayerUID, Privilege.controlserver, false);
        World.Api.Permissions.DenyPrivilege(p.Player.PlayerUID, Privilege.controlserver);
        Assert.False(p.Player.HasPrivilege(Privilege.controlserver));
        Assert.True(p.Player.HasPrivilege(Privilege.chat));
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
        Assert.Contains(Find(name)!.Invitations, i => i.TargetPlayerUid == member.Player.PlayerUID);
        await member.Say($"/faction accept \"{name}\"");
        await World.Until(() => Find(name)!.MemberUids.Contains(member.Player.PlayerUID));
    }

    private async Task Reject(ITestPlayer p, string command, string message)
    {
        int start = p.Client.ChatLines().Count();
        await p.Say(command);
        Assert.Contains(p.Client.ChatLines().Skip(start), s => s.Contains(message, StringComparison.Ordinal));
    }

    private FactionRecord? Find(string name)
    {
        var bytes = World.Api.WorldManager.SaveGame.GetData("schreissimplefactions:factiondata");
        return bytes == null ? null : JsonSerializer.Deserialize<FactionWorldData>(bytes)!.Factions.SingleOrDefault(f => f.Name == name);
    }
}

