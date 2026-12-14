using System.Reflection;
using System.Text.Json;
using Atlas.XUnit;
using FactionFramework;
using FactionFramework.Api;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.Server;
using Xunit;
using static EconomyJournalPrototype.JournalEconomyCommandScenarios;

namespace EconomyJournalPrototype;

public sealed class FactionCustomDataSeed
{
    internal static string DirectoryPath => Path.Combine(Path.GetDirectoryName(typeof(FactionCustomDataSeed).Assembly.Location)!, "FactionCustomDataSeeds");
    internal string Parent = "", Child = "", Future = "", Removed = "", Owner = "", Shared = "";
    internal long Revision;
    internal IFactionDataNamespace PreviousHandle = null!;
}

[AtlasDataFiles("FactionCustomDataSeeds")]
[TestCaseOrderer("EconomyJournalPrototype.StageOrderer", "EconomyJournal.Prototype.Tests")]
public sealed class PackagedFactionCustomDataScenarios(FactionCustomDataSeed seed) : AtlasScenarioBase, IClassFixture<FactionCustomDataSeed>
{
    private FactionFrameworkModSystem Framework => World.Api.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    private IFactionCustomDataApi Data => Assert.IsAssignableFrom<IFactionCustomDataApi>(Framework.FactionDataApi);
    private ModSystem SystemFor(string id) => World.Api.ModLoader.GetMod(id).Systems.Single();
    private IFactionDataNamespace Connect(ModSystem system, int version = 1, ModSystem? proposed = null)
        => (IFactionDataNamespace)system.GetType().GetMethod("Connect")!.Invoke(system, [Data, version, proposed])!;
    private static JsonElement Json<T>(T value) => JsonSerializer.SerializeToElement(value);
    private static FactionDataValue Success(FactionDataResult result)
    {
        Assert.Equal(FactionDataStatus.Success, result.Status);
        return Assert.IsType<FactionDataValue>(result.Entry);
    }

