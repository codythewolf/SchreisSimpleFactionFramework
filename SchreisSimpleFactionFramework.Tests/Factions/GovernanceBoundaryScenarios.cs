using Atlas.Api;
using Atlas.XUnit;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
public sealed class GovernanceBoundaryScenarios : StabilityScenarioBase
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 180000)]
    public async Task RealTimeExpiryRejectsInvitationNominationAndBothAdmissionApprovals()
    {
        var admin = await World.JoinPlayer("EdgeAdmin");
        foreach (string type in new[] { "town", "province" })
            foreach (string property in new[] { "InvitationLifetimeMinutes", "LeadershipNominationLifetimeMinutes", "ParentAdmissionApprovalLifetimeMinutes", "ChildFoundingApprovalLifetimeMinutes" })
                await admin.Say($"/factiontype set {type} {property} 1");
        var alice = await Ordinary("EdgeAlice");
        var bob = await Ordinary("EdgeBob");
        var carol = await Ordinary("EdgeCarol");
        var dave = await Ordinary("EdgeDave");
        await Found(alice, "province", "Province");
        await Found(bob, "town", "Town");
        await Join(bob, carol, "Town");
        await bob.Say("/faction invite \"EdgeDave\" \"Town\"");
        await bob.Say("/faction nominateleader \"EdgeCarol\" \"Town\"");
        await alice.Say("/faction approveparent \"Town\" Province");
        await alice.Say("/faction approvechild \"EdgeDave\" \"town\" \"Province\"");
        var eve = await Ordinary("EdgeEve");
        await alice.Say("/faction approvechild EdgeEve town Province");
        await Found(eve, "town", "Expiring Child", "Province");
        await alice.Say("/faction approveseparation \"Expiring Child\"");
        long deadline = new[] {
            Assert.Single(Find("Town")!.Invitations).ExpiresAtUnixSeconds,
            Find("Town")!.LeadershipNomination!.ExpiresAtUnixSeconds,
            Find("Town")!.ParentAdmissionApproval!.ExpiresAtUnixSeconds,
            Assert.Single(Find("Province")!.ChildFoundingApprovals).ExpiresAtUnixSeconds,
            Find("Expiring Child")!.SeparationApproval!.ExpiresAtUnixSeconds
        }.Max();
        Assert.InRange(deadline - DateTimeOffset.UtcNow.ToUnixTimeSeconds(), 50, 61);
        // Exercise the real clock boundary; no saved timestamps or production clocks are modified.
        await World.Until(() => DateTimeOffset.UtcNow.ToUnixTimeSeconds() > deadline, timeoutTicks: 3000);
        await Reject(dave, "/faction accept \"Town\"", "invitation has expired");
        await Reject(carol, "/faction acceptleader \"Town\"", "No valid leadership nomination");
        await Reject(eve, "/faction separate \"Expiring Child\" leaveparents", "requires current immediate-parent approval");
        await Reject(bob, "/faction parent \"Town\" Province", "Destination approval is required");
        await dave.GiveItem("game:gear-rusty", 1);
        await Reject(dave, "/faction createchild \"town\" \"ExpiredTown\" Province", "Approval from the leader");
        Assert.Null(Find("ExpiredTown"));
        Assert.Null(Find("Town")!.ParentResidenceId);
        Assert.Equal(bob.Player.PlayerUID, Find("Town")!.LeaderUid);
        Assert.DoesNotContain(dave.Player.PlayerUID, Find("Town")!.MemberUids);
        Assert.Null(dave.Player.GetGroup(Group("Town")));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task MovingTownRequiresSeparationBeforeDestinationAdmission()
    {
        var alice = await Ordinary("EdgeAlice");
        var bob = await Ordinary("EdgeBob");
        var carol = await Ordinary("EdgeCarol");
        var dave = await Ordinary("EdgeDave");
        await Found(alice, "province", "FirstProvince");
        await Found(carol, "province", "NextProvince");
        await alice.Say("/faction approvechild \"EdgeBob\" \"town\" \"FirstProvince\"");
        await Found(bob, "town", "Town", "FirstProvince");
        await Join(bob, dave, "Town");
        await Reject(alice, "/faction separate \"Town\"", "Only the child leader");
        await Reject(bob, "/faction parent \"Town\" NextProvince", "Separate from the current parent first");
        await carol.Say("/faction approveparent \"Town\" NextProvince");
        await Reject(bob, "/faction parent \"Town\" NextProvince", "Separate from the current parent first");
        await ConfirmSeparation(bob, "Town");
        await carol.Say("/faction approveparent \"Town\" NextProvince");
        await bob.Say("/faction parent \"Town\" NextProvince");
        Assert.Equal(Find("NextProvince")!.Id, Find("Town")!.ParentResidenceId);
        Assert.Null(Find("Town")!.ParentAdmissionApproval);
        foreach (var member in new[] { bob, dave })
        {
            Assert.Null(member.Player.GetGroup(Group("FirstProvince")));
            Assert.NotNull(member.Player.GetGroup(Group("NextProvince")));
            Assert.NotNull(member.Player.GetGroup(Group("Town")));
        }
        Assert.NotNull(alice.Player.GetGroup(Group("FirstProvince")));
        Assert.Equal(carol.Player.PlayerUID, Find("NextProvince")!.LeaderUid);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ChangingParentLeaderInvalidatesAdmissionAndFoundingConsent()
    {
        var alice = await Ordinary("EdgeAlice");
        var bob = await Ordinary("EdgeBob");
        var carol = await Ordinary("EdgeCarol");
        var dave = await Ordinary("EdgeDave");
        await Found(alice, "province", "Province");
        await Found(bob, "town", "Town");
        await Join(alice, carol, "Province");
        await alice.Say("/faction approveparent \"Town\" Province");
        await alice.Say("/faction approvechild \"EdgeDave\" \"town\" \"Province\"");
        Assert.NotNull(Find("Town")!.ParentAdmissionApproval);
        Assert.Single(Find("Province")!.ChildFoundingApprovals);
        await alice.Say("/faction nominateleader \"EdgeCarol\" \"Province\"");
        await carol.Say("/faction acceptleader \"Province\"");
        Assert.Equal(carol.Player.PlayerUID, Find("Province")!.LeaderUid);
        Assert.Null(Find("Town")!.ParentAdmissionApproval);
        Assert.Empty(Find("Province")!.ChildFoundingApprovals);
        await World.Until(() => Find("Province")!.OwnershipTransition == null, timeoutTicks: 2400);
        await Reject(bob, "/faction parent \"Town\" Province", "Destination approval is required");
        await dave.GiveItem("game:gear-rusty", 1);
        await Reject(dave, "/faction createchild \"town\" \"UnapprovedTown\" Province", "Approval from the leader");
        Assert.Null(Find("UnapprovedTown"));
        await carol.Say("/faction approveparent \"Town\" Province");
        await bob.Say("/faction parent \"Town\" Province");
        Assert.Equal(Find("Province")!.Id, Find("Town")!.ParentResidenceId);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task NativeGroupGuardsAllowIndependentGroupsAlongsideFactionGroups()
    {
        var alice = await Ordinary("EdgeAlice");
        var bob = await Ordinary("EdgeBob");
        await Found(alice, "town", "Town");
        await Join(alice, bob, "Town");
        await alice.Say("/group create IndependentGroup");
        var native = Assert.Single(World.Api.Groups.PlayerGroupsById.Values, g => g.Name == "IndependentGroup");
        await alice.Say("/group invite IndependentGroup EdgeBob");
        await bob.Say($"/group acceptinvite {native.Uid}");
        Assert.NotNull(bob.Player.GetGroup(native.Uid));
        await bob.Say("/group leave IndependentGroup");
        Assert.Null(bob.Player.GetGroup(native.Uid));
        Assert.NotNull(bob.Player.GetGroup(Group("Town")));
        Assert.Contains(bob.Player.PlayerUID, Find("Town")!.MemberUids);
        await Reject(bob, $"/group leave {World.Api.Groups.PlayerGroupsById[Group("Town")].Name}", "Use the faction commands");
        Assert.NotNull(bob.Player.GetGroup(Group("Town")));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task InvalidTypeEditsPreserveConfigAndLiveHierarchyRules()
    {
        var admin = await World.JoinPlayer("EdgeAdmin");
        var alice = await Ordinary("EdgeAlice");
        var bob = await Ordinary("EdgeBob");
        await Found(alice, "province", "Province");
        await Found(alice, "town", "Town", "Province");
        await Join(alice, bob, "Province");
        string config = Path.Combine(World.Api.GetOrCreateDataPath("ModConfig"), "factionframework.json");
        byte[] before = File.ReadAllBytes(config);
        foreach (string command in new[] {
            "/factiontype set province AllowedParentTypeIds town",
            "/factiontype set province MaxMembers 1",
            "/factiontype set town Category Association",
            "/factiontype set town AllowedParentTypeIds none"
        })
        {
            await Reject(admin, command, "Change rejected:");
            Assert.Equal(before, File.ReadAllBytes(config));
        }
        Assert.Equal(Find("Province")!.Id, Find("Town")!.ParentResidenceId);
        await alice.Say("/faction approvechild \"EdgeBob\" \"town\" \"Province\"");
        await Found(bob, "town", "SecondTown", "Province");
        Assert.Equal(Find("Province")!.Id, Find("SecondTown")!.ParentResidenceId);
        Assert.Equal(bob.Player.PlayerUID, Find("SecondTown")!.LeaderUid);
        NoEngineErrors();
    }

    private async Task Reject(ITestPlayer p, string command, string fragment)
    {
        int start = p.Client.ChatLines().Count();
        await p.Say(command);
        Assert.Contains(p.Client.ChatLines().Skip(start), s => s.Contains(fragment, StringComparison.Ordinal));
    }
}
