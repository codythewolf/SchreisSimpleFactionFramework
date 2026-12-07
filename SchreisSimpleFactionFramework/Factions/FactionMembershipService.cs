using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework
{
    public sealed class FactionMembershipService
    {
        private readonly FactionService factions;
        public FactionMembershipService(ICoreServerAPI api, FactionService factions) { this.factions = factions; }

        public FactionOperationResult Leave(IServerPlayer player, string? requestedName = null)
        {
            var check = PrepareLeave(player, out var faction, requestedName);
            if (!check.Succeeded) return check;
            return factions.CommitMemberDeparture(player.PlayerUID, faction!.Id);
        }

        public FactionOperationResult CheckLeave(IServerPlayer player, string? requestedName = null)
            => PrepareLeave(player, out _, requestedName);

        internal FactionOperationResult PrepareLeave(IServerPlayer player,
            out FactionRecord? preparedFaction, string? requestedName = null)
        {
            var selected = factions.SelectFaction(player.PlayerUID, requestedName, false, out preparedFaction);
            if (!selected.Succeeded) return selected;
            if (preparedFaction!.LeaderUid == player.PlayerUID)
                return FactionOperationResult.Error("The leader cannot leave. Nominate a replacement with /faction nominateleader first, then leave after they accept.");
            if (FactionAuthorization.Unavailable(preparedFaction))
                return FactionOperationResult.Error(FactionAuthorization.UnavailableMessage);
            if (factions.MustRetainParentMembership(preparedFaction.Id, player.PlayerUID))
                return FactionOperationResult.Error("A direct child leader must retain parent membership. Transfer leadership or resolve the relationship first.");
            return FactionOperationResult.Success("Departure is valid. Inherited membership from a descendant residence, if any, remains effective.");
        }

        public FactionOperationResult RecoverDeparture(IServerPlayer player) => factions.Reconcile();
#if SSFF_DEVELOPER_DIAGNOSTICS
        internal FactionOperationResult TestDepartureRollback(IServerPlayer player, bool simulateRestorationFailure = false)
            => FactionOperationResult.Error("Rollback diagnostics retired: use reconciliation tests and /factionsync.");
#endif
    }
}
