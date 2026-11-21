using System;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

/// <summary>Shared faction authority checks. Inspection checks rights without requiring an ordinary write.</summary>
internal static class FactionAuthorization
{
    internal const string UnavailableMessage = "Resolve faction removal or ownership/membership recovery before changing this faction.";

    internal static bool Unavailable(FactionRecord faction)
        => faction.RemovalPending || faction.OwnershipTransition != null || faction.MembershipRecovery != null;

    internal static bool CanLead(FactionRecord faction, string uid, bool administrator)
        => administrator || faction.LeaderUid == uid;

    internal static bool Has(FactionRecord faction, string uid, bool administrator, FactionPermission permission)
        => administrator || FactionRanks.Has(faction, uid, permission);

    internal static void RequireAvailable(FactionRecord faction)
    {
        if (Unavailable(faction)) throw new InvalidOperationException(UnavailableMessage);
    }

    internal static void RequirePermission(FactionRecord faction, Caller caller, FactionPermission permission, bool changing = true)
    {
        if (changing) RequireAvailable(faction);
        if (!Has(faction, caller.Player?.PlayerUID ?? "", caller.HasPrivilege(Privilege.controlserver), permission))
            throw new InvalidOperationException("Your direct faction rank does not permit this operation: " + permission);
    }
}
