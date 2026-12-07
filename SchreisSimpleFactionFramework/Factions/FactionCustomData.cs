using System;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vintagestory.API.Common;
using FactionFramework.Api;

namespace FactionFramework;

internal sealed record FactionCustomData
{
    private const int ValueLimit = 16 * 1024;
    private const int ValueDepthLimit = 32;
    private const int NamespaceLimit = 64 * 1024;
    private const int FactionLimit = 256 * 1024;
    internal const int WorldLimit = 8 * 1024 * 1024;
    internal const int KeyLimit = 64;
    public long Revision { get; init; }
    public ImmutableDictionary<string, ImmutableDictionary<string, FactionDataValue>> Namespaces { get; init; }
        = ImmutableDictionary<string, ImmutableDictionary<string, FactionDataValue>>.Empty;

    internal static bool ValidKey(string? key) => key != null && Regex.IsMatch(key, @"\A[a-zA-Z0-9][a-zA-Z0-9_.-]{0,63}\z");

    internal static bool ValidValue(JsonElement value)
    {
        try { return value.ValueKind != JsonValueKind.Undefined && WithinDepth(value, ValueDepthLimit) && JsonSize.Bytes(value) <= ValueLimit; }
        catch (InvalidOperationException) { return false; }
        catch (JsonException) { return false; }
    }

    private static bool WithinDepth(JsonElement value, int remaining) => value.ValueKind switch
    {
        JsonValueKind.Array => remaining > 0 && value.EnumerateArray().All(item => WithinDepth(item, remaining - 1)),
        JsonValueKind.Object => remaining > 0 && value.EnumerateObject().All(field => WithinDepth(field.Value, remaining - 1)),
        _ => true
    };

    internal FactionDataValue? Read(string owner, string key) =>
        Namespaces.TryGetValue(owner, out var values) && values.TryGetValue(key, out var entry) ? entry : null;

    internal FactionCustomData Change(string owner, string key, FactionDataValue? entry)
    {
        var values = Namespaces.TryGetValue(owner, out var existing) ? existing : ImmutableDictionary<string, FactionDataValue>.Empty;
        values = entry == null ? values.Remove(key) : values.SetItem(key, entry);
        return this with
        {
            Revision = checked(Revision + 1),
            Namespaces = values.IsEmpty ? Namespaces.Remove(owner) : Namespaces.SetItem(owner, values)
        };
    }

    internal bool WithinLimits() => Namespaces.Count <= 32 && Namespaces.Values.All(values => values.Count <= KeyLimit && JsonSize.Bytes(values) <= NamespaceLimit)
        && JsonSize.Bytes(this) <= FactionLimit;

    internal void Validate()
    {
        if (Revision < 0 || Namespaces == null || Namespaces.Any(ns => !ModInfo.IsValidModID(ns.Key) || ns.Value == null
                || ns.Value.IsEmpty || ns.Value.Any(p => !ValidKey(p.Key) || p.Value == null || p.Value.Revision <= 0
                    || p.Value.Revision > Revision || !ValidValue(p.Value.Value)))
            || !WithinLimits())
            throw new InvalidOperationException("Invalid faction custom data or storage limit exceeded.");
    }
}

public sealed partial class FactionService
{
    private long customDataGeneration;

    internal FactionDataResult ReadCustomData(string factionId, string owner, string key)
    {
        var faction = factionData.Factions.Find(f => f.Id == factionId);
        var value = faction?.CustomData?.Read(owner, key);
        return value == null ? new(FactionDataStatus.NotFound) : new(FactionDataStatus.Success, value with { Value = value.Value.Clone() });
    }

    internal bool HasCustomDataFaction(string factionId) => factionData.Factions.Exists(f => f.Id == factionId);

    internal FactionDataResult ChangeCustomData(string factionId, string owner, string key, JsonElement? value, long? expectedRevision)
    {
        if (!IsLoaded || registerWriteInProgress)
            return new(FactionDataStatus.Unavailable, Detail: "The faction register is unavailable or busy.");
        var faction = factionData.Factions.Find(f => f.Id == factionId);
        if (faction == null) return new(FactionDataStatus.NotFound);
        if (faction.RemovalPending) return new(FactionDataStatus.Unavailable, Detail: "Faction removal is pending.");
        var current = faction.CustomData ?? new();
        var existing = current.Read(owner, key);
        if (value == null && existing == null) return new(FactionDataStatus.NotFound);
        if (existing?.Revision != expectedRevision)
            return new(FactionDataStatus.Conflict, Detail: "The observed revision differs from the stored revision.");
        if (current.Revision == long.MaxValue)
            return new(FactionDataStatus.Unavailable, Detail: "The faction data revision limit was reached.");
        var entry = value is { } json ? new FactionDataValue(current.Revision + 1, json.Clone()) : null;
        var updated = current.Change(owner, key, entry);
        if (!updated.WithinLimits() || factionData.Factions.Where(f => f.Id != factionId && f.CustomData != null)
                .Sum(f => JsonSize.Bytes(f.CustomData)) + JsonSize.Bytes(updated) > FactionCustomData.WorldLimit)
            return new(FactionDataStatus.InvalidData, Detail: "A faction data storage limit was exceeded.");

        var candidate = factionData.WithCustomData(faction, updated);
        try
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(candidate);
            var publication = new WorldRegisterSnapshot(bytes);
            byte[] previous = publishedWorld?.CopyBytes() ?? JsonSerializer.SerializeToUtf8Bytes(factionData);
            registerWriteInProgress = true;
            try { WorldRegisterCommit.Store(api, FactionDataKey, bytes, previous); }
            finally { registerWriteInProgress = false; }
            factionData = candidate;
            publishedWorld = publication;
            customDataGeneration++;
            InvalidateEconomyReads();
        }
        catch (Exception error)
        {
            if (RecoveryRequiredException.Contains(error))
            {
                publishedWorld = null;
                persistenceFault = LoadError = "Faction custom data save requires administrator review.";
            }
            api.Logger.Error("[FactionFramework] Faction custom data publication failed ({0}).", error.GetType().Name);
            return new(FactionDataStatus.Unavailable, Detail: "Could not publish faction custom data.");
        }
        return new(FactionDataStatus.Success, entry);
    }
}
