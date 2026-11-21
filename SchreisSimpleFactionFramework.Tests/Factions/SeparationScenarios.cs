using System.Text;
using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using HarmonyLib;
using Vintagestory.API.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
public sealed class SeparationScenarios : StabilityScenarioBase
{
    private static int failNextSave;
    public static void RejectSave(string key)
    {
        if (key == "schreissimplefactions:factiondata" && Interlocked.Exchange(ref failNextSave, 0) == 1)
            throw new IOException("Deliberate separation storage failure.");
    }
    private byte[] Data() => World.Api.WorldManager.SaveGame.GetData("schreissimplefactions:factiondata");
    private async Task<string> Reply(ITestPlayer p, string command)
    {
        int start = p.Client.ChatLines().Count();
        await p.Say(command);
        return string.Join("\n", p.Client.ChatLines().Skip(start));
    }
    private async Task Attach(ITestPlayer parent, ITestPlayer owner, string type, string name, string destination)
    {
        await parent.Say($"/faction approvechild \"{owner.Player.PlayerName}\" {type} \"{destination}\"");
        await Found(owner, type, name, destination);
    }
    private async Task Realm(ITestPlayer admin)
    {
        await admin.Say("/factiontype create realm");
        await admin.Say("/factiontype requirement set realm game:gear-rusty 1 consume");
        await admin.Say("/factiontype set province AllowedParentTypeIds realm");
    }
    private static string Confirmation(string reply, string operation) => reply.Split('\n')
        .Single(s => s.StartsWith("/faction " + operation + " ", StringComparison.Ordinal));

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task VersionFiveMigrationPreservesExistingRankFloorClocksAndAdmissionConsent()
    {
        var alice = await Ordinary("SecAlice");
        var bob = await Ordinary("SecBob");
        await Found(alice, "province", "Province");
        await SetChildMinimum(alice, "Province", "officer");
        await Found(bob, "town", "Town");
        await alice.Say("/faction approveparent Town Province");
        var data = JsonSerializer.Deserialize<FactionWorldData>(Data())!;
        string beforeRecords = JsonSerializer.Serialize(data.Factions);
        data.SchemaVersion = 5; data.Territory = new();
        byte[] original = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(data));
        World.Api.WorldManager.SaveGame.StoreData("schreissimplefactions:factiondata", original);
        var types = new FactionTypeService(World.Api, new FactionRequirementService(World.Api));
        Assert.True(types.Load());
        var service = new FactionService(World.Api, types);
        service.Load();
        Assert.True(service.IsLoaded, service.LoadError);
        var loaded = JsonSerializer.Deserialize<FactionWorldData>(Data())!;
        Assert.Equal(9, loaded.SchemaVersion);
        Assert.Equal(beforeRecords, JsonSerializer.Serialize(loaded.Factions));
        Assert.Equal(original, World.Api.WorldManager.SaveGame.GetData("schreissimplefactions:factiondata:backup-v5"));
        var audit = Directory.GetFiles(World.Api.GetOrCreateDataPath("FactionFrameworkAudit"), "audit-*.jsonl", SearchOption.AllDirectories)
            .SelectMany(File.ReadLines).Select(line => JsonSerializer.Deserialize<FactionAuditEntry>(line)!);
        Assert.Contains(audit, e => e.SchemaVersionBefore == 5 && e.SchemaVersionAfter == 9);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task SaveFailureChangesNoMembershipRelationshipOrTagAndSameConfirmationCanRetry()
    {
        var admin = await World.JoinPlayer("SecAdmin");
        await admin.Say("/faction secessionpolicy true 24 true");
        var alice = await Ordinary("SecAlice");
        var bob = await Ordinary("SecBob");
        await Found(alice, "province", "Province");
        await Attach(alice, bob, "town", "Town", "Province");
        string command = Confirmation(await Reply(bob, "/faction secede Town"), "secede");
        byte[] before = Data();
        var method = AccessTools.Method(typeof(WorldRegisterCommit), nameof(WorldRegisterCommit.Store));
        var harmony = new Harmony("factionframework.tests.separation-storage-failure");
        harmony.Patch(method, prefix: new HarmonyMethod(typeof(SeparationScenarios).GetMethod(nameof(RejectSave))!));
        try
        {
            failNextSave = 1;
            Assert.Contains("Could not store faction data", await Reply(bob, command));
            Assert.Equal(before, Data());
            Assert.NotNull(bob.Player.GetGroup(Group("Province")));
            Assert.Null(Find("Town")!.TraitorTag);
        }
        finally { failNextSave = 0; harmony.UnpatchAll(harmony.Id); }
        await bob.Say(command);
        Assert.Null(Find("Town")!.ParentResidenceId);
        Assert.NotNull(Find("Town")!.TraitorTag);
        Assert.Null(bob.Player.GetGroup(Group("Province")));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task OrdinaryMembersKeepAncestorAndOwnersKeepBranchWithStalePreviewProtection()
    {
        var alice = await Ordinary("SecAlice");
        var bob = await Ordinary("SecBob");
        var carol = await Ordinary("SecCarol");
        await Found(alice, "province", "Province");
        await Attach(alice, bob, "town", "Town", "Province");
        await Join(alice, carol, "Province");
        await Join(bob, carol, "Town");
        byte[] before = Data();
        string preview = await Reply(bob, "/faction secede Town");
        Assert.Contains("Remove SecCarol from 'Town'", preview);
        Assert.Contains("Remove SecBob from 'Province'", preview);
        Assert.Equal(before, Data());
        string confirm = Confirmation(preview, "secede");
        await alice.Say("/faction config Province description changed");
        Assert.Contains("stale", await Reply(bob, confirm));
        await ConfirmSeparation(bob, "Town");
        Assert.Contains(carol.Player.PlayerUID, Find("Province")!.MemberUids);
        Assert.DoesNotContain(carol.Player.PlayerUID, Find("Town")!.MemberUids);
        Assert.DoesNotContain(bob.Player.PlayerUID, Find("Province")!.MemberUids);
        Assert.Null(carol.Player.GetGroup(Group("Town")));
        Assert.Null(bob.Player.GetGroup(Group("Province")));
        Assert.Null(Find("Town")!.TraitorTag);
        Assert.Contains("faction secede", await Reply(alice, "/faction audit Province"));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task FriendlyApprovalRequiresResolvedMembershipAndIsInvalidatedByLeaderChange()
    {
        var alice = await Ordinary("SecAlice");
        var bob = await Ordinary("SecBob");
        var carol = await Ordinary("SecCarol");
        await Found(alice, "province", "Province");
        await Attach(alice, bob, "town", "Town", "Province");
        Assert.Contains("requires current immediate-parent approval", await Reply(bob, "/faction separate Town"));
        Assert.Contains("Only the immediate parent", await Reply(bob, "/faction approveseparation Town"));
        await alice.Say("/faction approveseparation Town");
        Assert.Contains("Resolve direct memberships first", await Reply(bob, "/faction separate Town"));
        await Join(alice, carol, "Province");
        await alice.Say("/faction nominateleader SecCarol Province");
        await carol.Say("/faction acceptleader Province");
        Assert.Null(Find("Town")!.SeparationApproval);
        await carol.Say("/faction approveseparation Town");
        // Explicitly detach this owner's parent membership only after the hierarchy is made independent:
        // unilateral operation is required if conflicts remain; friendly operation never removes them.
        await ConfirmSeparation(bob, "Town");
        await carol.Say("/faction approveparent Town Province");
        await bob.Say("/faction parent Town Province");
        await Join(bob, alice, "Town");
        await bob.Say("/faction nominateleader SecAlice Town");
        await carol.Say("/faction approvechildleader Town");
        await alice.Say("/faction acceptleader Town");
        Assert.Null(Find("Town")!.SeparationApproval);
        var admin = await World.JoinPlayer("SecAdmin");
        await admin.Say("/faction setleader SecAlice Province");
        Assert.Equal(alice.Player.PlayerUID, Find("Province")!.LeaderUid);
        Assert.Contains(carol.Player.PlayerUID, Find("Province")!.MemberUids);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task AncestorOwnerCannotSecedeAndFriendlySeparationHasNoPenalty()
    {
        var admin = await World.JoinPlayer("SecAdmin");
        await admin.Say("/faction secessionpolicy true 24 true");
        var alice = await Ordinary("SecAlice");
        await Found(alice, "province", "Province");
        await Found(alice, "town", "Town", "Province");
        byte[] before = Data();
        Assert.Contains("also owns a former ancestor", await Reply(alice, "/faction secede Town"));
        Assert.Equal(before, Data());
        await alice.Say("/faction approveseparation Town");
        Assert.Contains("Resolve direct memberships first", await Reply(alice, "/faction separate Town"));
        var bob = await Ordinary("SecBob");
        await Join(alice, bob, "Town");
        await alice.Say("/faction nominateleader SecBob Town");
        await alice.Say("/faction approvechildleader Town");
        await bob.Say("/faction acceptleader Town");
        await World.Until(() => Find("Town")!.OwnershipTransition == null, timeoutTicks: 2400);
        await alice.Say("/faction leave Town");
        // A child leader's required parent membership cannot be removed first. Resolve it in one
        // friendly operation through the explicit owner-only option, covered below once approved.
        await alice.Say("/faction approveseparation Town");
        Assert.NotNull(Find("Town")!.SeparationApproval);
        await ConfirmSeparation(bob, "Town", false);
        Assert.Null(Find("Town")!.TraitorTag);
        Assert.DoesNotContain(bob.Player.PlayerUID, Find("Province")!.MemberUids);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 180000)]
    public async Task TraitorInheritanceIsDirectionalAndLeavingTaggedParentDoesNotCreateOrigin()
    {
        var admin = await World.JoinPlayer("SecAdmin");
        await Realm(admin);
        await admin.Say("/faction secessionpolicy true 24 true");
        var alice = await Ordinary("SecAlice");
        var bob = await Ordinary("SecBob");
        var carol = await Ordinary("SecCarol");
        var dave = await Ordinary("SecDave");
        await Found(alice, "realm", "Realm");
        await Attach(alice, bob, "province", "Province", "Realm");
        await Attach(bob, carol, "town", "Town", "Province");
        await ConfirmSeparation(bob, "Province");
        var tag = Find("Province")!.TraitorTag!;
        Assert.Equal(Find("Realm")!.Id, tag.BetrayedFactionId);
        Assert.Equal(86400, tag.ExpiresAtUnixSeconds - tag.AppliedAtUnixSeconds);
        Assert.Null(Find("Town")!.TraitorTag);
        Assert.Contains("Inherited from Province", await Reply(carol, "/faction info Town"));
        Assert.Contains("traitor tag prevents", await Reply(bob, "/faction parent Province Realm"));
        Assert.Contains("traitor tag prevents", await Reply(carol, "/faction parent Town Province"));
        // Both founding and admission beneath a tagged parent are allowed.
        await Attach(bob, dave, "town", "New Town", "Province");
        await ConfirmSeparation(dave, "New Town");
        Assert.Null(Find("New Town")!.TraitorTag);
        await bob.Say("/faction approveparent \"New Town\" Province");
        await dave.Say("/faction parent \"New Town\" Province");
        Assert.Equal(Find("Province")!.Id, Find("New Town")!.ParentResidenceId);
        await ConfirmSeparation(carol, "Town");
        Assert.Null(Find("Town")!.TraitorTag);
        Assert.Contains("Traitor status: None", await Reply(carol, "/faction info Town"));
        await admin.Say("/faction secessionpolicy true 48 false");
        Assert.Equal(tag.ExpiresAtUnixSeconds, Find("Province")!.TraitorTag!.ExpiresAtUnixSeconds);
        await alice.Say("/faction approveparent Province Realm");
        await bob.Say("/faction parent Province Realm");
        Assert.Equal(Find("Realm")!.Id, Find("Province")!.ParentResidenceId);
        Assert.Contains("Only a server administrator", await Reply(bob, "/faction cleartraitor Province"));
        await admin.Say("/faction cleartraitor Province");
        Assert.Null(Find("Province")!.TraitorTag);
        Assert.Contains("Traitor status: None", await Reply(dave, "/faction info \"New Town\""));
        Assert.Contains("global secession policy", await Reply(admin, "/faction audit *"));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 180000)]
    public async Task SiblingOwnershipCannotBeDissolvedIntoConflictingMembershipsAndExplicitTransferRemovesOnlyUnsupportedAncestors()
    {
        var admin = await World.JoinPlayer("SecAdmin");
        await Realm(admin);
        var alice = await Ordinary("SecAlice");
        var bob = await Ordinary("SecBob");
        var carol = await Ordinary("SecCarol");
        var dave = await Ordinary("SecDave");
        var eve = await Ordinary("SecEve");
        await Found(alice, "realm", "Realm");
        await Attach(alice, carol, "province", "First Province", "Realm");
        await Attach(alice, dave, "province", "Second Province", "Realm");
        await Attach(carol, bob, "town", "First Town", "First Province");
        await Attach(dave, bob, "town", "Second Town", "Second Province");
        byte[] before = Data();
        Assert.Contains("memberships supported by this ownership", await Reply(bob, "/faction remove \"First Town\""));
        Assert.Equal(before, Data());
        Assert.False(Find("First Town")!.RemovalPending);
        Assert.True(World.Api.Groups.PlayerGroupsById.ContainsKey(Group("First Town")));
        await Join(bob, eve, "First Town");
        await bob.Say("/faction nominateleader SecEve \"First Town\" leave");
        await carol.Say("/faction approvechildleader \"First Town\"");
        await eve.Say("/faction acceptleader \"First Town\"");
        Assert.Equal(eve.Player.PlayerUID, Find("First Town")!.LeaderUid);
        Assert.DoesNotContain(bob.Player.PlayerUID, Find("First Town")!.MemberUids);
        Assert.DoesNotContain(bob.Player.PlayerUID, Find("First Province")!.MemberUids);
        Assert.Contains(bob.Player.PlayerUID, Find("Second Province")!.MemberUids);
        Assert.Equal(bob.Player.PlayerUID, Find("Second Town")!.LeaderUid);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 180000)]
    public async Task MutinyRemovesAncestorOwnerAndTransfersNativeOwnershipWhileKeepingOtherDescendantOwners()
    {
        var admin = await World.JoinPlayer("SecAdmin");
        await Realm(admin);
        await admin.Say("/factiontype create empire");
        await admin.Say("/factiontype requirement set empire game:gear-rusty 1 consume");
        await admin.Say("/factiontype set realm AllowedParentTypeIds empire");
        await admin.Say("/factiontype create hamlet");
        await admin.Say("/factiontype requirement set hamlet game:gear-rusty 1 consume");
        await admin.Say("/factiontype set hamlet AllowedParentTypeIds town");
        var alice = await Ordinary("SecAlice");
        var bob = await Ordinary("SecBob");
        var carol = await Ordinary("SecCarol");
        var dave = await Ordinary("SecDave");
        await Found(alice, "empire", "Empire");
        await Attach(alice, dave, "realm", "Realm", "Empire");
        await Attach(dave, bob, "province", "Province", "Realm");
        await Attach(bob, alice, "town", "Mutiny Town", "Province");
        await Attach(bob, dave, "town", "Second Mutiny Town", "Province");
        await Attach(bob, carol, "town", "Loyal Town", "Province");
        await Attach(carol, alice, "hamlet", "Mutiny Hamlet", "Loyal Town");
        await Join(dave, carol, "Realm");
        await alice.Say("/faction block \"Mutiny Town\" SecBob");
        await carol.Say("/faction block \"Loyal Town\" SecBob");
        await dave.Say("/faction block \"Second Mutiny Town\" SecBob");
        await Disconnect(alice, dave);
        string preview = await Reply(bob, "/faction secede Province");
        Assert.Contains("Mutiny: 'Mutiny Town'", preview);
        Assert.Contains("former owner removed entirely", preview);
        await bob.Say(Confirmation(preview, "secede"));
        Assert.Null(Find("Province")!.ParentResidenceId);
        Assert.Equal(bob.Player.PlayerUID, Find("Mutiny Town")!.LeaderUid);
        Assert.Equal(bob.Player.PlayerUID, Find("Second Mutiny Town")!.LeaderUid);
        Assert.Single(Find("Mutiny Town")!.MutinyAdmissions);
        Assert.Single(Find("Second Mutiny Town")!.MutinyAdmissions);
        Assert.Single(Find("Loyal Town")!.MutinyAdmissions);
        Assert.Equal(bob.Player.PlayerUID, Find("Mutiny Hamlet")!.LeaderUid);
        Assert.Contains(bob.Player.PlayerUID, Find("Loyal Town")!.MemberUids);
        Assert.True(FactionAdmissions.Blocked(Find("Loyal Town")!, bob.Player.PlayerUID, FactionAdmissions.Now));
        Assert.True(FactionAdmissions.Blocked(Find("Mutiny Town")!, bob.Player.PlayerUID, FactionAdmissions.Now));
        Assert.DoesNotContain(dave.Player.PlayerUID, Find("Second Mutiny Town")!.MemberUids);
        Assert.DoesNotContain(alice.Player.PlayerUID, Find("Mutiny Town")!.MemberUids);
        Assert.DoesNotContain(alice.Player.PlayerUID, Find("Province")!.MemberUids);
        Assert.Contains(alice.Player.PlayerUID, Find("Empire")!.MemberUids);
        Assert.Contains(dave.Player.PlayerUID, Find("Realm")!.MemberUids);
        Assert.Equal(carol.Player.PlayerUID, Find("Loyal Town")!.LeaderUid);
        Assert.DoesNotContain(carol.Player.PlayerUID, Find("Realm")!.MemberUids);
        await World.Until(() => Find("Mutiny Town")!.OwnershipTransition == null);
        Assert.Equal(bob.Player.PlayerUID, World.Api.Groups.PlayerGroupsById[Group("Mutiny Town")].OwnerUID);
        Assert.Contains("Mutiny Town", await Reply(bob, "/faction audit \"Mutiny Town\""));
        var eve = await Ordinary("SecEve");
        await Join(bob, eve, "Mutiny Town");
        await bob.Say("/faction nominateleader SecEve \"Mutiny Town\"");
        await bob.Say("/faction approvechildleader \"Mutiny Town\"");
        Assert.Contains("Leadership unchanged", await Reply(eve, "/faction acceptleader \"Mutiny Town\""));
        Assert.Equal(bob.Player.PlayerUID, Find("Mutiny Town")!.LeaderUid);
        await bob.Say("/faction nominateleader SecEve \"Mutiny Town\" leave");
        await bob.Say("/faction approvechildleader \"Mutiny Town\"");
        await eve.Say("/faction acceptleader \"Mutiny Town\"");
        Assert.Equal(eve.Player.PlayerUID, Find("Mutiny Town")!.LeaderUid);
        Assert.DoesNotContain(bob.Player.PlayerUID, Find("Mutiny Town")!.MemberUids);
        Assert.Equal(bob.Player.PlayerUID, Find("Second Mutiny Town")!.LeaderUid);
        NoEngineErrors();
    }
}
