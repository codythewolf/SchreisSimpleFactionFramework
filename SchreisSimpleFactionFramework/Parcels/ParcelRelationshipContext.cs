using System;
using System.Collections.Generic;
using System.Linq;

namespace FactionFramework;

// Built once per authoritative faction snapshot. No transitive association membership is inferred.
public sealed class ParcelRelationshipContext
{
    private readonly Dictionary<string, FactionRecord> records;
    private readonly Dictionary<string, List<FactionRecord>> sources;
    private readonly Dictionary<string, string> roots;
    private readonly Dictionary<(string, string), DiplomaticStatus> diplomacy = new();
    public ParcelRelationshipContext(IEnumerable<FactionRecord> factions, FactionDiplomacyData? diplomacy = null)
    {
        records = factions.ToDictionary(f => f.Id);
        roots = records.Keys.ToDictionary(id => id, id => FactionDiplomacyData.Root(records.Values, id));
        foreach (var r in diplomacy?.Relationships.Where(r => r.EndedUtc == null) ?? Enumerable.Empty<DiplomaticRelationship>())
        {
            this.diplomacy.Add((r.FirstId, r.SecondId), r.Status);
            this.diplomacy.Add((r.SecondId, r.FirstId), r.Status);
        }
        sources = records.Values.SelectMany(f => f.MemberUids.Select(uid => (Uid: uid, Faction: f)))
            .GroupBy(pair => pair.Uid, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(pair => pair.Faction).ToList(), StringComparer.Ordinal);
    }
    private IEnumerable<FactionRecord> Sources(string uid) => sources.TryGetValue(uid, out var list) ? list : Enumerable.Empty<FactionRecord>();
    private int Distance(FactionRecord descendant, string ancestorId)
    {
        var seen = new HashSet<string> { descendant.Id };
        int distance = 0;
        while (descendant.ParentResidenceId != null)
        {
            if (!records.TryGetValue(descendant.ParentResidenceId, out var parent) || !seen.Add(parent.Id))
                throw new InvalidOperationException("Parcel hierarchy contains a missing parent or cycle.");
            distance++;
            if (parent.Id == ancestorId) return distance;
            descendant = parent;
        }
        return 0;
    }
    private bool Related(FactionRecord owner, FactionRecord source, ParcelRuleCondition condition)
    {
        if (owner.Id == source.Id || source.RemovalPending) return false;
        return condition switch
        {
            ParcelRuleCondition.DirectAncestor => Distance(owner, source.Id) == 1,
            ParcelRuleCondition.IndirectAncestor => Distance(owner, source.Id) >= 2,
            ParcelRuleCondition.DirectDescendant => Distance(source, owner.Id) == 1,
            ParcelRuleCondition.IndirectDescendant => Distance(source, owner.Id) >= 2,
            ParcelRuleCondition.Association => owner.AffiliatedResidenceIds.Contains(source.Id) || source.AffiliatedResidenceIds.Contains(owner.Id),
            ParcelRuleCondition.Ally => diplomacy.GetValueOrDefault((roots[owner.Id], roots[source.Id])) == DiplomaticStatus.Allied,
            ParcelRuleCondition.Enemy => diplomacy.GetValueOrDefault((roots[owner.Id], roots[source.Id])) == DiplomaticStatus.Hostile,
            _ => false
        };
    }
    public bool Matches(FactionRecord owner, string uid, ParcelRuleCondition condition) => Sources(uid).Any(source =>
        source.MemberUids.Contains(uid) && FactionRanks.Full(source, uid) && Related(owner, source, condition));
    public IEnumerable<string> Candidates(FactionRecord owner, IEnumerable<ParcelPrivilegeRule> rules)
    {
        var conditions = rules.Where(r => !ParcelPolicies.IsRank(r.Condition) && r.Condition != ParcelRuleCondition.Player).Select(r => r.Condition).Distinct().ToArray();
        return owner.MemberUids.Concat(records.Values.Where(f => conditions.Any(c => Related(owner, f, c))).SelectMany(f => f.MemberUids)).Distinct(StringComparer.Ordinal);
    }
    public string Explain(FactionRecord owner, string uid, ParcelRuleCondition condition) => string.Join(", ", Sources(uid)
        .Where(f => FactionRanks.Full(f, uid) && Related(owner, f, condition)).Select(f => $"{f.Name} (ID={f.Id})"));
}
