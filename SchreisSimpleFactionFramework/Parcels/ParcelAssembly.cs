using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Vintagestory.API.Common;

namespace FactionFramework;

public sealed class ParcelAssemblySource
{
    [JsonRequired] public string ParcelId { get; set; } = "";
    [JsonRequired] public long Area { get; set; }
    [JsonRequired] public List<string> SubplotIds { get; set; } = new();
}
public sealed class ParcelAssemblyEvent
{
    [JsonRequired] public string Id { get; set; } = "";
    [JsonRequired] public string SurvivorParcelId { get; set; } = "";
    [JsonRequired] public string ActorUid { get; set; } = "";
    [JsonRequired] public double GameTotalDays { get; set; }
    [JsonRequired] public long AreaBefore { get; set; }
    [JsonRequired] public long AreaAfter { get; set; }
    [JsonRequired] public List<ParcelAssemblySource> Absorbed { get; set; } = new();
    public static void ValidateHistory(string parcelId, List<ParcelAssemblyEvent> history)
    {
        if (history == null) throw new InvalidOperationException("Missing parcel assembly history.");
        var operations = new HashSet<string>();
        foreach (var e in history)
        {
            if (e == null || !Guid.TryParseExact(e.Id, "N", out _) || !operations.Add(e.Id) || e.SurvivorParcelId != parcelId
                || string.IsNullOrWhiteSpace(e.ActorUid) || !double.IsFinite(e.GameTotalDays) || e.GameTotalDays < 0 || e.AreaBefore < 1
                || e.Absorbed == null || e.Absorbed.Count is < 1 or >= ParcelWorldData.MaxSubplots)
                throw new InvalidOperationException("Invalid parcel assembly history.");
            var parcels = new HashSet<string> { parcelId }; var plots = new HashSet<string>(); long area = e.AreaBefore;
            foreach (var source in e.Absorbed)
            {
                if (source == null || !Guid.TryParseExact(source.ParcelId, "N", out _) || !parcels.Add(source.ParcelId) || source.Area < 1
                    || source.SubplotIds == null || source.SubplotIds.Count < 1
                    || source.SubplotIds.Any(id => !Guid.TryParseExact(id, "N", out _) || !plots.Add(id)))
                    throw new InvalidOperationException("Invalid absorbed parcel evidence.");
                area = checked(area + source.Area);
            }
            if (plots.Count >= ParcelWorldData.MaxSubplots || e.AreaAfter != area) throw new InvalidOperationException("Invalid assembly area or subplot evidence.");
        }
    }
}

