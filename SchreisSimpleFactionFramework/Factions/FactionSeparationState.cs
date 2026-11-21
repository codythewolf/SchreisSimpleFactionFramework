using System;

namespace FactionFramework
{
    public sealed class SeparationApproval
    {
        public string ParentId { get; set; } = "";
        public string ParentLeaderUid { get; set; } = "";
        public string ChildLeaderUid { get; set; } = "";
        public string ApprovedByUid { get; set; } = "";
        public long ExpiresAtUnixSeconds { get; set; }
        public SeparationApproval Copy() => (SeparationApproval)MemberwiseClone();
    }

    public sealed class FactionTraitorTag
    {
        public string BetrayedFactionId { get; set; } = "";
        public long AppliedAtUnixSeconds { get; set; }
        public long ExpiresAtUnixSeconds { get; set; }
        public bool IsActive(long now) => AppliedAtUnixSeconds <= now && ExpiresAtUnixSeconds > now;
        public FactionTraitorTag Copy() => (FactionTraitorTag)MemberwiseClone();
    }

    // Server-wide policy. Tags retain their original expiry when this policy changes.
    public sealed class FactionSeparationSettings
    {
        public bool ApplyTraitorTags { get; set; }
        public int TraitorDurationHours { get; set; } = 168;
        public bool BlockTaggedAdmission { get; set; } = true;
        public bool HostilityOnSecession { get; set; }
        public bool HostilityForHostingTraitors { get; set; }
        public void Validate()
        {
            if (TraitorDurationHours < 1 || TraitorDurationHours > 87600)
                throw new InvalidOperationException("Traitor duration must be 1–87600 hours.");
        }
    }
}
