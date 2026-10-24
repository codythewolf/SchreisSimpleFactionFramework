using Atlas.Api;
using Atlas.XUnit;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
public sealed class MultiplayerScenarios : AtlasScenarioBase
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task TwoPlayersConnectAndReceiveFactionCommandReplies()
    {
        var alice = await World.JoinPlayer("FactionAlice");
        var bob = await World.JoinPlayer("FactionBob");
        Assert.True(alice.IsConnected);
        Assert.True(bob.IsConnected);
        Assert.NotEqual(alice.Player.PlayerUID, bob.Player.PlayerUID);
        Assert.Equal(EnumClientState.Playing, alice.Player.ConnectionState);
        Assert.Equal(EnumClientState.Playing, bob.Player.ConnectionState);
        await alice.Say("/faction list");
        await bob.Say("/faction list");
        Assert.Contains(alice.Client.ChatLines(), line => line.Contains("No factions have been founded", StringComparison.Ordinal));
        Assert.Contains(bob.Client.ChatLines(), line => line.Contains("No factions have been founded", StringComparison.Ordinal));
        Assert.DoesNotContain(World.BootDiagnostics, entry => entry.Level is EnumLogType.Error or EnumLogType.Fatal);
    }
}
