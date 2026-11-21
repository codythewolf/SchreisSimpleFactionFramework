using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FactionFramework;

public enum EstablishmentPlayerEligibility { Unrestricted = 0, FullMember = 1 }
public sealed class FactionEstablishmentPolicy
{
    [JsonRequired] public bool AllowForeignNeutralFactions { get; set; }
    [JsonRequired] public EstablishmentPlayerEligibility PlayerEligibility { get; set; }
    [JsonRequired] public long ChangeSequence { get; set; }
    public FactionEstablishmentPolicy Copy() => JsonSerializer.Deserialize<FactionEstablishmentPolicy>(JsonSerializer.Serialize(this))!;
    public void Validate() { if (!Enum.IsDefined(PlayerEligibility) || ChangeSequence < 0) throw new InvalidOperationException("Invalid establishment policy."); }
}
public sealed record TerritoryFaction(string Id, string TypeId, FactionCategory Category, string? ParentId, List<string> Affiliations, FactionEstablishmentPolicy Policy);
public sealed record TerritorySoI(string Id, string FactionId, int Dimension, TerritoryRectangle Bounds, bool Active);
public sealed class TerritorySourceState
{
    public Dictionary<string, TerritoryFaction> Factions { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, TerritorySoI> SoIs { get; set; } = new(StringComparer.Ordinal);
    public TerritorySourceState Copy() => JsonSerializer.Deserialize<TerritorySourceState>(JsonSerializer.Serialize(this))!;
    public static TerritorySourceState Capture(FactionWorldData world, FactionTypeService types)
    {
        var state = new TerritorySourceState();
        foreach (var f in world.Factions)
        {
            if (!types.TryGetType(f.TypeId, out var type)) throw new InvalidOperationException("Missing territorial faction type: " + f.TypeId);
            state.Factions.Add(f.Id, new(f.Id, f.TypeId, type.Category, f.ParentResidenceId, f.AffiliatedResidenceIds.OrderBy(v => v, StringComparer.Ordinal).ToList(), f.EstablishmentPolicy.Copy()));
        }
        foreach (var r in world.Influence.Records) state.SoIs.Add(r.Id, new(r.Id, r.FactionId, r.Dimension, TerritoryRectangle.From(r), r.Active));
        return state;
    }
    public string Fingerprint() => JsonSerializer.Serialize(new { Factions = Factions.Values.OrderBy(f => f.Id, StringComparer.Ordinal), SoIs = SoIs.Values.OrderBy(s => s.Id, StringComparer.Ordinal) });
    public void Validate()
    {
        foreach (var pair in Factions)
        {
            var f = pair.Value;
            if (f == null || pair.Key != f.Id || !Guid.TryParseExact(f.Id, "N", out _) || !Enum.IsDefined(f.Category) || string.IsNullOrWhiteSpace(f.TypeId)
                || f.Policy == null || f.Affiliations == null || f.Affiliations.Distinct().Count() != f.Affiliations.Count
                || f.Affiliations.Any(id => !Factions.ContainsKey(id)) || f.ParentId != null && !Factions.ContainsKey(f.ParentId)) throw new InvalidOperationException("Invalid territorial faction evidence.");
            f.Policy.Validate(); var seen = new HashSet<string>(); var current = f;
            while (current.ParentId != null) { if (!seen.Add(current.Id)) throw new InvalidOperationException("Territorial hierarchy cycle."); current = Factions[current.ParentId]; }
        }
        foreach (var pair in SoIs)
        {
            var s = pair.Value;
            if (s == null || pair.Key != s.Id || !Guid.TryParseExact(s.Id, "N", out _) || !Factions.ContainsKey(s.FactionId) || s.Dimension != 0) throw new InvalidOperationException("Invalid territorial SoI evidence.");
            s.Bounds.Validate();
        }
    }
}
public sealed class TerritorySourceEvent
{
    [JsonRequired] public string Id { get; set; } = "";
    [JsonRequired] public long Sequence { get; set; }
    [JsonRequired] public double GameDays { get; set; }
    [JsonRequired] public string Actor { get; set; } = "system";
    [JsonRequired] public string Action { get; set; } = "territorial change";
    [JsonRequired] public string PreviousHash { get; set; } = "";
    [JsonRequired] public string Hash { get; set; } = "";
    [JsonRequired] public List<TerritoryFaction> Factions { get; set; } = new();
    [JsonRequired] public List<string> RemovedFactions { get; set; } = new();
    [JsonRequired] public List<TerritorySoI> SoIs { get; set; } = new();
    [JsonRequired] public List<string> RemovedSoIs { get; set; } = new();
    public string Checksum() => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { Id, Sequence, GameDays, Actor, Action, PreviousHash, Factions, RemovedFactions, SoIs, RemovedSoIs }))));
    public void Apply(TerritorySourceState state)
    {
        if (Factions == null || RemovedFactions == null || SoIs == null || RemovedSoIs == null || Factions.Any(f => f == null) || SoIs.Any(s => s == null)
            || Factions.Select(f => f.Id).Concat(RemovedFactions).Distinct().Count() != Factions.Count + RemovedFactions.Count
            || SoIs.Select(s => s.Id).Concat(RemovedSoIs).Distinct().Count() != SoIs.Count + RemovedSoIs.Count) throw new InvalidOperationException("Invalid territorial delta.");
        foreach (var id in RemovedSoIs) if (!state.SoIs.Remove(id)) throw new InvalidOperationException("Missing removed territorial SoI.");
        foreach (var id in RemovedFactions) if (!state.Factions.Remove(id)) throw new InvalidOperationException("Missing removed territorial faction.");
        foreach (var f in Factions) state.Factions[f.Id] = f;
        foreach (var s in SoIs) state.SoIs[s.Id] = s;
        state.Validate();
    }
}
public sealed class TerritoryOutboxData
{
    [JsonRequired] public int SchemaVersion { get; set; } = 1;
    [JsonRequired] public long Sequence { get; set; }
    [JsonRequired] public List<TerritorySourceEvent> Events { get; set; } = new();
    public TerritoryOutboxData Copy() => JsonSerializer.Deserialize<TerritoryOutboxData>(JsonSerializer.Serialize(this))!;
    private static readonly string EmptyHash = new('0', 64);
    internal static string UpgradeWorldJson(string json)
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(json)!;
        int version = root["SchemaVersion"]!.GetValue<int>();
        if (version is < 2 or > 8) return json;
        if (root["Territory"] is { } existing)
        {
            var unexpected = existing.Deserialize<TerritoryOutboxData>();
            if (unexpected == null || unexpected.Sequence != 0 || unexpected.Events.Count != 0) throw new InvalidOperationException("Unexpected authority history in legacy faction data; preserved.");
        }
        root["Territory"] = JsonSerializer.SerializeToNode(new TerritoryOutboxData());
        foreach (var faction in root["Factions"]!.AsArray())
            if (faction!["EstablishmentPolicy"] == null) faction["EstablishmentPolicy"] = JsonSerializer.SerializeToNode(new FactionEstablishmentPolicy());
        return root.ToJsonString();
    }
    public TerritorySourceState Replay()
    {
        if (SchemaVersion != 1 || Sequence < 0 || Events == null || Sequence != Events.Count) throw new InvalidOperationException("Invalid territorial outbox.");
        var state = new TerritorySourceState(); long sequence = 0; string previous = EmptyHash; var ids = new HashSet<string>();
        foreach (var e in Events)
        {
            if (e == null || !Guid.TryParseExact(e.Id, "N", out _) || !ids.Add(e.Id) || e.Sequence != ++sequence || e.PreviousHash != previous
                || string.IsNullOrWhiteSpace(e.Actor) || string.IsNullOrWhiteSpace(e.Action)
                || !double.IsFinite(e.GameDays) || e.GameDays < 0 || e.Hash != e.Checksum()) throw new InvalidOperationException("Territorial source history is missing or contradictory.");
            e.Apply(state); previous = e.Hash;
        }
        return state;
    }
    public void Capture(TerritorySourceState previous, TerritorySourceState next, double gameDays, string actor = "system", string action = "territorial change")
    {
        var e = new TerritorySourceEvent { Id = Guid.NewGuid().ToString("N"), Sequence = checked(Sequence + 1), GameDays = gameDays, Actor = actor, Action = action, PreviousHash = Events.LastOrDefault()?.Hash ?? EmptyHash };
        e.RemovedFactions = previous.Factions.Keys.Except(next.Factions.Keys).OrderBy(v => v, StringComparer.Ordinal).ToList();
        e.RemovedSoIs = previous.SoIs.Keys.Except(next.SoIs.Keys).OrderBy(v => v, StringComparer.Ordinal).ToList();
        e.Factions = next.Factions.Values.Where(f => !previous.Factions.TryGetValue(f.Id, out var old) || JsonSerializer.Serialize(f) != JsonSerializer.Serialize(old)).OrderBy(f => f.Id, StringComparer.Ordinal).ToList();
        e.SoIs = next.SoIs.Values.Where(s => !previous.SoIs.TryGetValue(s.Id, out var old) || old != s).OrderBy(s => s.Id, StringComparer.Ordinal).ToList();
        if (e.RemovedFactions.Count + e.RemovedSoIs.Count + e.Factions.Count + e.SoIs.Count == 0) return;
        e.Hash = e.Checksum(); Events.Add(e); Sequence = e.Sequence;
        if (JsonSerializer.SerializeToUtf8Bytes(this).Length > 64 * 1024 * 1024) throw new InvalidOperationException("Territorial source history exceeds its storage safeguard.");
    }
}

public sealed class TerritoryMutationConflictException : InvalidOperationException
{
    public TerritoryMutationConflictException() : base("Territorial/faction state cannot change during a parcel projection; retry afterward.") { }
}
public sealed class TerritoryMutationGate
{
    private int projections;
    public IDisposable Projection()
    { projections++; return new Lease(this); }
    public void CheckSource(bool sensitiveChange)
    { if (sensitiveChange && projections != 0) throw new TerritoryMutationConflictException(); }
    private sealed class Lease : IDisposable
    {
        private TerritoryMutationGate? gate;
        public Lease(TerritoryMutationGate gate) { this.gate = gate; }
        public void Dispose() { if (gate != null) { gate.projections--; gate = null; } }
    }
}
