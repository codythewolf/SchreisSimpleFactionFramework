using System;
using System.Collections.Generic;

namespace FactionFramework;

public sealed partial class EconomyArchiveReceipt
{
    // Never serialized or exposed. Only this class owns the detached expected payload.
    // DTOs remain mutable; every reuse compares all hashed fields before trusting this witness.
    private ProofWitness? verifiedProof;

    internal bool VerifyProof()
    {
        if (verifiedProof?.Matches(this) == true) return true;
        verifiedProof = null;
        if (ProofHash != Checksum()) return false;
        verifiedProof = new ProofWitness(this);
        return true;
    }

    internal void CopyProofTo(EconomyArchiveReceipt copy) => copy.verifiedProof = verifiedProof;

    private sealed class ProofWitness
    {
        private readonly EconomyArchiveReceipt expected;
        internal ProofWitness(EconomyArchiveReceipt receipt) => expected = EconomyCopies.ReceiptFields(receipt);
        internal bool Matches(EconomyArchiveReceipt receipt) => receipt.BatchId == expected.BatchId
            && receipt.RecordHash == expected.RecordHash && receipt.ProofHash == expected.ProofHash
            && Same(receipt.Summary, expected.Summary) && Sequence(receipt.LedgerDeltas, expected.LedgerDeltas, Equal);
    }

    private static bool Same(EconomyTransaction? a, EconomyTransaction? b) => a == null ? b == null : b != null
        && a.Id == b.Id && a.Utc == b.Utc && a.Actor == b.Actor && a.Operation == b.Operation && a.Reason == b.Reason
        && a.State == b.State && a.Outcome == b.Outcome && a.InventoryPlayerUid == b.InventoryPlayerUid && a.Request == b.Request
        && a.FinalizedUtc == b.FinalizedUtc && Sequence(a.LedgerIds, b.LedgerIds, Equal) && Sequence(a.Changes, b.Changes, Same)
        && Sequence(a.Legs, b.Legs, Equal) && Same(a.ParcelSale, b.ParcelSale) && Same(a.Fee, b.Fee)
        && Equals(a.Tax, b.Tax) && Sequence(a.ChargeHistory, b.ChargeHistory, Equal) && Equals(a.WalletPayment, b.WalletPayment);

    private static bool Same(EconomyChange? a, EconomyChange? b) => a == null ? b == null : b != null
        && a.BeforeEntryId == b.BeforeEntryId && a.LedgerId == b.LedgerId && a.Currency == b.Currency && a.GroupId == b.GroupId
        && a.EntryId == b.EntryId && a.Template == b.Template && a.Before == b.Before && a.After == b.After
        && a.UnitValue == b.UnitValue && a.BeforeUnitValue == b.BeforeUnitValue && a.BeforeTemplate == b.BeforeTemplate;

    private static bool Same(ConditionalFee? a, ConditionalFee? b) => a == null ? b == null : b != null
        && a.Kind == b.Kind && a.ReferenceId == b.ReferenceId && a.LedgerId == b.LedgerId && a.FactionId == b.FactionId
        && Sequence(a.Costs, b.Costs, Same);

    private static bool Same(CurrencyCost? a, CurrencyCost? b) => a == null ? b == null : b != null
        && a.CurrencyId == b.CurrencyId && a.BaseUnits == b.BaseUnits;

    private static bool Same(CurrencyCredit? a, CurrencyCredit? b) => a == null ? b == null : b != null
        && a.Id == b.Id && a.ParcelId == b.ParcelId && a.ListingId == b.ListingId && a.BuyerUid == b.BuyerUid
        && a.RecipientUid == b.RecipientUid && a.RecipientKind == b.RecipientKind && a.CurrencyTag == b.CurrencyTag
        && a.BaseUnits == b.BaseUnits && a.CurrencySnapshot == b.CurrencySnapshot && a.CreatedUtc == b.CreatedUtc
        && a.PayoutState == b.PayoutState && a.Delivery == b.Delivery && a.PayoutId == b.PayoutId
        && a.PaidUtc == b.PaidUtc && a.LastMessage == b.LastMessage;

    private static bool Equal<T>(T a, T b) => EqualityComparer<T>.Default.Equals(a, b);
    private static bool Sequence<T>(IReadOnlyList<T>? a, IReadOnlyList<T>? b, Func<T, T, bool> equal)
    {
        if (a == null) return b == null;
        if (b == null || a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++) if (!equal(a[i], b[i])) return false;
        return true;
    }
}
