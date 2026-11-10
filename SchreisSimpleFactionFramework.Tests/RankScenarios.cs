using System.Text;
using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
public sealed class RankScenarios : StabilityScenarioBase
{
    private async Task NewFaction(ITestPlayer owner, string type, string name, string? parent = null)
    {
        // Do not use the legacy scenarios' full-member entry-policy helper.
        await owner.GiveItem("game:gear-rusty", 1);
        await owner.Say(parent == null ? $"/faction create \"{type}\" \"{name}\"" : $"/faction createchild \"{type}\" \"{name}\" \"{parent}\"");
        await World.Until(() => Find(name) != null);
        Assert.Equal("initiate", Find(name)!.RankData!.EntryRankId);
    }
    private async Task<string> Reply(ITestPlayer p, string command)
    {
        int start = p.Client.ChatLines().Count();
        await p.Say(command);
        string reply = string.Join("\n", p.Client.ChatLines().Skip(start));
        VtmlParser.Tokenize(World.Api.Logger, $"<font color=\"#CCe0cfbb\">{reply}</font>");
        return reply;
    }
    private string Rank(string faction, ITestPlayer p) => FactionRanks.Rank(Find(faction)!, p.Player.PlayerUID).Id;
    private byte[] Data() => World.Api.WorldManager.SaveGame.GetData("schreissimplefactions:factiondata");

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task InitiatesHaveNoNativeAccessAndPromotionDemotionAndDepartureReconcile()
    {
        var alice = await Ordinary("RankAlice");
        var bob = await Ordinary("RankBob");
        await NewFaction(alice, "province", "Province");
        await NewFaction(alice, "town", "Town", "Province");
        await alice.Say("/faction rank \"Province\" rename member Citizen");
        await Join(alice, bob, "Town");
        Assert.Equal("initiate", Rank("Town", bob));
        Assert.Null(bob.Player.GetGroup(Group("Town")));
        Assert.Null(bob.Player.GetGroup(Group("Province")));
        Assert.Contains("Faction chat: No", await Reply(bob, "/faction access \"Town\""));
        Assert.Contains("Full membership is required", await Reply(bob, "/faction members \"Town\""));
        Assert.Contains("direct or inherited membership", await Reply(bob, "/faction info \"Province\""));
        await alice.Say("/faction setrank \"Town\" RankBob member");
        AssertClientGroup(bob, "Town", EnumPlayerGroupMemberShip.Member);
        AssertClientGroup(bob, "Province", EnumPlayerGroupMemberShip.Member);
        Assert.Contains("Your role: Citizen (inherited)", await Reply(bob, "/faction info \"Province\""));
        Assert.Contains("RankBob — Citizen; inherited through Town", await Reply(alice, "/faction members \"Province\""));
        await alice.Say("/faction setrank \"Town\" RankBob initiate");
        Assert.Null(bob.Player.GetGroup(Group("Town")));
        Assert.Null(bob.Player.GetGroup(Group("Province")));
        await Disconnect(bob);
        bob = await Ordinary("RankBob");
        Assert.Equal("initiate", Rank("Town", bob));
        Assert.Null(bob.Player.GetGroup(Group("Town")));
        await bob.Say("/faction leave \"Town\"");
        Assert.DoesNotContain(bob.Player.PlayerUID, Find("Town")!.RankData!.MemberRankIds.Keys);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task FullDescendantsRecognizeExistingAndNewDirectAncestorMembersPermanently()
    {
        var alice = await Ordinary("RankAlice");
        var bob = await Ordinary("RankBob");
        var carol = await Ordinary("RankCarol");
        await NewFaction(alice, "province", "Province");
        await NewFaction(alice, "town", "Town", "Province");
        await Join(alice, bob, "Province");
        await Join(alice, bob, "Town");
        await alice.Say("/faction setrank \"Town\" RankBob member");
        Assert.Equal("member", Rank("Province", bob));
        Assert.Contains("Full descendant membership", await Reply(alice, "/faction setrank \"Province\" RankBob initiate"));
        await bob.Say("/faction leave \"Town\"");
        Assert.Equal("member", Rank("Province", bob));
        Assert.NotNull(bob.Player.GetGroup(Group("Province")));
        await Join(alice, carol, "Town");
        await alice.Say("/faction setrank \"Town\" RankCarol member");
        await Join(alice, carol, "Province");
        Assert.Equal("member", Rank("Province", carol));
        await carol.Say("/faction leave \"Town\"");
        Assert.NotNull(carol.Player.GetGroup(Group("Province")));
        Assert.Contains("Qualifying membership sources: Province", await Reply(carol, "/faction access \"Province\""));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task PeersHaveDifferentPermissionsAndCannotAdministerEachOtherOrSelf()
    {
        var alice = await Ordinary("RankAlice");
        var bob = await Ordinary("RankBob");
        var carol = await Ordinary("RankCarol");
        var dave = await Ordinary("RankDave");
        await NewFaction(alice, "town", "Town");
        await Join(alice, bob, "Town");
        await Join(alice, carol, "Town");
        await alice.Say("/faction rank \"Town\" create Treasurer 500");
        await alice.Say("/faction rank \"Town\" create \"Guard Captain\" 500");
        await alice.Say("/faction rank \"Town\" permission \"Guard Captain\" Invite true");
        await alice.Say("/faction rank \"Town\" permission \"Guard Captain\" Kick true");
        await alice.Say("/faction rank \"Town\" permission \"Guard Captain\" Promote true");
        await alice.Say("/faction rank \"Town\" permission \"Guard Captain\" Demote true");
        await alice.Say("/faction rank \"Town\" assignable \"Guard Captain\" member,initiate");
        await alice.Say("/faction setrank \"Town\" RankBob \"Guard Captain\"");
        await alice.Say("/faction setrank \"Town\" RankCarol Treasurer");
        byte[] before = Data();
        Assert.Contains("strictly lower-ranked", await Reply(bob, "/faction kick \"RankCarol\" \"Town\""));
        Assert.Contains("strictly below", await Reply(bob, "/faction setrank \"Town\" RankCarol member"));
        Assert.Contains("strictly below", await Reply(bob, "/faction setrank \"Town\" RankBob member"));
        Assert.Equal(before, Data());
        Assert.Contains("No qualifying", await Reply(carol, "/faction invite \"RankDave\" \"Town\""));
        await Join(bob, dave, "Town");
        Assert.Equal("initiate", Rank("Town", dave));
        await bob.Say("/faction setrank \"Town\" RankDave member");
        Assert.Equal("member", Rank("Town", dave));
        Assert.Equal(EnumPlayerGroupMemberShip.Member, bob.Player.GetGroup(Group("Town"))!.Level);
        Assert.Contains("Only the target faction", await Reply(bob, "/faction kickdown \"RankDave\" \"Town\""));
        Assert.Contains("Only the faction Leader", await Reply(bob, "/faction rank \"Town\" rename Treasurer Steward"));
        await bob.Say("/faction kick \"RankDave\" \"Town\"");
        Assert.DoesNotContain(dave.Player.PlayerUID, Find("Town")!.RankData!.MemberRankIds.Keys);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task EntrySafetyDeletionPreviewAndAtomicRankValidation()
    {
        var alice = await Ordinary("RankAlice");
        var bob = await Ordinary("RankBob");
        await NewFaction(alice, "town", "Town");
        await alice.Say("/faction rank \"Town\" create Resident 500");
        var resident = Find("Town")!.RankData!.Ranks.Single(r => r.Name == "Resident");
        await alice.Say("/faction rank \"Town\" entry Resident");
        await Join(alice, bob, "Town");
        Assert.Equal(resident.Id, Rank("Town", bob));
        byte[] before = Data();
        Assert.Contains("entry rank cannot", await Reply(alice, "/faction rank \"Town\" permission Resident Invite true"));
        Assert.Contains("entry rank cannot", await Reply(alice, "/faction rank \"Town\" entry officer"));
        Assert.Contains("Mandatory rank", await Reply(alice, "/faction rank \"Town\" previewdelete member initiate"));
        Assert.Contains("Required order", await Reply(alice, "/faction rank \"Town\" precedence Resident 10000"));
        Assert.Equal(before, Data());
        string preview = await Reply(alice, "/faction rank \"Town\" previewdelete Resident member");
        Assert.Contains("RankBob", preview);
        string confirm = preview.Split('\n').Single(s => s.StartsWith("/faction rank \"Town\" delete", StringComparison.Ordinal));
        await alice.Say("/faction rank \"Town\" rename Resident \"Citizen Plus\"");
        Assert.Equal(resident.Id, Rank("Town", bob));
        Assert.Contains("stale", await Reply(alice, confirm));
        preview = await Reply(alice, "/faction rank \"Town\" previewdelete \"Citizen Plus\" member");
        confirm = preview.Split('\n').Single(s => s.StartsWith("/faction rank \"Town\" delete", StringComparison.Ordinal));
        await alice.Say(confirm);
        Assert.Equal("member", Rank("Town", bob));
        Assert.Equal("member", Find("Town")!.RankData!.EntryRankId);
        Assert.DoesNotContain(Find("Town")!.RankData!.Ranks, r => r.Id == resident.Id);
        await alice.Say("/faction rank \"Town\" rename leader Mayor");
        await alice.Say("/faction rank \"Town\" rename member Citizen");
        Assert.Contains("Your role: Mayor", await Reply(alice, "/faction info \"Town\""));
        Assert.Contains("Your role: Citizen (direct)", await Reply(bob, "/faction info \"Town\""));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task DelegatedConfigurationIsLocalAndRevokedInviteAuthorityCannotBeUsed()
    {
        var alice = await Ordinary("RankAlice");
        var bob = await Ordinary("RankBob");
        var carol = await Ordinary("RankCarol");
        var dave = await Ordinary("RankDave");
        await NewFaction(alice, "town", "Town");
        await NewFaction(dave, "town", "Other Town");
        await Join(alice, bob, "Town");
        await alice.Say("/faction setrank \"Town\" RankBob officer");
        await bob.Say("/faction invite \"RankCarol\" \"Town\"");
        Assert.Single(Find("Town")!.Invitations);
        Assert.Contains("does not permit", await Reply(bob, "/faction config \"Town\" description Test"));
        await alice.Say("/faction rank \"Town\" permission officer EditDescription true");
        await alice.Say("/faction rank \"Town\" permission officer ConfigureInvitationLifetime true");
        await alice.Say("/faction rank \"Town\" permission officer RenameFaction true");
        await bob.Say("/faction config \"Town\" description \"Our town\"");
        await bob.Say("/faction config \"Town\" invitationlifetimeminutes 2");
        Assert.Equal("Our town", Find("Town")!.Description);
        Assert.Equal(2, Find("Town")!.InvitationLifetimeMinutes);
        Assert.Null(Find("Other Town")!.InvitationLifetimeMinutes);
        Assert.Contains("does not permit", await Reply(bob, "/faction config \"Other Town\" description Nope"));
        await alice.Say("/faction rank \"Town\" permission officer Invite false");
        Assert.Empty(Find("Town")!.Invitations);
        Assert.Contains("do not have an invitation", await Reply(carol, "/faction accept \"Town\""));
        await bob.Say("/faction config \"Town\" name \"Renamed Town\"");
        Assert.Null(Find("Town"));
        Assert.Contains("Renamed_Town", bob.Player.GetGroup(Group("Renamed Town"))!.GroupName);
        Assert.Contains("Our town", await Reply(alice, "/faction info \"Renamed Town\""));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task AuditIsGlobalPersistentAndFactionFilteredWithExplicitReadAuthority()
    {
        var alice = await Ordinary("RankAlice");
        var bob = await Ordinary("RankBob");
        var admin = await World.JoinPlayer("RankAdmin");
        await NewFaction(alice, "province", "Province");
        await NewFaction(alice, "town", "Town", "Province");
        await Join(alice, bob, "Town");
        await alice.Say("/faction config \"Town\" description \"Audited change\"");
        string audit = await Reply(alice, "/faction audit \"Town\"");
        Assert.Contains("RankAlice", audit);
        Assert.Contains("Description", audit);
        Assert.Contains("Relationship event affecting this faction", await Reply(alice, "/faction audit \"Province\""));
        Assert.Contains("cannot read", await Reply(bob, "/faction audit \"Town\""));
        await alice.Say("/faction rank \"Town\" create Auditor 500");
        await alice.Say("/faction rank \"Town\" permission Auditor ReadAudit true");
        await alice.Say("/faction setrank \"Town\" RankBob Auditor");
        Assert.Contains("event", await Reply(bob, "/faction audit \"Town\""));
        await NewFaction(admin, "town", "Other Town");
        Assert.DoesNotContain("Other Town", await Reply(bob, "/faction audit \"Town\""));
        Assert.Contains("Other Town", await Reply(admin, "/faction audit \"*\""));
        var files = Directory.GetFiles(World.Api.GetOrCreateDataPath("FactionFrameworkAudit"), "audit-*.jsonl", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        var entries = files.SelectMany(File.ReadLines).Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => JsonSerializer.Deserialize<FactionAuditEntry>(l)!).ToList();
        Assert.Contains(entries, e => e.ActorUid == alice.Player.PlayerUID && e.Changes.Any(c => c.Before?.Description == "" && c.After?.Description == "Audited change"));
        int count = entries.Count;
        await alice.Say("/faction info \"Town\"");
        await alice.Say("/faction ranks \"Town\"");
        Assert.Equal(count, files.SelectMany(File.ReadLines).Count(l => !string.IsNullOrWhiteSpace(l)));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task VersionTwoMigrationPreservesFullMembershipAndLeadershipTransferAssignsOfficer()
    {
        var alice = await Ordinary("RankAlice");
        var bob = await Ordinary("RankBob");
        await NewFaction(alice, "town", "Town");
        await Join(alice, bob, "Town");
        await alice.Say("/faction nominateleader \"RankBob\" \"Town\"");
        await bob.Say("/faction acceptleader \"Town\"");
        Assert.Equal("officer", Rank("Town", alice));
        Assert.Equal("leader", Rank("Town", bob));
        AssertClientGroup(alice, "Town", EnumPlayerGroupMemberShip.Member);
        AssertClientGroup(bob, "Town", EnumPlayerGroupMemberShip.Owner);
        var legacy = JsonSerializer.Deserialize<FactionWorldData>(Data())!;
        legacy.SchemaVersion = 2; legacy.Territory = new();
        foreach (var f in legacy.Factions) f.RankData = null;
        byte[] originalBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(legacy));
        World.Api.WorldManager.SaveGame.StoreData("schreissimplefactions:factiondata", originalBytes);
        var types = new FactionTypeService(World.Api, new FactionRequirementService(World.Api));
        types.Load();
        var migrated = new FactionService(World.Api, types);
        migrated.Load();
        Assert.True(migrated.IsLoaded, migrated.LoadError);
        var data = JsonSerializer.Deserialize<FactionWorldData>(Data())!;
        Assert.Equal(9, data.SchemaVersion);
        Assert.Equal(originalBytes, World.Api.WorldManager.SaveGame.GetData("schreissimplefactions:factiondata:backup-v2"));
        Assert.Equal("leader", FactionRanks.Rank(Assert.Single(data.Factions), bob.Player.PlayerUID).Id);
        Assert.Equal("member", FactionRanks.Rank(Assert.Single(data.Factions), alice.Player.PlayerUID).Id);
        migrated.Load();
        Assert.True(migrated.IsLoaded);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task AuditFailureDoesNotRejectCommittedChangesAndRecoveryRotatesFiles()
    {
        World.Api.StoreModConfig(new FactionAuditSettings { RetentionDays = 0 }, "factionframework-audit.json");
        var alice = await Ordinary("RankAlice");
        await NewFaction(alice, "town", "Town");
        string reply = await Reply(alice, "/faction config \"Town\" description \"Saved despite audit failure\"");
        Assert.Equal("Saved despite audit failure", Find("Town")!.Description);
        Assert.Contains("Faction change saved, but its audit entry", reply);
        Assert.Contains("Faction configuration saved", reply);
        World.Api.StoreModConfig(new FactionAuditSettings { RetentionDays = 1, MaxFileBytes = 65536 }, "factionframework-audit.json");
        for (int i = 0; i < 22; i++)
            await alice.Say($"/faction config \"Town\" description \"{i}{new string('x', 1900)}\"");
        string root = World.Api.GetOrCreateDataPath("FactionFrameworkAudit");
        var files = Directory.GetFiles(root, "audit-*.jsonl", SearchOption.AllDirectories);
        Assert.True(files.Length >= 2, "Size limit should rotate audit files.");
        string expired = Path.Combine(Path.GetDirectoryName(files[0])!, "audit-20000101-expired.jsonl");
        File.WriteAllText(expired, "");
        File.SetLastWriteTimeUtc(expired, DateTime.UtcNow.AddDays(-3));
        await alice.Say("/faction config \"Town\" description Recovered");
        Assert.False(File.Exists(expired));
        Assert.DoesNotContain("could not be written", await Reply(alice, "/faction audit \"Town\""));
        NoEngineErrors();
    }
}
