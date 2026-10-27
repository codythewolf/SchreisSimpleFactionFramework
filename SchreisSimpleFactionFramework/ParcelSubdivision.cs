using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Vintagestory.API.Common;

namespace FactionFramework;

public sealed class ParcelSubdivisionEvent
{
    [JsonRequired] public string Id { get; set; } = "";
    [JsonRequired] public string SourceParcelId { get; set; } = "";
    [JsonRequired] public string CreatedParcelId { get; set; } = "";
    [JsonRequired] public string ActorUid { get; set; } = "";
    [JsonRequired] public double GameTotalDays { get; set; }
    [JsonRequired] public long AreaBefore { get; set; }
    [JsonRequired] public long RemainingArea { get; set; }
    [JsonRequired] public long CreatedArea { get; set; }
    [JsonRequired] public List<string> MovedSubplotIds { get; set; } = new();
    public static void ValidateHistory(string parcelId, List<ParcelSubdivisionEvent> history)
    {
        if (history == null) throw new InvalidOperationException("Missing parcel subdivision history.");
        var ids = new HashSet<string>();
        foreach (var e in history)
            if (e == null || !Guid.TryParseExact(e.Id, "N", out _) || !ids.Add(e.Id)
                || !Guid.TryParseExact(e.SourceParcelId, "N", out _) || !Guid.TryParseExact(e.CreatedParcelId, "N", out _)
                || e.SourceParcelId == e.CreatedParcelId || (parcelId != e.SourceParcelId && parcelId != e.CreatedParcelId)
                || string.IsNullOrWhiteSpace(e.ActorUid) || !double.IsFinite(e.GameTotalDays) || e.GameTotalDays < 0
                || e.RemainingArea < 1 || e.CreatedArea < 1 || e.AreaBefore != checked(e.RemainingArea + e.CreatedArea)
                || e.MovedSubplotIds == null || e.MovedSubplotIds.Count is < 1 or >= ParcelWorldData.MaxSubplots
                || e.MovedSubplotIds.Any(id => !Guid.TryParseExact(id, "N", out _)) || e.MovedSubplotIds.Distinct().Count() != e.MovedSubplotIds.Count)
                throw new InvalidOperationException("Invalid parcel subdivision history.");
    }
}

