using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using Vintagestory.API.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
public sealed class AffiliationScenarios : StabilityScenarioBase
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task TwoLeadersConsentWithoutChangingMembershipChatAccessOrHierarchy()
    {
        await ConfigureGuild();
        var alice = await Ordinary("AffAlice");
        var bob = await Ordinary("AffBob");
        var carol = await Ordinary("AffCarol");
        var dave = await Ordinary("AffDave");
        await Found(alice, "province", "Test Province");
        await Found(alice, "town", "Test Town", "Test Province");
        await Found(bob, "guild", "Test Guild");
        await Join(alice, carol, "Test Town");
        await Join(bob, dave, "Test Guild");
        string nativeBefore = NativeSnapshot();
        await Reject(bob, "/faction affiliate \"Test Guild\" \"Test Province\"", "Residence approval is required");
        await Reject(alice, "/faction affiliate \"Test Guild\" \"Test Province\"", "Only the association leader");
        await Reject(dave, "/faction approveaffiliation \"Test Guild\" \"Test Province\"", "Only the residence leader");
        await alice.Say("/faction approveaffiliation \"Test Guild\" \"Test Province\"");
        var approval = Assert.Single(Find("Test Guild")!.AffiliationApprovals);
        Assert.Equal(bob.Player.PlayerUID, approval.AssociationLeaderUid);
        Assert.Equal(alice.Player.PlayerUID, approval.ResidenceLeaderUid);
        Assert.Contains("Test Guild (approved)", await Reply(alice, "/faction info \"Test Province\""));
        await bob.Say("/faction affiliate \"Test Guild\" \"Test Province\"");
        Assert.Equal(Find("Test Province")!.Id, Assert.Single(Find("Test Guild")!.AffiliatedResidenceIds));
        Assert.Empty(Find("Test Guild")!.AffiliationApprovals);
        Assert.Null(Find("Test Guild")!.ParentResidenceId);
        Assert.Single(Find("Test Province")!.MemberUids);
        Assert.Equal(2, Find("Test Guild")!.MemberUids.Count);
        Assert.Equal(nativeBefore, NativeSnapshot());
        Assert.Null(bob.Player.GetGroup(Group("Test Province")));
        Assert.Null(dave.Player.GetGroup(Group("Test Province")));
        Assert.Null(carol.Player.GetGroup(Group("Test Guild")));
        await Reject(bob, "/faction members \"Test Province\"", "direct or inherited membership");
        await Reject(alice, "/faction members \"Test Guild\"", "direct or inherited membership");
        Assert.Contains("Affiliated residences: Test Province", await Reply(bob, "/faction info \"Test Guild\""));
        Assert.Contains("Affiliated associations: Test Guild", await Reply(alice, "/faction info \"Test Province\""));
        Assert.DoesNotContain("Test Guild", await Reply(carol, "/faction tree \"Test Province\""));
        Assert.Contains("(1 faction)", await Reply(bob, "/faction tree \"Test Guild\""));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ApprovalsArePairScopedRevocableAndAllowMultipleResidencesAndEitherLeaderExit()
    {
        var admin = await ConfigureGuild();
        var alice = await Ordinary("AffAlice");
        var bob = await Ordinary("AffBob");
        var carol = await Ordinary("AffCarol");
        var dave = await Ordinary("AffDave");
        await Found(alice, "province", "First Province");
        await Found(carol, "province", "Other Province");
        await Found(bob, "guild", "Guild");
        await Found(dave, "guild", "Other Guild");
        await alice.Say("/faction approveaffiliation \"Guild\" \"First Province\"");
        await Reject(bob, "/faction affiliate \"Guild\" \"Other Province\"", "Residence approval is required");
        await Reject(dave, "/faction affiliate \"Other Guild\" \"First Province\"", "Residence approval is required");
        await bob.Say("/faction revokeaffiliation \"Guild\" \"First Province\"");
        Assert.Empty(Find("Guild")!.AffiliationApprovals);
        await Reject(bob, "/faction affiliate \"Guild\" \"First Province\"", "Residence approval is required");
        await alice.Say("/faction approveaffiliation \"Guild\" \"First Province\"");
        await carol.Say("/faction approveaffiliation \"Guild\" \"Other Province\"");
        Assert.Equal(2, Find("Guild")!.AffiliationApprovals.Count);
        await bob.Say("/faction affiliate \"Guild\" \"First Province\"");
        Assert.Single(Find("Guild")!.AffiliationApprovals);
        await bob.Say("/faction affiliate \"Guild\" \"Other Province\"");
        Assert.Equal(2, Find("Guild")!.AffiliatedResidenceIds.Count);
        byte[] before = Data();
        await Reject(bob, "/faction affiliate \"Guild\" \"First Province\"", "already affiliated");
        await Reject(dave, "/faction unaffiliate \"Guild\" \"First Province\"", "Only either faction's leader");
        Assert.Equal(before, Data());
        await admin.Say("/factiontype set province Enabled false");
        // Disabled types must not prevent either side ending an existing link.
        await alice.Say("/faction unaffiliate \"Guild\" \"First Province\"");
        Assert.Equal(Find("Other Province")!.Id, Assert.Single(Find("Guild")!.AffiliatedResidenceIds));
        await bob.Say("/faction unaffiliate \"Guild\" \"Other Province\"");
        Assert.Empty(Find("Guild")!.AffiliatedResidenceIds);
        await Reject(bob, "/faction affiliate \"Guild\" \"First Province\"", "Both faction types must be enabled");
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task SharedLeaderAndAdministratorCanConsentButOrdinaryMembersCannot()
    {
        var admin = await ConfigureGuild();
        var alice = await Ordinary("AffAlice");
        var bob = await Ordinary("AffBob");
        await Found(alice, "province", "Province");
        await Found(alice, "guild", "Guild");
        await Join(alice, bob, "Province");
        await Join(alice, bob, "Guild");
        await alice.Say("/faction affiliate \"Guild\" Province");
        Assert.Single(Find("Guild")!.AffiliatedResidenceIds);
        await Reject(bob, "/faction unaffiliate \"Guild\" Province", "Only either faction's leader");
        await admin.Say("/faction unaffiliate \"Guild\" Province");
        Assert.Empty(Find("Guild")!.AffiliatedResidenceIds);
        await Found(bob, "guild", "Other Guild");
        await admin.Say("/faction affiliate \"Other Guild\" Province");
        Assert.Single(Find("Other Guild")!.AffiliatedResidenceIds);
        await Reject(admin, "/faction affiliate \"Province\" Guild", "Association first");
        await Reject(admin, "/faction affiliate \"Guild\" Guild", "existing, different");
        await Reject(admin, "/faction approveaffiliation \"Guild\" \"Province\" extra", "Too many arguments");
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task EitherLeadershipChangeInvalidatesPendingConsentButPreservesEstablishedLinks()
    {
        await ConfigureGuild();
        var alice = await Ordinary("AffAlice");
        var bob = await Ordinary("AffBob");
        var dave = await Ordinary("AffDave");
        var eve = await Ordinary("AffEve");
        var frank = await Ordinary("AffFrank");
        await Found(alice, "province", "Province");
        await Found(eve, "province", "Other Province");
        await Found(bob, "guild", "Guild");
        await Join(bob, dave, "Guild");
        await Join(eve, frank, "Other Province");
        await alice.Say("/faction approveaffiliation \"Guild\" Province");
        await bob.Say("/faction affiliate \"Guild\" Province");
        await eve.Say("/faction approveaffiliation \"Guild\" \"Other Province\"");
        Assert.Single(Find("Guild")!.AffiliationApprovals);
        await bob.Say("/faction nominateleader \"AffDave\" \"Guild\"");
        await dave.Say("/faction acceptleader \"Guild\"");
        Assert.Equal(dave.Player.PlayerUID, Find("Guild")!.LeaderUid);
        await World.Until(() => Find("Guild")!.OwnershipTransition == null, timeoutTicks: 2400);
        Assert.Empty(Find("Guild")!.AffiliationApprovals);
        Assert.Single(Find("Guild")!.AffiliatedResidenceIds);
        await Reject(dave, "/faction affiliate \"Guild\" \"Other Province\"", "Residence approval is required");
        await eve.Say("/faction approveaffiliation \"Guild\" \"Other Province\"");
        await eve.Say("/faction nominateleader \"AffFrank\" \"Other Province\"");
        await frank.Say("/faction acceptleader \"Other Province\"");
        Assert.Equal(frank.Player.PlayerUID, Find("Other Province")!.LeaderUid);
        await World.Until(() => Find("Other Province")!.OwnershipTransition == null, timeoutTicks: 2400);
        Assert.Empty(Find("Guild")!.AffiliationApprovals);
        await Reject(dave, "/faction affiliate \"Guild\" \"Other Province\"", "Residence approval is required");
        await frank.Say("/faction approveaffiliation \"Guild\" \"Other Province\"");
        await dave.Say("/faction affiliate \"Guild\" \"Other Province\"");
        Assert.Equal(2, Find("Guild")!.AffiliatedResidenceIds.Count);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task DissolutionRequiresUnlinkingAndClearsPendingApprovalsForDeletedFactions()
    {
        await ConfigureGuild();
        var alice = await Ordinary("AffAlice");
        var bob = await Ordinary("AffBob");
        await Found(alice, "province", "Province");
        await Found(bob, "guild", "Guild");
        await alice.Say("/faction approveaffiliation \"Guild\" Province");
        await alice.Say("/faction remove \"Province\"");
        await World.Until(() => Find("Province") == null);
        Assert.Empty(Find("Guild")!.AffiliationApprovals);
        await Found(alice, "province", "Province");
        await Reject(bob, "/faction affiliate \"Guild\" Province", "Residence approval is required");
        await alice.Say("/faction approveaffiliation \"Guild\" Province");
        await bob.Say("/faction affiliate \"Guild\" Province");
        await Reject(alice, "/faction remove \"Province\"", "Remove hierarchy and affiliation links");
        await Reject(bob, "/faction remove \"Guild\"", "Remove hierarchy and affiliation links");
        Assert.False(Find("Province")!.RemovalPending);
        Assert.False(Find("Guild")!.RemovalPending);
        await bob.Say("/faction unaffiliate \"Guild\" Province");
        await alice.Say("/faction approveaffiliation \"Guild\" Province");
        await bob.Say("/faction remove \"Guild\"");
        await World.Until(() => Find("Guild") == null);
        Assert.Contains("Pending affiliation approvals: None", await Reply(alice, "/faction info \"Province\""));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 180000)]
    public async Task ExpiredApprovalCannotEstablishLinkAndCanBeRenewed()
    {
        var admin = await ConfigureGuild();
        await admin.Say("/factiontype set province AffiliationApprovalLifetimeMinutes 1");
        await Reject(admin, "/factiontype set province AffiliationApprovalLifetimeMinutes 0", "between 1 and 10080");
        await Reject(admin, "/factiontype set province AffiliationApprovalLifetimeMinutes 10081", "between 1 and 10080");
        var alice = await Ordinary("AffAlice");
        var bob = await Ordinary("AffBob");
        await Found(alice, "province", "Province");
        await Found(bob, "guild", "Guild");
        await alice.Say("/faction approveaffiliation \"Guild\" Province");
        long deadline = Assert.Single(Find("Guild")!.AffiliationApprovals).ExpiresAtUnixSeconds;
        Assert.InRange(deadline - DateTimeOffset.UtcNow.ToUnixTimeSeconds(), 1, 60);
        await World.Until(() => DateTimeOffset.UtcNow.ToUnixTimeSeconds() > deadline, timeoutTicks: 3000);
        await Reject(bob, "/faction affiliate \"Guild\" Province", "Residence approval is required");
        Assert.Empty(Find("Guild")!.AffiliatedResidenceIds);
        Assert.Contains("Province (expired)", await Reply(bob, "/faction info \"Guild\""));
        await alice.Say("/faction approveaffiliation \"Guild\" Province");
        await bob.Say("/faction affiliate \"Guild\" Province");
        Assert.Single(Find("Guild")!.AffiliatedResidenceIds);
        Assert.Empty(Find("Guild")!.AffiliationApprovals);
        NoEngineErrors();
    }

    private async Task<ITestPlayer> ConfigureGuild()
    {
        var admin = await World.JoinPlayer("AffAdmin");
        await admin.Say("/factiontype create guild");
        await admin.Say("/factiontype set guild Category Association");
        await admin.Say("/factiontype requirement set guild game:gear-rusty 1 consume");
        return admin;
    }
    private async Task<string> Reply(ITestPlayer p, string command)
    {
        int start = p.Client.ChatLines().Count();
        await p.Say(command);
        string response = string.Join("\n", p.Client.ChatLines().Skip(start));
        VtmlParser.Tokenize(World.Api.Logger, $"<font>{response}</font>");
        return response;
    }
    private async Task Reject(ITestPlayer p, string command, string expected) => Assert.Contains(expected, await Reply(p, command));
    private byte[] Data() => World.Api.WorldManager.SaveGame.GetData("schreissimplefactions:factiondata");
    private string NativeSnapshot() => JsonSerializer.Serialize(World.Api.PlayerData.PlayerDataByUid.Values
        .OrderBy(p => p.PlayerUID, StringComparer.Ordinal).Select(p => new { p.PlayerUID,
            Groups = p.PlayerGroupMemberships.OrderBy(g => g.Key).Select(g => new { g.Key, g.Value.Level }) }));
}
