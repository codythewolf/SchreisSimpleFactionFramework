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
public sealed class PromotionScenarios : StabilityScenarioBase
{
    private async Task Create(ITestPlayer owner)
    {
        await owner.GiveItem("game:gear-rusty", 1);
        await owner.Say("/faction create \"town\" \"Town\"");
        await World.Until(() => Find("Town") != null);
    }
    private async Task<string> Reply(ITestPlayer player, string command)
    {
        int start = player.Client.ChatLines().Count();
        await player.Say(command);
        string text = string.Join("\n", player.Client.ChatLines().Skip(start));
        VtmlParser.Tokenize(World.Api.Logger, $"<font color=\"#CCe0cfbb\">{text}</font>");
        return text;
    }
    private string Rank(ITestPlayer p) => FactionRanks.Rank(Find("Town")!, p.Player.PlayerUID).Id;
    private long Count(ITestPlayer p, string code) => new FactionRequirementService(World.Api).CountCarriedItem(p.Player, new AssetLocation(code));
    private byte[] Data() => World.Api.WorldManager.SaveGame.GetData("schreissimplefactions:factiondata");

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task PolicyIsOwnerOnlyValidatedAndItemsAreExplicitAllOrNothingAndNotDoubleCharged()
    {
        var alice = await Ordinary("PromoAlice");
        var bob = await Ordinary("PromoBob");
        await Create(alice);
        await Join(alice, bob, "Town");
        Assert.False(Find("Town")!.PromotionPolicy.Enabled);
        Assert.Contains("disabled", await Reply(bob, "/faction submitpromotion \"Town\""));
        await alice.Say("/faction setrank \"Town\" PromoBob officer");
        Assert.Contains("Only the faction Leader", await Reply(bob, "/faction promotion \"Town\" enabled true"));
        await alice.Say("/faction setrank \"Town\" PromoBob initiate");
        byte[] before = Data();
        Assert.Contains("Use /faction promotion", await Reply(alice, "/faction promotion \"Town\" membershipminutes -1"));
        Assert.Contains("Use /faction promotion", await Reply(alice, "/faction promotion \"Town\" serverminutes 5256001"));
        Assert.Contains("not found", await Reply(alice, "/faction promotion \"Town\" item game:no-such-promotion-item 1 consume"));
        Assert.Equal(before, Data());
        await alice.Say("/faction promotion \"Town\" item game:gear-rusty 2 consume");
        await alice.Say("/faction promotion \"Town\" item game:stick 1 keep");
        await alice.Say("/faction promotion \"Town\" enabled true");
        await bob.GiveItem("game:gear-rusty", 5);
        Assert.Contains("Missing required items", await Reply(bob, "/faction submitpromotion \"Town\""));
        Assert.Equal(5, Count(bob, "game:gear-rusty"));
        Assert.Equal("initiate", Rank(bob));
        var hotbar = bob.Player.InventoryManager.GetOwnInventory(Vintagestory.API.Config.GlobalConstants.hotBarInvClassName)!;
        hotbar[1]!.Itemstack = hotbar[0]!.Itemstack!.Clone();
        hotbar[1]!.Itemstack!.StackSize = 1;
        hotbar[2]!.Itemstack = hotbar[0]!.Itemstack!.Clone();
        hotbar[2]!.Itemstack!.StackSize = 4;
        hotbar[1]!.MarkDirty();
        hotbar[2]!.MarkDirty();
        hotbar[0]!.Itemstack = null;
        hotbar[0]!.MarkDirty();
        await bob.GiveItem("game:stick", 1);
        Assert.Contains("game:stick (kept)", await Reply(bob, "/faction access \"Town\""));
        await bob.Say("/faction submitpromotion \"Town\"");
        Assert.Equal("member", Rank(bob));
        Assert.Equal(3, Count(bob, "game:gear-rusty"));
        Assert.Equal(1, Count(bob, "game:stick"));
        AssertClientGroup(bob, "Town", EnumPlayerGroupMemberShip.Member);
        Assert.Contains("already above Initiate", await Reply(bob, "/faction submitpromotion \"Town\""));
        Assert.Equal(3, Count(bob, "game:gear-rusty"));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 180000)]
    public async Task RealMembershipAndServerTenureConditionsPromoteThroughPeriodicListenerAndAuditAsSystem()
    {
        var alice = await Ordinary("PromoAlice");
        var bob = await Ordinary("PromoBob");
        string nativeFirst = World.Api.PlayerData.GetPlayerDataByUid(bob.Player.PlayerUID)!.FirstJoinDate;
        Assert.True(FactionPromotionRules.TryFirstJoin(nativeFirst, out long first), "Native first-join format: " + nativeFirst);
        Assert.InRange(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - first, -60, 60);
        await Create(alice);
        await alice.Say("/faction promotion \"Town\" membershipminutes 1");
        await alice.Say("/faction promotion \"Town\" serverminutes 1");
        await alice.Say("/faction promotion \"Town\" enabled true");
        await Join(alice, bob, "Town");
        Assert.Equal("initiate", Rank(bob));
        Assert.Contains("duration requirement is not met", await Reply(bob, "/faction submitpromotion \"Town\""));
        await World.Until(() => Rank(bob) == "member", timeoutTicks: 8500);
        long promotedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Assert.True(promotedAt >= Find("Town")!.MemberSinceUnixSeconds[bob.Player.PlayerUID] + 60,
            "Faction duration must be met independently.");
        Assert.True(promotedAt >= first + 60, "Server tenure must also be met independently.");
        AssertClientGroup(bob, "Town", EnumPlayerGroupMemberShip.Member);
        var records = Directory.GetFiles(World.Api.GetOrCreateDataPath("FactionFrameworkAudit"), "audit-*.jsonl", SearchOption.AllDirectories)
            .SelectMany(File.ReadLines).Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => JsonSerializer.Deserialize<FactionAuditEntry>(l)!);
        Assert.Contains(records, e => e.Action == "automatic promotion" && e.ActorUid == "system");
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task RejoiningResetsMembershipClockAndPolicyEditsApplyToExistingInitiates()
    {
        var alice = await Ordinary("PromoAlice");
        var bob = await Ordinary("PromoBob");
        await Create(alice);
        await alice.Say("/faction promotion \"Town\" membershipminutes 1");
        await alice.Say("/faction promotion \"Town\" enabled true");
        await Join(alice, bob, "Town");
        long original = Find("Town")!.MemberSinceUnixSeconds[bob.Player.PlayerUID];
        await Disconnect(bob);
        await World.Until(() => DateTimeOffset.UtcNow.ToUnixTimeSeconds() > original);
        bob = await Ordinary("PromoBob");
        Assert.Equal(original, Find("Town")!.MemberSinceUnixSeconds[bob.Player.PlayerUID]);
        Assert.Equal("initiate", Rank(bob));
        await bob.Say("/faction leave \"Town\"");
        Assert.DoesNotContain(bob.Player.PlayerUID, Find("Town")!.MemberSinceUnixSeconds.Keys);
        await Join(alice, bob, "Town");
        Assert.True(Find("Town")!.MemberSinceUnixSeconds[bob.Player.PlayerUID] > original);
        Assert.Contains("duration requirement is not met", await Reply(bob, "/faction submitpromotion \"Town\""));
        await alice.Say("/faction promotion \"Town\" serverminutes 10");
        await alice.Say("/faction promotion \"Town\" membershipminutes 0");
        Assert.Equal("initiate", Rank(bob));
        Assert.Contains("Server tenure requirement is not met", await Reply(bob, "/faction submitpromotion \"Town\""));
        await alice.Say("/faction promotion \"Town\" serverminutes 0");
        Assert.Equal("member", Rank(bob));
        await alice.Say("/faction rank \"Town\" create \"Citizen Plus\" 500");
        await alice.Say("/faction setrank \"Town\" PromoBob \"Citizen Plus\"");
        await alice.Say("/faction promotion \"Town\" serverminutes 0");
        Assert.Equal("Citizen Plus", FactionRanks.Rank(Find("Town")!, bob.Player.PlayerUID).Name);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task FailedFactionSaveRestoresItemsAndRetryChargesOnce()
    {
        var alice = await Ordinary("PromoAlice");
        var bob = await Ordinary("PromoBob");
        await Create(alice);
        await Join(alice, bob, "Town");
        await alice.Say("/faction promotion \"Town\" item game:gear-rusty 2 consume");
        await alice.Say("/faction promotion \"Town\" enabled true");
        await bob.GiveItem("game:gear-rusty", 5);
        var method = World.Api.WorldManager.SaveGame.GetType().GetMethod("StoreData", new[] { typeof(string), typeof(byte[]) })!;
        var harmony = new Harmony("factionframework.tests.promotion-storage-failure");
        harmony.Patch(method, prefix: new HarmonyMethod(typeof(PromotionScenarios).GetMethod(nameof(RejectOneFactionSave))!));
        try
        {
            failNextSave = 1;
            Assert.Contains("Could not store faction data", await Reply(bob, "/faction submitpromotion \"Town\""));
            Assert.Equal("initiate", Rank(bob));
            Assert.Equal(5, Count(bob, "game:gear-rusty"));
        }
        finally { failNextSave = 0; harmony.UnpatchAll(harmony.Id); }
        await bob.Say("/faction submitpromotion \"Town\"");
        Assert.Equal("member", Rank(bob));
        Assert.Equal(3, Count(bob, "game:gear-rusty"));
        // The deliberate StoreData failure is expected to produce one diagnostic error.
    }
    private static int failNextSave;
    public static void RejectOneFactionSave(string __0)
    {
        if (__0 == "schreissimplefactions:factiondata" && Interlocked.Exchange(ref failNextSave, 0) == 1)
            throw new IOException("Deliberate promotion test: faction storage unavailable.");
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task KeptItemsStillRequireSubmissionAndEligibleOfflineInitiatePromotesOnLogin()
    {
        var alice = await Ordinary("PromoAlice");
        var bob = await Ordinary("PromoBob");
        await Create(alice);
        await Join(alice, bob, "Town");
        await alice.Say("/faction promotion \"Town\" item game:gear-rusty 1 keep");
        await alice.Say("/faction promotion \"Town\" enabled true");
        await bob.GiveItem("game:gear-rusty", 2);
        long start = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await World.Until(() => DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= start + 33, timeoutTicks: 2500);
        Assert.Equal("initiate", Rank(bob));
        Assert.Equal(2, Count(bob, "game:gear-rusty"));
        await Disconnect(bob);
        await alice.Say("/faction promotion \"Town\" clearitems");
        Assert.Equal("initiate", FactionRanks.Rank(Find("Town")!, bob.Player.PlayerUID).Id);
        bob = await Ordinary("PromoBob");
        await World.Until(() => Rank(bob) == "member", timeoutTicks: 100);
        AssertClientGroup(bob, "Town", EnumPlayerGroupMemberShip.Member);
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task VersionThreeMigrationPreservesRanksAndBacksUpOriginalWhileStartingUnknownClocksNow()
    {
        var alice = await Ordinary("PromoAlice");
        var bob = await Ordinary("PromoBob");
        await Create(alice);
        await Join(alice, bob, "Town");
        await alice.Say("/faction rank \"Town\" rename member Citizen");
        var old = JsonSerializer.Deserialize<FactionWorldData>(Data())!;
        old.SchemaVersion = 3; old.Territory = new();
        foreach (var f in old.Factions) f.MemberSinceUnixSeconds.Clear();
        byte[] original = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(old));
        World.Api.WorldManager.SaveGame.StoreData("schreissimplefactions:factiondata", original);
        var types = new FactionTypeService(World.Api, new FactionRequirementService(World.Api));
        types.Load();
        var service = new FactionService(World.Api, types);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        service.Load();
        Assert.True(service.IsLoaded, service.LoadError);
        var migrated = JsonSerializer.Deserialize<FactionWorldData>(Data())!;
        Assert.Equal(9, migrated.SchemaVersion);
        var town = Assert.Single(migrated.Factions);
        Assert.False(town.PromotionPolicy.Enabled);
        Assert.Equal("Citizen", FactionRanks.Required(town, FactionRankKind.Member).Name);
        Assert.Equal("initiate", FactionRanks.Rank(town, bob.Player.PlayerUID).Id);
        Assert.InRange(town.MemberSinceUnixSeconds[bob.Player.PlayerUID], now, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        Assert.Equal(original, World.Api.WorldManager.SaveGame.GetData("schreissimplefactions:factiondata:backup-v3"));
        long since = town.MemberSinceUnixSeconds[bob.Player.PlayerUID];
        service.Load();
        Assert.Equal(since, Assert.Single(service.GetFactions()).MemberSinceUnixSeconds[bob.Player.PlayerUID]);
        NoEngineErrors();
    }
}
