using System.Text.Json;
using Atlas.Api;
using Atlas.XUnit;
using FactionFramework;
using Vintagestory.API.Common;
using Xunit;
namespace SchreisSimpleFactionFramework.Tests;

public abstract class DiplomacyScenarioBase : StabilityScenarioBase
{
    protected FactionFrameworkModSystem Mod => World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    protected FactionService Factions => Mod.Factions!;
    protected FactionWorldData Data => Factions.InfluenceSnapshot();
    protected static Caller As(ITestPlayer p) => new() { Player = p.Player, Type = EnumCallerType.Player };
    protected static void Good(FactionOperationResult r) => Assert.True(r.Succeeded, r.Message);
    protected DiplomaticStatus Status(string a, string b) => Data.Diplomacy.Between(Data.Factions, Find(a)!.Id, Find(b)!.Id);
    protected async Task<string> Reply(ITestPlayer p, string command)
    {
        int count = p.Client.ChatLines().Count(); await p.Say(command);
        string result = string.Join("\n", p.Client.ChatLines().Skip(count));
        VtmlParser.Tokenize(World.Api.Logger, result); return result;
    }
    protected async Task Alliance(ITestPlayer a, string first, ITestPlayer b, string second)
    {
        Assert.Contains("proposal created", await Reply(a, $"/faction diplomacy \"{first}\" alliance propose \"{second}\""));
        Assert.Equal(DiplomaticStatus.Neutral, Status(first, second));
        string id = Data.Diplomacy.Proposals.Last().Id;
        Assert.Contains("Alliance established", await Reply(b, $"/faction diplomacy \"{second}\" alliance accept {id}"));
        Assert.Equal(DiplomaticStatus.Allied, Status(first, second));
    }
    protected void Seed(Action<FactionWorldData> edit)
    {
        var data = Data; edit(data); World.Api.WorldManager.SaveGame.StoreData("schreissimplefactions:factiondata", JsonSerializer.SerializeToUtf8Bytes(data));
        Factions.Load(); Assert.True(Factions.IsLoaded, Factions.LoadError);
    }
}

