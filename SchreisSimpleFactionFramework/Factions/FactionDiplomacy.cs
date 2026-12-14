using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FactionFramework;

public enum DiplomaticStatus { Neutral = 0, Allied = 1, Hostile = 2 }

public sealed class DiplomaticRelationship
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string FirstId { get; set; } = "";
    public string SecondId { get; set; } = "";
    public DiplomaticStatus Status { get; set; }
    public long StartedUtc { get; set; }
    public long? EndedUtc { get; set; }
    public string Reason { get; set; } = "";
    public string? EndReason { get; set; }
    public bool Connects(string a, string b) => FirstId == a && SecondId == b || FirstId == b && SecondId == a;
}

public sealed class DiplomaticProposal
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string FromId { get; set; } = "";
    public string ToId { get; set; } = "";
    public string FromLeader { get; set; } = "";
    public string ToLeader { get; set; } = "";
    public DiplomaticStatus Requested { get; set; }
    public long CreatedUtc { get; set; }
    public long ExpiresUtc { get; set; }
    public string State { get; set; } = "pending";
    public string Reason { get; set; } = "";
}

public sealed class DiplomaticHostingApproval
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string RootId { get; set; } = "";
    public string RootLeader { get; set; } = "";
    public string ChildId { get; set; } = "";
    public string ChildLeader { get; set; } = "";
    public string ParentId { get; set; } = "";
    public string ParentLeader { get; set; } = "";
    public string Basis { get; set; } = "";
    public long CreatedUtc { get; set; }
    public long ExpiresUtc { get; set; }
    public string State { get; set; } = "pending";
}

/// <summary>One symmetric source of truth. Neutral has no active relationship record.</summary>
public sealed class FactionDiplomacyData
{
    public List<DiplomaticRelationship> Relationships { get; set; } = new();
    public List<DiplomaticProposal> Proposals { get; set; } = new();
    public List<DiplomaticHostingApproval> HostingApprovals { get; set; } = new();
    public FactionDiplomacyData Copy() => JsonSerializer.Deserialize<FactionDiplomacyData>(JsonSerializer.Serialize(this))!;

    public static string Root(IEnumerable<FactionRecord> factions, string id)
        => RootOf(factions.ToDictionary(f => f.Id, StringComparer.Ordinal), id);

    internal static string RootOf(IReadOnlyDictionary<string, FactionRecord> records, string id)
    {
        // A valid chain reaches its root after visiting at most records.Count factions.
        for (int remaining = records.Count; remaining > 0; remaining--)
        {
            if (!records.TryGetValue(id, out var faction)) break;
            if (faction.ParentResidenceId == null) return id;
            id = faction.ParentResidenceId;
        }
        throw new InvalidOperationException("Diplomacy hierarchy contains a missing faction or a cycle.");
    }

    public DiplomaticStatus Between(IEnumerable<FactionRecord> factions, string a, string b)
    {
        var records = factions.ToDictionary(f => f.Id, StringComparer.Ordinal);
        return BetweenRoots(RootOf(records, a), RootOf(records, b));
    }
    public DiplomaticStatus BetweenRoots(string a, string b)
        => a == b ? DiplomaticStatus.Neutral : Relationships.SingleOrDefault(r => r.EndedUtc == null && r.Connects(a, b))?.Status ?? DiplomaticStatus.Neutral;

    internal static DiplomaticStatus ProposalBase(DiplomaticStatus requested)
        => requested == DiplomaticStatus.Allied ? DiplomaticStatus.Neutral : DiplomaticStatus.Hostile;

    internal bool Current(DiplomaticProposal p, IReadOnlyCollection<FactionRecord> factions, long now)
    {
        var from = factions.SingleOrDefault(f => f.Id == p.FromId);
        var to = factions.SingleOrDefault(f => f.Id == p.ToId);
        return p.State == "pending" && p.ExpiresUtc > now && from != null && to != null
            && !from.RemovalPending && !to.RemovalPending && from.ParentResidenceId == null && to.ParentResidenceId == null
            && from.LeaderUid == p.FromLeader && to.LeaderUid == p.ToLeader
            && BetweenRoots(from.Id, to.Id) == ProposalBase(p.Requested);
    }

    internal void Prune(IReadOnlyCollection<FactionRecord> factions, long now)
    {
        foreach (var p in Proposals.Where(p => p.State == "pending" && !Current(p, factions, now)))
        {
            p.State = p.ExpiresUtc <= now ? "expired" : "cancelled";
            p.Reason = p.State == "expired" ? "Proposal lifetime elapsed." : "Leadership, independence or relationship changed.";
        }
        foreach (var a in HostingApprovals.Where(a => a.State == "pending"))
        {
            var root = factions.SingleOrDefault(f => f.Id == a.RootId);
            var child = factions.SingleOrDefault(f => f.Id == a.ChildId);
            var parent = factions.SingleOrDefault(f => f.Id == a.ParentId);
            if (a.ExpiresUtc <= now || root == null || child == null || parent == null
                || root.LeaderUid != a.RootLeader || child.LeaderUid != a.ChildLeader || parent.LeaderUid != a.ParentLeader
                || root.RemovalPending || child.RemovalPending || parent.RemovalPending
                || root.ParentResidenceId != null || child.ParentResidenceId != null || Root(factions, parent.Id) != root.Id)
                a.State = a.ExpiresUtc <= now ? "expired" : "cancelled";
        }
    }

