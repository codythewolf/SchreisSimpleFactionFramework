using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace FactionFramework
{
    public enum FactionRankKind { Initiate = 0, Member = 1, Custom = 2, Officer = 3, Leader = 4 }
    public enum FactionPermission
    {
        // Persisted values: append new permissions without renumbering existing entries.
        Invite = 0, RevokeInvitations = 1, Kick = 2, Promote = 3, Demote = 4,
        RenameFaction = 5, EditDescription = 6, EditCharter = 7, ConfigureInvitationLifetime = 8, ReadAudit = 9,
        LedgerView = 10, LedgerDeposit = 11, LedgerWithdraw = 12, LedgerPay = 13, ManageCoffers = 14,
        FoundSoI = 15, RelocateSoI = 16, DeleteSoI = 17, DisableSoI = 18, ReactivateSoI = 19,
        ConfigureEstablishmentPolicy = 20, IssueEstablishmentAuthorization = 21, RevokeEstablishmentAuthorization = 22,
        ConfigureParcelTaxes = 23, ViewParcelTaxBills = 24, PayParcelTaxes = 25, ViewParcelTaxReceivables = 26,
        IssueParcelTaxNotebooks = 27, ForgiveParcelTaxes = 28,
        ViewApplications = 29, ApproveApplications = 30, RejectApplications = 31, BlockAdmissions = 32, UnblockAdmissions = 33
    }

    public sealed class FactionRank
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public FactionRankKind Kind { get; set; }
        public int Precedence { get; set; }
        public List<FactionPermission> Permissions { get; set; } = new();
        public List<string> AssignableRankIds { get; set; } = new();
        public FactionRank Copy() => new() { Id = Id, Name = Name, Kind = Kind,
            Precedence = Precedence, Permissions = new(Permissions), AssignableRankIds = new(AssignableRankIds) };
    }

    public sealed class FactionRankData
    {
        public List<FactionRank> Ranks { get; set; } = new();
        public Dictionary<string, string> MemberRankIds { get; set; } = new(StringComparer.Ordinal);
        public string EntryRankId { get; set; } = "initiate";
        public FactionRankData Copy() => new() { Ranks = Ranks.ConvertAll(r => r.Copy()),
            MemberRankIds = new(MemberRankIds, StringComparer.Ordinal), EntryRankId = EntryRankId };

        public static FactionRankData Create(FactionRecord faction, bool legacy)
        {
            var data = new FactionRankData { Ranks = new()
            {
                new() { Id = "initiate", Name = "Initiate", Kind = FactionRankKind.Initiate, Precedence = 0 },
                new() { Id = "member", Name = "Member", Kind = FactionRankKind.Member, Precedence = 100 },
                new() { Id = "officer", Name = "Officer", Kind = FactionRankKind.Officer, Precedence = 10000,
                    Permissions = new() { FactionPermission.Invite, FactionPermission.RevokeInvitations, FactionPermission.Kick } },
                new() { Id = "leader", Name = "Leader", Kind = FactionRankKind.Leader, Precedence = 20000 }
            }};
            foreach (var uid in faction.MemberUids)
                data.MemberRankIds.Add(uid, uid == faction.LeaderUid ? "leader" : legacy ? "member" : "initiate");
            return data;
        }
    }

    public static class FactionRanks
    {
        private static readonly System.Buffers.SearchValues<char> InvalidTextCharacters =
            System.Buffers.SearchValues.Create("<>\r\n");

        internal static bool ValidOverride(string value) =>
            value.Length <= 2000 && !value.AsSpan().ContainsAny(InvalidTextCharacters);

        public static FactionRank Rank(FactionRecord faction, string uid)
        {
            var data = faction.RankData ?? throw new InvalidOperationException("Rank data is missing.");
            if (!data.MemberRankIds.TryGetValue(uid, out var id)) throw new InvalidOperationException("No direct rank assignment.");
            return data.Ranks.Single(r => r.Id == id);
        }
        public static FactionRank Required(FactionRecord faction, FactionRankKind kind) => faction.RankData!.Ranks.Single(r => r.Kind == kind);
        public static bool Has(FactionRecord faction, string uid, FactionPermission permission) =>
            faction.MemberUids.Contains(uid) && (uid == faction.LeaderUid || Rank(faction, uid).Permissions.Contains(permission));
        public static bool Full(FactionRecord faction, string uid) => faction.MemberUids.Contains(uid)
            && Rank(faction, uid).Kind != FactionRankKind.Initiate;
        public static FactionRank? Resolve(FactionRecord faction, string value)
        {
            value = value.Trim();
            return faction.RankData!.Ranks.FirstOrDefault(r =>
                r.Id.Equals(value, StringComparison.OrdinalIgnoreCase) || r.Name.Equals(value, StringComparison.OrdinalIgnoreCase));
        }

        public static void Validate(FactionRecord faction)
        {
            var data = faction.RankData ?? throw new InvalidOperationException("Rank data is missing.");
            ParcelPolicies.ValidateFaction(faction);
            if (data.Ranks == null || data.MemberRankIds == null || data.Ranks.Count > 100)
                throw new InvalidOperationException("Invalid rank collection (maximum 100).");
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rank in data.Ranks)
            {
                if (rank == null || !Regex.IsMatch(rank.Id, @"\A[a-z][a-z0-9_-]{0,63}\z") || !ids.Add(rank.Id)
                    || !Regex.IsMatch(rank.Name, @"\A[\p{L}\p{N}][\p{L}\p{N} '\-]{0,47}\z") || !names.Add(rank.Name)
                    || !Enum.IsDefined(rank.Kind) || rank.Permissions == null || rank.AssignableRankIds == null
                    || rank.Permissions.Any(p => !Enum.IsDefined(p)) || rank.Permissions.Distinct().Count() != rank.Permissions.Count
                    || rank.AssignableRankIds.Distinct(StringComparer.Ordinal).Count() != rank.AssignableRankIds.Count)
                    throw new InvalidOperationException("Rank IDs/names must be unique and valid; permissions must be known and unique.");
            }
            // A name cannot shadow a different rank's ID: commands accept both.
            if (data.Ranks.Any(r => data.Ranks.Any(other => other.Id != r.Id && other.Id.Equals(r.Name, StringComparison.OrdinalIgnoreCase))))
                throw new InvalidOperationException("A rank name cannot shadow another rank ID.");
            foreach (var kind in new[] { FactionRankKind.Initiate, FactionRankKind.Member, FactionRankKind.Officer, FactionRankKind.Leader })
                if (data.Ranks.Count(r => r.Kind == kind) != 1) throw new InvalidOperationException("Exactly one definition of each mandatory rank type is required.");
            int initiate = Required(faction, FactionRankKind.Initiate).Precedence;
            int member = Required(faction, FactionRankKind.Member).Precedence;
            int officer = Required(faction, FactionRankKind.Officer).Precedence;
            int leader = Required(faction, FactionRankKind.Leader).Precedence;
            if (!(initiate < member && member < officer && officer < leader)
                || data.Ranks.Any(r => r.Kind == FactionRankKind.Custom && (r.Precedence <= member || r.Precedence >= officer)))
                throw new InvalidOperationException("Required order: Initiate, Member, custom ranks, Officer, Leader. Custom ranks may be peers.");
            foreach (var rank in data.Ranks)
            {
                if (rank.Kind is FactionRankKind.Initiate or FactionRankKind.Member
                    && (rank.Permissions.Count != 0 || rank.AssignableRankIds.Count != 0))
                    throw new InvalidOperationException("Initiate and Member are ordinary standing ranks; administrative permissions require a custom rank or Officer.");
                foreach (string id in rank.AssignableRankIds)
                    if (!data.Ranks.Any(r => r.Id == id && r.Precedence < rank.Precedence && r.Kind != FactionRankKind.Leader))
                        throw new InvalidOperationException("Assignable ranks must exist and be strictly below the assigning rank.");
            }
            var entry = data.Ranks.SingleOrDefault(r => r.Id == data.EntryRankId);
            if (entry == null || entry.Kind is FactionRankKind.Officer or FactionRankKind.Leader
                || entry.Permissions.Count != 0 || entry.AssignableRankIds.Count != 0)
                throw new InvalidOperationException("The entry rank cannot have administrative permissions or assignment privileges, or be Officer/Leader.");
            if (data.MemberRankIds.Count != faction.MemberUids.Count || data.MemberRankIds.Keys.Any(uid => !faction.MemberUids.Contains(uid)))
                throw new InvalidOperationException("Every direct member must have exactly one rank assignment.");
            foreach (string uid in faction.MemberUids)
                if (!data.MemberRankIds.TryGetValue(uid, out var id) || !data.Ranks.Any(r => r.Id == id)
                    || (uid == faction.LeaderUid) != (Rank(faction, uid).Kind == FactionRankKind.Leader))
                    throw new InvalidOperationException("Exactly the faction leader must hold the Leader rank.");
            if (faction.InvitationLifetimeMinutes is < 1 or > 10080)
                throw new InvalidOperationException("Invitation lifetime must be between 1 and 10080 minutes.");
            if (faction.Description is { } description && !ValidOverride(description)
                || faction.CharterTitle is { } title && !ValidOverride(title)
                || faction.CharterText is { } text && !ValidOverride(text))
                throw new InvalidOperationException("Faction text overrides must be plain text of at most 2000 characters.");
        }
    }
}
