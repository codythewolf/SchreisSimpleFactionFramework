using System.Reflection;
using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.EconomyJournal;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.Common;
using Vintagestory.Server;
using Xunit;

namespace EconomyJournalPrototype;

[Trait("Category", "PackagedJournalStartup")]
[AtlasAllowBootDiagnostic("^\\[FactionFramework\\] Journal startup refused: " + JournalStartupFailureProbe.Failure + "$", Level = "Error")]
[TestCaseOrderer("EconomyJournalPrototype.StageOrderer", "EconomyJournal.Prototype.Tests")]
public sealed class PackagedJournalStartupFailureScenarios(JournalStartupFailureProbe probe)
    : AtlasScenarioBase, IClassFixture<JournalStartupFailureProbe>
{
    private static readonly string[] FrameworkCommands =
    ["parcel", "factionsync", "factiontype", "ftype", "factiontag", "faction", "currency", "ledger", "coffer"];

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public void S01_ArmFailureForTheNextWorld()
    {
        Assert.True(World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>().ServerApi?.IsReady);
        Assert.DoesNotContain(World.Api.ChatCommands, entry => entry.Key is "factiongroupdebug" or "fgd" or "fgdebug");
        Assert.Equal("recovermembership", World.Api.ChatCommands.Get("faction")["recovermembership"].Name);
        var methods = typeof(ModCommandHandlers).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.DoesNotContain(methods, method => method.Name is "OnFailNextCreation" or "OnArmAdminRemovalFailure"
            or "OnFailRemovalCompletion" or "OnArmMembershipRestoreFailure");
        probe.Arm();
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S02_LateJournalFailureRemovesCommandsAndSaveListeners()
    {
        var api = World.Api;
        var mod = api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
        Assert.Equal(JournalStartupFailureProbe.Failure, mod.JournalStartupError);
        Assert.Same(api.World, probe.FailedWorld);
        Assert.Null(mod.StartupJournal);
        Assert.Null(mod.Economy);
        Assert.Null(mod.Parcels);
        Assert.False(mod.ServerApi?.IsReady);
        Assert.False(mod.FactionDataApi?.IsReady);
        Assert.Null(CofferBackends.Find(api.World));

        var remaining = JournalStartupFailureProbe.Commands(api);
        foreach (string name in FrameworkCommands)
        {
            Assert.Contains(name, probe.CommandsAtFailure);
            Assert.DoesNotContain(name, remaining.Keys);
        }
        foreach (var (key, command) in probe.OriginalCommands)
            Assert.Same(command, remaining[key]);
        Assert.False((await World.ExecuteCommand("/ledger info me")).Ok);
        Assert.True((await World.ExecuteCommand("/atlasstartupalias")).Ok);

        Assert.Contains(probe.SaveAtFailure, d => d.Target is JournalRuntime && d.Method.Name == "BeforeSave");
        Assert.Contains(probe.SaveAtFailure, d => d.Target is WorldSaveJournalStore && d.Method.Name == "Flush");
        Assert.Contains(probe.SaveAtFailure, d => d.Target is ParcelService && d.Method.Name == nameof(ParcelService.Save));
        Assert.Contains(probe.SaveAtFailure, d => d.Target is FactionFrameworkModSystem && d.Method.Name == "SaveWithReconciliation");
        var remainingSaves = JournalStartupFailureProbe.SaveListeners(api);
        foreach (var added in probe.SaveAtFailure.Except(probe.OriginalSaveListeners))
            Assert.DoesNotContain(added, remainingSaves);
        foreach (var original in probe.OriginalSaveListeners)
            Assert.Contains(original, remainingSaves);
        Assert.DoesNotContain(JournalStartupFailureProbe.ShutdownListeners(api), d => d.Method.Name == "SaveJournalWorld");

        var native = JournalStartupFailureProbe.NativeHandlers(api);
        Assert.NotEqual(probe.OriginalHandlers.Group, probe.HandlersAtFailure.Group);
        Assert.NotEqual(probe.OriginalHandlers.Land, probe.HandlersAtFailure.Land);
        Assert.NotEqual(probe.OriginalHandlers.Time, probe.HandlersAtFailure.Time);
        Assert.Equal(probe.OriginalHandlers, native);

        var save = api.WorldManager.SaveGame;
        probe.WorldId = save.SavegameIdentifier;
        await World.SaveNow();
        Assert.Null(save.GetData(JournalPersistence.RootKey));
        Assert.Null(save.GetData(EconomyStartupSelection.JournalOwnerKey));
        Assert.Null(save.GetData(ParcelService.DataKey));
        Assert.Null(save.GetData(FactionService.FactionDataKey));
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public async Task S03_AfterRemovingTheFaultTheSameWorldStartsTheJournal()
    {
        Assert.Equal(probe.WorldId, World.Api.WorldManager.SaveGame.SavegameIdentifier);
        var mod = World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
        Assert.True(mod.StartupJournal?.IsReady, mod.JournalStartupError);
        Assert.Null(mod.Economy);
        Assert.True((await World.ExecuteCommand("/ledger help")).Ok);
        await World.SaveNow();
        var save = World.Api.WorldManager.SaveGame;
        var manifest = JournalPersistence.DecodeManifest(save.SavegameIdentifier, save.GetData(JournalPersistence.RootKey));
        var factions = JsonSerializer.Deserialize<FactionWorldData>(save.GetData(FactionService.FactionDataKey))!;
        var parcels = JsonSerializer.Deserialize<ParcelWorldData>(save.GetData(ParcelService.DataKey))!;
        Assert.Equal("ssff-release", manifest.Format);
        Assert.Equal("ssff-release", factions.Format);
        Assert.Equal("ssff-release", parcels.Format);
        Assert.Equal(1, manifest.Schema);
        Assert.Equal(1, factions.SchemaVersion);
        Assert.Equal(1, factions.Influence.SchemaVersion);
        Assert.Equal(1, parcels.SchemaVersion);
    }
}

public sealed class JournalStartupFailureProbe : IDisposable
{
    internal const string Failure = "Atlas injected late journal startup failure";
    private static JournalStartupFailureProbe? armed;
    private readonly Harmony harmony = new("ssff.atlas.journal-startup-cleanup");
    private static readonly FieldInfo ApiField = AccessTools.Field(typeof(FactionFrameworkModSystem), "serverApi");
    private static readonly FieldInfo EventManager = AccessTools.Field(typeof(ServerMain), "ModEventManager");
    private static readonly FieldInfo SaveEvent = AccessTools.Field(typeof(ServerEventManager), "OnGameWorldBeingSaved");
    private static readonly FieldInfo PhaseEvents = AccessTools.Field(typeof(ServerEventManager), "serverRunPhaseDelegates");
    private static readonly FieldInfo Precondition = AccessTools.Field(typeof(ChatCommandImpl), "_precond");
    private static readonly FieldInfo Handler = AccessTools.Field(typeof(ChatCommandImpl), "handler");
    private ICoreServerAPI? starting;
    internal IServerWorldAccessor? FailedWorld;
    internal string WorldId = "";
    internal Dictionary<string, IChatCommand> OriginalCommands = null!;
    internal string[] CommandsAtFailure = null!;
    internal Delegate[] OriginalSaveListeners = null!, SaveAtFailure = null!;
    internal (Delegate? Group, Delegate? Land, Delegate? Time) OriginalHandlers, HandlersAtFailure;

    internal void Arm()
    {
        harmony.Patch(AccessTools.Method(typeof(FactionFrameworkModSystem), "StartJournalWorld"),
            prefix: new(typeof(JournalStartupFailureProbe), nameof(CaptureOriginal)));
        harmony.Patch(AccessTools.Method(typeof(InfluenceMaintenanceService), nameof(InfluenceMaintenanceService.Start), [typeof(bool)]),
            postfix: new(typeof(JournalStartupFailureProbe), nameof(RejectAfterRegistration)));
        armed = this;
    }

    private static void CaptureOriginal(FactionFrameworkModSystem __instance)
    {
        if (armed is not { } probe) return;
        var api = (ICoreServerAPI)ApiField.GetValue(__instance)!;
        probe.starting = api;
        api.ChatCommands.Create("atlasstartupcheck").WithAlias("atlasstartupalias")
            .WithDescription("Atlas startup fixture").RequiresPrivilege(Privilege.controlserver)
            .HandleWith(_ => TextCommandResult.Success("Unrelated command remains registered."));
        probe.OriginalCommands = Commands(api);
        probe.OriginalSaveListeners = SaveListeners(api);
        probe.OriginalHandlers = NativeHandlers(api);
    }

    private static void RejectAfterRegistration(bool registerRunGame)
    {
        if (registerRunGame || armed is not { starting: { } api } probe) return;
        armed = null;
        probe.starting = null;
        probe.FailedWorld = api.World;
        probe.CommandsAtFailure = Commands(api).Keys.ToArray();
        probe.SaveAtFailure = SaveListeners(api);
        probe.HandlersAtFailure = NativeHandlers(api);
        throw new InvalidOperationException(Failure);
    }

    internal static Dictionary<string, IChatCommand> Commands(ICoreServerAPI api) =>
        api.ChatCommands.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);

    internal static Delegate[] SaveListeners(ICoreServerAPI api) =>
        (SaveEvent.GetValue(EventManager.GetValue(api.World)) as Delegate)?.GetInvocationList() ?? [];

    internal static IReadOnlyList<Action> ShutdownListeners(ICoreServerAPI api) =>
        ((Dictionary<EnumServerRunPhase, List<Action>>)PhaseEvents.GetValue(EventManager.GetValue(api.World))!)
        .GetValueOrDefault(EnumServerRunPhase.Shutdown) ?? [];

    internal static (Delegate? Group, Delegate? Land, Delegate? Time) NativeHandlers(ICoreServerAPI api) =>
        (Read(Precondition, api, "group", "join"), Read(Precondition, api, "land", "free"), Read(Handler, api, "time", "set"));

    private static Delegate? Read(FieldInfo field, ICoreServerAPI api, string root, string child) =>
        field.GetValue(api.ChatCommands.Get(root).Subcommands.Single(command => command.Name == child)) as Delegate;

    public void Dispose()
    {
        if (ReferenceEquals(armed, this)) armed = null;
        harmony.UnpatchAll(harmony.Id);
    }
}
