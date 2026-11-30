using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FactionFramework;

public sealed class FactionAge
{
    [JsonRequired] public double SinceGameDays { get; set; }
    [JsonRequired] public string Source { get; set; } = "tracked";
    public void Validate()
    { if (!double.IsFinite(SinceGameDays) || SinceGameDays < 0 || Source is not ("founded" or "tracked" or "corrected")) throw new InvalidOperationException("Invalid faction age provenance."); }
}

public sealed class InfluenceRecord
{
    [JsonRequired] public string Id { get; set; } = "";
    [JsonRequired] public string FactionId { get; set; } = "";
    [JsonRequired] public string Name { get; set; } = "";
    [JsonRequired] public int Dimension { get; set; }
    [JsonRequired] public int X { get; set; }
    [JsonRequired] public int Y { get; set; }
    [JsonRequired] public int Z { get; set; }
    [JsonRequired] public int Reach { get; set; }
    [JsonRequired] public double FoundedGameDays { get; set; }
    [JsonRequired] public long FoundedSequence { get; set; }
    [JsonRequired] public bool Active { get; set; }
    [JsonRequired] public string StateReason { get; set; } = "";
    [JsonIgnore] public long Area => checked(4L * Reach * Reach);
    public void ValidateBounds(int sizeX, int sizeY, int sizeZ)
    {
        if (Dimension != 0 || Reach < 1 || Reach > 100000 || Y < 0 || Y >= sizeY
            || (long)X - Reach < 0 || (long)Z - Reach < 0 || (long)X + Reach > sizeX || (long)Z + Reach > sizeZ)
            throw new InvalidOperationException("The whole SoI square must fit inside the main world's boundaries.");
    }
}

public sealed class InfluenceGrant
{
    [JsonRequired] public string Id { get; set; } = "";
    [JsonRequired] public string FactionId { get; set; } = "";
    [JsonRequired] public string Issuer { get; set; } = "";
    [JsonRequired] public DateTimeOffset IssuedUtc { get; set; }
    public DateTimeOffset? ExpiresUtc { get; set; }
    [JsonRequired] public string State { get; set; } = "unused";
    public string? OperationId { get; set; }
}

public sealed class InfluenceOperation
{
    [JsonRequired] public string Id { get; set; } = "";
    [JsonRequired] public string Kind { get; set; } = "";
    [JsonRequired] public string FactionId { get; set; } = "";
    public string? InfluenceId { get; set; }
    [JsonRequired] public string Actor { get; set; } = "";
    [JsonRequired] public DateTimeOffset Utc { get; set; }
    [JsonRequired] public double GameDays { get; set; }
    [JsonRequired] public string Details { get; set; } = "";
}

public sealed class InfluenceShortage
{
    [JsonRequired] public string Id { get; set; } = "";
    [JsonRequired] public string FactionId { get; set; } = "";
    [JsonRequired] public DateTimeOffset StartedUtc { get; set; }
    [JsonRequired] public DateTimeOffset DeadlineUtc { get; set; }
    [JsonRequired] public int GraceDays { get; set; }
    [JsonRequired] public int FullMembersAtStart { get; set; }
    [JsonRequired] public long RequiredMembersAtStart { get; set; }
    [JsonRequired] public int ActiveAtStart { get; set; }
    [JsonRequired] public string Reason { get; set; } = "membership maintenance";
}

public sealed class InfluencePaymentEvidence
{
    [JsonRequired] public List<CurrencyCost> Costs { get; set; } = new();
    [JsonRequired] public string? Ledger { get; set; }
    public string? JournalOrder { get; set; }
    public static InfluencePaymentEvidence Read(InfluenceOperation operation)
    {
        using var document = JsonDocument.Parse(operation.Details);
        var payment = JsonSerializer.Deserialize<InfluencePaymentEvidence>(document.RootElement.GetProperty("Payment").GetString()!)
            ?? throw new InvalidOperationException("Missing SoI financial evidence.");
        if (payment.Costs == null || payment.Costs.Count > 64 || payment.Costs.Any(c => c == null || !CurrencyCatalogue.IsId(c.CurrencyId) || c.BaseUnits < 1 || c.BaseUnits > CurrencyMath.MaxValue)
            || payment.Costs.Select(c => c.CurrencyId).Distinct().Count() != payment.Costs.Count
            || payment.Ledger != null && (!Guid.TryParseExact(payment.Ledger,"N",out _) || payment.Costs.Count == 0)
            || payment.JournalOrder != null && (payment.JournalOrder.Length != 64 || !payment.JournalOrder.All(char.IsAsciiHexDigit)))
            throw new InvalidOperationException("Invalid SoI financial evidence.");
        return payment;
    }
}