    [AtlasScenario(FreshWorld = true, TimeoutMs = 120000)]
    public async Task S01_OwnershipScopeKeyGrantsAndRevisionsAreEnforced()
    {
        Assert.True(Data.IsReady);
        Assert.Equal(1, Data.ApiVersion);
        var ownerSystem = SystemFor("ssffdataowner");
        var sharedSystem = SystemFor("ssffdatashared");
        Assert.Throws<ArgumentException>(() => Data.Register(new UnloadedSystem(), Data.ApiVersion));
        Assert.IsType<ArgumentException>(Assert.Throws<TargetInvocationException>(() => Connect(ownerSystem, 999)).InnerException);
        Assert.IsType<ArgumentException>(Assert.Throws<TargetInvocationException>(() => Connect(sharedSystem, proposed: ownerSystem)).InnerException);
        var owner = Connect(ownerSystem);
        var shared = Connect(sharedSystem);
        var outsider = Connect(SystemFor("ssffdataoutsider"));
        Assert.Equal(ownerSystem.Mod.Info.ModID, owner.ModId);
        Assert.Same(owner, Connect(ownerSystem));
        seed.Owner = owner.ModId;
        seed.Shared = shared.ModId;
        seed.PreviousHandle = owner;

        var leader = await World.JoinPlayer("CustomDataOwner");
        World.Api.Permissions.SetRole(leader.Player, "admin");
        var slot = leader.Player.InventoryManager.ActiveHotbarSlot;
        slot.Itemstack = new ItemStack(World.Api.World.GetItem(new AssetLocation("game:gear-rusty")), 10);
        slot.MarkDirty();
        await Say(leader, "/faction create region DataParent", "You founded");
        await Say(leader, "/faction createchild settlement DataChild DataParent", "You founded");
        seed.Parent = Framework.ServerApi!.FindFaction("DataParent")!.Id;
        seed.Child = Framework.ServerApi.FindFaction("DataChild")!.Id;

        FactionDataValue first;
        using (var document = JsonDocument.Parse("{\"standing\":4,\"detail\":\"owner-only-value\"}"))
            first = Success(owner.Write(seed.Parent, owner.ModId, "reputation", document.RootElement, null));
        Assert.Equal(4, first.Value.GetProperty("standing").GetInt32());
        await Task.Run(() => Assert.Equal(FactionDataStatus.Unavailable, owner.Read(seed.Parent, owner.ModId, "reputation").Status));
        Assert.Equal(FactionDataStatus.NotFound, owner.Read(seed.Parent, owner.ModId, "empty").Status);
        Success(owner.Write(seed.Parent, owner.ModId, "private", Json("never-share-this"), null));
        Success(outsider.Write(seed.Parent, outsider.ModId, "reputation", Json(99), null));
        Assert.Equal(FactionDataStatus.Denied, outsider.Read(seed.Parent, owner.ModId, "reputation").Status);
        Assert.Equal(99, Success(outsider.Read(seed.Parent, outsider.ModId, "reputation")).Value.GetInt32());
        Assert.DoesNotContain("never-share-this", JsonSerializer.Serialize(Framework.Factions!.GetFactions()));
        Assert.DoesNotContain("owner-only-value", JsonSerializer.Serialize(Framework.ServerApi.FindFaction(seed.Parent)));
        Assert.Equal(FactionDataStatus.InvalidData, owner.Write(seed.Parent, owner.ModId, "tooBig", Json(new string('x', 20_000)), null).Status);
        using var deeplyNested = JsonDocument.Parse(new string('[', 33) + "0" + new string(']', 33));
        Assert.Equal(FactionDataStatus.InvalidData, owner.Write(seed.Parent, owner.ModId, "tooDeep", deeplyNested.RootElement, null).Status);

        var sharedKeys = new[] { "reputation" };
        owner.SetGrant(shared.ModId, FactionDataAccess.Read, keys: sharedKeys);
        sharedKeys[0] = "private";
        Assert.Equal(first.Revision, Success(shared.Read(seed.Parent, owner.ModId, "reputation")).Revision);
        Assert.Equal(FactionDataStatus.Denied, shared.Read(seed.Parent, owner.ModId, "private").Status);
        Assert.Equal(FactionDataStatus.Denied, shared.Write(seed.Parent, owner.ModId, "reputation", Json(5), first.Revision).Status);

        owner.SetGrant(shared.ModId, FactionDataAccess.ReadWrite, seed.Parent, ["reputation"]);
        var changed = Success(shared.Write(seed.Parent, owner.ModId, "reputation", Json(5), first.Revision));
        Assert.Equal(FactionDataStatus.Conflict, owner.Write(seed.Parent, owner.ModId, "reputation", Json(6), first.Revision).Status);
        Assert.Equal(FactionDataStatus.Denied, shared.Delete(seed.Parent, owner.ModId, "reputation", changed.Revision).Status);
        Assert.Equal(FactionDataStatus.Denied, shared.Write(seed.Parent, owner.ModId, "private", Json(5), null).Status);
        Assert.Equal(FactionDataStatus.Denied, shared.Write(seed.Child, owner.ModId, "reputation", Json(5), null).Status);
        owner.RevokeGrant(shared.ModId, FactionDataAccess.ReadWrite, seed.Parent);
        Assert.Equal(5, Success(shared.Read(seed.Parent, owner.ModId, "reputation")).Value.GetInt32());
        Assert.Equal(FactionDataStatus.Denied, shared.Write(seed.Parent, owner.ModId, "reputation", Json(6), changed.Revision).Status);

        owner.SetGrant(shared.ModId, FactionDataAccess.ReadWrite, seed.Child);
        Success(shared.Write(seed.Child, owner.ModId, "newKey", Json(true), null));
        Assert.True(Success(shared.Read(seed.Child, owner.ModId, "newKey")).Value.GetBoolean());
        Assert.Equal(FactionDataStatus.Denied, shared.Read(seed.Parent, owner.ModId, "newKey").Status);
        owner.RevokeGrant(shared.ModId, FactionDataAccess.ReadWrite, seed.Child);
        var created = Success(owner.Write(seed.Child, owner.ModId, "temporary", Json(true), null));
        Assert.Equal(FactionDataStatus.Success, owner.Delete(seed.Child, owner.ModId, "temporary", created.Revision).Status);
        var recreated = Success(owner.Write(seed.Child, owner.ModId, "temporary", Json(false), null));
        Assert.True(recreated.Revision > created.Revision);
        Assert.Equal(FactionDataStatus.Conflict, owner.Delete(seed.Child, owner.ModId, "temporary", created.Revision).Status);

        await Say(leader, "/faction createchild settlement DataFuture DataParent", "You founded");
        seed.Future = Framework.ServerApi.FindFaction("DataFuture")!.Id;
        Success(owner.Write(seed.Future, owner.ModId, "reputation", Json(12), null));
        Assert.Equal(12, Success(shared.Read(seed.Future, owner.ModId, "reputation")).Value.GetInt32());
        owner.SetGrant(shared.ModId, FactionDataAccess.ReadWrite, keys: ["sharedKey"]);
        Success(shared.Write(seed.Child, owner.ModId, "sharedKey", Json(77), null));
        Success(shared.Write(seed.Future, owner.ModId, "sharedKey", Json(78), null));
        owner.RevokeGrant(shared.ModId, FactionDataAccess.ReadWrite);
        Assert.Equal(FactionDataStatus.Denied, shared.Read(seed.Future, owner.ModId, "sharedKey").Status);
        seed.Revision = changed.Revision;
        Assert.Equal(seed.Revision, Success(owner.Read(seed.Parent, owner.ModId, "reputation")).Revision);

        await Say(leader, "/faction create association DataTemporary", "You founded");
        seed.Removed = Framework.ServerApi.FindFaction("DataTemporary")!.Id;
        Success(owner.Write(seed.Removed, owner.ModId, "removedKey", Json(14), null));
        await Say(leader, "/faction remove DataTemporary", "has been removed");
        Assert.Equal(FactionDataStatus.NotFound, owner.Read(seed.Removed, owner.ModId, "removedKey").Status);

        // A normal faction change or deletion must not export another mod's private namespace.
        var audit = Directory.EnumerateFiles(World.Api.GetOrCreateDataPath("FactionFrameworkAudit"),
            "audit-*.jsonl", SearchOption.AllDirectories).SelectMany(File.ReadLines).ToArray();
        Assert.Contains(audit, line => line.Contains(seed.Removed, StringComparison.Ordinal));
        Assert.DoesNotContain(audit, line => line.Contains("\"CustomData\"", StringComparison.Ordinal)
            || line.Contains("never-share-this", StringComparison.Ordinal) || line.Contains("removedKey", StringComparison.Ordinal));

        leader.Player.Disconnect();
        await World.Until(() => !leader.IsConnected);
        await World.Ticks(3);
        await World.SaveNow();
        var server = (ServerMain)World.Api.World;
        await World.Until(() => !server.PlayerDataManager.playerDataDirty && !server.PlayerDataManager.playerGroupsDirty, timeoutTicks: 3000);
        PackagedJournalStartupScenarios.CopyRestartData(World.Api, FactionCustomDataSeed.DirectoryPath);
    }

