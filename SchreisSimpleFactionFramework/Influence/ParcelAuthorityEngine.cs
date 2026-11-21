using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FactionFramework;

public static class ParcelAuthorityEngine
{
    internal static void RequireAssemblyJurisdiction(IReadOnlyList<ParcelTerritorialState> origins, ParcelTerritorialState result, TerritorySourceState source)
    {
        var jurisdictions = origins.Select(s => ParcelAuthorityResolver.Resolve(s, source)).ToArray();
        var target = ParcelAuthorityResolver.Resolve(result, source);
        if (jurisdictions.Any(r => r.Status == "awaiting-choice") || jurisdictions.Any(r => r.Status != jurisdictions[0].Status || r.GovernorId != jurisdictions[0].GovernorId)
            || target.Status != jurisdictions[0].Status || target.GovernorId != jurisdictions[0].GovernorId)
            throw new InvalidOperationException("Assembly requires one resolved jurisdiction (or all ungoverned) and must preserve it.");
    }
    public static void Audit(ParcelAuthorityWorldData data, string action, string actor, string? reference, double days, object details, string? id = null)
        => data.Events.Add(new() { Id = id ?? Guid.NewGuid().ToString("N"), Action = action, Actor = actor, ReferenceId = reference, GameDays = days, Utc = DateTimeOffset.UtcNow, Details = JsonSerializer.Serialize(details) });

    public static bool Reconcile(ParcelAuthorityWorldData data, IReadOnlyList<ParcelRecord> parcels,
        TerritoryOutboxData source, double days, ParcelTaxData? taxes = null)
    {
        if (!data.Initialized)
        {
            data.Source = source.Replay(); data.SourceSequence = source.Sequence; data.SourceHash = source.Events.LastOrDefault()?.Hash ?? new string('0', 64);
            data.Clock = checked(data.Clock + 1); data.Initialized = true;
            foreach (var parcel in parcels.Where(p => !p.IsDraft)) data.Parcels.Add(parcel.Id, ParcelInfluenceHistory.Update(parcel.Id, parcel.Subplots.Select(TerritoryRectangle.From), data.Source, Array.Empty<ParcelTerritorialState>(), data.Clock, days, provenance: "tracked"));
            Audit(data, "tracking-started", "server", null, days, new { SourceSequence = data.SourceSequence, Parcels = data.Parcels.Keys.ToArray() });
            return true;
        }
        string expected = data.SourceSequence == 0 ? new string('0', 64) : source.Events.SingleOrDefault(e => e.Sequence == data.SourceSequence)?.Hash ?? "";
        if (source.Sequence < data.SourceSequence || data.SourceHash != expected) throw new RecoveryRequiredException("Territorial source cursor disagrees with saved authority history. Review consistent backups.");
        bool changed = false;
        foreach (var e in source.Events.Where(e => e.Sequence > data.SourceSequence))
        {
            if (e.Sequence != data.SourceSequence + 1 || e.PreviousHash != data.SourceHash || e.Hash != e.Checksum()) throw new RecoveryRequiredException("Territorial source event gap.");
            e.Apply(data.Source); data.Clock = checked(data.Clock + 1);
            if (taxes != null)
                foreach (string removed in e.RemovedFactions)
                {
                    if (taxes.ActivePolicies.ContainsKey(removed))
                        Audit(data, ParcelTaxEligibilityReader.PolicyEvent, "server", removed, e.GameDays, new { Enabled = false });
                    taxes.EndDissolvedCreditorCycles(removed, e.GameDays);
                }
            foreach (var parcel in parcels.Where(p => !p.IsDraft))
            {
                if (!data.Parcels.TryGetValue(parcel.Id, out var old)) throw new RecoveryRequiredException("Authority parcel history is missing.");
                var next = ParcelInfluenceHistory.Update(parcel.Id, parcel.Subplots.Select(TerritoryRectangle.From), data.Source, [old], data.Clock, e.GameDays);
                data.Parcels[parcel.Id] = next;
                if (taxes?.Cycles.Count > 0)
                    taxes.ObserveEligibility(parcel, ParcelAuthorityResolver.Resolve(next, data.Source, updateChoice: false).GovernorId, e.GameDays);
            }
            foreach (var g in data.Authorizations.Where(g => g.State == "unused" && (!data.Source.Factions.ContainsKey(g.GovernorId) || g.OwnerKind == "faction" && !data.Source.Factions.ContainsKey(g.OwnerId))))
            {
                string id = Guid.NewGuid().ToString("N"); g.State = "revoked"; g.OutcomeId = id;
                Audit(data, "authorization-revoked", "server", g.Id, e.GameDays, new { Reason = "faction-dissolved", SourceEvent = e.Id }, id);
            }
            data.SourceSequence = e.Sequence; data.SourceHash = e.Hash; changed = true;
            Audit(data, "source-reconciled", "server", e.Id, e.GameDays, new { e.Sequence, e.Hash });
        }
        if (data.Source.Fingerprint() != source.Replay().Fingerprint()) throw new RecoveryRequiredException("Cached territorial source state differs from its retained source events.");
        return changed;
    }

    public static void PrepareMutation(ParcelWorldData previous, ParcelWorldData candidate, double days)
    {
        var data = candidate.Authority;
        if (!data.Initialized) return;
        foreach (var parcel in candidate.Parcels.Where(p => !p.IsDraft))
        {
            string shape = TerritoryGeometry.Fingerprint(parcel.Subplots.Select(TerritoryRectangle.From));
            previous.Authority.Parcels.TryGetValue(parcel.Id, out var old);
            if (old != null && JsonSerializer.Serialize(old.Shape) == shape) continue;
            data.Clock = checked(data.Clock + 1);
            var priorParcel = previous.Parcels.SingleOrDefault(p => p.Id == parcel.Id);
            var split = parcel.SubdivisionHistory.LastOrDefault(e => priorParcel == null || !priorParcel.SubdivisionHistory.Any(oldEvent => oldEvent.Id == e.Id));
            var assembly = parcel.AssemblyHistory.LastOrDefault(e => priorParcel == null || !priorParcel.AssemblyHistory.Any(oldEvent => oldEvent.Id == e.Id));
            var origins = new List<ParcelTerritorialState>(); string mode = "continuous";
            if (split != null)
            {
                if (!previous.Authority.Parcels.TryGetValue(split.SourceParcelId, out var source)) throw new RecoveryRequiredException("Subdivision source history unavailable.");
                origins.Add(source); mode = "subdivision";
            }
            else if (assembly != null)
            {
                foreach (string id in assembly.Absorbed.Select(p => p.ParcelId).Prepend(parcel.Id))
                    origins.Add(previous.Authority.Parcels.GetValueOrDefault(id) ?? throw new RecoveryRequiredException("Assembly source authority unavailable."));
            }
            else if (old != null) origins.Add(old);
            var next = ParcelInfluenceHistory.Update(parcel.Id, parcel.Subplots.Select(TerritoryRectangle.From), data.Source, origins, data.Clock, days, mode);
            if (assembly != null)
                RequireAssemblyJurisdiction(origins, next, data.Source);
            data.Parcels[parcel.Id] = next;
            Audit(data, "parcel-footprint", "server", parcel.Id, days, new { Mode = mode, Before = origins, After = next });
        }
        foreach (var id in data.Parcels.Keys.Where(id => !candidate.Parcels.Any(p => p.Id == id && !p.IsDraft)).ToArray())
        {
            Audit(data, "parcel-retired", "server", id, days, new { Before = data.Parcels[id] }); data.Parcels.Remove(id);
        }
    }
}
