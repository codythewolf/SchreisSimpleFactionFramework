using Atlas.Api;
using Atlas.XUnit;
using Vintagestory.API.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
public sealed class InspectionScenarios : StabilityScenarioBase
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ParentTreeReplyPassesClientMarkupParser()
    {
        var alice = await Ordinary("BrowseAlice");
        await Found(alice, "province", "testProv");
        await Found(alice, "town", "testTown2", "testProv");
        string reply = await Reply(alice, "/faction tree \"testProv\"");
        Assert.Contains("testProv", reply);
        Assert.Contains("testTown2", reply);
        // Client chat wraps command replies in a font tag before parsing the whole history.
        var tokens = VtmlParser.Tokenize(World.Api.Logger, $"<font color=\"#CCe0cfbb\">{reply}</font>");
        Assert.NotEmpty(tokens);
        Assert.Contains("testProv → testTown2", PlainText(tokens));

        const string description = "The treasurer's notes & accounts";
        Assert.Contains("saved", await Reply(alice, $"/faction config testProv description \"{description}\""));
        string info = await Reply(alice, "/faction info testProv");
        Assert.Contains("Description: " + description, PlainText(VtmlParser.Tokenize(World.Api.Logger, info)));
        Assert.Contains("testTown2", await Reply(alice, "/faction tree testProv"));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task MembersExplainDirectInheritedAndCombinedSourcesWithoutPromotingChildLeader()
    {
        var alice = await Ordinary("BrowseAlice");
        var bob = await Ordinary("BrowseBob");
        var carol = await Ordinary("BrowseCarol");
        var dave = await Ordinary("BrowseDave");
        await Found(alice, "province", "Test Province");
        await Join(alice, bob, "Test Province");
        await alice.Say("/faction approvechild \"BrowseBob\" \"town\" \"Test Province\"");
        await Found(bob, "town", "Test Town", "Test Province");
        await Join(bob, carol, "Test Town");
        string info = await Reply(carol, "/faction info \"Test Province\"");
        Assert.Contains("Your role: Member (inherited)", info);
        Assert.Contains("No qualifying direct membership", await Reply(carol, "/faction invite \"BrowseDave\" \"Test Province\""));
        await Disconnect(carol);
        byte[] before = SavedData();
        string roster = await Reply(alice, "/faction members \"Test Province\"");
        Assert.Contains("2 direct; 3 effective", roster);
        Assert.Contains("BrowseAlice — Leader; direct", roster);
        Assert.Contains("BrowseBob — Member; direct and inherited through Test Town", roster);
        Assert.Contains("BrowseCarol — Member; inherited through Test Town", roster);
        Assert.Single(Rows(roster), l => l.StartsWith("BrowseBob —", StringComparison.Ordinal));
        Assert.Contains("BrowseBob — Leader; direct", await Reply(bob, "/faction members \"Test Town\""));
        Assert.Equal(before, SavedData());
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task VisibilityAllowsAncestorsAndTreesButProtectsOtherRostersAndMutations()
    {
        var alice = await Ordinary("BrowseAlice");
        var bob = await Ordinary("BrowseBob");
        var outsider = await Ordinary("BrowseOutsider");
        var sibling = await Ordinary("BrowseSibling");
        var admin = await World.JoinPlayer("BrowseAdmin");
        await Found(alice, "province", "Province");
        await alice.Say("/faction approvechild \"BrowseBob\" \"town\" \"Province\"");
        await Found(bob, "town", "First Town", "Province");
        await alice.Say("/faction approvechild \"BrowseSibling\" \"town\" \"Province\"");
        await Found(sibling, "town", "Other Town", "Province");
        byte[] before = SavedData();
        string tree = await Reply(bob, "/faction tree \"Province\"");
        Assert.Contains("Province → First Town — Type: Town (town); Leader: BrowseBob", tree);
        Assert.Contains("Province → Other Town — Type: Town (town); Leader: BrowseSibling", tree);
        Assert.DoesNotContain("Player UID:", tree);
        Assert.Contains("3 effective", await Reply(bob, "/faction members \"Province\""));
        foreach (string command in new[] { "tree", "members", "info" })
        {
            Assert.Contains("direct or inherited membership", await Reply(outsider, $"/faction {command} \"Province\""));
            Assert.Contains("direct or inherited membership", await Reply(bob, $"/faction {command} \"Other Town\""));
        }
        Assert.Contains("direct or inherited membership", await Reply(alice, "/faction members \"First Town\""));
        Assert.Contains("BrowseBob — Leader; direct", await Reply(admin, "/faction members \"First Town\""));
        Assert.Contains("Other Town", await Reply(admin, "/faction tree \"Province\""));
        Assert.Contains("Your role: Administrator; no membership", await Reply(admin, "/faction info \"First Town\""));
        Assert.Equal(before, SavedData());
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task OmittedTargetsChooseSingleDirectMembershipAndRejectAmbiguity()
    {
        var alice = await Ordinary("BrowseAlice");
        var bob = await Ordinary("BrowseBob");
        var outsider = await Ordinary("BrowseOutsider");
        var admin = await World.JoinPlayer("BrowseAdmin");
        await Found(alice, "province", "Province");
        Assert.Contains("Faction tree for 'Province'", await Reply(admin, "/faction tree"));
        await Found(alice, "town", "Town", "Province");
        await Join(alice, bob, "Town");
        foreach (string command in new[] { "tree", "members", "info" })
        {
            Assert.Contains("Specify a faction name", await Reply(alice, $"/faction {command}"));
            Assert.Contains("Specify a faction name", await Reply(admin, $"/faction {command}"));
        }
        Assert.Contains("Faction tree for 'Town'", await Reply(bob, "/faction tree"));
        Assert.Contains("Effective members of 'Town'", await Reply(bob, "/faction members"));
        Assert.Contains("no direct faction membership", await Reply(outsider, "/faction members"));
        Assert.Contains("No such faction", await Reply(admin, "/faction tree \"Missing Faction\""));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 180000)]
    public async Task PaginationIsStableBoundedAndValidatesPagesWithoutLosingNamesWithSpaces()
    {
        var alice = await Ordinary("BrowseAlice");
        await Found(alice, "province", "Test Province");
        for (int i = 11; i >= 1; i--)
        {
            var founder = await Ordinary($"BrowseUser{i:00}");
            await alice.Say($"/faction approvechild \"BrowseUser{i:00}\" \"town\" \"Test Province\"");
            await Found(founder, "town", $"Town {i:00}", "Test Province");
        }
        byte[] before = SavedData();
        foreach (string command in new[] { "tree", "members" })
        {
            string first = await Reply(alice, $"/faction {command} \"Test Province\"");
            string second = await Reply(alice, $"/faction {command} \"Test Province\" 2");
            Assert.Contains("Page 1/2", first);
            Assert.Contains("Page 2/2", second);
            Assert.Contains($"Next: /faction {command} \"Test Province\" 2", first);
            Assert.DoesNotContain("Next:", second);
            string[] firstRows = Rows(first), secondRows = Rows(second);
            Assert.Equal(10, firstRows.Length);
            Assert.Equal(2, secondRows.Length);
            Assert.Empty(firstRows.Intersect(secondRows));
            Assert.Equal(first, await Reply(alice, $"/faction {command} \"Test Province\" 1"));
            Assert.Contains(command == "tree" ? "Town 10" : "BrowseUser10", secondRows[0]);
            Assert.Contains(command == "tree" ? "Town 11" : "BrowseUser11", secondRows[1]);
            Assert.Contains("Page 2/2", await Reply(alice, $"/faction {command} \"\" 2"));
            foreach (string bad in new[] { "0", "-1", "abc", "2147483648", "1.5", "" })
                Assert.Contains("positive whole number", await Reply(alice, $"/faction {command} \"Test Province\" \"{bad}\""));
            Assert.Contains("out of range", await Reply(alice, $"/faction {command} \"Test Province\" 3"));
            Assert.Contains("Too many arguments", await Reply(alice, $"/faction {command} \"Test Province\" 2 3"));
        }
        Assert.Equal(before, SavedData());
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task MultiLevelSourcesRemainDistinctAndAssociationsStayIndependent()
    {
        var admin = await World.JoinPlayer("BrowseAdmin");
        await admin.Say("/factiontype create realm");
        await admin.Say("/factiontype requirement set realm game:gear-rusty 1 consume");
        await admin.Say("/factiontype set province AllowedParentTypeIds realm");
        await admin.Say("/factiontype create guild");
        await admin.Say("/factiontype requirement set guild game:gear-rusty 1 consume");
        await admin.Say("/factiontype set guild Category Association");
        var alice = await Ordinary("BrowseAlice");
        var bob = await Ordinary("BrowseBob");
        var carol = await Ordinary("BrowseCarol");
        var dave = await Ordinary("BrowseDave");
        await Found(alice, "realm", "Realm");
        await alice.Say("/faction approvechild \"BrowseBob\" \"province\" \"Realm\"");
        await Found(bob, "province", "Province", "Realm");
        await bob.Say("/faction approvechild \"BrowseCarol\" \"town\" \"Province\"");
        await Found(carol, "town", "Town", "Province");
        await Join(bob, dave, "Province");
        await Join(carol, dave, "Town");
        await Found(dave, "guild", "Guild");
        string realmRoster = await Reply(dave, "/faction members \"Realm\"");
        Assert.Contains("BrowseDave — Member; inherited through Province, Town", realmRoster);
        Assert.Single(Rows(realmRoster), l => l.StartsWith("BrowseDave —", StringComparison.Ordinal));
        Assert.DoesNotContain("Guild", realmRoster);
        Assert.Contains("Realm → Province → Town", await Reply(dave, "/faction tree \"Realm\""));
        string guildTree = await Reply(dave, "/faction tree \"Guild\"");
        Assert.Contains("(1 faction)", guildTree);
        Assert.DoesNotContain("Realm", guildTree);
        Assert.Contains("BrowseDave — Leader; direct", await Reply(dave, "/faction members \"Guild\""));
        Assert.Contains("direct or inherited membership", await Reply(alice, "/faction members \"Guild\""));
        NoEngineErrors();
    }

    private async Task<string> Reply(ITestPlayer p, string command)
    {
        int start = p.Client.ChatLines().Count();
        await p.Say(command);
        string reply = string.Join("\n", p.Client.ChatLines().Skip(start));
        if (command.StartsWith("/faction tree", StringComparison.Ordinal))
            VtmlParser.Tokenize(World.Api.Logger, $"<font color=\"#CCe0cfbb\">{reply}</font>");
        return reply;
    }
    private static string PlainText(IEnumerable<VtmlToken> tokens) => string.Concat(tokens.Select(t =>
        t is VtmlTextToken text ? text.Text : t is VtmlTagToken tag ? PlainText(tag.ChildElements) : ""));
    private byte[] SavedData() => World.Api.WorldManager.SaveGame.GetData("schreissimplefactions:factiondata");
    private static string[] Rows(string output) => output.Split('\n').Where(l => l.Contains(" — Type:")
        || l.Contains(" — Leader;") || l.Contains(" — Member;")).ToArray();
}