    [AtlasScenario(RestartWorld = true, TimeoutMs = 120000)]
    public Task S02_ValuesSurviveRestartAndOwnersDeclareFreshGrants()
    {
        Assert.True(Data.IsReady, Framework.JournalStartupError ?? Framework.Factions?.LoadError);
        Assert.Equal(FactionDataStatus.Unavailable, seed.PreviousHandle.Read(seed.Parent, seed.Owner, "reputation").Status);
        var shared = Connect(SystemFor(seed.Shared));
        Assert.Equal(FactionDataStatus.Denied, shared.Read(seed.Parent, seed.Owner, "reputation").Status);
        var owner = Connect(SystemFor(seed.Owner));
        Assert.Equal(FactionDataStatus.Denied, shared.Read(seed.Parent, seed.Owner, "reputation").Status);
        var saved = Success(owner.Read(seed.Parent, seed.Owner, "reputation"));
        Assert.Equal(seed.Revision, saved.Revision);
        Assert.Equal(5, saved.Value.GetInt32());
        Assert.Equal("never-share-this", Success(owner.Read(seed.Parent, seed.Owner, "private")).Value.GetString());
        Assert.True(Success(owner.Read(seed.Child, seed.Owner, "newKey")).Value.GetBoolean());
        Assert.Equal(FactionDataStatus.NotFound, owner.Read(seed.Removed, owner.ModId, "removedKey").Status);
        owner.SetGrant(shared.ModId, FactionDataAccess.Read, keys: ["reputation"]);
        Assert.Equal(5, Success(shared.Read(seed.Parent, seed.Owner, "reputation")).Value.GetInt32());
        Assert.Equal(12, Success(shared.Read(seed.Future, seed.Owner, "reputation")).Value.GetInt32());
        return Task.CompletedTask;
    }

    private sealed class UnloadedSystem : ModSystem { }
}