[AtlasDataFiles("Fixtures/ModConfig", TargetPath = "ModConfig")]
public sealed class DiplomacyScenarios : DiplomacyScenarioBase
{
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task RootConsentInheritanceAndAllTransitionsUseRealCommands()
    {
        var a = await Ordinary("DipA"); var b = await Ordinary("DipB"); var stranger = await Ordinary("DipStranger");
        await Found(a, "province", "Alpha Root"); await Found(a, "town", "Alpha Child", "Alpha Root");
        await Found(b, "province", "Beta Root"); await Found(b, "town", "Beta Child", "Beta Root");
        Assert.Contains("Only", await Reply(stranger, "/faction diplomacy \"Alpha Root\" hostility \"Beta Root\""));
        Assert.Contains("topmost", await Reply(a, "/faction diplomacy \"Alpha Child\" hostility \"Beta Root\""));
        Assert.Contains("topmost", await Reply(a, "/faction diplomacy \"Alpha Root\" hostility \"Beta Child\""));
        await Alliance(a, "Alpha Root", b, "Beta Root");
        Assert.Equal(DiplomaticStatus.Allied, Status("Alpha Child", "Beta Child"));
        Assert.Contains("Governing faction: Alpha Root", await Reply(stranger, "/faction diplomacy \"Alpha Child\" info \"Beta Child\""));
        Assert.Contains("Hostility established", await Reply(a, "/faction diplomacy \"Alpha Root\" hostility \"Beta Root\""));
        Assert.Equal(DiplomaticStatus.Hostile, Status("Beta Child", "Alpha Child"));
        Assert.Contains("peace first", await Reply(b, "/faction diplomacy \"Beta Root\" alliance propose \"Alpha Root\""));
        await a.Say("/faction diplomacy \"Alpha Root\" peace propose \"Beta Root\"");
        string peace = Data.Diplomacy.Proposals.Last().Id;
        Assert.Contains("recipient", await Reply(a, "/faction diplomacy \"Alpha Root\" peace accept " + peace));
        await b.Say("/faction diplomacy \"Beta Root\" peace accept " + peace);
        Assert.Equal(DiplomaticStatus.Neutral, Status("Alpha Child", "Beta Child"));
        await Alliance(a, "Alpha Root", b, "Beta Root");
        await b.Say("/faction diplomacy \"Beta Root\" alliance end \"Alpha Root\"");
        Assert.Equal(DiplomaticStatus.Neutral, Status("Alpha Root", "Beta Root"));
        Assert.All(Data.Diplomacy.Relationships, r => Assert.NotNull(r.EndedUtc));
        var audit = Directory.EnumerateFiles(World.Api.GetOrCreateDataPath("FactionFrameworkAudit"), "audit-*.jsonl", SearchOption.AllDirectories).SelectMany(File.ReadLines).Select(s => JsonSerializer.Deserialize<FactionAuditEntry>(s)!);
        Assert.Contains(audit, e => e.DiplomacyChanges.Any(c => c.Kind == "relationship") && e.AffectedFactionIds.Contains(Find("Alpha Child")!.Id));
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task ProposalsExpireWithdrawRejectAndInvalidateOnLeadershipChanges()
    {
        var a = await Ordinary("DipPropA"); var b = await Ordinary("DipPropB"); var next = await Ordinary("DipPropNext");
        await Found(a, "town", "Alpha"); await Found(b, "town", "Beta");
        await a.Say("/faction diplomacy Alpha alliance propose Beta");
        var first = Data.Diplomacy.Proposals.Single(); Assert.Equal(604800, first.ExpiresUtc - first.CreatedUtc);
        Assert.Contains(first.Id, await Reply(b, "/faction diplomacy Beta proposals"));
        Assert.Contains("already exists", await Reply(b, "/faction diplomacy Beta alliance propose Alpha"));
        await a.Say("/faction diplomacy Alpha withdraw " + first.Id); Assert.Equal("withdrawn", Data.Diplomacy.Proposals.Single().State);
        await a.Say("/faction diplomacy Alpha alliance propose Beta"); var second = Data.Diplomacy.Proposals.Last();
        await b.Say("/faction diplomacy Beta reject " + second.Id); Assert.Equal("rejected", Data.Diplomacy.Proposals.Last().State);
        await a.Say("/faction diplomacy Alpha alliance propose Beta");
        Seed(d => { var p = d.Diplomacy.Proposals.Last(); p.CreatedUtc -= 604801; p.ExpiresUtc -= 604801; });
        Assert.Contains("No current", await Reply(b, "/faction diplomacy Beta alliance accept " + Data.Diplomacy.Proposals.Last().Id));
        await a.Say("/faction diplomacy Alpha alliance propose Beta"); var third = Data.Diplomacy.Proposals.Last();
        await Join(b, next, "Beta"); await b.Say("/faction nominateleader DipPropNext Beta"); await next.Say("/faction acceptleader Beta");
        Assert.Equal("cancelled", Data.Diplomacy.Proposals.Single(p => p.Id == third.Id).State);
        Assert.Equal(DiplomaticStatus.Neutral, Status("Alpha", "Beta"));
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task JoiningCannotEraseHostilityButMayPreserveItThroughTheNewRoot()
    {
        var a = await Ordinary("DipJoinA"); var b = await Ordinary("DipJoinB"); var x = await Ordinary("DipJoinX");
        await Found(a, "town", "Alpha"); await Found(b, "province", "Beta"); await Found(x, "town", "Outside");
        await a.Say("/faction diplomacy Alpha hostility Outside");
        var rejected = Factions.ChangeParent(a.Player.PlayerUID, true, "Alpha", "Beta");
        Assert.False(rejected.Succeeded); Assert.Contains("mutual peace", rejected.Message); Assert.Null(Find("Alpha")!.ParentResidenceId);
        await b.Say("/faction diplomacy Beta hostility Outside");
        Good(Factions.ChangeParent(a.Player.PlayerUID, true, "Alpha", "Beta"));
        Assert.Equal(DiplomaticStatus.Hostile, Status("Alpha", "Outside"));
        Assert.Equal(Find("Beta")!.Id, Find("Alpha")!.ParentResidenceId);
        Assert.Single(Data.Diplomacy.Relationships, r => r.EndedUtc == null);
        NoEngineErrors();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task SecessionAndHostingAreAtomicAndRequireRootConsent()
    {
        var p = await Ordinary("DipSecParent"); var child = await Ordinary("DipSecChild"); var host = await Ordinary("DipSecHost"); var admin = await World.JoinPlayer("DipSecAdmin");
        await admin.Say("/factiontype create hamlet"); await admin.Say("/factiontype requirement set hamlet game:gear-rusty 1 consume"); await admin.Say("/factiontype set hamlet AllowedParentTypeIds town");
        await Found(p, "province", "Parent"); await p.Say("/faction approvechild DipSecChild hamlet Parent"); await Found(child, "hamlet", "Child", "Parent");
        await Found(host, "province", "Host"); await Found(host, "town", "HostChild", "Host");
        Good(Factions.ConfigureSeparation(admin.Player, ["true", "168", "false", "true", "true"]));
        await ConfirmSeparation(child, "Child");
        Assert.Equal(DiplomaticStatus.Hostile, Status("Child", "Parent")); Assert.NotNull(Find("Child")!.TraitorTag);
        var rejected = Factions.ChangeParent(child.Player.PlayerUID, true, "Child", "HostChild");
        Assert.False(rejected.Succeeded); Assert.Contains("hosting approval", rejected.Message);
        Assert.Null(Find("Child")!.ParentResidenceId); Assert.Equal(DiplomaticStatus.Neutral, Status("Host", "Parent"));
        Assert.Contains("topmost", await Reply(host, "/faction diplomacy HostChild hosting approve Child HostChild"));
        Assert.Contains("Hosting approval recorded", await Reply(host, "/faction diplomacy Host hosting approve Child HostChild"));
        string approvalId = Data.Diplomacy.HostingApprovals.Single().Id;
        string approvalAlias = RecordAlias.Format(RecordAlias.HostingApproval, approvalId);
        var proposals = await Reply(host, "/faction diplomacy Host proposals");
        Assert.Contains(approvalId, proposals);
        Assert.Contains(approvalAlias, proposals);
        Assert.Contains("topmost", await Reply(host, "/faction diplomacy HostChild hosting revoke " + approvalAlias));
        Assert.Contains("Hosting approval revoked", await Reply(host, "/faction diplomacy Host hosting revoke " + approvalAlias));
        Assert.Contains("No pending", await Reply(host, "/faction diplomacy Host hosting revoke " + approvalAlias));
        Assert.False(Factions.ChangeParent(child.Player.PlayerUID, true, "Child", "HostChild").Succeeded);
        await host.Say("/faction diplomacy Host hosting approve Child HostChild");
        NoEngineErrors();
        bool rejectedSave = false;
        using (new RegisterWriteFault((key, bytes) =>
        {
            if (rejectedSave || key != "schreissimplefactions:factiondata") return;
            var saved = JsonSerializer.Deserialize<FactionWorldData>(bytes)!;
            if (saved.Factions.Single(f => f.Name == "Child").ParentResidenceId == null) return;
            rejectedSave = true; throw new IOException("Injected hosting admission rejection");
        }, (_, _) => { }))
            Assert.False(Factions.ChangeParent(child.Player.PlayerUID, true, "Child", "HostChild").Succeeded);
        Assert.True(rejectedSave); Assert.Null(Find("Child")!.ParentResidenceId);
        Assert.Equal(DiplomaticStatus.Neutral, Status("Host", "Parent"));
        Assert.Equal("pending", Data.Diplomacy.HostingApprovals.Last().State);
        Good(Factions.ChangeParent(child.Player.PlayerUID, true, "Child", "HostChild"));
        Assert.Equal(DiplomaticStatus.Hostile, Status("Host", "Parent")); Assert.Equal(DiplomaticStatus.Hostile, Status("Child", "Parent"));
        Assert.Equal("consumed", Data.Diplomacy.HostingApprovals.Last().State);
        Assert.NotNull(Find("Child")!.TraitorTag); Assert.Null(Find("Host")!.TraitorTag);
        // The injected storage rejection above is expected to be logged.
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task LeavingTaggedParentIsExemptAndFriendlySeparationNeverCreatesHostility()
    {
        var p = await Ordinary("DipTagParent"); var c = await Ordinary("DipTagChild"); var x = await Ordinary("DipTagX"); var admin = await World.JoinPlayer("DipTagAdmin");
        await Found(p, "province", "Parent"); await Found(x, "town", "Outside"); await p.Say("/faction approvechild DipTagChild town Parent"); await Found(c, "town", "ChildTown", "Parent");
        Good(Factions.ConfigureSeparation(admin.Player, ["true", "168", "false", "true", "true"]));
        Seed(d => d.Factions.Single(f => f.Name == "Parent").TraitorTag = new() { BetrayedFactionId = Find("Outside")!.Id, AppliedAtUnixSeconds = FactionAdmissions.Now - 60, ExpiresAtUnixSeconds = FactionAdmissions.Now + 3600 });
        await ConfirmSeparation(c, "ChildTown"); Assert.Null(Find("ChildTown")!.TraitorTag); Assert.Equal(DiplomaticStatus.Neutral, Status("ChildTown", "Parent"));
        Good(Factions.ChangeParent(c.Player.PlayerUID, true, "ChildTown", "Parent"));
        await p.Say("/faction approveseparation ChildTown"); await ConfirmSeparation(c, "ChildTown", false);
        Assert.Equal(DiplomaticStatus.Neutral, Status("ChildTown", "Parent")); NoEngineErrors();
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task RejectedDiplomacySavePreservesRelationshipAndPendingConsentForRetry()
    {
        var a = await Ordinary("DipSaveA"); var b = await Ordinary("DipSaveB"); await Found(a, "town", "Alpha"); await Found(b, "town", "Beta");
        await a.Say("/faction diplomacy Alpha alliance propose Beta"); string id = Data.Diplomacy.Proposals.Single().Id;
        bool rejected = false;
        using (new RegisterWriteFault((key, bytes) =>
        {
            if (rejected || key != "schreissimplefactions:factiondata") return;
            var d = JsonSerializer.Deserialize<FactionWorldData>(bytes)!; if (d.Diplomacy.Relationships.Count == 0) return;
            rejected = true; throw new IOException("Injected diplomacy write rejection");
        }, (_, _) => { }))
            Assert.False(Factions.DiplomacyCommand(As(b), "Beta", ["alliance", "accept", id]).Succeeded);
        Assert.True(rejected); Assert.Equal("pending", Data.Diplomacy.Proposals.Single().State); Assert.Equal(DiplomaticStatus.Neutral, Status("Alpha", "Beta"));
        Good(Factions.DiplomacyCommand(As(b), "Beta", ["alliance", "accept", id])); Assert.Equal(DiplomaticStatus.Allied, Status("Alpha", "Beta"));
    }
    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task MarkedDiplomacyMissingFromSavedRegisterFailsClosedAndPreservesBytes()
    {
        var a = await Ordinary("DipLostA"); var b = await Ordinary("DipLostB"); await Found(a, "town", "Alpha"); await Found(b, "town", "Beta");
        await Alliance(a, "Alpha", b, "Beta");
        const string key = "schreissimplefactions:factiondata";
        byte[] original = World.Api.WorldManager.SaveGame.GetData(key);
        var node = System.Text.Json.Nodes.JsonNode.Parse(original)!; node.AsObject().Remove("Diplomacy");
        byte[] broken = JsonSerializer.SerializeToUtf8Bytes(node); World.Api.WorldManager.SaveGame.StoreData(key, broken);
        Factions.Load();
        Assert.False(Factions.IsLoaded);
        // Release schema 1 rejects the missing required property during deserialization.
        Assert.Contains("Diplomacy", Factions.LoadError);
        Assert.Equal(broken, World.Api.WorldManager.SaveGame.GetData(key));
        World.Api.WorldManager.SaveGame.StoreData(key, original); Factions.Load(); Assert.True(Factions.IsLoaded, Factions.LoadError);
        Assert.Equal(DiplomaticStatus.Allied, Status("Alpha", "Beta"));
    }}
