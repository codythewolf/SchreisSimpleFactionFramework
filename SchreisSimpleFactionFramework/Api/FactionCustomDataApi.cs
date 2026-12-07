using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework.Api;

internal sealed class FactionCustomDataApi(ICoreServerAPI api, FactionFrameworkServerApi world,
    System.Func<FactionService?> factions) : IFactionCustomDataApi
{
    private readonly Dictionary<string, Namespace> namespaces = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Owner, string Recipient, string? Faction, FactionDataAccess Access), ImmutableHashSet<string>?> grants = new();
    private FactionService Factions => factions()!;
    public int ApiVersion => 1;
    public bool IsReady => world.IsReady;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public IFactionDataNamespace Register(ModSystem consumer, int apiVersion)
    {
        RequireReady();
        ArgumentNullException.ThrowIfNull(consumer);
        if (apiVersion != ApiVersion || Assembly.GetCallingAssembly() != consumer.GetType().Assembly
            || !api.ModLoader.Systems.Any(system => ReferenceEquals(system, consumer))
            || consumer.Mod?.Info?.ModID is not { } id || !ModInfo.IsValidModID(id) || !ReferenceEquals(consumer.Mod, api.ModLoader.GetMod(id)))
        {
            api.Logger.Warning("[FactionFramework] Faction data registration rejected for {0}. Check the loaded server mod and API version.", consumer.GetType().FullName);
            throw new ArgumentException("A loaded server mod system and a supported API version are required.");
        }
        if (!namespaces.TryGetValue(id, out var handle)) namespaces.Add(id, handle = new(this, id));
        return handle;
    }

    internal void Close()
    {
        grants.Clear();
        namespaces.Clear();
    }

    private void RequireReady()
    {
        if (!IsReady) throw new InvalidOperationException("Faction custom data requires a ready world and the server thread.");
    }

    private FactionDataResult Access(string caller, string owner, string faction, string key, bool write, bool delete = false)
    {
        if (!IsReady) return new(FactionDataStatus.Unavailable, Detail: "Use the ready world's server thread.");
        if (!Guid.TryParseExact(faction, "N", out _) || string.IsNullOrEmpty(owner) || !ModInfo.IsValidModID(owner) || !FactionCustomData.ValidKey(key))
            return Failure(caller, FactionDataStatus.InvalidData, "Use a stable faction ID, mod ID and valid key.");
        if (caller == owner) return new(FactionDataStatus.Success);

        bool Granted(string? scope, FactionDataAccess access) =>
            grants.TryGetValue((owner, caller, scope, access), out var keys) && (keys == null || keys.Contains(key));
        if (!delete && namespaces.ContainsKey(owner) && api.ModLoader.IsModEnabled(owner)
            && (Granted(faction, FactionDataAccess.ReadWrite) || Granted(null, FactionDataAccess.ReadWrite)
                || !write && (Granted(faction, FactionDataAccess.Read) || Granted(null, FactionDataAccess.Read))))
            return new(FactionDataStatus.Success);
        return Failure(caller, FactionDataStatus.Denied, "The namespace grant does not allow this operation.", owner, faction, key);
    }

    private FactionDataResult Failure(string caller, FactionDataStatus status, string detail, string? owner = null, string? faction = null, string? key = null)
    {
        api.Logger.Warning("[FactionFramework] Faction custom data {0} for mod {1}, owner {2}, faction {3}, key {4}. {5}",
            status, caller, owner ?? "-", faction ?? "-", key ?? "-", detail);
        return new(status, Detail: detail);
    }

    private void ChangeGrant(string owner, string recipient, string? factionId, FactionDataAccess access, bool revoke, IReadOnlyCollection<string>? keys)
    {
        RequireReady();
        if (string.IsNullOrEmpty(recipient) || recipient == owner || !ModInfo.IsValidModID(recipient) || !Enum.IsDefined(access)
            || (!revoke && !api.ModLoader.IsModEnabled(recipient))
            || factionId != null && (!Guid.TryParseExact(factionId, "N", out _) || !revoke && !Factions.HasCustomDataFaction(factionId))
            || keys != null && (keys.Count is < 1 or > FactionCustomData.KeyLimit || keys.Any(key => !FactionCustomData.ValidKey(key))))
        {
            Failure(owner, FactionDataStatus.InvalidData, "Invalid grant recipient, scope, access level, or keys.");
            throw new ArgumentException("Invalid custom faction data grant.");
        }
        var grant = (owner, recipient, factionId, access);
        if (revoke) grants.Remove(grant);
        else grants[grant] = keys?.ToImmutableHashSet(StringComparer.Ordinal);
    }

    private sealed class Namespace(FactionCustomDataApi service, string modId) : IFactionDataNamespace
    {
        public string ModId => modId;

        public FactionDataResult Read(string factionId, string ownerModId, string key)
        {
            var access = service.Access(modId, ownerModId, factionId, key, write: false);
            return access.Status == FactionDataStatus.Success ? service.Factions.ReadCustomData(factionId, ownerModId, key) : access;
        }

        public FactionDataResult Write(string factionId, string ownerModId, string key, JsonElement value, long? expectedRevision)
        {
            var access = service.Access(modId, ownerModId, factionId, key, write: true);
            if (access.Status != FactionDataStatus.Success) return access;
            if (expectedRevision is <= 0 || !FactionCustomData.ValidValue(value))
                return service.Failure(modId, FactionDataStatus.InvalidData, "A supported JSON value and a valid revision are required.", ownerModId, factionId, key);
            return Change(factionId, ownerModId, key, value, expectedRevision);
        }

        public FactionDataResult Delete(string factionId, string ownerModId, string key, long expectedRevision)
        {
            var access = service.Access(modId, ownerModId, factionId, key, write: true, delete: true);
            if (access.Status != FactionDataStatus.Success) return access;
            if (expectedRevision <= 0)
                return service.Failure(modId, FactionDataStatus.InvalidData, "Deletion requires a valid revision.", ownerModId, factionId, key);
            return Change(factionId, ownerModId, key, null, expectedRevision);
        }

        private FactionDataResult Change(string factionId, string owner, string key, JsonElement? value, long? revision)
        {
            var result = service.Factions.ChangeCustomData(factionId, owner, key, value, revision);
            return result.Status is FactionDataStatus.Success or FactionDataStatus.NotFound ? result
                : service.Failure(modId, result.Status, result.Detail ?? "Faction custom data change failed.", owner, factionId, key);
        }

        public void SetGrant(string recipientModId, FactionDataAccess access, string? factionId = null, IReadOnlyCollection<string>? keys = null)
            => service.ChangeGrant(modId, recipientModId, factionId, access, revoke: false, keys);

        public void RevokeGrant(string recipientModId, FactionDataAccess access, string? factionId = null)
            => service.ChangeGrant(modId, recipientModId, factionId, access, revoke: true, keys: null);
    }
}
