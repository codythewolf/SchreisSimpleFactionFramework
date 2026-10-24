using System;
using System.Collections.Generic;
using System.Linq;

namespace FactionFramework
{
    public static class FactionHierarchyRules
    {
        public static void ValidateTypes(IReadOnlyDictionary<string, FactionTypeDefinition> types)
        {
            if (types == null) throw new InvalidOperationException("The Types collection cannot be null.");
            foreach (var entry in types)
            {
                var type = entry.Value;
                if (type == null || type.AllowedParentTypeIds == null)
                    throw new InvalidOperationException($"Type '{entry.Key}' needs an AllowedParentTypeIds list.");
                if (type.AffiliationApprovalLifetimeMinutes < 1 || type.AffiliationApprovalLifetimeMinutes > 10080)
                    throw new InvalidOperationException("AffiliationApprovalLifetimeMinutes must be between 1 and 10080.");
                if (type.ParentAdmissionApprovalLifetimeMinutes < 1 || type.ParentAdmissionApprovalLifetimeMinutes > 10080
                    || type.LeadershipNominationLifetimeMinutes < 1 || type.LeadershipNominationLifetimeMinutes > 10080)
                    throw new InvalidOperationException("Parent admission and leadership nomination lifetimes must be between 1 and 10080 minutes.");
                if (type.ChildFoundingApprovalLifetimeMinutes < 1 || type.ChildFoundingApprovalLifetimeMinutes > 10080)
                    throw new InvalidOperationException("ChildFoundingApprovalLifetimeMinutes must be between 1 and 10080.");
                if (type.AllowedParentTypeIds.Distinct(StringComparer.Ordinal).Count() != type.AllowedParentTypeIds.Count)
                    throw new InvalidOperationException($"Type '{entry.Key}' has duplicate allowed parent types.");
                foreach (var parentId in type.AllowedParentTypeIds)
                {
                    if (string.IsNullOrWhiteSpace(parentId) || parentId == entry.Key
                        || !types.TryGetValue(parentId, out var parent) || parent == null
                        || type.Category != FactionCategory.Residence || parent.Category != FactionCategory.Residence)
                        throw new InvalidOperationException($"Invalid parent type '{parentId}' for '{entry.Key}'.");
                }
            }
            var complete = new HashSet<string>(StringComparer.Ordinal);
            var visiting = new HashSet<string>(StringComparer.Ordinal);
            void Visit(string id)
            {
                if (complete.Contains(id)) return;
                if (!visiting.Add(id)) throw new InvalidOperationException("Faction type hierarchy contains a cycle.");
                foreach (var parent in types[id].AllowedParentTypeIds) Visit(parent);
                visiting.Remove(id);
                complete.Add(id);
            }
            foreach (var id in types.Keys) Visit(id);
        }

        public static bool CanParent(IReadOnlyDictionary<string, FactionTypeDefinition> types,
            string childType, string parentType)
        {
            if (childType == parentType || !types.TryGetValue(childType, out var child)
                || !types.TryGetValue(parentType, out var parent)
                || child.Category != FactionCategory.Residence || parent.Category != FactionCategory.Residence)
                return false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            bool Reaches(string id)
            {
                if (!seen.Add(id) || !types.TryGetValue(id, out var type)) return false;
                return type.AllowedParentTypeIds.Any(p => p == parentType || Reaches(p));
            }
            return Reaches(childType);
        }
    }

    public sealed class ChildFoundingApproval
    {
        public string RankGrantSignature { get; set; } = "";
        public string FounderUid { get; set; } = "";
        public string ChildTypeId { get; set; } = "";
        public string ApprovedByUid { get; set; } = "";
        public string ParentLeaderUid { get; set; } = "";
        public long ExpiresAtUnixSeconds { get; set; }
        public ChildFoundingApproval Copy() => (ChildFoundingApproval)MemberwiseClone();

        public bool Permits(string uid, string typeId, string currentLeaderUid, long now) =>
            FounderUid == uid && ChildTypeId == typeId && ParentLeaderUid == currentLeaderUid
            && ExpiresAtUnixSeconds > now;
    }
}
