using System;
using System.Collections.Generic;
using System.Linq;

namespace FactionFramework
{
    public sealed class AffiliationApproval
    {
        public string ResidenceId { get; set; } = "";
        public string AssociationLeaderUid { get; set; } = "";
        public string ResidenceLeaderUid { get; set; } = "";
        public string ApprovedByUid { get; set; } = "";
        public long ExpiresAtUnixSeconds { get; set; }
        public AffiliationApproval Copy() => (AffiliationApproval)MemberwiseClone();
    }

    public sealed partial class FactionService
    {
        internal FactionOperationResult ChangeAffiliation(string actorUid, bool admin,
            string associationName, string residenceName, string operation)
        {
            if (!IsLoaded) return FactionOperationResult.Error("Faction data is unavailable.");
            var association = FindFoundingParent(associationName);
            var residence = FindFoundingParent(residenceName);
            if (association == null || residence == null || association.Id == residence.Id)
                return FactionOperationResult.Error("Choose existing, different association and residence factions.");
            var definitions = types.GetTypes();
            if (definitions[association.TypeId].Category != FactionCategory.Association
                || definitions[residence.TypeId].Category != FactionCategory.Residence)
                return FactionOperationResult.Error("Use an Association first and a Residence second. Enclose each name containing spaces in double quotes.");
            bool leadsAssociation = CanLead(actorUid, admin, association);
            bool leadsResidence = CanLead(actorUid, admin, residence);
            bool linked = association.AffiliatedResidenceIds.Contains(residence.Id);
            var approval = association.AffiliationApprovals.SingleOrDefault(a => a.ResidenceId == residence.Id);
            var candidate = factionData.Copy();
            var changed = candidate.Factions.Single(f => f.Id == association.Id);
            string message;

            switch (operation)
            {
                case "approve":
                    if (!leadsResidence) return FactionOperationResult.Error("Only the residence leader or an administrator may approve affiliation.");
                    if (linked) return FactionOperationResult.Error("These factions are already affiliated.");
                    var available = CheckAffiliationAvailable(association, residence, definitions);
                    if (!available.Succeeded) return available;
                    int minutes = definitions[residence.TypeId].AffiliationApprovalLifetimeMinutes;
                    changed.AffiliationApprovals.RemoveAll(a => a.ResidenceId == residence.Id);
                    changed.AffiliationApprovals.Add(new AffiliationApproval
                    {
                        ResidenceId = residence.Id, AssociationLeaderUid = association.LeaderUid,
                        ResidenceLeaderUid = residence.LeaderUid, ApprovedByUid = actorUid,
                        ExpiresAtUnixSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + minutes * 60L
                    });
                    message = $"Affiliation of '{association.Name}' with '{residence.Name}' approved for {minutes} minutes. "
                        + $"The association leader can run /faction affiliate {FactionCommandArguments.Quote(association.Name)} {FactionCommandArguments.Quote(residence.Name)}.";
                    break;

                case "affiliate":
                    if (!leadsAssociation) return FactionOperationResult.Error("Only the association leader or an administrator may establish affiliation.");
                    if (linked) return FactionOperationResult.Error("These factions are already affiliated.");
                    var ready = CheckAffiliationAvailable(association, residence, definitions);
                    if (!ready.Succeeded) return ready;
                    if (!leadsResidence && (approval == null
                        || approval.AssociationLeaderUid != association.LeaderUid
                        || approval.ResidenceLeaderUid != residence.LeaderUid
                        || approval.ExpiresAtUnixSeconds <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
                        return FactionOperationResult.Error($"Residence approval is required. Its leader can use /faction approveaffiliation {FactionCommandArguments.Quote(association.Name)} {FactionCommandArguments.Quote(residence.Name)}.");
                    changed.AffiliatedResidenceIds.Add(residence.Id);
                    changed.AffiliationApprovals.RemoveAll(a => a.ResidenceId == residence.Id);
                    message = $"'{association.Name}' is now affiliated with '{residence.Name}'. Memberships and chat access are unchanged.";
                    break;

                case "unaffiliate":
                    if (!leadsAssociation && !leadsResidence)
                        return FactionOperationResult.Error("Only either faction's leader or an administrator may end affiliation.");
                    if (!linked) return FactionOperationResult.Error("These factions are not affiliated.");
                    changed.AffiliatedResidenceIds.Remove(residence.Id);
                    changed.AffiliationApprovals.RemoveAll(a => a.ResidenceId == residence.Id);
                    message = $"Affiliation between '{association.Name}' and '{residence.Name}' ended. Memberships and chat access are unchanged.";
                    break;

                case "revoke":
                    if (!leadsAssociation && !leadsResidence)
                        return FactionOperationResult.Error("Only either faction's leader or an administrator may withdraw affiliation approval.");
                    if (approval == null) return FactionOperationResult.Error("No pending affiliation approval exists. Use unaffiliate to end an established link.");
                    changed.AffiliationApprovals.RemoveAll(a => a.ResidenceId == residence.Id);
                    message = "Pending affiliation approval withdrawn.";
                    break;

                default: return FactionOperationResult.Error("Unknown affiliation operation.");
            }
            var saved = SaveAndActivate(candidate);
            return !saved.Succeeded ? saved : FactionOperationResult.Success(message);
        }

        private static FactionOperationResult CheckAffiliationAvailable(FactionRecord association,
            FactionRecord residence, IReadOnlyDictionary<string, FactionTypeDefinition> definitions)
        {
            if (Unavailable(association) || Unavailable(residence))
                return FactionOperationResult.Error("Resolve faction removal or membership recovery before establishing affiliation.");
            if (!definitions[association.TypeId].Enabled || !definitions[residence.TypeId].Enabled)
                return FactionOperationResult.Error("Both faction types must be enabled to establish affiliation.");
            return FactionOperationResult.Success("Affiliation is available.");
        }

        private static void InvalidateAffiliationApprovals(FactionWorldData candidate, string changedId)
        {
            foreach (var faction in candidate.Factions)
                if (faction.Id == changedId) faction.AffiliationApprovals.Clear();
                else faction.AffiliationApprovals.RemoveAll(a => a.ResidenceId == changedId);
        }

        private void ValidateAffiliationState(FactionWorldData data)
        {
            var definitions = types.GetTypes();
            var records = data.Factions.ToDictionary(f => f.Id, StringComparer.Ordinal);
            foreach (var f in data.Factions)
            {
                if (f.AffiliationApprovals == null) throw new InvalidOperationException("AffiliationApprovals cannot be null.");
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var a in f.AffiliationApprovals)
                    if (a == null || definitions[f.TypeId].Category != FactionCategory.Association
                        || string.IsNullOrWhiteSpace(a.ResidenceId) || !seen.Add(a.ResidenceId)
                        || string.IsNullOrWhiteSpace(a.ApprovedByUid) || a.ExpiresAtUnixSeconds <= 0
                        || a.AssociationLeaderUid != f.LeaderUid || f.AffiliatedResidenceIds.Contains(a.ResidenceId)
                        || !records.TryGetValue(a.ResidenceId, out var residence)
                        || definitions[residence.TypeId].Category != FactionCategory.Residence
                        || a.ResidenceLeaderUid != residence.LeaderUid)
                        throw new InvalidOperationException("Invalid affiliation approval.");
            }
        }

        internal string DescribeAffiliations(string factionId)
        {
            var records = GetFactions();
            var selected = records.Single(f => f.Id == factionId);
            bool association = types.GetTypes()[selected.TypeId].Category == FactionCategory.Association;
            var linked = association
                ? records.Where(f => selected.AffiliatedResidenceIds.Contains(f.Id))
                : records.Where(f => f.AffiliatedResidenceIds.Contains(selected.Id));
            string names = string.Join(", ", linked.Select(f => f.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
            var pending = association ? selected.AffiliationApprovals.Select(a => (Name: records.Single(f => f.Id == a.ResidenceId).Name, Approval: a))
                : records.SelectMany(f => f.AffiliationApprovals.Where(a => a.ResidenceId == selected.Id).Select(a => (Name: f.Name, Approval: a)));
            string approvals = string.Join(", ", pending.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(p =>
                p.Name + (p.Approval.ExpiresAtUnixSeconds <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() ? " (expired)" : " (approved)")));
            return (association ? "Affiliated residences: " : "Affiliated associations: ") + (names.Length == 0 ? "None" : names)
                + "\nPending affiliation approvals: " + (approvals.Length == 0 ? "None" : approvals);
        }
    }
}
