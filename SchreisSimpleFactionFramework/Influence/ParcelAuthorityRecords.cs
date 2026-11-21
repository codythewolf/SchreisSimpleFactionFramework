using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text;

namespace FactionFramework;

public sealed class TerritoryInfluencePiece
{
    [JsonRequired] public string FactionId { get; set; } = "";
    [JsonRequired] public TerritoryRectangle Bounds { get; set; }
    [JsonRequired] public long Since { get; set; }
    [JsonRequired] public double GameDays { get; set; }
    [JsonRequired] public string Provenance { get; set; } = "observed";
}
public sealed class TerritoryContinuity
{
    [JsonRequired] public string FactionId { get; set; } = "";
    [JsonRequired] public long Since { get; set; }
    [JsonRequired] public double GameDays { get; set; }
    [JsonRequired] public string Provenance { get; set; } = "observed";
}
public sealed class ParcelTerritorialState
{
    [JsonRequired] public string ParcelId { get; set; } = "";
    [JsonRequired] public List<TerritoryRectangle> Shape { get; set; } = new();
    [JsonRequired] public List<TerritoryInfluencePiece> Pieces { get; set; } = new();
    [JsonRequired] public List<TerritoryContinuity> Continuity { get; set; } = new();
    public string? ChosenFactionId { get; set; }
    public List<string> ChosenTie { get; set; } = new();
}
public sealed class ParcelEstablishmentAuthorization
{
    [JsonRequired] public string Id { get; set; } = "";
    [JsonRequired] public string OwnerKind { get; set; } = "";
    [JsonRequired] public string OwnerId { get; set; } = "";
    [JsonRequired] public string GovernorId { get; set; } = "";
    [JsonRequired] public string Operation { get; set; } = "";
    public string? ParcelId { get; set; }
    public string? BaseGeometry { get; set; }
    [JsonRequired] public List<TerritoryRectangle> Geometry { get; set; } = new();
    [JsonRequired] public string Issuer { get; set; } = "";
    [JsonRequired] public DateTimeOffset IssuedUtc { get; set; }
    public DateTimeOffset? ExpiresUtc { get; set; }
    [JsonRequired] public string State { get; set; } = "unused";
    public string? OutcomeId { get; set; }
    public string? EnemyAuthorityRootId { get; set; }
    public string Scope() => JsonSerializer.Serialize(new { OwnerKind, OwnerId, GovernorId, Operation, ParcelId, BaseGeometry, Geometry });
}
public sealed class ParcelAuthorityEvent
{
    [JsonRequired] public string Id { get; set; } = "";
    [JsonRequired] public string Action { get; set; } = "";
    [JsonRequired] public string Actor { get; set; } = "";
    public string? ReferenceId { get; set; }
    [JsonRequired] public DateTimeOffset Utc { get; set; }
    [JsonRequired] public double GameDays { get; set; }
    [JsonRequired] public string Details { get; set; } = "";
}
public sealed class ParcelAuthorityWorldData
{
    [JsonRequired] public int SchemaVersion { get; set; } = 1;
    [JsonRequired] public bool Initialized { get; set; }
    [JsonRequired] public long Revision { get; set; }
    [JsonRequired] public long Clock { get; set; }
    [JsonRequired] public long SourceSequence { get; set; }
    [JsonRequired] public string SourceHash { get; set; } = new('0', 64);
    [JsonRequired] public TerritorySourceState Source { get; set; } = new();
    [JsonRequired] public Dictionary<string, ParcelTerritorialState> Parcels { get; set; } = new();
    [JsonRequired] public List<ParcelEstablishmentAuthorization> Authorizations { get; set; } = new();
    [JsonRequired] public List<ParcelAuthorityEvent> Events { get; set; } = new();
    [JsonRequired] public string StateHash { get; set; } = "";
    public ParcelAuthorityWorldData Copy() => JsonSerializer.Deserialize<ParcelAuthorityWorldData>(JsonSerializer.Serialize(this))!;
    // The newest commit contains this checksum, so cover every preceding event rather than hashing that final event recursively.
    private string Checksum(bool committed = false) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
    {
        SchemaVersion, Initialized, Revision, Clock, SourceSequence, SourceHash, Source, Parcels, Authorizations,
        Evidence = Events.Take(Events.Count - (committed ? 1 : 0))
    }))));
    internal void Seal(double days)
    {
        if (!Initialized) return;
        string before = StateHash; StateHash = Checksum();
        ParcelAuthorityEngine.Audit(this, "state-committed", "server", null, days, new { Before = before, After = StateHash });
    }
    public void Validate(IReadOnlyList<ParcelRecord> parcels, IReadOnlyList<string> completed)
    {
        if (JsonSerializer.SerializeToUtf8Bytes(this).Length > 64 * 1024 * 1024)
            throw new InvalidOperationException("Parcel authority history exceeds its storage safeguard; administrator review required.");
        if (SchemaVersion != 1 || Revision < 0 || Clock < 0 || SourceSequence < 0 || SourceHash == null || SourceHash.Length != 64 || Source == null || Parcels == null || Authorizations == null || Events == null)
            throw new InvalidOperationException("Invalid parcel authority register.");
        if (!Initialized && (Clock != 0 || SourceSequence != 0 || Parcels.Count != 0 || Authorizations.Count != 0 || Events.Count != 0 || Source.Factions.Count != 0 || Source.SoIs.Count != 0))
            throw new InvalidOperationException("Uninitialized authority register contains history.");
        Source.Validate();
        if (Initialized)
        {
            if (Events.Count == 0 || Events[^1].Action != "state-committed") throw new InvalidOperationException("Missing committed authority evidence.");
            if (StateHash != Checksum(committed: true)) throw new InvalidOperationException("Parcel authority state/history differs from its committed evidence.");
            var seal = Events[^1];
            using var proof = JsonDocument.Parse(seal.Details);
            if (proof.RootElement.GetProperty("After").GetString() != StateHash) throw new InvalidOperationException("Authority commit proof mismatch.");
        }
        if (Initialized && !Parcels.Keys.OrderBy(v => v).SequenceEqual(parcels.Where(p => !p.IsDraft).Select(p => p.Id).OrderBy(v => v))) throw new InvalidOperationException("Authority records disagree with registered parcels.");
        foreach (var pair in Parcels)
        {
            var state = pair.Value; var parcel = parcels.Single(p => p.Id == pair.Key);
            if (state == null || state.ParcelId != pair.Key || state.Shape == null || state.Pieces == null || state.Continuity == null || state.ChosenTie == null
                || JsonSerializer.Serialize(state.Shape) != TerritoryGeometry.Fingerprint(parcel.Subplots.Select(TerritoryRectangle.From))
                || state.Continuity.Select(c => c.FactionId).Distinct().Count() != state.Continuity.Count) throw new InvalidOperationException("Invalid authority parcel footprint/history.");
            foreach (var continuity in state.Continuity)
                if (continuity == null || !Source.Factions.ContainsKey(continuity.FactionId) || continuity.Since < 1 || continuity.Since > Clock || !double.IsFinite(continuity.GameDays) || continuity.GameDays < 0 || continuity.Provenance is not ("tracked" or "observed")) throw new InvalidOperationException("Invalid parcel influence continuity.");
            foreach (var piece in state.Pieces)
                if (piece == null || !state.Continuity.Any(c => c.FactionId == piece.FactionId) || piece.Since < 1 || piece.Since > Clock || !double.IsFinite(piece.GameDays) || piece.GameDays < 0 || piece.Provenance is not ("tracked" or "observed")) throw new InvalidOperationException("Invalid spatial influence history.");
            foreach (var group in state.Pieces.GroupBy(p => p.FactionId))
            {
                if (TerritoryGeometry.Area(group.Select(p => p.Bounds)) != group.Sum(p => p.Bounds.Area) || TerritoryGeometry.Subtract(group.Select(p => p.Bounds), state.Shape).Count != 0)
                    throw new InvalidOperationException("Overlapping/out-of-parcel influence provenance.");
            }
            var actualFactions = new HashSet<string>();
            foreach (var group in Source.SoIs.Values.Where(s => s.Active).GroupBy(s => s.FactionId))
            {
                var coverage = TerritoryGeometry.Intersect(state.Shape, group.Select(s => s.Bounds));
                if (coverage.Count == 0) continue;
                actualFactions.Add(group.Key);
                if (JsonSerializer.Serialize(coverage) != TerritoryGeometry.Fingerprint(state.Pieces.Where(p => p.FactionId == group.Key).Select(p => p.Bounds)))
                    throw new InvalidOperationException("Spatial history disagrees with actual SoI coverage.");
            }
            if (!actualFactions.SetEquals(state.Continuity.Select(c => c.FactionId))) throw new InvalidOperationException("Missing or phantom influence continuity.");
            ParcelAuthorityResolver.Resolve(state, Source, updateChoice: false);
        }
        var ids = new HashSet<string>();
        foreach (var e in Events)
            if (e == null || !Guid.TryParseExact(e.Id, "N", out _) || !ids.Add(e.Id) || string.IsNullOrWhiteSpace(e.Action) || string.IsNullOrWhiteSpace(e.Actor) || e.Utc == default || !double.IsFinite(e.GameDays) || e.GameDays < 0 || e.Details == null)
                throw new InvalidOperationException("Invalid authority audit evidence.");
        foreach (var g in Authorizations)
        {
            if (g == null || !Guid.TryParseExact(g.Id, "N", out _) || !ids.Add(g.Id) || g.OwnerKind is not ("player" or "faction") || string.IsNullOrWhiteSpace(g.OwnerId)
                || !Guid.TryParseExact(g.GovernorId, "N", out _) || g.Operation is not ("acquire" or "expand") || g.Geometry == null || g.Geometry.Count == 0
                || g.Operation == "expand" && (!Guid.TryParseExact(g.ParcelId, "N", out _) || g.BaseGeometry == null)
                || g.Operation == "acquire" && (g.ParcelId != null || g.BaseGeometry != null) || g.IssuedUtc == default || g.ExpiresUtc <= g.IssuedUtc || string.IsNullOrWhiteSpace(g.Issuer)
                || g.EnemyAuthorityRootId != null && (g.OwnerKind != "faction" || !Guid.TryParseExact(g.EnemyAuthorityRootId, "N", out _))
                || g.State is not ("unused" or "revoked" or "consumed") || (g.State == "unused" ? g.OutcomeId != null || !Source.Factions.ContainsKey(g.GovernorId) : !Guid.TryParseExact(g.OutcomeId, "N", out _)))
                throw new InvalidOperationException("Invalid establishment authorization.");
            if (JsonSerializer.Serialize(g.Geometry) != TerritoryGeometry.Fingerprint(g.Geometry)) throw new InvalidOperationException("Authorization boundaries are not canonical.");
            if (!Events.Any(e => e.Action == "authorization-issued" && e.ReferenceId == g.Id)) throw new InvalidOperationException("Missing authorization issuance evidence.");
            if (g.State == "consumed" && (!completed.Contains(g.OutcomeId!) || !Events.Any(e => e.Action == "authorization-consumed" && e.ReferenceId == g.Id && e.Id == g.OutcomeId)))
                throw new InvalidOperationException("Authorization consumption lacks its parcel outcome.");
            if (g.State == "revoked" && !Events.Any(e => e.Id == g.OutcomeId && e.ReferenceId == g.Id && e.Action == "authorization-revoked")) throw new InvalidOperationException("Missing authorization revocation evidence.");
        }
    }
}

