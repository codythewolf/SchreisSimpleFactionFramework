using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class AdmissionRestartSeed : IDisposable
{
    private static string AssemblyDirectory => Path.GetDirectoryName(typeof(AdmissionRestartSeed).Assembly.Location)!;
    public static string PathName { get; } = Path.Combine(AssemblyDirectory, "AdmissionRestartSeeds");
    public AdmissionRestartSeed()
    {
        Directory.CreateDirectory(PathName); Clear();
        Directory.CreateDirectory(Path.Combine(PathName, "ModConfig"));
        FixtureConfiguration.CopyDefaults(Path.Combine(AssemblyDirectory, "Fixtures", "ModConfig", "factionframework.json"), Path.Combine(PathName, "ModConfig", "factionframework.json"));
    }
    public void Dispose() => Clear();
    private static void Clear()
    {
        string root = Path.GetFullPath(PathName);
        if (!root.StartsWith(Path.GetFullPath(AssemblyDirectory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unexpected admission test seed path.");
        foreach (string file in Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories)) File.Delete(file);
    }
}

[AtlasDataFiles("AdmissionRestartSeeds")]
[TestCaseOrderer("SchreisSimpleFactionFramework.Tests.RestartStageOrderer", "SchreisSimpleFactionFramework.Tests")]
public sealed class AdmissionRestartScenarios : StabilityScenarioBase, IClassFixture<AdmissionRestartSeed>
{
    private static string applicantUid = "", applicationId = "", kickedUid = "", blockedUid = "";
    private static long applicationExpiry, kickExpiry;
    private FactionFrameworkModSystem Mod => World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();

    [AtlasScenario(TimeoutMs = 180000)]
    public async Task S01_SavePendingApplicationExplicitBlockAndKickRestriction()
    {
        var owner = await Ordinary("AdmitRstOwner");
        var applicant = await Ordinary("AdmitRstApply");
        var kicked = await Ordinary("AdmitRstKick");
        var blocked = await Ordinary("AdmitRstBlock");
        applicantUid = applicant.Player.PlayerUID; kickedUid = kicked.Player.PlayerUID; blockedUid = blocked.Player.PlayerUID;
        await Found(owner, "town", "Restart Admission");
        await owner.Say("/faction rank \"Restart Admission\" entry initiate");
        await Join(owner, kicked, "Restart Admission");
        await owner.Say("/faction kick AdmitRstKick \"Restart Admission\"");
        await owner.Say("/faction block \"Restart Admission\" AdmitRstBlock \"Saved manual restriction\"");
        await owner.Say("/faction admission \"Restart Admission\" mode application");
        await owner.Say("/faction admission \"Restart Admission\" applicationlifetime 20");
        await applicant.Say("/faction apply \"Restart Admission\"");
        var request = Assert.Single(Find("Restart Admission")!.Applications);
        applicationId = request.Id; applicationExpiry = request.ExpiresAtUnixSeconds;
        kickExpiry = Find("Restart Admission")!.AdmissionBlocks.Single(b => b.Kind == "kick").ExpiresAtUnixSeconds!.Value;
        await owner.Say("/faction admission \"Restart Admission\" applicationlifetime 40");
        await owner.Say("/faction admission \"Restart Admission\" kickblock 5");
        await owner.Say("/faction rank \"Restart Admission\" permission officer manageApplications true");
        var admin = await World.JoinPlayer("AdmitRstAdmin");
        await admin.Say("/factiontype set town AdmissionMode open");
        await admin.Say("/factiontype set town ApplicationLifetimeMinutes 15");
        await admin.Say("/factiontype set town KickBlockMinutes 2");
        Assert.Equal(FactionAdmissionMode.Application, Find("Restart Admission")!.Admission.Mode);
        await Disconnect(owner, applicant, kicked, blocked, admin); await FlushNativeFiles();
        foreach (string part in new[] { "ModConfig", "Playerdata", "FactionFrameworkCurrency", "FactionFrameworkAudit" })
        {
            string source = World.Api.GetOrCreateDataPath(part);
            foreach (string file in Directory.EnumerateFiles(source, "*.json", SearchOption.AllDirectories))
            {
                string target = Path.Combine(AdmissionRestartSeed.PathName, part, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target, true);
            }
        }
        NoEngineErrors();
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 180000)]
    public async Task S02_RestartRetainsExpiryDefaultsAndSupportsOfflineApproval()
    {
        var faction = Find("Restart Admission")!;
        Assert.NotNull(faction);
        Assert.Equal(FactionAdmissionMode.Application, faction.Admission.Mode);
        Assert.Equal(40, faction.Admission.ApplicationLifetimeMinutes); Assert.Equal(5, faction.Admission.KickBlockMinutes);
        var request = Assert.Single(faction.Applications);
        Assert.Equal(applicationId, request.Id); Assert.Equal(applicationExpiry, request.ExpiresAtUnixSeconds);
        Assert.True(request.Pending(FactionAdmissions.Now));
        Assert.True(FactionAdmissions.Blocked(faction, blockedUid, FactionAdmissions.Now));
        Assert.Equal(kickExpiry, faction.AdmissionBlocks.Single(b => b.Kind == "kick").ExpiresAtUnixSeconds);
        Assert.True(FactionAdmissions.Blocked(faction, kickedUid, FactionAdmissions.Now));
        Assert.Contains(FactionPermission.ApproveApplications, FactionRanks.Required(faction, FactionRankKind.Officer).Permissions);
        var owner = await Ordinary("AdmitRstOwner");
        var kicked = await Ordinary("AdmitRstKick");
        Assert.False(Mod.Factions!.ApplyForMembership(kicked.Player, faction.Name).Succeeded);
        var result = Mod.Factions!.ApplicationCommand(owner.Player, faction.Name, ["approve", applicationId]);
        Assert.True(result.Succeeded, result.Message);
        Assert.Equal("accepted", Assert.Single(Find(faction.Name)!.Applications).State);
        Assert.Contains(applicantUid, Find(faction.Name)!.MemberUids);
        var applicant = await Ordinary("AdmitRstApply");
        Assert.Equal(applicantUid, applicant.Player.PlayerUID);
        Assert.Equal("initiate", FactionRanks.Rank(Find(faction.Name)!, applicantUid).Id);
        Assert.Null(applicant.Player.GetGroup(Group(faction.Name)));
        var founder = await Ordinary("AdmitRstNew");
        await Found(founder, "town", "New Default Town");
        var founded = Find("New Default Town")!;
        Assert.Equal(FactionAdmissionMode.Open, founded.Admission.Mode);
        Assert.Equal(15, founded.Admission.ApplicationLifetimeMinutes); Assert.Equal(2, founded.Admission.KickBlockMinutes);
        NoEngineErrors();
    }
}
