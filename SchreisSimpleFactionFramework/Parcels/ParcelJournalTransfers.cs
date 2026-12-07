using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using FactionFramework.EconomyJournal;

namespace FactionFramework;

// Domain evidence only: no price, balances or financial outcome is owned here.
internal sealed record ParcelJournalReceipt(string Id, string World, string OrderHash, OperationOutcome Outcome, string? Reason);
public sealed partial class ParcelService
{
    internal IReadOnlyList<ParcelJournalReceipt> ReadJournalReceipts()
    {
        EnsurePurchaseReady();
        return data.JournalTransfers?.ToArray() ?? [];
    }

    internal ParcelJournalReceipt? JournalReceipt(string id)
    { EnsurePurchaseReady(); return data.JournalTransfers?.SingleOrDefault(r => r.Id == id); }
    internal ParcelJournalReceipt PrepareJournalTransfer(string id, string world, string hash)
    {
        EnsurePurchaseReady(); var known = JournalReceipt(id);
        if (known != null)
        {
            if (known.World != world || known.OrderHash != hash) throw new RecoveryRequiredException("Parcel operation ID belongs to different terms.");
            return known;
        }
        if (HasCompletedPurchaseTransaction(id)) throw new RecoveryRequiredException("Purchase marker has no matching journal domain receipt.");
        return StoreJournalReceipt(new(id, world, hash, OperationOutcome.Prepared, null));
    }
    internal ParcelJournalReceipt CancelJournalTransfer(string id, string world, string hash, string reason)
    {
        var receipt = PrepareJournalTransfer(id, world, hash);
        if (receipt.Outcome != OperationOutcome.Prepared) return receipt;
        if (HasCompletedPurchaseTransaction(id)) throw new RecoveryRequiredException("Ownership may have committed without its domain receipt.");
        return StoreJournalReceipt(receipt with { Outcome = OperationOutcome.NotCompleted, Reason = reason });
    }
    private ParcelJournalReceipt StoreJournalReceipt(ParcelJournalReceipt receipt)
    {
        var candidate = Copy(data); candidate.JournalTransfers ??= new(); candidate.JournalTransfers.RemoveAll(r => r.Id == receipt.Id); candidate.JournalTransfers.Add(receipt);
        Validate(candidate); Store(candidate); data = candidate; return receipt;
    }
    private void CompleteJournalTransfer(ParcelWorldData candidate, string id, ParcelJournalReceipt receipt)
    {
        var known = data.JournalTransfers?.SingleOrDefault(r => r.Id == id);
        if (known != receipt || receipt.Outcome != OperationOutcome.Prepared || receipt.World != api.WorldManager.SaveGame.SavegameIdentifier)
            throw new RecoveryRequiredException("Parcel journal operation is not prepared or belongs to another world.");
        candidate.JournalTransfers!.RemoveAll(r => r.Id == id); candidate.JournalTransfers.Add(receipt with { Outcome = OperationOutcome.Completed });
    }
    internal static void ValidateJournalTransfers(ParcelWorldData state)
    {
        if (state.JournalTransfers == null) return;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in state.JournalTransfers)
        {
            JournalValidation.Id(r.Id); JournalValidation.Text(r.World); JournalValidation.Hash(r.OrderHash);
            JournalValidation.Require(ids.Add(r.Id) && r.Outcome is OperationOutcome.Prepared or OperationOutcome.Completed or OperationOutcome.NotCompleted
                && (r.Outcome == OperationOutcome.Completed) == state.CompletedPurchaseTransactionIds.Contains(r.Id), "Invalid or inconsistent parcel journal receipt.");
            if (r.Outcome == OperationOutcome.NotCompleted) JournalValidation.Text(r.Reason!);
        }
    }
}
