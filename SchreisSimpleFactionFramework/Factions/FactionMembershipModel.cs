using System;
using System.Collections.Generic;
using System.Linq;

namespace FactionFramework
{
    public enum FactionCategory { Residence, Association }

    // Provenance is derived, never persisted or passed to the native group API.
    public sealed class EffectiveFactionMember
    {
        public string PlayerUid { get; }
        public bool IsDirect { get; internal set; }
        public HashSet<string> SourceFactionIds { get; } = new(StringComparer.Ordinal);
        public EffectiveFactionMember(string uid) { PlayerUid = uid; }
    }

    public sealed class FactionMembershipModel
    {
        private readonly Dictionary<string, FactionRecord> records;
        private readonly IReadOnlyDictionary<string, FactionTypeDefinition> types;

        public FactionMembershipModel(IEnumerable<FactionRecord> factions,
            IReadOnlyDictionary<string, FactionTypeDefinition> types)
        {
            records = factions.ToDictionary(f => f.Id, StringComparer.Ordinal);
            this.types = types;
        }

        public FactionCategory Category(FactionRecord faction)
        {
            if (!types.TryGetValue(faction.TypeId, out var type))
                throw new InvalidOperationException($"Unknown type '{faction.TypeId}' in '{faction.Name}'.");
            return type.Category;
        }

        public void Validate()
        {
            FactionHierarchyRules.ValidateTypes(types);
            foreach (var faction in records.Values)
            {
                var category = Category(faction);
                if (!Enum.IsDefined(category))
                    throw new InvalidOperationException("Unknown faction category.");
                if (faction.MemberUids == null || faction.MemberUids.Any(string.IsNullOrWhiteSpace)
                    || faction.MemberUids.Distinct(StringComparer.Ordinal).Count() != faction.MemberUids.Count)
                    throw new InvalidOperationException($"Invalid direct members in '{faction.Name}'.");
                if (!faction.MemberUids.Contains(faction.LeaderUid))
                    throw new InvalidOperationException($"Leader must be a direct member of '{faction.Name}'.");
                if (faction.MemberUids.Count > types[faction.TypeId].MaxMembers)
                    throw new InvalidOperationException($"'{faction.Name}' exceeds its direct member limit.");
                if (faction.ParentResidenceId != null)
                {
                    if (category != FactionCategory.Residence
                        || !records.TryGetValue(faction.ParentResidenceId, out var parent)
                        || Category(parent) != FactionCategory.Residence)
                        throw new InvalidOperationException($"Invalid residential parent for '{faction.Name}'.");
                    if (!FactionHierarchyRules.CanParent(types, faction.TypeId, parent.TypeId))
                        throw new InvalidOperationException($"Type '{faction.TypeId}' cannot have parent type '{parent.TypeId}'.");
                }
                if (faction.AffiliatedResidenceIds == null
                    || faction.AffiliatedResidenceIds.Distinct(StringComparer.Ordinal).Count()
                        != faction.AffiliatedResidenceIds.Count)
                    throw new InvalidOperationException("Invalid association affiliations.");
                foreach (var id in faction.AffiliatedResidenceIds)
                {
                    if (category != FactionCategory.Association || !records.TryGetValue(id, out var residence)
                        || Category(residence) != FactionCategory.Residence)
                        throw new InvalidOperationException($"Invalid affiliation for '{faction.Name}'.");
                }
            }
            var conflicts = ResidentialConflicts();
            if (conflicts.Count != 0)
                throw new InvalidOperationException(string.Join(" | ", conflicts.Select(c =>
                    $"Player '{c.PlayerUid}' has conflicting residences '{c.FirstFactionName}' and '{c.SecondFactionName}'.")));
        }