public sealed record ParcelAuthorityResolution(string Status, string? GovernorId, List<string> Candidates, List<string> Explanation);
public static class ParcelAuthorityResolver
{
    public static ParcelAuthorityResolution Resolve(ParcelTerritorialState state, TerritorySourceState source, bool updateChoice = true)
    {
        var candidates = state.Continuity.ToList(); var explanation = new List<string>();
        if (candidates.Any(c => !source.Factions.ContainsKey(c.FactionId))) throw new InvalidOperationException("Authority candidate faction unavailable.");
        void Filter(string reason, System.Func<TerritoryContinuity, bool> predicate)
        { candidates = candidates.Where(predicate).ToList(); explanation.Add(reason + ": " + string.Join(", ", candidates.Select(c => c.FactionId))); }
        if (candidates.Count > 0)
        {
            long earliest = candidates.Min(c => c.Since); Filter("Earliest continuous influence", c => c.Since == earliest);
            if (candidates.Any(c => source.Factions[c.FactionId].Category == FactionCategory.Residence)) Filter("Settlement category", c => source.Factions[c.FactionId].Category == FactionCategory.Residence);
            var remaining = candidates.Select(c => c.FactionId).ToHashSet(StringComparer.Ordinal);
            Filter("Ancestor precedence", c => !Ancestors(source, c.FactionId).Any(remaining.Contains));
            var areas = candidates.ToDictionary(c => c.FactionId, c => state.Pieces.Where(p => p.FactionId == c.FactionId).Sum(p => p.Bounds.Area));
            long greatest = areas.Values.Max(); Filter("Unique coverage", c => areas[c.FactionId] == greatest);
        }
        var tied = candidates.Select(c => c.FactionId).OrderBy(v => v, StringComparer.Ordinal).ToList();
        bool validChoice = tied.Count > 1 && state.ChosenFactionId != null && tied.Contains(state.ChosenFactionId) && state.ChosenTie.SequenceEqual(tied);
        if (!validChoice && (state.ChosenFactionId != null || state.ChosenTie.Count > 0))
        {
            if (!updateChoice) throw new InvalidOperationException("Stored authority choice no longer matches its final tie.");
            state.ChosenFactionId = null; state.ChosenTie.Clear();
        }
        return new(tied.Count == 0 ? "ungoverned" : tied.Count == 1 || validChoice ? "resolved" : "awaiting-choice", tied.Count == 1 ? tied[0] : validChoice ? state.ChosenFactionId : null, tied, explanation);
    }
    public static IEnumerable<string> Ancestors(TerritorySourceState source, string id)
    {
        var seen = new HashSet<string>();
        while (source.Factions.TryGetValue(id, out var faction) && faction.ParentId != null)
        { if (!seen.Add(faction.ParentId)) throw new InvalidOperationException("Authority hierarchy cycle."); yield return faction.ParentId; id = faction.ParentId; }
    }
}

