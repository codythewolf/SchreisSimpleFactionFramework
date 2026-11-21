namespace FactionFramework
{
    // Services return this independent result; commands adapt it to chat.
    public sealed class FactionOperationResult
    {
        public bool Succeeded { get; }
        public string Message { get; }
        public bool RequiresRecovery { get; private set; }
        public System.Collections.Generic.IReadOnlyList<ResidentialMembershipConflict> Conflicts { get; private set; }
            = System.Array.Empty<ResidentialMembershipConflict>();

        private FactionOperationResult(bool succeeded, string message)
        {
            Succeeded = succeeded;
            Message = message;
        }

        public static FactionOperationResult Success(string message)
            => new FactionOperationResult(true, message);

        public static FactionOperationResult Error(string message,
            System.Collections.Generic.IReadOnlyList<ResidentialMembershipConflict> conflicts)
            => new FactionOperationResult(false, message) { Conflicts = conflicts };

        public static FactionOperationResult Error(string message)
            => new FactionOperationResult(false, message);

        public static FactionOperationResult RecoveryRequired(string message)
            => new FactionOperationResult(false, message) { RequiresRecovery = true };
    }
}
