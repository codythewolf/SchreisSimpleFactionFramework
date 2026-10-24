namespace FactionFramework
{
    public sealed class ParentAdmissionApproval
    {
        public string RankGrantSignature { get; set; } = "";
        public string ParentId { get; set; } = "";
        public string ChildLeaderUid { get; set; } = "";
        public string ParentLeaderUid { get; set; } = "";
        public string ApprovedByUid { get; set; } = "";
        public string? OriginalParentId { get; set; }
        public long ExpiresAtUnixSeconds { get; set; }
        public ParentAdmissionApproval Copy() => (ParentAdmissionApproval)MemberwiseClone();
    }

    public sealed class LeadershipNomination
    {
        public bool FormerLeaderLeaves { get; set; }
        public string Id { get; set; } = System.Guid.NewGuid().ToString("N");
        public string NomineeUid { get; set; } = "";
        public string LeaderUid { get; set; } = "";
        public long ExpiresAtUnixSeconds { get; set; }
        public LeadershipNomination Copy() => (LeadershipNomination)MemberwiseClone();
    }

    public sealed class ChildLeaderApproval
    {
        public string ApprovedByUid { get; set; } = "";
        public string NominationId { get; set; } = "";
        public string ParentId { get; set; } = "";
        public string ParentLeaderUid { get; set; } = "";
        public string RankGrantSignature { get; set; } = "";
        public long ExpiresAtUnixSeconds { get; set; }
        public ChildLeaderApproval Copy() => (ChildLeaderApproval)MemberwiseClone();
    }

    public sealed class NativeOwnershipTransition
    {
        public int GroupId { get; set; }
        public string FromUid { get; set; } = "";
        public string ToUid { get; set; } = "";
        public NativeOwnershipTransition Copy() => (NativeOwnershipTransition)MemberwiseClone();

        public bool Matches(FactionRecord faction) => GroupId > 0 && faction.NativeGroupId == GroupId
            && !string.IsNullOrWhiteSpace(FromUid) && FromUid != ToUid && ToUid == faction.LeaderUid;

        public static bool CanPromoteSuccessor(FactionRecord faction, string playerUid, int? desiredLevel,
            System.Collections.Generic.IReadOnlyDictionary<string, int> members, int ownerLevel, int? formerDesiredLevel = 1)
        {
            var transition = faction.OwnershipTransition;
            return desiredLevel != ownerLevel || transition == null || playerUid != transition.ToUid
                || !members.TryGetValue(transition.FromUid, out var previousLevel)
                || (formerDesiredLevel.HasValue && previousLevel <= formerDesiredLevel.Value);
        }

        public static bool AcceptsOwner(FactionRecord faction, string actualOwnerUid) =>
            faction.OwnershipTransition == null ? actualOwnerUid == faction.LeaderUid :
            faction.OwnershipTransition.Matches(faction)
                && (actualOwnerUid == faction.OwnershipTransition.FromUid
                    || actualOwnerUid == faction.OwnershipTransition.ToUid);
    }

    public sealed class ResidentialMembershipConflict
    {
        public string PlayerUid { get; init; } = "";
        public string FirstFactionId { get; init; } = "";
        public string SecondFactionId { get; init; } = "";
        public string FirstFactionName { get; init; } = "";
        public string SecondFactionName { get; init; } = "";
    }
}