    internal void Set(string a, string b, DiplomaticStatus status, long now, string reason)
    {
        if (a == b) throw new InvalidOperationException("Diplomacy cannot be declared within the same hierarchy.");
        if (!Enum.IsDefined(status)) throw new InvalidOperationException("Unknown diplomatic status.");
        foreach (var old in Relationships.Where(r => r.EndedUtc == null && r.Connects(a, b)))
        { old.EndedUtc = now; old.EndReason = reason; }
        if (status != DiplomaticStatus.Neutral)
            Relationships.Add(new() { FirstId = a, SecondId = b, Status = status, StartedUtc = now, Reason = reason });
    }

    public void Validate(IReadOnlyCollection<FactionRecord> factions)
    {
        if (Relationships == null || Proposals == null || HostingApprovals == null)
            throw new InvalidOperationException("Missing diplomacy register.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        bool Id(string id) => Guid.TryParseExact(id, "N", out _) && ids.Add(id);
        bool Utc(long value) => value > 0 && value <= DateTimeOffset.MaxValue.ToUnixTimeSeconds();
        var pairs = new HashSet<string>(StringComparer.Ordinal);
        Dictionary<string, FactionRecord>? records = null;
        foreach (var r in Relationships)
        {
            if (r == null || !Id(r.Id) || !Guid.TryParseExact(r.FirstId, "N", out _) || !Guid.TryParseExact(r.SecondId, "N", out _)
                || r.FirstId == r.SecondId || r.Status is not (DiplomaticStatus.Allied or DiplomaticStatus.Hostile)
                || !Utc(r.StartedUtc) || r.EndedUtc.HasValue && (!Utc(r.EndedUtc.Value) || r.EndedUtc < r.StartedUtc) || string.IsNullOrWhiteSpace(r.Reason))
                throw new InvalidOperationException("Invalid diplomatic relationship evidence.");
            if (r.EndedUtc == null)
            {
                records ??= factions.ToDictionary(f => f.Id, StringComparer.Ordinal);
                if (RootOf(records, r.FirstId) != r.FirstId || RootOf(records, r.SecondId) != r.SecondId
                    || !pairs.Add(string.Join(":", new[] { r.FirstId, r.SecondId }.OrderBy(x => x, StringComparer.Ordinal))))
                    throw new InvalidOperationException("Active diplomacy must connect distinct independent factions, once per pair.");
            }
        }
        var pendingPairs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in Proposals)
        {
            if (p == null || !Id(p.Id) || !Guid.TryParseExact(p.FromId, "N", out _) || !Guid.TryParseExact(p.ToId, "N", out _) || p.FromId == p.ToId
                || string.IsNullOrWhiteSpace(p.FromLeader) || string.IsNullOrWhiteSpace(p.ToLeader)
                || p.Requested is not (DiplomaticStatus.Neutral or DiplomaticStatus.Allied) || !Utc(p.CreatedUtc) || !Utc(p.ExpiresUtc) || p.ExpiresUtc <= p.CreatedUtc
                || p.State is not ("pending" or "accepted" or "withdrawn" or "rejected" or "expired" or "cancelled"))
                throw new InvalidOperationException("Invalid diplomatic proposal evidence.");
            if (p.State == "pending" && !pendingPairs.Add(string.Join(":", new[] { p.FromId, p.ToId }.OrderBy(id => id, StringComparer.Ordinal))))
                throw new InvalidOperationException("Duplicate pending diplomatic proposals for one pair.");
        }
        foreach (var a in HostingApprovals)
            if (a == null || !Id(a.Id) || !Guid.TryParseExact(a.RootId, "N", out _) || !Guid.TryParseExact(a.ChildId, "N", out _)
                || !Guid.TryParseExact(a.ParentId, "N", out _) || a.RootId == a.ChildId || string.IsNullOrWhiteSpace(a.RootLeader)
                || string.IsNullOrWhiteSpace(a.ChildLeader) || string.IsNullOrWhiteSpace(a.ParentLeader) || string.IsNullOrWhiteSpace(a.Basis)
                || !Utc(a.CreatedUtc) || !Utc(a.ExpiresUtc) || a.ExpiresUtc <= a.CreatedUtc || a.State is not ("pending" or "consumed" or "revoked" or "expired" or "cancelled"))
                throw new InvalidOperationException("Invalid hosting approval evidence.");
        if (JsonSerializer.SerializeToUtf8Bytes(this).Length > 64 * 1024 * 1024)
            throw new InvalidOperationException("Diplomacy register exceeds its 64 MiB technical safeguard.");
    }
}
