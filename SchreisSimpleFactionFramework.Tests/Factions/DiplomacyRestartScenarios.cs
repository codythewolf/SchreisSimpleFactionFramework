using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;
namespace SchreisSimpleFactionFramework.Tests;

public sealed class DiplomacyRestartSeed : IDisposable
{
    private static string AssemblyDirectory => Path.GetDirectoryName(typeof(DiplomacyRestartSeed).Assembly.Location)!;
    public static string SeedPath => Path.Combine(AssemblyDirectory, "DiplomacyRestartSeeds");
    public DiplomacyRestartSeed()
    {
        Directory.CreateDirectory(SeedPath); Clear(); Directory.CreateDirectory(Path.Combine(SeedPath, "ModConfig"));
        FixtureConfiguration.CopyDefaults(Path.Combine(AssemblyDirectory, "Fixtures", "ModConfig", "factionframework.json"), Path.Combine(SeedPath, "ModConfig", "factionframework.json"));
    }
    public void Dispose() => Clear();
    private static void Clear()
    {
        if (!Path.GetFullPath(SeedPath).StartsWith(Path.GetFullPath(AssemblyDirectory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unexpected diplomacy test seed path.");
        foreach (var file in Directory.EnumerateFiles(SeedPath, "*.json", SearchOption.AllDirectories)) File.Delete(file);
    }
}

[AtlasDataFiles("DiplomacyRestartSeeds")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer", "SchreisSimpleFactionFramework.Tests")]
public sealed class DiplomacyRestartScenarios : DiplomacyScenarioBase, IClassFixture<DiplomacyRestartSeed>
{
    private static string peaceId = "", parcelId = "", visitorUid = "";
    private static long expiry;
    [AtlasScenario(TimeoutMs = 180000)]
    public async Task S01_SaveAllianceHostilityPendingPeaceAndEffectiveParcelAccess()
    {
        var a = await Ordinary("DipRestartA"); var b = await Ordinary("DipRestartB"); var c = await Ordinary("DipRestartC"); var admin = await World.JoinPlayer("DipRestartAdmin");
        await Found(a, "province", "Root Alpha"); await Found(a, "town", "Child Alpha", "Root Alpha");
        await Found(b, "province", "Root Beta"); await Found(b, "town", "Child Beta", "Root Beta"); await Found(c, "town", "Outside");
        await Alliance(a, "Root Alpha", b, "Root Beta");
        await a.Say("/faction diplomacy \"Root Alpha\" hostility Outside"); await a.Say("/faction diplomacy \"Root Alpha\" peace propose Outside");
        var proposal = Data.Diplomacy.Proposals.Last(); peaceId = proposal.Id; expiry = proposal.ExpiresUtc; visitorUid = b.Player.PlayerUID;
        Good(Factions.ConfigureSeparation(admin.Player, ["true", "168", "false", "true", "true"]));
        var server = new Caller { Type = EnumCallerType.Console, CallerPrivileges = [Privilege.controlserver] };
        Good(Mod.Wilderness!.Configure(server, ["free"])); Good(Mod.Wilderness.Configure(server, ["enable", "true"]));
        var spawn = World.Api.World.DefaultSpawnPosition; a.Player.Entity.Pos.X = (int)spawn.X + 40; a.Player.Entity.Pos.Z = (int)spawn.Z + 40; a.Player.Entity.Pos.Y = 12;
        var created = Mod.Wilderness.Claim(As(a), ["new", "Diplomatic Parcel", "faction", "Root Alpha"]); Good(created);
        parcelId = created.Message.Split("(ID=")[1].Split(')')[0];
        Good(Mod.Wilderness.Claim(As(a), ["start"])); a.Player.Entity.Pos.X += 1; a.Player.Entity.Pos.Z += 1;
        Good(Mod.Wilderness.Claim(As(a), ["end"])); Good(Mod.Wilderness.Claim(As(a), ["add"]));
        var preview = Mod.Wilderness.Claim(As(a), ["preview"]); Good(preview);
        string token = preview.Message.Split('\n').Single(line => line.StartsWith("/parcel claim confirm ", StringComparison.Ordinal)).Split(' ')[^1];
        Good(Mod.Wilderness.Claim(As(a), ["confirm", token]));
        Good(Mod.Parcels!.ParcelRulesCommand(As(a), parcelId, ["set", "visitors", "diplomacy", "ally", "use"]));
        Assert.Equal(ParcelInteractionScope.Use, Mod.Parcels.Find(parcelId).NativeInteractionAccess[visitorUid]);
        await Disconnect(a, b, c, admin); await FlushNativeFiles();
        foreach (string part in new[] { "ModConfig", "Playerdata", "FactionFrameworkCurrency", "FactionFrameworkAudit" })
        {
            string source = World.Api.GetOrCreateDataPath(part);
            foreach (string file in Directory.EnumerateFiles(source, "*.json", SearchOption.AllDirectories))
            {
                string target = Path.Combine(DiplomacyRestartSeed.SeedPath, part, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target, true);
            }
        }
        NoEngineErrors();
    }
    [AtlasScenario(RestartWorld = true, TimeoutMs = 180000)]
    public async Task S02_RestartPreservesDiplomacyDeadlinesAndLiveAccessThenAcceptsPeace()
    {
        Assert.False(string.IsNullOrEmpty(peaceId), "Run the complete restart class in order.");
        Assert.Equal(DiplomaticStatus.Allied, Status("Child Alpha", "Child Beta")); Assert.Equal(DiplomaticStatus.Hostile, Status("Child Alpha", "Outside"));
        var proposal = Data.Diplomacy.Proposals.Single(p => p.Id == peaceId); Assert.Equal(expiry, proposal.ExpiresUtc); Assert.Equal("pending", proposal.State);
        Assert.Equal(ParcelInteractionScope.Use, Mod.Parcels!.Find(parcelId).NativeInteractionAccess[visitorUid]);
        var a = await Ordinary("DipRestartA"); var b = await Ordinary("DipRestartB"); var c = await Ordinary("DipRestartC"); var admin = await World.JoinPlayer("DipRestartAdmin");
        var policy = World.Api.LoadModConfig<FactionSeparationSettings>("factionframework-separation.json"); Assert.True(policy.HostilityOnSecession); Assert.True(policy.HostilityForHostingTraitors);
        Assert.Contains(peaceId, await Reply(c, "/faction diplomacy Outside proposals"));
        Assert.Contains("Peace accepted", await Reply(c, "/faction diplomacy Outside peace accept " + peaceId));
        Assert.Equal(DiplomaticStatus.Neutral, Status("Child Alpha", "Outside"));
        await b.Say("/faction diplomacy \"Root Beta\" alliance end \"Root Alpha\"");
        Assert.DoesNotContain(visitorUid, Mod.Parcels.Find(parcelId).NativeInteractionAccess.Keys);
        NoEngineErrors();
    }
}
