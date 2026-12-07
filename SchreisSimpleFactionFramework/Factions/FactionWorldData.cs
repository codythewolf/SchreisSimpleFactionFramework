using System.Collections.Generic;

namespace FactionFramework
{
    public class FactionWorldData
    {
        [System.Text.Json.Serialization.JsonRequired] public string Format { get; init; } = ReleaseDataFormat.Identifier;
        [System.Text.Json.Serialization.JsonRequired] public int SchemaVersion { get; set; } = ReleaseDataFormat.InitialSchemaVersion;
        // Written in the same world-data object as founding; retained after faction deletion.
        public List<string> CompletedFoundingTransactions { get; set; } = new();
        [System.Text.Json.Serialization.JsonRequired] public EconomyWorldData Economy { get; set; } = new();
        [System.Text.Json.Serialization.JsonRequired] public MembershipTaxData MembershipTaxes { get; set; } = new();
        [System.Text.Json.Serialization.JsonRequired] public FactionDiplomacyData Diplomacy { get; set; } = new();
        [System.Text.Json.Serialization.JsonRequired] public int DiplomacyVersion { get; set; } = 1;
        [System.Text.Json.Serialization.JsonRequired] public InfluenceWorldData Influence { get; set; } = new();
        [System.Text.Json.Serialization.JsonRequired] public TerritoryOutboxData Territory { get; set; } = new();

        [System.Text.Json.Serialization.JsonRequired]
        public List<FactionRecord> Factions { get; set; }
            = new List<FactionRecord>();

        public FactionWorldData Copy() => CopyWithEconomy(Economy);

        // Economy commits supply a replacement: do not clone the old economy just to discard it.
        // The replacement is still detached, as are all other mutable world records.
        internal FactionWorldData CopyWithEconomy(EconomyWorldData economy)
        {
            return new FactionWorldData
            {
                Format = Format,
                SchemaVersion = SchemaVersion,
                CompletedFoundingTransactions = new(CompletedFoundingTransactions),
                Economy = economy.Copy(),
                MembershipTaxes = MembershipTaxes.Copy(),
                Diplomacy = Diplomacy.Copy(),
                DiplomacyVersion = DiplomacyVersion,
                Influence = Influence.Copy(),
                Territory = Territory.Copy(),

                Factions = Factions.ConvertAll(faction => faction.CopyForWorld())
            };
        }

        internal FactionWorldData WithCustomData(FactionRecord faction, FactionCustomData data)
        {
            var copy = (FactionWorldData)MemberwiseClone();
            copy.Factions = Factions.ConvertAll(record => record == faction ? record.CopyForWorld(data) : record);
            return copy;
        }
    }


    public class FactionRecord
    {
        [System.Text.Json.Serialization.JsonInclude]
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        internal FactionCustomData? CustomData { get; set; }

        internal FactionRecord CopyForWorld(FactionCustomData? data = null)
        {
            var copy = Copy();
            copy.CustomData = data ?? CustomData;
            return copy;
        }
        
        public string Id { get; set; } = "";

        public string Name { get; set; } = "";

        public string TypeId { get; set; } = "";
        public FactionAge? Age { get; set; }
        [System.Text.Json.Serialization.JsonRequired] public FactionEstablishmentPolicy EstablishmentPolicy { get; set; } = new();

        public List<FactionParcelPolicy> ParcelPolicies { get; set; } = new();
        public string? DefaultParcelPolicyId { get; set; }
        public FactionRankData? RankData { get; set; }
        public FactionAdmissionPolicy Admission { get; set; } = new();
        public List<FactionApplication> Applications { get; set; } = new();
        public List<FactionAdmissionBlock> AdmissionBlocks { get; set; } = new();
        public List<FactionMutinyAdmission> MutinyAdmissions { get; set; } = new();
        public string ChildLeaderMinimumRankId { get; set; } = "member";
        public ChildLeaderApproval? ChildLeaderApproval { get; set; }
        public string Description { get; set; } = "";
        public string? CharterTitle { get; set; }
        public string? CharterText { get; set; }
        public int? InvitationLifetimeMinutes { get; set; }
        public FactionPromotionPolicy PromotionPolicy { get; set; } = new();
        public Dictionary<string, long> MemberSinceUnixSeconds { get; set; } = new();

