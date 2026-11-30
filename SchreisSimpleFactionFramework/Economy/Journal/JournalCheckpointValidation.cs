using System;
using System.Collections.Generic;
using System.Linq;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal static class JournalCheckpointValidation
{
    internal static void Validate(EconomyCheckpoint checkpoint)
    {
        Require(checkpoint != null && !string.IsNullOrWhiteSpace(checkpoint.WorldId) && checkpoint.Sequence >= 0,
            "Invalid checkpoint world/sequence.");
        _ = JournalPersistence.CatalogueHash(checkpoint.CatalogueJson);
        if (checkpoint.CatalogueHistory != null)
            foreach (var pair in checkpoint.CatalogueHistory)
            {
                Hash(pair.Key);
                Require(JournalPersistence.CatalogueHash(pair.Value) == pair.Key && pair.Key != JournalPersistence.CatalogueHash(checkpoint.CatalogueJson),
                    "Historical catalogue checksum mismatch.");
            }
        Require(!checkpoint.Ledgers.IsDefault && !checkpoint.Accounts.IsDefault && !checkpoint.Transactions.IsDefault
            && !checkpoint.Requests.IsDefault && !checkpoint.Archives.IsDefault, "Missing checkpoint section.");
        var ledgers = new Dictionary<string, LedgerDefinition>(StringComparer.Ordinal); var owners = new HashSet<Party>();
        foreach (var ledger in checkpoint.Ledgers)
        {
            Require(ledger != null, "Missing ledger definition."); Id(ledger.Id); Party(ledger.Owner);
            Require(ledger.Owner.Kind != PartyKind.System && ledger.Revision >= 0 && ledgers.TryAdd(ledger.Id, ledger) && owners.Add(ledger.Owner), "Duplicate/invalid ledger or owner.");
            if (ledger.DisposalSettings != null)
            {
                Require(ledger.Owner.Kind == PartyKind.Faction, "Only faction ledgers have disposal settings.");
                ledger.DisposalSettings.Validate();
            }
        }
        var accounts = new Dictionary<(string, string), CurrencyAccount>(); var groupIds = new HashSet<(string, string)>();
        foreach (var account in checkpoint.Accounts)
        {
            Require(account != null, "Missing currency account."); Id(account.LedgerId); Currency(account.Currency);
            Require(ledgers.TryGetValue(account.LedgerId, out var ledger), "Orphan currency account.");
            Require(account.Revision >= 0 && account.Coins != null
                && accounts.TryAdd((account.LedgerId, account.Currency), account), "Duplicate or invalid currency account.");
            long value = 0;
            foreach (var pair in account.Coins)
            {
                Coin(pair.Value); Require(pair.Key == pair.Value.Id && groupIds.Add((account.LedgerId, pair.Key)), "Duplicate/mismatched coin group identity.");
                value = checked(value + checked(pair.Value.Quantity * pair.Value.UnitValue));
            }
            Require(value <= CurrencyMath.MaxValue && (!ledger!.Closed || value == 0), "Closed or oversized account contains funds.");
        }
        var transactions = new Dictionary<string, TransactionSummary>(StringComparer.Ordinal);
        foreach (var transaction in checkpoint.Transactions)
        { Summary(transaction, checkpoint.Sequence); Require(transactions.TryAdd(transaction.Id, transaction), "Duplicate transaction ID."); }
        foreach (var ledger in ledgers.Values.Where(l => l.DissolutionApproval != null))
            Require(transactions.TryGetValue(ledger.DissolutionApproval!, out var approval)
                && approval.AdministrativeEffectCommitted && approval.Terms.Origin == new FeatureReference("dissolution-approval", ledger.Id)
                && approval.Terms.Payer == ledger.Owner, "Ledger disposal approval is missing or belongs to another owner.");
        var requests = new Dictionary<string, RequestReceipt>(StringComparer.Ordinal);
        long next = 1;
        var orderedRequests = checkpoint.Requests.OrderBy(r => r?.FirstSequence).ToArray();
        foreach (var request in orderedRequests)
        {
            Receipt(request!, checkpoint.Sequence);
            Require(request!.FirstSequence == next && requests.TryAdd(request.Id, request)
                && transactions.ContainsKey(request.TransactionId), "Request ranges overlap, have gaps or lack a transaction.");
            next = checked(request.LastSequence + 1);
        }
        Require(next - 1 == checkpoint.Sequence, "Checkpoint request receipts do not cover its committed sequence.");
        var archives = new HashSet<ArchiveReference>();
        foreach (var archive in checkpoint.Archives)
        { Archive(archive); Require(archive.ThroughSequence <= checkpoint.Sequence && archives.Add(archive), "Duplicate or future archive reference."); }
        var reserved = new Dictionary<(string, string, string), long>();
        foreach (var transaction in transactions.Values)
        {
            var lastRequest = FindRequest(orderedRequests, transaction.LastSequence);
            Require(lastRequest != null && (lastRequest.TransactionId == transaction.Id || transactions[lastRequest.TransactionId].Terms.OriginalTransactionId == transaction.Id),
                "Transaction projection has no matching committed request.");
            if (transaction.Archive != null) Require(archives.Contains(transaction.Archive), "Transaction archive is not registered.");
            if (transaction.Forgiveness is { } forgiveness)
                Require(requests.TryGetValue(forgiveness.Id, out var waiver) && waiver.TransactionId == transaction.Id
                    && waiver.Actor == forgiveness.Actor && waiver.Outcome == RequestOutcome.Accepted,
                    "Recorded forgiveness has no matching accepted receipt.");
            if (transaction.Operation?.Evidence != null)
            {
                var evidence = transaction.Operation.Evidence;
                Require(requests.TryGetValue(evidence.RequestId, out var request) && request.TransactionId == transaction.Id,
                    "Domain receipt refers to an unknown request.");
            }
            if (transaction.FundingSource?.Kind == EndpointKind.Ledger)
                Require(ledgers.ContainsKey(transaction.FundingSource.Id), "Unknown funding ledger.");
            foreach (var evidence in transaction.Evidence)
                Require(requests.TryGetValue(evidence.RequestId, out var evidenceRequest) && evidenceRequest.TransactionId == transaction.Id,
                    "Retained adapter evidence has no committed request.");
            if (transaction.InventoryPlans != null) foreach (var plan in transaction.InventoryPlans.Values)
            {
                Require(requests.TryGetValue(plan.Id, out var intentRequest), "Inventory intent has no committed request.");
                JournalRequests.Match(new(plan.Id, transaction.Id, plan.Actor, "inventory.prepare", JournalInventoryCodec.Input(plan.Input)), intentRequest);
            }
            if (transaction.Reservation != null)
                foreach (var held in transaction.Reservation.Coins)
                {
                    Require(accounts.TryGetValue((held.LedgerId, held.Currency), out var account), "Reservation account is missing.");
                    Require(account.Coins.TryGetValue(held.GroupId, out var coin), "Reserved group is missing.");
                    var source = transaction.Terms.Debits == null ? transaction.FundingSource : JournalConditionalDebits.Ledger(transaction.Terms)?.Source;
                    Require(coin.UnitValue == held.UnitValue
                        && JournalPersistence.Hash(coin.Template) == held.TemplateHash && held.AccountRevision <= account.Revision
                        && source == new Endpoint(EndpointKind.Ledger, held.LedgerId),
                        "Reservation does not match current funding holdings.");
                    var key = (held.LedgerId, held.Currency, held.GroupId);
                    reserved[key] = checked(reserved.GetValueOrDefault(key) + held.Quantity);
                    Require(reserved[key] <= coin!.Quantity, "Coin group is over-reserved.");
                }
            if (JournalConditionalDebits.Ledger(transaction.Terms) is { } debit)
                Require(ledgers.TryGetValue(debit.Source.Id, out var fundingLedger) && fundingLedger.Owner == debit.Owner, "Declared ledger debit has the wrong owner.");
        }
        ValidateRefunds(transactions, ledgers);
        if (checkpoint.Coffers != null)
        {
            Require(checkpoint.Coffers.All(p => p.Key == p.Value.Id), "Coffer dictionary identity differs.");
            JournalCofferValidation.All(checkpoint.Coffers.Values, ledgers.ContainsKey);
        }
    }

    private static void ValidateRefunds(Dictionary<string, TransactionSummary> transactions, Dictionary<string, LedgerDefinition> ledgers)
    {
        var verified = new HashSet<string>(StringComparer.Ordinal);
        foreach (var transaction in transactions.Values)
        {
            var path = new HashSet<string>(StringComparer.Ordinal); var node = transaction;
            while (!verified.Contains(node.Id))
            {
                Require(path.Add(node.Id), "Cyclic refund link.");
                if (node.Terms.OriginalTransactionId == null) break;
                Require(transactions.TryGetValue(node.Terms.OriginalTransactionId, out node), "Missing original refund transaction.");
            }
            verified.UnionWith(path);
        }
        var totals = new Dictionary<(string, string), (long Paid, long HeldPaid, long HeldPending, long RecipientPending)>();
        foreach (var refund in transactions.Values.Where(t => t.Terms.Kind == JournalTransactionKind.Refund))
        {
            Require(transactions.TryGetValue(refund.Terms.OriginalTransactionId!, out var original)
                && original.Id != refund.Id && refund.Terms.Payee == FundingOwner(original, ledgers) && refund.Terms.Payer == original.Terms.Payee,
                "Refund does not identify its original payer/recipient.");
            foreach (var pair in refund.Currencies)
            {
                Require(original.Currencies.TryGetValue(pair.Key, out var parent) && parent.Collected > 0, "Unfunded or wrong-currency payment cannot be refunded.");
                var key = (original.Id, pair.Key); var total = totals.GetValueOrDefault(key); var p = pair.Value;
                total.Paid = checked(total.Paid + p.Collected);
                bool held = refund.Terms.RefundSource == RefundSource.HeldFunds;
                if (held) total.HeldPaid = checked(total.HeldPaid + p.Collected);
                if (p.Collected == 0 && !refund.Cancelled)
                {
                    if (held) total.HeldPending = checked(total.HeldPending + p.Assessed);
                    else total.RecipientPending = checked(total.RecipientPending + p.Assessed);
                }
                totals[key] = total;
            }
        }
        foreach (var transaction in transactions.Values)
            foreach (var pair in transaction.Currencies)
            {
                // Conditional debit returns are validated against the original source
                // and provider proof in the same transaction.
                if (transaction.Terms.Debits != null) continue;
                var expected = totals.GetValueOrDefault((transaction.Id, pair.Key)); var actual = pair.Value;
                Require(actual.Refunded == expected.Paid && actual.RefundedFromHeld == expected.HeldPaid
                    && actual.PendingHeldRefunds == expected.HeldPending && actual.PendingRecipientRefunds == expected.RecipientPending,
                    "Refund totals differ from linked refund transactions.");
            }
    }

    private static RequestReceipt? FindRequest(RequestReceipt[] requests, long sequence)
    {
        int low = 0, high = requests.Length - 1;
        while (low <= high)
        {
            int middle = low + (high - low) / 2; var request = requests[middle];
            if (sequence < request.FirstSequence) high = middle - 1;
            else if (sequence > request.LastSequence) low = middle + 1;
            else return request;
        }
        return null;
    }

    private static Party FundingOwner(TransactionSummary transaction, Dictionary<string, LedgerDefinition> ledgers)
    {
        Require(transaction.FundingSource != null, "Original payment has no funding source.");
        return transaction.FundingSource.Kind switch
        {
            EndpointKind.Ledger => ledgers[transaction.FundingSource.Id].Owner,
            EndpointKind.Inventory => new(PartyKind.Player, transaction.FundingSource.Id),
            // A refund-of-refund is linked to the named original business payer.
            EndpointKind.Held => transaction.Terms.Payer,
            EndpointKind.System => new(PartyKind.System, transaction.FundingSource.Id),
            _ => throw new System.IO.InvalidDataException("Unsupported funding owner.")
        };
    }
}
