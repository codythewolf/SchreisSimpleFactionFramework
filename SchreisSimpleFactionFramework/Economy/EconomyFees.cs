using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;

namespace FactionFramework;

public sealed partial class EconomyService
{
    internal FactionOperationResult ExecuteFee(IPlayer player, string id, ConditionalFee fee, string reason,
        CurrencyInventoryPlan plan, System.Func<FactionOperationResult> action, EconomyWorldData? prepared = null, ParcelService? parcels = null)
    {
        try
        {
            Ready();
            return transactions.ExecuteFee(prepared ?? Data(), id, player, fee, reason, plan, action,
                (terms, transactionId) => HasFeeOutcome(terms, transactionId, parcels), ValidateLoadedHoldings);
        }
        catch (Exception ex)
        {
            return RecoveryRequiredException.Contains(ex)
                ? FactionOperationResult.RecoveryRequired(ex.Message)
                : FactionOperationResult.Error(ex.Message);
        }
    }

    internal IReadOnlyList<string> RecoverFees(ParcelService? parcels = null)
    {
        Ready();
        return transactions.RecoverFees((fee, id) => HasFeeOutcome(fee, id, parcels), ValidateLoadedHoldings);
    }

    private bool HasFeeOutcome(ConditionalFee fee, string id, ParcelService? parcels)
        => fee.Kind switch
        {
            "founding" => factions.HasCompletedFoundingTransaction(id),
            "influence" => factions.HasInfluenceOperation(id),
            _ => (parcels ?? TaxParcels ?? throw new RecoveryRequiredException("Parcel recovery is unavailable."))
                .HasCompletedPurchaseTransaction(id)
        };

    internal FactionOperationResult? RecordedFee(string id, string actor, string kind, string? reference = null, string? factionId = null)
    {
        var entry = Data().TransactionEvidence.SingleOrDefault(t => t.Id == id && t.Actor == actor && t.Fee?.Kind == kind
            && (reference == null || t.Fee.ReferenceId == reference) && (factionId == null || t.Fee.FactionId == factionId));
        return entry?.State switch
        {
            TransactionState.Posted => FactionOperationResult.Success("Action and fee already posted. Transaction: " + id),
            TransactionState.Rejected => FactionOperationResult.Error(entry.Outcome + " Transaction: " + id),
            TransactionState.Pending => FactionOperationResult.RecoveryRequired("Fee transaction pending reconciliation: " + id),
            _ => null
        };
    }
}