public sealed partial class ParcelService
{
    internal List<ParcelRecord> ValidateAssembly(Caller caller, string survivorReference, IReadOnlyList<string> absorbedReferences)
    {
        if (absorbedReferences.Count is < 1 or >= ParcelWorldData.MaxSubplots)
            throw new InvalidOperationException("Select at least one parcel to absorb, within the combined subplot limit.");
        var records = new[] { survivorReference }.Concat(absorbedReferences).Select(reference => Find(caller, reference)).ToList();
        if (records.Select(p => p.Id).Distinct().Count() != records.Count) throw new InvalidOperationException("Select each parcel once; the survivor cannot absorb itself.");
        var survivor = records[0];
        foreach (var parcel in records)
        {
            if (parcel.IsDraft) throw new InvalidOperationException("Assembly requires registered parcels with land.");
            if (parcel.OwnerKind != survivor.OwnerKind || parcel.OwnerId != survivor.OwnerId)
                throw new InvalidOperationException("All participating parcels must have identical ownership. Transfer ownership separately before assembly.");
            if (parcel.DimensionId != survivor.DimensionId) throw new InvalidOperationException("All parcels must share a dimension.");
            RequireManagement(caller, parcel, ParcelManagementPermission.AssembleParcel); RequireEditable(parcel.Id);
        }
        RequireTaxRestructuringReady(records);
        var combined = records.SelectMany(p => p.Subplots).ToList();
        ParcelWorldData.ValidateGeometry(combined, api.WorldManager.MapSizeX, api.WorldManager.MapSizeZ);
        Authority?.ValidateAssembly(records);
        var projected = Copy(survivor); projected.Subplots = combined;
        protection.Project(projected); // The assembled native full-height volume must fit too.
        return records;
    }
    internal FactionOperationResult Assemble(Caller caller, string survivorId, IReadOnlyList<string> absorbedIds, IReadOnlyList<string> expected, string operationId)
    {
        bool committed = false;
        try
        {
            if (!Guid.TryParseExact(operationId, "N", out _)) throw new InvalidOperationException("Invalid assembly operation ID.");
            var records = ValidateAssembly(caller, survivorId, absorbedIds);
            if (records.Count != expected.Count || records.Where((p, i) => Fingerprint(p) != expected[i]).Any())
                throw new InvalidOperationException("A participating parcel changed after preview. Request a new preview.");
            var previous = records[0]; var donors = records.Skip(1).ToList(); var removed = donors.Select(p => p.Id).ToHashSet();
            var candidate = Copy(data); var survivor = candidate.Parcels.Single(p => p.Id == survivorId);
            foreach (var plot in donors.SelectMany(p => p.Subplots)) survivor.AddSubplot(Copy(plot));
            survivor.PurchaseOffer = null; survivor.SaleOffer = null;
            // The survivor's rules, provenance and native access are deliberately retained, never combined with donor grants.
            var change = new ParcelAssemblyEvent { Id = operationId, SurvivorParcelId = survivorId, ActorUid = caller.Player?.PlayerUID ?? "server",
                GameTotalDays = api.World.Calendar.TotalDays, AreaBefore = previous.Area, AreaAfter = survivor.Area,
                Absorbed = donors.Select(p => new ParcelAssemblySource { ParcelId = p.Id, Area = p.Area, SubplotIds = p.Subplots.Select(s => s.Id).ToList() }).ToList() };
            survivor.AssemblyHistory.Add(change); candidate.Parcels.RemoveAll(p => removed.Contains(p.Id));
            // Global payment markers are retained even though the absorbed records and their local histories disappear.
            Validate(candidate);
            try
            {
                void Install(int index)
                {
                    if (index < donors.Count) protection.Remove(donors[index], () => Install(index + 1));
                    else protection.Apply(previous, survivor, () => Store(candidate,
                        prepareTaxRestructuring: prepared => CarryTaxCycles(prepared, records.Select(p => p.Id).ToArray(),
                            [survivor], operationId, change.GameTotalDays, false)));
                }
                // Remove donor projections before enlarging the survivor; callbacks compensate in reverse order on failure.
                Install(0); data = candidate; committed = true;
            }
            catch (Exception ex)
            {
                string? fault = null;
                if (OperationRollbackException.ContainsRollback(ex)) fault = ex.Message;
                foreach (var record in records)
                    try { protection.CheckCurrent(record); }
                    catch (Exception restore) { fault = "Assembly native rollback failed: " + restore.Message; }
                if (fault != null) foreach (var record in records) rollbackFaults[record.Id] = fault;
                throw;
            }
            api.Logger.Notification($"[FactionFramework] Parcels assembled: operation={operationId}; actor={change.ActorUid}; survivor={survivorId}; absorbed={string.Join(",", removed)}; owner={survivor.OwnerKind}/{survivor.OwnerId}; area={change.AreaBefore}->{change.AreaAfter}; gameDay={change.GameTotalDays}.");
            return FactionOperationResult.Success($"Assembled {records.Count} parcels into '{survivor.Name}' (ID={survivorId}): {survivor.Area} square blocks; {survivor.Subplots.Count} subplots. Absorbed records removed. The survivor's interaction and management rules now govern all land. No fee or refund.");
        }
        catch (Exception ex)
        {
            return committed ? FactionOperationResult.Success("Assembly committed; inspect diagnostics for follow-up.")
                : MutationFailure("Assembly rejected", ex);
        }
    }
}