public sealed partial class ParcelService
{
    internal (ParcelRecord Source, List<ParcelSubplot> Remaining, List<ParcelSubplot> Moved) ValidateSubdivision(Caller caller, string reference, string name, IReadOnlyList<string> subplotIds)
    {
        var source = Find(reference);
        if (source.IsDraft) throw new InvalidOperationException("Subdivision requires a registered parcel.");
        RequireManagement(caller, source, ParcelManagementPermission.SubdivideParcel); RequireEditable(source.Id);
        WildernessName(name);
        if (subplotIds.Count == 0 || subplotIds.Count >= source.Subplots.Count || subplotIds.Distinct().Count() != subplotIds.Count)
            throw new InvalidOperationException("Select unique whole subplot IDs, leaving at least one subplot in each parcel.");
        if (subplotIds.Any(id => !source.Subplots.Any(s => s.Id == id))) throw new InvalidOperationException("Unknown subplot ID for this parcel.");
        var moved = source.Subplots.Where(s => subplotIds.Contains(s.Id)).ToList();
        var remaining = source.Subplots.Where(s => !subplotIds.Contains(s.Id)).ToList();
        ParcelWorldData.ValidateGeometry(remaining, api.WorldManager.MapSizeX, api.WorldManager.MapSizeZ);
        ParcelWorldData.ValidateGeometry(moved, api.WorldManager.MapSizeX, api.WorldManager.MapSizeZ);
        return (source, remaining, moved);
    }
    internal FactionOperationResult Subdivide(Caller caller, string id, string expected, string name, IReadOnlyList<string> subplotIds, string createdId, string operationId)
    {
        bool committed = false;
        try
        {
            if (!Guid.TryParseExact(createdId, "N", out _) || !Guid.TryParseExact(operationId, "N", out _))
                throw new InvalidOperationException("Invalid subdivision IDs.");
            var partition = ValidateSubdivision(caller, id, name, subplotIds);
            var previous = partition.Source;
            if (Fingerprint(previous) != expected) throw new InvalidOperationException("Parcel changed after preview. Request a new preview.");
            var candidate = Copy(data); var remaining = candidate.Parcels.Single(p => p.Id == id);
            remaining.Subplots = Copy(partition.Remaining); remaining.PurchaseOffer = null; remaining.SaleOffer = null;
            double day = api.World.Calendar.TotalDays; string actor = caller.Player?.PlayerUID ?? "server";
            var created = new ParcelRecord { Id = createdId, Name = ParcelWorldData.ValidateName(name), DimensionId = previous.DimensionId,
                CreatedGameTotalDays = day, OwnerKind = previous.OwnerKind, OwnerId = previous.OwnerId, NativeOwnerAccessUid = previous.NativeOwnerAccessUid,
                Subplots = Copy(partition.Moved), PrivilegeRules = Copy(previous.PrivilegeRules), LastAppliedPolicyId = previous.LastAppliedPolicyId,
                NativeInteractionAccess = Copy(previous.NativeInteractionAccess),
                OwnershipHistory = new() { new() { ActorUid = actor, GameTotalDays = day } } };
            if (created.OwnerKind != "unowned") created.OwnershipHistory.Add(new() { ActorUid = actor, GameTotalDays = day, OwnerKind = created.OwnerKind, OwnerId = created.OwnerId });
            var change = new ParcelSubdivisionEvent { Id = operationId, SourceParcelId = id, CreatedParcelId = createdId, ActorUid = actor,
                GameTotalDays = day, AreaBefore = previous.Area, RemainingArea = remaining.Area, CreatedArea = created.Area,
                MovedSubplotIds = partition.Moved.Select(s => s.Id).ToList() };
            remaining.SubdivisionHistory.Add(Copy(change)); created.SubdivisionHistory.Add(Copy(change));
            candidate.Parcels.Add(created); Validate(candidate);
            byte[] original = JsonSerializer.SerializeToUtf8Bytes(data);
            try
            {
                // Nested projections compensate in reverse order: remove the new claim, then restore the original footprint.
                // The complete register is stored only after both native claims have been installed.
                protection.Apply(previous, remaining, () => protection.Apply(null, created, () => Store(candidate)));
                data = candidate; committed = true;
            }
            catch (Exception ex)
            {
                string? fault = null;
                try { api.WorldManager.SaveGame.StoreData(DataKey, original); }
                catch (Exception restore) { fault = "Subdivision data rollback failed: " + restore.Message; rollbackFaults["world-register"] = fault; }
                if (ex.Message.Contains("rollback failed", StringComparison.OrdinalIgnoreCase)) fault = ex.Message;
                try
                {
                    protection.CheckCurrent(previous);
                    if (protection.Linked(createdId).Count != 0) throw new InvalidOperationException("Partial new parcel protection remains.");
                }
                catch (Exception restore) { fault = "Subdivision native rollback failed: " + restore.Message; }
                if (fault != null) { rollbackFaults[id] = fault; rollbackFaults[createdId] = fault; }
                throw;
            }
            api.Logger.Notification($"[FactionFramework] Parcel subdivided: operation={operationId}; actor={actor}; source={id}; created={createdId}; owner={previous.OwnerKind}/{previous.OwnerId}; area={previous.Area}->{remaining.Area}+{created.Area}; gameDay={day}; moved={string.Join(",", change.MovedSubplotIds)}.");
            return FactionOperationResult.Success($"Parcel subdivided. '{remaining.Name}' (ID={id}): {remaining.Area} square blocks. New parcel '{created.Name}' (ID={createdId}): {created.Area} square blocks. Owner retained; applied rules copied independently. No fee or refund.");
        }
        catch (Exception ex)
        {
            return committed ? FactionOperationResult.Success("Subdivision committed; inspect diagnostics for follow-up.")
                : FactionOperationResult.Error("Subdivision rejected: " + ex.Message);
        }
    }
}
