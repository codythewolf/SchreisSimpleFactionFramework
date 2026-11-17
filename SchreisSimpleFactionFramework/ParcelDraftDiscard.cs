using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace FactionFramework;

public sealed partial class ParcelService
{
    internal ParcelRecord DraftDiscardTarget(Caller caller, string reference)
    {
        if (!caller.HasPrivilege(Privilege.controlserver)) throw new InvalidOperationException("Only server administrators may discard parcel drafts.");
        var parcel = Find(caller, reference);
        if (!parcel.IsDraft || parcel.OwnerKind != "unowned" || parcel.NativeProtectionLinked)
            throw new InvalidOperationException("Only an empty unowned draft without native protection may be discarded. Use the release commands for registered land.");
        RequireEditable(parcel.Id); // Unexpected native markers are an ambiguity, not permission to erase evidence.
        return parcel;
    }

    internal FactionOperationResult DiscardDraft(Caller caller, string id, string expected)
    {
        try
        {
            var previous = DraftDiscardTarget(caller, id);
            if (Fingerprint(previous) != expected) throw new InvalidOperationException("Draft changed after preview. Request a new preview.");
            var candidate = Copy(data);
            candidate.Parcels.RemoveAll(p => p.Id == id);
            // Financial completion markers and credits belong to the server register and are retained.
            Store(candidate); data = candidate;
            api.Logger.Notification($"[FactionFramework] Discarded empty unowned draft '{previous.Name}' ({id}); actor={caller.Player?.PlayerUID ?? "server"}; no refund.");
            return FactionOperationResult.Success($"Discarded empty draft '{previous.Name}' (ID={id}). No archived parcel or refund was created.");
        }
        catch (Exception error) { return MutationFailure("Draft discard rejected", error); }
    }
}
