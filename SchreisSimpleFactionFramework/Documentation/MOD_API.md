# Faction Framework server API

The framework exposes read-only gameplay queries through `ServerApi` and mod-owned faction data through `FactionDataApi`. Build against the Faction Framework DLL and declare `schreissimplefactionframework` as a dependency in your mod's `modinfo.json`. Use a build of the dependency that includes the interface you need. The game loads the dependency's DLL at runtime. Each interface versions its contract independently of the package version.

## Get the API

From a server-thread callback such as `PlayerNowPlaying`, get the framework's mod system through `ICoreServerAPI.ModLoader`. Check `IsReady` before issuing queries. If the world is still loading, retry from a later server callback. Obtain a fresh API reference for each world.

```csharp
using FactionFramework;
using FactionFramework.Api;
using Vintagestory.API.Server;

static ParcelInfo? FindRegisteredParcel(ICoreServerAPI server, int dimension, int x, int z)
{
    var framework = server.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    if (framework?.ServerApi is { IsReady: true, ApiVersion: 1 } factions)
        return factions.FindParcelAt(dimension, x, z);

    return null;
}
```

Query methods require a ready world and the owning server thread. A call from an unready world or another thread throws `InvalidOperationException`. DTOs are immutable snapshots and stay valid as values after the world changes. Fetch a new snapshot to see current state.

## Version 1 queries

| Method | Result |
|---|---|
| `FindFaction(reference)` | Faction ID, name, configured type and category, leader UID, parent residence, direct affiliations, native group ID, and pending removal status. |
| `FindMembership(factionReference, playerUid)` | Direct and effective recorded membership, eligibility for faction benefits, and the player's direct rank when present. |
| `FindParcel(reference)` | Parcel ID, name, ownership, draft status, dimension, area, and subplot bounds. |
| `FindParcelAt(dimensionId, x, z)` | Registered parcel containing the absolute world coordinates. Subplot bounds include both ends and apply across the parcel's vertical extent. |
| `FindCurrency(tag)` | Configured currency tag, display name, enabled status, and configured singular and plural base-unit names. |

Faction and parcel references accept stable IDs or case-insensitive names. Use exact player UIDs and catalogue tags. An unknown reference or empty position returns `null`. Membership queries return `null` for an unknown faction. Querying a known faction for a nonmember returns a snapshot with all three membership flags false.

An Initiate can be an effective recorded member while `ReceivesFactionBenefits` is false. A full member of a descendant residence can receive ancestor benefits with a null direct rank there. Use the flag that matches your integration. Parcel queries report the registered record. Gameplay interaction continues through Vintage Story's claim checks.

## Custom faction data

Register from your own loaded server `ModSystem` assembly after `FactionDataApi.IsReady` becomes true. Reuse the returned namespace handle during that world and register again for the next world. The framework checks the loaded mod identity and the registration caller's assembly. The handle grants access to your mod's namespace and any namespaces their owners share with your mod. Treat the handle as private to your integration. Mods installed in the server process run with the server's trust, so store gameplay data and keep secrets elsewhere.

```csharp
using System.Text.Json;
using FactionFramework;
using FactionFramework.Api;
using Vintagestory.API.Server;

// Instance method on the integrating mod's ModSystem.
private void SaveReputation(ICoreServerAPI server, string factionId, int standing)
{
    var framework = server.ModLoader.GetModSystem<FactionFrameworkModSystem>();
    if (framework?.FactionDataApi is not { IsReady: true, ApiVersion: 1 } data)
        return;

    var mine = data.Register(this, 1);
    var current = mine.Read(factionId, mine.ModId, "reputation");
    if (current.Status is FactionDataStatus.Success or FactionDataStatus.NotFound)
    {
        var value = JsonSerializer.SerializeToElement(new { standing });
        var saved = mine.Write(factionId, mine.ModId, "reputation", value, current.Entry?.Revision);
        // On Conflict, read again and decide how to reconcile the change.
    }
}
```

Use the stable faction ID from `ServerApi`. A null expected revision creates an absent key. Updates and deletes require the revision returned by a read or successful write. Values and revisions save with the faction, stay out of public snapshots, and are removed when the faction is deleted. The API returns detached JSON values. Keys are case-sensitive, have at most 64 characters, start with an ASCII letter or digit, and may also contain `.`, `_`, and `-`. Limits are 16 KiB and 32 levels of arrays or objects per JSON value, 64 keys and 64 KiB per namespace per faction, 32 namespaces and 256 KiB per faction, and 8 MiB of custom data per world. Aggregate limits include the serialized metadata.

**Audit files.** Starting with v0.1.1, the framework excludes custom namespace contents from new faction audit snapshots, including the final snapshot on removal. The original v0.1.0 build could write namespace contents into the server's `FactionFrameworkAudit` files. Existing files and backups remain unchanged. Review older records before sharing them. The world save still contains the data needed by the owning mod.

The owning mod declares grants, with no player command or operator approval. For example, `mine.SetGrant("mapoverlay", FactionDataAccess.Read, keys: ["reputation"])` grants reads across the world, including future factions. `mine.SetGrant("mapoverlay", FactionDataAccess.ReadWrite, factionId)` grants reads, inserts and updates to all keys for that faction. Only the owner can delete keys or change grants. Grants for overlapping scopes are additive. Setting or revoking a grant affects the matching recipient, faction scope and access level. Pass no faction ID for world scope and no key list for all keys. Grant declarations apply to the running world and must be issued again after startup. A recipient must be an enabled mod and register its own handle. The log records rejected operations without including JSON values.