public static class ParcelInfluenceHistory
{
    public static ParcelTerritorialState Update(string parcelId, IEnumerable<TerritoryRectangle> shape, TerritorySourceState source,
        IReadOnlyList<ParcelTerritorialState> origins, long order, double days, string mode = "continuous", string provenance = "observed")
    {
        var result = new ParcelTerritorialState { ParcelId = parcelId, Shape = TerritoryGeometry.Union(shape) };
        foreach (var group in source.SoIs.Values.Where(s => s.Active).GroupBy(s => s.FactionId))
        {
            var coverage = TerritoryGeometry.Intersect(result.Shape, group.Select(s => s.Bounds)); if (coverage.Count == 0) continue;
            var oldPieces = origins.SelectMany(s => s.Pieces).Where(p => p.FactionId == group.Key).ToArray();
            foreach (var old in oldPieces)
                foreach (var r in TerritoryGeometry.Intersect([old.Bounds], coverage)) result.Pieces.Add(new() { FactionId = group.Key, Bounds = r, Since = old.Since, GameDays = old.GameDays, Provenance = old.Provenance });
            foreach (var r in TerritoryGeometry.Subtract(coverage, oldPieces.Select(p => p.Bounds))) result.Pieces.Add(new() { FactionId = group.Key, Bounds = r, Since = order, GameDays = days, Provenance = provenance });
            // Origins are disjoint parcel footprints; canonicalize each date group without moving history into another date.
            var ownPieces = result.Pieces.Where(p => p.FactionId == group.Key).ToArray();
            result.Pieces.RemoveAll(p => p.FactionId == group.Key);
            foreach (var dated in ownPieces.GroupBy(p => (p.Since, p.GameDays, p.Provenance)))
                foreach (var r in TerritoryGeometry.Union(dated.Select(p => p.Bounds))) result.Pieces.Add(new() { FactionId = group.Key, Bounds = r, Since = dated.Key.Since, GameDays = dated.Key.GameDays, Provenance = dated.Key.Provenance });
            var previous = mode == "subdivision" ? null : origins.SelectMany(s => s.Continuity).Where(c => c.FactionId == group.Key).MinBy(c => c.Since);
            var oldest = result.Pieces.Where(p => p.FactionId == group.Key).MinBy(p => p.Since)!;
            result.Continuity.Add(new() { FactionId = group.Key, Since = previous?.Since ?? oldest.Since, GameDays = previous?.GameDays ?? oldest.GameDays, Provenance = previous?.Provenance ?? oldest.Provenance });
        }
        var own = origins.FirstOrDefault(s => s.ParcelId == parcelId)
            ?? (mode == "subdivision" && origins.Count == 1 ? origins[0] : null);
        if (own != null) { result.ChosenFactionId = own.ChosenFactionId; result.ChosenTie = new(own.ChosenTie); }
        ParcelAuthorityResolver.Resolve(result, source);
        return result;
    }
}
