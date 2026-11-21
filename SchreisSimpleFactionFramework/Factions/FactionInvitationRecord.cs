namespace FactionFramework
{
    public sealed class FactionInvitationRecord
    {
        public string Id { get; set; } = "";

        public string TargetPlayerUid { get; set; } = "";

        public string InviterPlayerUid { get; set; } = "";

        public long CreatedAtUnixSeconds { get; set; }

        public long ExpiresAtUnixSeconds { get; set; }

        public FactionInvitationRecord Copy()
        {
            return new FactionInvitationRecord
            {
                Id = Id,
                TargetPlayerUid = TargetPlayerUid,
                InviterPlayerUid = InviterPlayerUid,
                CreatedAtUnixSeconds = CreatedAtUnixSeconds,
                ExpiresAtUnixSeconds = ExpiresAtUnixSeconds
            };
        }
    }
}