        // Direct membership is authoritative; inherited membership is derived.
        public string? ParentResidenceId { get; set; }
        public List<string> AffiliatedResidenceIds { get; set; } = new();
        public List<AffiliationApproval> AffiliationApprovals { get; set; } = new();

        public List<ChildFoundingApproval> ChildFoundingApprovals { get; set; } = new();

        public ParentAdmissionApproval? ParentAdmissionApproval { get; set; }
        public SeparationApproval? SeparationApproval { get; set; }
        public FactionTraitorTag? TraitorTag { get; set; }
        public LeadershipNomination? LeadershipNomination { get; set; }
        public NativeOwnershipTransition? OwnershipTransition { get; set; }

        public string LeaderUid { get; set; } = "";

        public int? NativeGroupId { get; set; }

        public bool RemovalPending { get; set; } = false;

        public FactionMembershipRecoveryData? MembershipRecovery { get; set; }

        public List<string> MemberUids { get; set; }
            = new List<string>();

        public List<FactionInvitationRecord> Invitations { get; set; }
            = new List<FactionInvitationRecord>();

        public FactionRecord Copy()
        {
            return new FactionRecord
            {
                Id = Id,
                Name = Name,
                TypeId = TypeId,
                Age = Age == null ? null : new FactionAge { SinceGameDays = Age.SinceGameDays, Source = Age.Source },
                EstablishmentPolicy = EstablishmentPolicy.Copy(),
                RankData = RankData?.Copy(),
                Admission = Admission.Copy(),
                Applications = Applications.ConvertAll(a => a.Copy()),
                AdmissionBlocks = AdmissionBlocks.ConvertAll(b => b.Copy()),
                MutinyAdmissions = new(MutinyAdmissions),
                ParcelPolicies = ParcelPolicies.ConvertAll(p => p.Copy()),
                DefaultParcelPolicyId = DefaultParcelPolicyId,
                ChildLeaderMinimumRankId = ChildLeaderMinimumRankId,
                ChildLeaderApproval = ChildLeaderApproval?.Copy(),
                Description = Description,
                CharterTitle = CharterTitle,
                CharterText = CharterText,
                InvitationLifetimeMinutes = InvitationLifetimeMinutes,
                PromotionPolicy = PromotionPolicy.Copy(),
                MemberSinceUnixSeconds = new(MemberSinceUnixSeconds),
                LeaderUid = LeaderUid,
                ParentAdmissionApproval = ParentAdmissionApproval?.Copy(),
                SeparationApproval = SeparationApproval?.Copy(),
                TraitorTag = TraitorTag?.Copy(),
                LeadershipNomination = LeadershipNomination?.Copy(),
                OwnershipTransition = OwnershipTransition?.Copy(),
                ChildFoundingApprovals = ChildFoundingApprovals.ConvertAll(a => a.Copy()),
                ParentResidenceId = ParentResidenceId,
                AffiliatedResidenceIds = new List<string>(AffiliatedResidenceIds),
                AffiliationApprovals = AffiliationApprovals.ConvertAll(a => a.Copy()),
                NativeGroupId = NativeGroupId,
                RemovalPending = RemovalPending,
                MemberUids = new List<string>(MemberUids),
                MembershipRecovery = MembershipRecovery?.Copy(),
                Invitations = Invitations.ConvertAll(
                    invitation => invitation.Copy()),
            };
        }

    }

    public sealed class FactionMembershipRecoveryData
    {
        public int GroupId { get; set; }

        public string GroupName { get; set; } = "";

        public string GroupOwnerUid { get; set; } = "";

        public string PlayerUid { get; set; } = "";

        // null means the player originally had no membership record.
        public int? OriginalLevel { get; set; }

        public FactionMembershipRecoveryData Copy()
        {
            return new FactionMembershipRecoveryData
            {
                GroupId = GroupId,
                GroupName = GroupName,
                GroupOwnerUid = GroupOwnerUid,
                PlayerUid = PlayerUid,
                OriginalLevel = OriginalLevel
            };
        }
    }


}
