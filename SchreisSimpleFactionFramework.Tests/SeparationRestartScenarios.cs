using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("RestartSeeds")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer", "SchreisSimpleFactionFramework.Tests")]
public sealed class SeparationRestartScenarios : StabilityScenarioBase, IClassFixture<RestartSeedFixture>
{
    private static long originalExpiry;

    [AtlasScenario(TimeoutMs = 180000)]
    public async Task S01_SaveOriginatingTagInheritedChildAndFriendlyApproval()
    {
        var admin = await World.JoinPlayer("SepRestartAdmin");
        await admin.Say("/factiontype create realm");
        await admin.Say("/factiontype requirement set realm game:gear-rusty 1 consume");
        await admin.Say("/factiontype set province AllowedParentTypeIds realm");
        await admin.Say("/faction secessionpolicy true 24 true");
        var alice = await Ordinary("SepRestartAlice");
        var bob = await Ordinary("SepRestartBob");
        var carol = await Ordinary("SepRestartCarol");
        var dave = await Ordinary("SepRestartDave");
        await Found(alice, "realm", "Realm");
        await alice.Say("/faction approvechild SepRestartBob province Realm");
        await Found(bob, "province", "Tagged Province", "Realm");
        await bob.Say("/faction approvechild SepRestartCarol town \"Tagged Province\"");
        await Found(carol, "town", "Inherited Town", "Tagged Province");
        await alice.Say("/faction approvechild SepRestartDave province Realm");
        await Found(dave, "province", "Friendly Province", "Realm");
        await alice.Say("/faction approveseparation \"Friendly Province\"");
        await ConfirmSeparation(bob, "Tagged Province");
        originalExpiry = Find("Tagged Province")!.TraitorTag!.ExpiresAtUnixSeconds;
        await Disconnect(admin, alice, bob, carol, dave);
        await FlushNativeFiles();
        foreach (string name in new[] { "playerdata.json", "playergroups.json" })
            File.Copy(Path.Combine(World.Api.GetOrCreateDataPath("Playerdata"), name),
                Path.Combine(RestartSeedFixture.SeedPath, "Playerdata", name), true);
        foreach (string name in new[] { "factionframework.json", "factionframework-separation.json", "factionframework-economy.json", "factionframework-currencies.json" })
            File.Copy(Path.Combine(World.Api.GetOrCreateDataPath("ModConfig"), name),
                Path.Combine(RestartSeedFixture.SeedPath, "ModConfig", name), true);
        NoEngineErrors();
    }

    [AtlasScenario(TimeoutMs = 180000)]
    public async Task S02_LoadTagsAndApprovalThenFriendlySeparateAndClearOrigin()
    {
        Assert.NotNull(Find("Tagged Province"));
        var bob = await Ordinary("SepRestartBob");
        var carol = await Ordinary("SepRestartCarol");
        var dave = await Ordinary("SepRestartDave");
        Assert.Equal(originalExpiry, Find("Tagged Province")!.TraitorTag!.ExpiresAtUnixSeconds);
        Assert.Null(Find("Inherited Town")!.TraitorTag);
        Assert.NotNull(Find("Friendly Province")!.SeparationApproval);
        int start = carol.Client.ChatLines().Count();
        await carol.Say("/faction info \"Inherited Town\"");
        Assert.Contains(carol.Client.ChatLines().Skip(start), s => s.Contains("Inherited from Tagged Province"));
        await ConfirmSeparation(dave, "Friendly Province", false);
        Assert.Null(Find("Friendly Province")!.TraitorTag);
        AssertClientGroup(bob, "Tagged Province", EnumPlayerGroupMemberShip.Owner);
        AssertClientGroup(carol, "Tagged Province", EnumPlayerGroupMemberShip.Member);
        var admin = await World.JoinPlayer("SepRestartAdmin");
        await admin.Say("/faction cleartraitor \"Tagged Province\"");
        Assert.Null(Find("Tagged Province")!.TraitorTag);
        NoEngineErrors();
    }
}
