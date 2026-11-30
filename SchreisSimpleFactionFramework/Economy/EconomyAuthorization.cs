using System;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

internal static class EconomyAuthorization
{
    internal static void Require(Caller caller, string ownerKind, string ownerId, EconomyRight right, System.Func<string, FactionRecord?> factionLookup)
    {
        if (!Enum.IsDefined(right)) throw new InvalidOperationException("Unknown ledger right.");
        if (caller.HasPrivilege(Privilege.controlserver)) return;
        string uid = caller.Player?.PlayerUID ?? throw new InvalidOperationException("An identified player is required.");
        if (ownerKind == "player" && ownerId == uid) return;
        if (ownerKind == "faction")
        {
            var faction = factionLookup(ownerId) ?? throw new InvalidOperationException("Unknown faction.");
            var permission = right switch { EconomyRight.View => FactionPermission.LedgerView, EconomyRight.Deposit => FactionPermission.LedgerDeposit,
                EconomyRight.Withdraw => FactionPermission.LedgerWithdraw, EconomyRight.Pay => FactionPermission.LedgerPay, _ => FactionPermission.ManageCoffers };
            if (FactionAuthorization.Has(faction, uid, false, permission)) return;
        }
        throw new InvalidOperationException("You do not have direct permission for this ledger operation.");
    }
}
