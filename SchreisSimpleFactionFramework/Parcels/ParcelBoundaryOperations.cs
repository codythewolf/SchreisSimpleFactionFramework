using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using Vintagestory.API.Common;

namespace FactionFramework;

public sealed class ParcelBoundaryEvent
{
    [JsonRequired] public string Id { get; set; } = "";
    [JsonRequired] public string ActorUid { get; set; } = "";
    [JsonRequired] public string Operation { get; set; } = "";
    [JsonRequired] public double GameTotalDays { get; set; }
    [JsonRequired] public long AreaBefore { get; set; }
    [JsonRequired] public long AreaAfter { get; set; }
    [JsonRequired] public List<string> AddedSubplotIds { get; set; } = new();
    [JsonRequired] public List<string> RemovedSubplotIds { get; set; } = new();
    public string? TransactionId { get; set; }
    public static void ValidateHistory(List<ParcelBoundaryEvent> history, List<string> completed)
    {
        if (history == null) throw new InvalidOperationException("Missing parcel boundary history.");
        var ids = new HashSet<string>();
        foreach (var entry in history)
        {
            if (entry == null || !Guid.TryParseExact(entry.Id, "N", out _) || !ids.Add(entry.Id) || string.IsNullOrWhiteSpace(entry.ActorUid)
                || !double.IsFinite(entry.GameTotalDays) || entry.GameTotalDays < 0 || entry.AreaBefore < 1 || entry.AreaAfter < 1
                || entry.AddedSubplotIds == null || entry.RemovedSubplotIds == null
                || entry.AddedSubplotIds.Concat(entry.RemovedSubplotIds).Any(id => !Guid.TryParseExact(id, "N", out _))
                || entry.AddedSubplotIds.Concat(entry.RemovedSubplotIds).Distinct().Count() != entry.AddedSubplotIds.Count + entry.RemovedSubplotIds.Count
                || (entry.Operation == "expansion" ? entry.AreaAfter <= entry.AreaBefore || entry.AddedSubplotIds.Count == 0 || entry.RemovedSubplotIds.Count != 0
                        || entry.TransactionId != entry.Id || !completed.Contains(entry.Id)
                    : entry.Operation != "release" || entry.AreaAfter >= entry.AreaBefore || entry.RemovedSubplotIds.Count != 1 || entry.AddedSubplotIds.Count != 0 || entry.TransactionId != null))
                throw new InvalidOperationException("Invalid parcel boundary history or expansion completion evidence.");
        }
    }
}
public sealed partial class ParcelService
{
    internal ParcelRecord BoundaryTarget(Caller caller, string reference, ParcelManagementPermission permission)
    {
        var parcel = Find(caller, reference);
        if (parcel.IsDraft || parcel.OwnerKind == "unowned") throw new InvalidOperationException("Boundary management requires a registered owned parcel.");
        RequireManagement(caller, parcel, permission); RequireEditable(parcel.Id); return parcel;
    }
    internal ParcelRecord ValidateExpansion(Caller caller, string id, IReadOnlyList<ParcelSubplot> additions)
    {
        var parcel = BoundaryTarget(caller, id, ParcelManagementPermission.ExpandParcel);
        if (additions.Count == 0) throw new InvalidOperationException("Add at least one expansion subplot.");
        ValidateSelection(parcel.DimensionId, parcel.Subplots.Concat(additions).ToList(), parcel.Id);
        ValidateSurveyMarkers(parcel.DimensionId, additions);
        return parcel;
    }
    internal ParcelRecord ValidateRelease(Caller caller, string id, string subplotRef, out ParcelSubplot plot)
    {
        var parcel = BoundaryTarget(caller, id, ParcelManagementPermission.ReleaseLand);
        plot = parcel.ResolveSubplot(subplotRef);
        if (parcel.Subplots.Count == 1) throw new InvalidOperationException("The final subplot cannot be released here. Use /parcel releaseall <parcel> to release the entire parcel.");
        string subplotId = plot.Id;
        ValidateSelection(parcel.DimensionId, parcel.Subplots.Where(s => s.Id != subplotId).ToList(), parcel.Id); return parcel;
    }
    internal FactionOperationResult CommitBoundaries(Caller caller, string id, string expected, IReadOnlyList<ParcelSubplot> additions, string? releaseId, string eventId,
        string? expectedTaxRelease = null, ParcelJournalReceipt? journalReceipt = null)
    {
        bool expansion = releaseId == null;
        try
        {
            if (!Guid.TryParseExact(eventId, "N", out _)) throw new InvalidOperationException("Invalid boundary operation ID.");
            if (expansion) { EnsurePurchaseReady(); if (HasCompletedPurchaseTransaction(eventId)) throw new InvalidOperationException("Expansion already completed."); }
            ParcelRecord previous;
            if (releaseId == null) previous = ValidateExpansion(caller, id, additions);
            else { previous = ValidateRelease(caller, id, releaseId, out var plot); releaseId = plot.Id; }
            if (Fingerprint(previous) != expected) throw new InvalidOperationException("Parcel changed after preview. Request a new preview.");
            var candidate = Copy(data); var next = candidate.Parcels.Single(p => p.Id == id); next.SaleOffer = null;
            double gameDay = api.World.Calendar.TotalDays;
            if (expansion)
            {
                foreach (var addition in additions) next.AddSubplot(Copy(addition));
                candidate.CompletedPurchaseTransactionIds.Add(eventId);
            }
            else
            {
                var released = next.Subplots.Single(s => s.Id == releaseId);
                ApplyTaxRelease(candidate, caller, id, released, eventId, expectedTaxRelease ?? "", gameDay);
                next.RemoveSubplot(released);
            }
            if (journalReceipt != null)
            {
                if (!expansion) throw new InvalidOperationException("Only an expansion has a journal acquisition receipt.");
                CompleteJournalTransfer(candidate, eventId, journalReceipt);
            }
            next.BoundaryHistory.Add(new() { Id = eventId, ActorUid = caller.Player?.PlayerUID ?? "server", Operation = expansion ? "expansion" : "release",
                GameTotalDays = gameDay, AreaBefore = previous.Area, AreaAfter = next.Area,
                AddedSubplotIds = additions.Select(s => s.Id).ToList(), RemovedSubplotIds = releaseId == null ? new() : new() { releaseId }, TransactionId = expansion ? eventId : null });
            Validate(candidate); CommitProjection(previous, next, candidate);
            api.Logger.Notification($"[FactionFramework] Parcel boundary {(expansion ? "expansion" : "release")}: parcel={id}; actor={caller.Player?.PlayerUID ?? "server"}; operation={eventId}; area={previous.Area}->{next.Area}.");
            return FactionOperationResult.Success($"Parcel '{next.Name}' {(expansion ? "expanded" : "released one subplot")}: {previous.Area} -> {next.Area} square blocks. Ownership, policy rules and remaining subplot IDs retained.");
        }
        catch (Exception ex)
        {
            if (IsLoaded && (expansion ? data.CompletedPurchaseTransactionIds.Contains(eventId) : data.Parcels.Any(p => p.BoundaryHistory.Any(e => e.Id == eventId))))
                return FactionOperationResult.Success("Boundary change committed; inspect diagnostics for follow-up.");
            return MutationFailure("Parcel boundary change rejected", ex);
        }
    }
}
