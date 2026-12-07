using System.Collections.Generic;
using System.Text.Json;
using Vintagestory.API.Common;

namespace FactionFramework.Api;

public interface IFactionCustomDataApi
{
    int ApiVersion { get; }
    bool IsReady { get; }
    IFactionDataNamespace Register(ModSystem consumer, int apiVersion);
}

public enum FactionDataAccess { Read, ReadWrite }
public enum FactionDataStatus { Success, NotFound, Denied, Conflict, InvalidData, Unavailable }

public sealed record FactionDataValue(long Revision, JsonElement Value);
public sealed record FactionDataResult(FactionDataStatus Status, FactionDataValue? Entry = null, string? Detail = null);

/// <summary>A server-world handle bound to the registered consumer's mod ID.</summary>
public interface IFactionDataNamespace
{
    string ModId { get; }
    FactionDataResult Read(string factionId, string ownerModId, string key);

    /// <summary>Pass null to create an absent key, or the current revision to update an existing key.</summary>
    FactionDataResult Write(string factionId, string ownerModId, string key, JsonElement value, long? expectedRevision);

    FactionDataResult Delete(string factionId, string ownerModId, string key, long expectedRevision);

    /// <summary>Replaces this recipient, scope and access level's grant. Null faction or keys mean world-wide or whole namespace respectively.</summary>
    void SetGrant(string recipientModId, FactionDataAccess access, string? factionId = null, IReadOnlyCollection<string>? keys = null);

    void RevokeGrant(string recipientModId, FactionDataAccess access, string? factionId = null);
}
