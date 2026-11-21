using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
public sealed class QuotedCommandScenarios : StabilityScenarioBase
{
    private async Task<string> Reply(ITestPlayer player, string command)
    {
        int start = player.Client.ChatLines().Count();
        await player.Say(command);
        string reply = string.Join("\n", player.Client.ChatLines().Skip(start));
        VtmlParser.Tokenize(World.Api.Logger, $"<font color=\"#CCe0cfbb\">{reply}</font>");
        return reply;
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task QuotedArgumentsReachRealGameHandlersAndGeneratedCommandsCanBeReused()
    {
        var alice = await Ordinary("QuoteAlice");
        var bob = await Ordinary("QuoteBob");
        await alice.GiveItem("game:gear-rusty", 2);
        await alice.Say("/faction create province \"New Province\"");
        await World.Until(() => Find("New Province") != null);
        await alice.Say("/faction createchild town \"New Town\" \"New Province\"");
        await World.Until(() => Find("New Town") != null);
        await alice.Say("/faction rank \"New Town\" create \" Guard Captain \" 500");
        Assert.Contains(Find("New Town")!.RankData!.Ranks, r => r.Name == "Guard Captain");
        await alice.Say("/faction config \"New Town\" name \" New  Town   \"");
        Assert.Equal("New Town", Find("New Town")!.Name);
        await alice.Say("/faction invite QuoteBob \"New Town\"");
        await bob.Say("/faction accept \"New Town\"");
        Assert.Contains(bob.Player.PlayerUID, Find("New Town")!.MemberUids);
        await alice.Say("/faction setrank \"New Town\" QuoteBob \" Guard Captain \"");
        Assert.Equal("Guard Captain", FactionRanks.Rank(Find("New Town")!, bob.Player.PlayerUID).Name);
        await alice.Say("/faction config \"New Town\" description \"Our \\\"common\\\" hall | C:\\\\mods\"");
        Assert.Equal("Our \"common\" hall | C:\\mods", Find("New Town")!.Description);
        await alice.Say("/faction config \"New Town\" description \"  padded  text  \"");
        // Native CmdArgs collapses repeated spaces before custom argument parsers run.
        Assert.Equal(" padded text ", Find("New Town")!.Description);
        string preview = await Reply(alice, "/faction rank \"New Town\" previewdelete \"Guard Captain\" member");
        string confirm = preview.Split('\n').Single(s => s.StartsWith("/faction rank ", StringComparison.Ordinal));
        Assert.DoesNotContain("|", confirm);
        await alice.Say(confirm);
        Assert.Equal("member", FactionRanks.Rank(Find("New Town")!, bob.Player.PlayerUID).Id);
        preview = await Reply(alice, "/faction childleader \"New Province\" preview officer");
        await alice.Say(preview.Split('\n').Single(s => s.StartsWith("/faction childleader ", StringComparison.Ordinal)));
        Assert.Equal("officer", Find("New Province")!.ChildLeaderMinimumRankId);
        Assert.Contains("New Town", await Reply(alice, "/faction tree \"New Province\" 1"));
        Assert.Contains("New Town", await Reply(bob, "/faction members \"\" 1"));
        NoEngineErrors();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task BadQuotingExtraArgumentsAndOldPipesCannotMutateFactionState()
    {
        var alice = await Ordinary("QuoteAlice");
        await alice.GiveItem("game:gear-rusty", 1);
        await alice.Say("/faction create town \"New Town\"");
        await World.Until(() => Find("New Town") != null);
        byte[] Data() => World.Api.WorldManager.SaveGame.GetData("schreissimplefactions:factiondata");
        byte[] before = Data();
        foreach (string command in new[] {
            "/faction config \"New Town\" description \"Unclosed",
            "/faction config \"New Town\" description \"Closed\"suffix",
            "/faction config \"New Town\" description one extra",
            "/faction config \"New Town\" description",
            "/faction config New Town | description | changed",
            "/faction rank \"New Town\" create \"Unclosed",
            "/faction parent \"New Town\" \"Other Parent\" extra",
            "/faction parent \"New Town\"" })
        {
            Assert.NotEmpty(await Reply(alice, command));
            Assert.Equal(before, Data());
        }
        Assert.Contains("double quotes", await Reply(alice, "/faction info New Town"));
        Assert.Equal(before, Data());
        NoEngineErrors();
    }
}
