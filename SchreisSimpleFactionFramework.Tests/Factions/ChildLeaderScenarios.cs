using System.Text;
using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
public sealed class ChildLeaderScenarios : StabilityScenarioBase
{
    private byte[] Data() => World.Api.WorldManager.SaveGame.GetData("schreissimplefactions:factiondata");
    private string Rank(string faction, ITestPlayer player) => FactionRanks.Rank(Find(faction)!, player.Player.PlayerUID).Id;
    private async Task<string> Reply(ITestPlayer player, string command)
    {
        int start = player.Client.ChatLines().Count();
        await player.Say(command);
        string reply = string.Join("\n", player.Client.ChatLines().Skip(start));
        VtmlParser.Tokenize(World.Api.Logger, $"<font color=\"#CCe0cfbb\">{reply}</font>");
        return reply;
    }
    private async Task Minimum(ITestPlayer owner, string faction, string rank)
    {
        string preview = await Reply(owner, $"/faction childleader \"{faction}\" preview \"{rank}\"");
        string command = preview.Split('\n').Single(s => s.StartsWith("/faction childleader ", StringComparison.Ordinal));
        Assert.Contains("saved", await Reply(owner, command));
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task FoundingGrantsExactOfficePreservesPeersAndRequiresReviewedPolicyChanges()
    {
        var alice = await Ordinary("FloorAlice");
        var bob = await Ordinary("FloorBob");
        var carol = await Ordinary("FloorCarol");
        await Found(alice, "province", "Province");
        await alice.Say("/faction rank \"Province\" create Steward 500");
        await alice.Say("/faction rank \"Province\" create Treasurer 500");
        await alice.Say("/faction rank \"Province\" permission Steward Invite true");
        await Minimum(alice, "Province", "Steward");
        string steward = Find("Province")!.ChildLeaderMinimumRankId;
        await Join(alice, carol, "Province");
        await alice.Say("/faction setrank \"Province\" FloorCarol Treasurer");
        await alice.Say("/faction approvechild \"FloorBob\" \"town\" \"Province\"");
        await Found(bob, "town", "BobTown", "Province");
        var foundingAudit = Directory.GetFiles(World.Api.GetOrCreateDataPath("FactionFrameworkAudit"), "audit-*.jsonl", SearchOption.AllDirectories)
            .SelectMany(File.ReadLines).Select(line => JsonSerializer.Deserialize<FactionAuditEntry>(line)!)
            .Single(e => e.Changes.Any(c => c.Before == null && c.After?.Name == "BobTown"));
        Assert.Equal(bob.Player.PlayerUID, foundingAudit.ActorUid);
        Assert.Contains(foundingAudit.Changes, c => c.After?.Name == "Province");
        Assert.Equal(steward, Rank("Province", bob));
        Assert.Equal(EnumPlayerGroupMemberShip.Member, bob.Player.GetGroup(Group("Province"))!.Level);
        Assert.True(FactionRanks.Has(Find("Province")!, bob.Player.PlayerUID, FactionPermission.Invite));
        await alice.Say("/faction approvechild \"FloorCarol\" \"town\" \"Province\"");
        await Found(carol, "town", "CarolTown", "Province");
        Assert.Equal("Treasurer", FactionRanks.Rank(Find("Province")!, carol.Player.PlayerUID).Name);
        Assert.Contains("Only the parent Leader", await Reply(bob, "/faction childleader \"Province\" preview officer"));
        byte[] before = Data();
        Assert.Contains("minimum", await Reply(alice, "/faction setrank \"Province\" FloorBob member"));
        Assert.Contains("must retain parent membership", await Reply(bob, "/faction leave \"Province\""));
        Assert.Contains("must retain parent membership", await Reply(alice, "/faction kick \"FloorBob\" \"Province\""));
        Assert.Contains("Member, a custom rank, or Officer", await Reply(alice, "/faction childleader \"Province\" preview leader"));
        Assert.Equal(before, Data());
        string preview = await Reply(alice, "/faction childleader \"Province\" preview officer");
        Assert.Contains("FloorBob", preview);
        Assert.Contains("FloorCarol", preview);
        string confirm = preview.Split('\n').Single(s => s.StartsWith("/faction childleader \"Province\" set", StringComparison.Ordinal));
        await alice.Say("/faction config \"Province\" Description \"Changed after preview\"");
        Assert.Contains("stale", await Reply(alice, confirm));
        await Minimum(alice, "Province", "officer");
        Assert.Equal("officer", Rank("Province", bob));
        Assert.Equal("officer", Rank("Province", carol));
        await Minimum(alice, "Province", "member");
        Assert.Equal("officer", Rank("Province", bob));
        Assert.Contains("for leading BobTown", await Reply(bob, "/faction access \"Province\""));
        Assert.Contains("Child-leader minimum: Member [member]", await Reply(bob, "/faction info \"Province\""));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task SuccessorRequiresFreshParentConsentAndFormerLeaderRetainsStanding()
    {
        var alice = await Ordinary("FloorAlice");
        var bob = await Ordinary("FloorBob");
        var carol = await Ordinary("FloorCarol");
        await Found(alice, "province", "Province");
        await Minimum(alice, "Province", "officer");
        await alice.Say("/faction approvechild \"FloorBob\" \"town\" \"Province\"");
        await Found(bob, "town", "Town", "Province");
        await Join(bob, carol, "Town");
        await bob.Say("/faction nominateleader \"FloorCarol\" \"Town\"");
        byte[] before = Data();
        Assert.Contains("Parent approval is required", await Reply(carol, "/faction acceptleader \"Town\""));
        Assert.Equal(before, Data());
        await alice.Say("/faction approvechildleader \"Town\"");
        Assert.Contains("faction approvechildleader", await Reply(alice, "/faction audit \"Province\""));
        await alice.Say("/faction revokechildleader \"Town\"");
        Assert.Contains("Parent approval is required", await Reply(carol, "/faction acceptleader \"Town\""));
        await alice.Say("/faction approvechildleader \"Town\"");
        await bob.Say("/faction nominateleader \"FloorCarol\" \"Town\"");
        Assert.Null(Find("Town")!.ChildLeaderApproval);
        await alice.Say("/faction approvechildleader \"Town\"");
        await alice.Say("/faction rank \"Province\" permission officer EditDescription true");
        Assert.Null(Find("Town")!.ChildLeaderApproval);
        Assert.Contains("Parent approval is required", await Reply(carol, "/faction acceptleader \"Town\""));
        await alice.Say("/faction approvechildleader \"Town\"");
        var admin = await World.JoinPlayer("FloorAdmin");
        await admin.Say("/factiontype set province MaxMembers 2");
        before = Data();
        Assert.Contains("direct member limit", await Reply(carol, "/faction acceptleader \"Town\""));
        Assert.Equal(before, Data());
        Assert.Equal(bob.Player.PlayerUID, Find("Town")!.LeaderUid);
        await admin.Say("/factiontype set province MaxMembers 20");
        await carol.Say("/faction acceptleader \"Town\"");
        Assert.Equal(carol.Player.PlayerUID, Find("Town")!.LeaderUid);
        Assert.Equal("officer", Rank("Province", carol));
        Assert.Equal("officer", Rank("Province", bob));
        Assert.Null(Find("Town")!.ChildLeaderApproval);
        // The old leader can now be demoted normally, but the current one cannot.
        await alice.Say("/faction setrank \"Province\" FloorBob member");
        Assert.Equal("member", Rank("Province", bob));
        Assert.Contains("minimum", await Reply(alice, "/faction setrank \"Province\" FloorCarol member"));
        await World.Until(() => Find("Town")!.OwnershipTransition == null, timeoutTicks: 2400);
        await bob.Say("/faction leave \"Town\"");
        Assert.DoesNotContain(bob.Player.PlayerUID, Find("Town")!.MemberUids);
        Assert.Equal("member", Rank("Province", bob));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task AttachmentCapacityAndExplicitSeparationRespectMembershipConsent()
    {
        var alice = await Ordinary("FloorAlice");
        var bob = await Ordinary("FloorBob");
        var admin = await World.JoinPlayer("FloorAdmin");
        await Found(alice, "province", "Province");
        await Found(bob, "town", "Town");
        await Minimum(alice, "Province", "officer");
        await alice.Say("/faction approveparent \"Town\" Province");
        await admin.Say("/factiontype set province MaxMembers 1");
        byte[] before = Data();
        Assert.Contains("direct member limit", await Reply(bob, "/faction parent \"Town\" Province"));
        Assert.Equal(before, Data());
        await bob.GiveItem("game:gear-rusty", 1);
        await alice.Say("/faction approvechild \"FloorBob\" \"town\" \"Province\"");
        before = Data();
        Assert.Contains("direct member limit", await Reply(bob, "/faction createchild \"town\" \"OtherTown\" Province"));
        Assert.Null(Find("OtherTown"));
        await admin.Say("/factiontype set province MaxMembers 20");
        await bob.Say("/faction parent \"Town\" Province");
        Assert.Equal("officer", Rank("Province", bob));
        await alice.Say("/faction approveseparation Town");
        before = Data();
        Assert.Contains("Resolve direct memberships first", await Reply(bob, "/faction separate \"Town\""));
        Assert.Equal(before, Data());
        await ConfirmSeparation(bob, "Town", false);
        Assert.Null(Find("Town")!.ParentResidenceId);
        Assert.DoesNotContain(bob.Player.PlayerUID, Find("Province")!.MemberUids);
        Assert.Null(bob.Player.GetGroup(Group("Province")));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task RankDeletionRedirectsMinimumAndReorderingCannotInvalidateLeaders()
    {
        var alice = await Ordinary("FloorAlice");
        var bob = await Ordinary("FloorBob");
        await Found(alice, "province", "Province");
        await alice.Say("/faction rank \"Province\" create Steward 500");
        await alice.Say("/faction rank \"Province\" create Treasurer 500");
        await Minimum(alice, "Province", "Steward");
        await alice.Say("/faction approvechild \"FloorBob\" \"town\" \"Province\"");
        await Found(bob, "town", "Town", "Province");
        await alice.Say("/faction setrank \"Province\" FloorBob Treasurer");
        byte[] before = Data();
        Assert.Contains("must hold a direct rank", await Reply(alice, "/faction rank \"Province\" precedence Steward 600"));
        Assert.Contains("must hold a direct rank", await Reply(alice, "/faction rank \"Province\" previewdelete Steward officer"));
        Assert.Equal(before, Data());
        await alice.Say("/faction setrank \"Province\" FloorBob officer");
        string preview = await Reply(alice, "/faction rank \"Province\" previewdelete Steward officer");
        Assert.Contains("child-leader minimum", preview);
        await alice.Say(preview.Split('\n').Single(s => s.StartsWith("/faction rank \"Province\" delete", StringComparison.Ordinal)));
        Assert.Equal("officer", Find("Province")!.ChildLeaderMinimumRankId);
        Assert.Equal("officer", Rank("Province", bob));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task VersionFourMigrationAddsDirectMemberStandingAndPreservesPromotionClocks()
    {
        var alice = await Ordinary("FloorAlice");
        var bob = await Ordinary("FloorBob");
        await Found(alice, "province", "Province");
        await alice.Say("/faction approvechild \"FloorBob\" \"town\" \"Province\"");
        await Found(bob, "town", "Town", "Province");
        var legacy = JsonSerializer.Deserialize<FactionWorldData>(Data())!;
        legacy.SchemaVersion = 4; legacy.Territory = new();
        var parent = legacy.Factions.Single(f => f.Name == "Province");
        parent.MemberUids.Remove(bob.Player.PlayerUID);
        parent.RankData!.MemberRankIds.Remove(bob.Player.PlayerUID);
        parent.MemberSinceUnixSeconds.Remove(bob.Player.PlayerUID);
        parent.PromotionPolicy.Enabled = true;
        parent.PromotionPolicy.MembershipMinutes = 60;
        long since = legacy.Factions.Single(f => f.Name == "Town").MemberSinceUnixSeconds[bob.Player.PlayerUID];
        byte[] original = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(legacy));
        World.Api.WorldManager.SaveGame.StoreData("schreissimplefactions:factiondata", original);
        var types = new FactionTypeService(World.Api, new FactionRequirementService(World.Api));
        types.Load();
        var service = new FactionService(World.Api, types);
        service.Load();
        Assert.True(service.IsLoaded, service.LoadError);
        Assert.Equal(9, JsonSerializer.Deserialize<FactionWorldData>(Data())!.SchemaVersion);
        Assert.Equal("member", Rank("Province", bob));
        Assert.True(Find("Province")!.PromotionPolicy.Enabled);
        Assert.Equal(60, Find("Province")!.PromotionPolicy.MembershipMinutes);
        Assert.Equal(since, Find("Town")!.MemberSinceUnixSeconds[bob.Player.PlayerUID]);
        Assert.Equal(original, World.Api.WorldManager.SaveGame.GetData("schreissimplefactions:factiondata:backup-v4"));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task FloorsApplyOnlyToImmediateChildrenAndQualifiedSuccessorsNeedNoExtraApproval()
    {
        var admin = await World.JoinPlayer("FloorAdmin");
        await admin.Say("/factiontype create realm");
        await admin.Say("/factiontype requirement set realm game:gear-rusty 1 consume");
        await admin.Say("/factiontype set province AllowedParentTypeIds realm");
        var alice = await Ordinary("FloorAlice");
        var bob = await Ordinary("FloorBob");
        var carol = await Ordinary("FloorCarol");
        var dave = await Ordinary("FloorDave");
        await Found(alice, "realm", "Realm");
        await Minimum(alice, "Realm", "officer");
        await alice.Say("/faction approvechild \"FloorBob\" \"province\" \"Realm\"");
        await Found(bob, "province", "Province", "Realm");
        await Minimum(bob, "Province", "officer");
        await bob.Say("/faction approvechild \"FloorCarol\" \"town\" \"Province\"");
        await Found(carol, "town", "Town", "Province");
        Assert.Equal("officer", Rank("Realm", bob));
        Assert.Equal("officer", Rank("Province", carol));
        Assert.DoesNotContain(carol.Player.PlayerUID, Find("Realm")!.MemberUids);
        Assert.False(FactionRanks.Has(Find("Realm")!, carol.Player.PlayerUID, FactionPermission.Invite));
        AssertClientGroup(carol, "Realm", EnumPlayerGroupMemberShip.Member);
        await Join(bob, dave, "Province");
        await bob.Say("/faction setrank \"Province\" FloorDave officer");
        await Join(carol, dave, "Town");
        await carol.Say("/faction nominateleader \"FloorDave\" \"Town\"");
        Assert.Null(Find("Town")!.ChildLeaderApproval);
        await dave.Say("/faction acceptleader \"Town\"");
        Assert.Equal(dave.Player.PlayerUID, Find("Town")!.LeaderUid);
        Assert.Equal("officer", Rank("Province", dave));
        Assert.DoesNotContain(dave.Player.PlayerUID, Find("Realm")!.MemberUids);
        Assert.Equal("officer", Rank("Province", carol));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task MigrationCapacityFailurePreservesOriginalAndCanBeRetriedAfterIncreasingLimit()
    {
        var alice = await Ordinary("FloorAlice");
        var bob = await Ordinary("FloorBob");
        await Found(alice, "province", "Province");
        await alice.Say("/faction approvechild \"FloorBob\" \"town\" \"Province\"");
        await Found(bob, "town", "Town", "Province");
        var legacy = JsonSerializer.Deserialize<FactionWorldData>(Data())!;
        legacy.SchemaVersion = 4; legacy.Territory = new();
        var parent = legacy.Factions.Single(f => f.Name == "Province");
        parent.MemberUids.Remove(bob.Player.PlayerUID);
        parent.RankData!.MemberRankIds.Remove(bob.Player.PlayerUID);
        parent.MemberSinceUnixSeconds.Remove(bob.Player.PlayerUID);
        byte[] original = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(legacy));
        World.Api.WorldManager.SaveGame.StoreData("schreissimplefactions:factiondata", original);
        // Simulate a pre-policy config whose direct limit did not include child leaders.
        var types = new FactionTypeService(World.Api, new FactionRequirementService(World.Api));
        Assert.True(types.Load());
        Assert.True(types.SetProperty("province", "MaxMembers", "1").Succeeded);
        var service = new FactionService(World.Api, types);
        service.Load();
        Assert.False(service.IsLoaded);
        Assert.Contains("direct member limit", service.LoadError);
        Assert.Equal(original, Data());
        Assert.Null(World.Api.WorldManager.SaveGame.GetData("schreissimplefactions:factiondata:backup-v4"));
        Assert.True(types.SetProperty("province", "MaxMembers", "20").Succeeded);
        service.Load();
        Assert.True(service.IsLoaded, service.LoadError);
        Assert.Equal("member", Rank("Province", bob));
        Assert.Equal(original, World.Api.WorldManager.SaveGame.GetData("schreissimplefactions:factiondata:backup-v4"));
        // The deliberately rejected load is the only expected engine error.
        var error = Assert.Single(World.BootDiagnostics, e => e.Level is EnumLogType.Error or EnumLogType.Fatal);
        Assert.Contains("direct member limit", error.Message);
    }
}
