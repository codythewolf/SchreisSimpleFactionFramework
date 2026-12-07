using System;
using System.Collections.Generic;
using System.Linq;

namespace FactionFramework;

public sealed partial class ParcelService
{
    // Shared ownership initialization for transfers and first acquisition from wilderness.
    private FactionParcelPolicy? AssignRecipient(ParcelWorldData candidate, ParcelRecord next, string kind, string? ownerId, string? accessUid, string actorUid, string? transactionId)
    {
        next.PurchaseOffer = null; next.SaleOffer = null;
        if (transactionId != null) candidate.CompletedPurchaseTransactionIds.Add(transactionId);
        next.OwnerKind = kind; next.OwnerId = ownerId; next.NativeOwnerAccessUid = accessUid;
        next.OwnershipHistory.Add(new() { ActorUid = actorUid, GameTotalDays = api.World.Calendar.TotalDays, OwnerKind = kind, OwnerId = ownerId, TransactionId = transactionId });
        var policy = DefaultPolicy(kind, ownerId);
        next.PrivilegeRules = policy?.Rules.Select(r => r.Copy()).ToList() ?? new();
        next.LastAppliedPolicyId = policy?.Id; next.NativeInteractionAccess = ResolveInteractionAccess(next);
        return policy;
    }
    public string WildernessName(string? name)
    {
        EnsureProtection();
        if (name == null)
        {
            int index = 1;
            while (data.Parcels.Any(p => p.Name.Equals("Parcel " + index, StringComparison.OrdinalIgnoreCase))) index = checked(index + 1);
            name = "Parcel " + index;
        }
        name = ParcelWorldData.ValidateName(name);
        if (data.Parcels.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException("Parcel name is already registered.");
        return name;
    }
    internal FactionOperationResult RegisterWilderness(string id, string name, int dimension, IReadOnlyList<ParcelSubplot> plots,
        string kind, string ownerId, string accessUid, string actorUid, string transactionId,
        ParcelJournalReceipt? journalReceipt = null)
    {
        try
        {
            EnsurePurchaseReady();
            if (kind is not ("player" or "faction") || !Guid.TryParseExact(transactionId, "N", out _) || HasCompletedPurchaseTransaction(transactionId))
                throw new InvalidOperationException("Invalid or completed wilderness acquisition.");
            if (ResolveOwnerAccess(kind, ownerId) != accessUid) throw new InvalidOperationException("Recipient leadership changed.");
            ValidateWildernessSelection(dimension, plots); name = WildernessName(name);
            var candidate = Copy(data); double day = api.World.Calendar.TotalDays;
            var parcel = new ParcelRecord { Id = id, Name = name, DimensionId = dimension, CreatedGameTotalDays = day, Subplots = Copy(plots.ToList()),
                OwnershipHistory = new() { new() { ActorUid = actorUid, GameTotalDays = day } } };
            parcel.InitializeSubplotAliases();
            candidate.Parcels.Add(parcel); AssignRecipient(candidate, parcel, kind, ownerId, accessUid, actorUid, transactionId);
            if (journalReceipt != null) CompleteJournalTransfer(candidate, transactionId, journalReceipt);
            Validate(candidate); CommitProjection(null, parcel, candidate);
            api.Logger.Notification($"[FactionFramework] Wilderness acquired: parcel={id}; owner={kind}/{ownerId}; actor={actorUid}; transaction={transactionId}; area={parcel.Area}.");
            return FactionOperationResult.Success($"Acquired '{name}' (ID={id}), {parcel.Area} square blocks. Owner: {OwnerDescription(parcel)}. Native protection is active.");
        }
        catch (Exception ex)
        {
            if (IsLoaded && data.CompletedPurchaseTransactionIds.Contains(transactionId)) return FactionOperationResult.Success("Wilderness ownership committed; inspect transaction diagnostics.");
            return MutationFailure("Wilderness registration rejected", ex);
        }
    }
}
