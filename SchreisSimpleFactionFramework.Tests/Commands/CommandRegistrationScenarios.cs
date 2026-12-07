using Atlas.Api;
using Atlas.XUnit;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
public sealed class CommandRegistrationScenarios : StabilityScenarioBase
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ConsolidatedCommandsRegisterAndDispatchWithOriginalPermissions()
    {
        foreach (string root in new[] { "faction", "factiontype", "factiontag", "factionsync", "parcel", "currency", "ledger", "coffer" })
            Assert.Contains(World.Api.ChatCommands, command => command.Key == root);

        CheckChildren("faction", "create", "rank", "secede", "parcelpolicy", "soi", "establishment", "tax", "taxlog", "taxforgive",
            "taxnotebook", "membertax", "membertaxbills", "membertaxpay", "diplomacy", "admission", "application", "apply", "block", "blocks", "join", "unblock", "recovermembership");
        CheckChildren("parcel", "addsubplot", "wilderness", "claim", "document", "sale", "gift", "authority", "expand", "release",
            "subdivide", "assemble", "taxnotice", "maintenance", "taxbills", "taxpay", "taxnotebook");
        CheckChildren("currency", "info", "capture", "ledger");
        Assert.DoesNotContain(World.Api.ChatCommands.Get("currency").Subcommands, c => c.Name == "collect");
        CheckChildren("factiontype", "requirement", "list");
        CheckChildren("factiontag", "list", "bind");
#if SSFF_DEVELOPER_DIAGNOSTICS
        CheckChildren("factiongroupdebug", "testmembership", "failnextcreation");
#else
        Assert.DoesNotContain(World.Api.ChatCommands, command => command.Key is "factiongroupdebug" or "fgd" or "fgdebug");
#endif
        var subplot = World.Api.ChatCommands.Get("parcel")["addsubplot"];
        foreach (string child in new[] { "start", "end", "info", "confirm", "cancel" })
            Assert.Equal(child, subplot[child].Name);

        var player = await Ordinary("CommandPlayer");
        var admin = await World.JoinPlayer("CommandAdmin");
        Assert.True(admin.Player.HasPrivilege(Privilege.controlserver));
        Assert.True(admin.Player.HasPrivilege(Privilege.manageotherplayergroups));
        Assert.Contains("no saved membership recovery", await Reply(admin, "/faction recovermembership 1"));

        Assert.Contains("No factions", await Reply(player, "/faction list"));
        Assert.Equal(await Reply(player, "/faction requirements town"), await Reply(player, "/faction reqs town"));
        await player.GiveItem("game:gear-rusty", 1);
        await player.Say("/faction found town \"Command Test Town\"");
        await World.Until(() => Find("Command Test Town") != null);
        Assert.Equal(player.Player.PlayerUID, Find("Command Test Town")!.LeaderUid);
        Assert.Contains("Command Test Town", await Reply(player, "/faction info \"Command Test Town\""));

        Assert.Contains("Ledger references", await Reply(player, "/ledger help"));
        Assert.Contains("Administrator tools", await Reply(admin, "/ledger help"));
        Assert.Contains("/ledger info me", await Reply(player, "/ledger balance"));
        Assert.Contains("/coffer create", await Reply(player, "/coffer invalid"));
        Assert.NotEmpty(await Reply(player, "/currency list"));

        Assert.Contains("No parcels", await Reply(player, "/parcel list"));
        await Reply(player, "/parcel create \"Command Test Parcel\"");
        Assert.Contains("No parcels", await Reply(player, "/parcel list"));
        await Reply(admin, "/parcel create \"Command Test Parcel\"");
        Assert.Contains("Command Test Parcel", await Reply(player, "/parcel list"));
        NoEngineErrors();
    }

    private void CheckChildren(string root, params string[] children)
    {
        var command = World.Api.ChatCommands.Get(root);
        foreach (string child in children)
            Assert.Equal(child, command[child].Name);
    }

    private static async Task<string> Reply(ITestPlayer player, string command)
    {
        int start = player.Client.ChatLines().Count();
        await player.Say(command);
        var reply = player.Client.ChatLines().Skip(start).ToArray();
        Assert.NotEmpty(reply);
        return string.Join("\n", reply);
    }
}
