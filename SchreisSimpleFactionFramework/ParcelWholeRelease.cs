using System;
using System.Text.Json;
using Vintagestory.API.Common;

namespace FactionFramework;

public sealed partial class ParcelService
{
    internal ParcelRecord WholeReleaseTarget(Caller caller, string reference)
    {
        var parcel = Find(caller, reference);
        if (parcel.IsDraft) throw new InvalidOperationException("Whole-parcel release requires a registered parcel with land.");
        RequireManagement(caller, parcel, ParcelManagementPermission.ReleaseParcel);
        RequireEditable(parcel.Id);
        return parcel;
    }
    internal FactionOperationResult ReleaseParcel(Caller caller, string id, string expected, string operationId, string expectedTaxRelease)
    {
        bool committed = false;
        try
        {
            if (!Guid.TryParseExact(operationId, "N", out _)) throw new InvalidOperationException("Invalid release operation ID.");
            var previous = WholeReleaseTarget(caller, id);
            if (Fingerprint(previous) != expected) throw new InvalidOperationException("Parcel changed after preview. Request a new preview.");
            var candidate = Copy(data);
            ApplyTaxRelease(candidate, caller, id, null, operationId, expectedTaxRelease, api.World.Calendar.TotalDays);
            candidate.Parcels.RemoveAll(p => p.Id == id);
            // Completed payment markers are global evidence, retained even after the parcel ceases to exist.
            Validate(candidate);
            try
            {
                protection.Remove(previous, () => Store(candidate));
                data = candidate; committed = true;
            }
            catch (Exception ex)
            {
                if (OperationRollbackException.ContainsRollback(ex)) rollbackFaults[id] = ex.Message;
                throw;
            }
            api.Logger.Notification($"[FactionFramework] Whole parcel released: parcel={id}; actor={caller.Player?.PlayerUID ?? "server"}; operation={operationId}; owner={previous.OwnerKind}/{previous.OwnerId}; area={previous.Area}; subplots={previous.Subplots.Count}; gameDay={api.World.Calendar.TotalDays}.");
            return FactionOperationResult.Success($"Parcel '{previous.Name}' (ID={id}) released: {previous.Area} square blocks returned to wilderness. Parcel record and native protection removed. No refund.");
        }
        catch (Exception ex)
        {
            return committed ? FactionOperationResult.Success("Whole parcel release committed; inspect diagnostics for follow-up.")
                : MutationFailure("Whole parcel release rejected", ex);
        }
    }
}