        public List<ResidentialMembershipConflict> ResidentialConflicts()
        {
            var conflicts = new List<ResidentialMembershipConflict>();
            // Validate every chain once, including factions whose members have no other residence.
            // Build these indexes per check so a staged hierarchy edit is always visible.
            var ancestors = records.Values.ToDictionary(f => f.Id,
                f => Ancestors(f).Select(parent => parent.Id).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
            var memberships = new Dictionary<string, List<FactionRecord>>(StringComparer.Ordinal);
            foreach (var faction in records.Values)
            {
                bool residence = Category(faction) == FactionCategory.Residence;
                foreach (var uid in faction.MemberUids)
                {
                    if (!memberships.TryGetValue(uid, out var list)) memberships.Add(uid, list = new());
                    if (residence && (list.Count == 0 || list[^1] != faction)) list.Add(faction);
                }
            }
            foreach (var (uid, residences) in memberships)
            {
                for (int i = 0; i < residences.Count; i++)
                    for (int j = i + 1; j < residences.Count; j++)
                        if (!ancestors[residences[j].Id].Contains(residences[i].Id)
                            && !ancestors[residences[i].Id].Contains(residences[j].Id)
                            && !OwnershipAllowsSiblings(uid, residences[i], residences[j], ancestors))
                            conflicts.Add(new ResidentialMembershipConflict
                            {
                                PlayerUid = uid, FirstFactionId = residences[i].Id, SecondFactionId = residences[j].Id,
                                FirstFactionName = residences[i].Name, SecondFactionName = residences[j].Name
                            });
            }
            return conflicts;
        }

        public IEnumerable<FactionRecord> Direct(string uid) => records.Values.Where(f => f.MemberUids.Contains(uid));

        public FactionRecord? PrincipalResidence(string uid) => Direct(uid)
            .Where(f => Category(f) == FactionCategory.Residence)
            .OrderByDescending(f => Ancestors(f).Count()).FirstOrDefault();

        public Dictionary<string, EffectiveFactionMember> Effective(string factionId)
        {
            var target = records[factionId];
            var result = new Dictionary<string, EffectiveFactionMember>(StringComparer.Ordinal);
            foreach (var source in MembershipSources(target))
            {
                foreach (var uid in source.MemberUids)
                {
                    if (!result.TryGetValue(uid, out var member)) result[uid] = member = new EffectiveFactionMember(uid);
                    member.SourceFactionIds.Add(source.Id);
                    member.IsDirect |= source.Id == target.Id;
                }
            }
            return result;
        }

        private IEnumerable<FactionRecord> MembershipSources(FactionRecord target) => records.Values.Where(source =>
            source.Id == target.Id || Category(source) == FactionCategory.Residence
            && Category(target) == FactionCategory.Residence && IsAncestor(target, source));

        internal (bool Effective, bool Benefits) MemberStanding(string factionId, string uid)
        {
            bool effective = false;
            foreach (var source in MembershipSources(records[factionId]))
            {
                if (!source.MemberUids.Contains(uid)) continue;
                effective = true;
                if (FactionRanks.Full(source, uid)) return (true, true);
            }
            return (effective, false);
        }

        // Recorded membership and benefit eligibility are deliberately separate.
        public Dictionary<string, EffectiveFactionMember> Beneficiaries(string factionId)
        {
            var result = Effective(factionId);
            foreach (var member in result.Values.ToList())
            {
                member.SourceFactionIds.RemoveWhere(id => !FactionRanks.Full(records[id], member.PlayerUid));
                if (member.SourceFactionIds.Count == 0) result.Remove(member.PlayerUid);
                else member.IsDirect = member.SourceFactionIds.Contains(factionId);
            }
            return result;
        }

        private bool IsAncestor(FactionRecord ancestor, FactionRecord child) => Ancestors(child).Any(f => f.Id == ancestor.Id);
        // Ownership supports sibling residences and the ancestor memberships needed to lead them.
        // It does not allow ordinary sibling memberships or memberships in independent trees.
        private bool OwnershipAllowsSiblings(string uid, FactionRecord first, FactionRecord second,
            Dictionary<string, HashSet<string>> ancestors)
        {
            bool Supports(FactionRecord side) => records.Values.Any(owned => owned.LeaderUid == uid
                && (owned.Id == side.Id || ancestors[owned.Id].Contains(side.Id)));
            return ancestors[first.Id].Overlaps(ancestors[second.Id]) && Supports(first) && Supports(second);
        }
        private IEnumerable<FactionRecord> Ancestors(FactionRecord faction)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal) { faction.Id };
            while (faction.ParentResidenceId != null)
            {
                if (!records.TryGetValue(faction.ParentResidenceId, out var parent) || !seen.Add(parent.Id))
                    throw new InvalidOperationException("Residential hierarchy contains a missing parent or cycle.");
                yield return parent;
                faction = parent;
            }
        }
    }
}