public sealed class InfluenceWorldData
{
    [JsonRequired] public int SchemaVersion { get; set; } = 2;
    [JsonRequired] public long Revision { get; set; }
    [JsonRequired] public long Sequence { get; set; }
    [JsonRequired] public List<InfluenceRecord> Records { get; set; } = new();
    [JsonRequired] public List<InfluenceGrant> Grants { get; set; } = new();
    [JsonRequired] public List<InfluenceOperation> Operations { get; set; } = new();
    [JsonRequired] public List<InfluenceShortage> Shortages { get; set; } = new();
    public InfluenceUpkeepData Upkeep { get; set; } = new();
    public InfluenceWorldData Copy() => JsonSerializer.Deserialize<InfluenceWorldData>(JsonSerializer.Serialize(this))!;
    [JsonIgnore] public bool HasState => Records.Count != 0 || Grants.Count != 0 || Operations.Count != 0 || Shortages.Count != 0 || Revision != 0 || Sequence != 0;
    internal static string UpgradeLegacyJson(string json, out bool migrated)
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(json)!;
        migrated = root["Influence"] is System.Text.Json.Nodes.JsonObject component && component["SchemaVersion"]?.GetValue<int>() == 1;
        if (!migrated) return json;
        var influence = root["Influence"]!.AsObject();
        if (influence.ContainsKey("Shortages")) throw new InvalidOperationException("Unexpected maintenance data in a version 1 SoI register; saved bytes preserved.");
        influence["SchemaVersion"] = 2;
        influence["Shortages"] = new System.Text.Json.Nodes.JsonArray();
        return root.ToJsonString();
    }
    public void Validate(IReadOnlyList<FactionRecord> factions, int x, int y, int z)
    {
        if (SchemaVersion != 2 || Revision < 0 || Sequence < 0 || Records == null || Grants == null || Operations == null || Shortages == null) throw new InvalidOperationException("Invalid SoI register.");
        var ids = new HashSet<string>(); var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var origins = new HashSet<string>(); var sequences = new HashSet<long>();
        foreach (var r in Records)
        {
            if (r == null || !Guid.TryParseExact(r.Id, "N", out _) || !ids.Add(r.Id) || !factions.Any(f => f.Id == r.FactionId)
                || ParcelWorldData.ValidateName(r.Name) != r.Name || !names.Add(r.FactionId + ":" + r.Name)
                || !origins.Add($"{r.FactionId}:{r.Dimension}:{r.X}:{r.Z}") || !double.IsFinite(r.FoundedGameDays) || r.FoundedGameDays < 0
                || r.FoundedSequence < 1 || r.FoundedSequence > Sequence || !sequences.Add(r.FoundedSequence) || string.IsNullOrWhiteSpace(r.StateReason))
                throw new InvalidOperationException("Invalid or duplicate SoI record.");
            r.ValidateBounds(x, y, z);
        }
        foreach (var g in Grants)
            if (g == null || !Guid.TryParseExact(g.Id, "N", out _) || !ids.Add(g.Id) || !Guid.TryParseExact(g.FactionId, "N", out _)
                || string.IsNullOrWhiteSpace(g.Issuer) || g.IssuedUtc == default || g.ExpiresUtc <= g.IssuedUtc || g.State is not ("unused" or "consumed" or "revoked")
                || (g.State == "unused" ? g.OperationId != null || !factions.Any(f => f.Id == g.FactionId) : !Guid.TryParseExact(g.OperationId, "N", out _)))
                throw new InvalidOperationException("Invalid founding grant.");
        var operations = new HashSet<string>();
        foreach (var o in Operations)
            if (o == null || !Guid.TryParseExact(o.Id, "N", out _) || !operations.Add(o.Id) || !Guid.TryParseExact(o.FactionId, "N", out _)
                || o.InfluenceId != null && !Guid.TryParseExact(o.InfluenceId, "N", out _) || string.IsNullOrWhiteSpace(o.Actor) || o.Utc == default
                || !double.IsFinite(o.GameDays) || o.GameDays < 0 || o.Details == null
                || o.Kind is not ("found" or "relocate" or "delete" or "disable" or "activate" or "grant" or "revokegrant" or "correctage" or "updatereach" or "dissolve" or "shortage-start" or "shortage-recovered" or "shortage-disable" or "financial-state"))
                throw new InvalidOperationException("Invalid SoI operation evidence.");
        foreach (var g in Grants.Where(g => g.State != "unused"))
            if (!Operations.Any(o => o.Id == g.OperationId && o.FactionId == g.FactionId && o.Kind == (g.State == "consumed" ? "found" : "revokegrant")))
                throw new InvalidOperationException("Grant lacks matching completion evidence.");
        var foundations = new Dictionary<string, InfluenceOperation>(StringComparer.Ordinal);
        foreach (var operation in Operations.Where(o => o.Kind is "found" or "relocate"))
        {
            if (operation.InfluenceId == null || operation.Kind == "found" && !foundations.TryAdd(operation.InfluenceId, operation))
                throw new InvalidOperationException("Missing or duplicate SoI foundation identity.");
            InfluencePaymentEvidence.Read(operation);
        }
        foreach (var r in Records)
        {
            if (!foundations.TryGetValue(r.Id, out var foundation) || foundation.FactionId != r.FactionId)
                throw new InvalidOperationException("SoI record lacks its retained founding outcome.");
            if (names.Contains(r.FactionId + ":" + r.Id) && !r.Name.Equals(r.Id, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("SoI names cannot shadow another SoI ID.");
        }
        foreach (var grant in Grants.Where(g => g.State == "consumed"))
        {
            using var details = JsonDocument.Parse(Operations.Single(o => o.Id == grant.OperationId).Details);
            if (details.RootElement.GetProperty("Grant").GetString() != grant.Id)
                throw new InvalidOperationException("Consumed grant differs from its founding outcome.");
        }
        var shortageFactions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var shortage in Shortages)
        {
            if (shortage == null || !Guid.TryParseExact(shortage.Id, "N", out _) || !ids.Add(shortage.Id) || !shortageFactions.Add(shortage.FactionId)
                || !factions.Any(f => f.Id == shortage.FactionId) || shortage.StartedUtc == default || shortage.GraceDays < 0 || shortage.GraceDays > 3650
                || shortage.DeadlineUtc != shortage.StartedUtc.AddDays(shortage.GraceDays) || shortage.FullMembersAtStart < 0
                || shortage.RequiredMembersAtStart <= shortage.FullMembersAtStart || shortage.ActiveAtStart < 1 || shortage.Reason != "membership maintenance"
                || !Operations.Any(o => o.Id == shortage.Id && o.FactionId == shortage.FactionId && o.Kind == "shortage-start"))
                throw new InvalidOperationException("Invalid or unproven SoI shortage deadline.");
        }
        // Retained outcomes also prove an outstanding deadline was not omitted or extended in a restored snapshot.
        var pending = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var operation in Operations)
        {
            if (operation.Kind == "dissolve") { pending.Remove(operation.FactionId); continue; }
            if (operation.Kind is not ("shortage-start" or "shortage-recovered" or "shortage-disable")) continue;
            using var document = JsonDocument.Parse(operation.Details);
            var episode = document.RootElement.GetProperty("Shortage").Deserialize<InfluenceShortage>() ?? throw new InvalidOperationException("Missing shortage history.");
            string evidence = JsonSerializer.Serialize(episode);
            if (episode.FactionId != operation.FactionId) throw new InvalidOperationException("Shortage history belongs to another faction.");
            if (operation.Kind == "shortage-start")
            {
                if (episode.Id != operation.Id || operation.Utc != episode.StartedUtc || !pending.TryAdd(operation.FactionId, evidence))
                    throw new InvalidOperationException("A continuous SoI shortage cannot restart its deadline.");
            }
            else if (!pending.Remove(operation.FactionId, out string? expected) || expected != evidence)
                throw new InvalidOperationException("Shortage resolution differs from its original deadline.");
        }
        if (pending.Count != Shortages.Count || Shortages.Any(s => pending.GetValueOrDefault(s.FactionId) != JsonSerializer.Serialize(s)))
            throw new InvalidOperationException("Outstanding SoI shortages disagree with retained maintenance history.");
    }
}
