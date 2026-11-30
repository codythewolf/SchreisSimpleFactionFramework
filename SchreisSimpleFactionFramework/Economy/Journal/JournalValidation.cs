using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;

namespace FactionFramework.EconomyJournal;

internal static class JournalValidation
{
    internal static void Require([DoesNotReturnIf(false)] bool condition, string message)
    { if (!condition) throw new InvalidDataException(message); }
    internal static void Id(string id) => Require(Guid.TryParseExact(id, "N", out var parsed)
        && parsed != Guid.Empty && parsed.ToString("N") == id, "Expected a nonempty canonical stable ID.");
    internal static void Hash(string hash) => Require(hash is { Length: 64 } && hash.All(char.IsAsciiHexDigit), "Invalid evidence hash.");
    internal static void Currency(string tag) => Require(CurrencyCatalogue.IsId(tag), "Invalid currency tag.");
    internal static void Amount(long amount) => Require(amount is > 0 and <= CurrencyMath.MaxValue, "Invalid base-unit amount.");
    internal static void Text(string text) => Require(!string.IsNullOrWhiteSpace(text), "Missing diagnostic/reference text.");
    internal static void Reason(string text) => Require(!string.IsNullOrWhiteSpace(text) && text.Length <= 1000, "A reason of 1–1000 characters is required.");
    internal static void Feature(FeatureReference feature) { Require(feature != null, "Missing feature reference."); Text(feature.Service); Text(feature.RecordId); }
    internal static void Party(Party party)
    {
        Require(party != null && Enum.IsDefined(party.Kind), "Invalid party."); Text(party.Id);
        if (party.Kind == PartyKind.Faction) Id(party.Id);
        if (party.Kind == PartyKind.Server) Require(party.Id == "server", "Invalid server identity.");
        if (party.Kind == PartyKind.System) Require(party.Id is "fee" or "destroyed" or "adjustment" or "valuation" or "distribution", "Unknown system party.");
    }
    internal static void Endpoint(Endpoint endpoint)
    {
        Require(endpoint != null && Enum.IsDefined(endpoint.Kind), "Invalid posting endpoint."); Text(endpoint.Id);
        if (endpoint.Kind is EndpointKind.Ledger or EndpointKind.Held) Id(endpoint.Id);
        if (endpoint.Kind == EndpointKind.System) Require(endpoint.Id is "fee" or "destroyed" or "adjustment" or "valuation", "Unknown system endpoint.");
    }
    internal static void Terms(TransactionTerms terms)
    {
        Require(terms != null && Enum.IsDefined(terms.Kind), "Invalid transaction kind."); Feature(terms.Origin); Party(terms.Payer); Party(terms.Payee);
        if (terms.ContextJson != null) { Require(terms.ContextJson.Length <= 2 * 1024 * 1024, "Excessive business context."); using var context = System.Text.Json.JsonDocument.Parse(terms.ContextJson); }
        Require(terms.Amounts != null && terms.Amounts.Count <= 64, "Missing or excessive currencies.");
        if (terms.Amounts.Count == 0)
            Require(terms.Kind is JournalTransactionKind.ConditionalPayment or JournalTransactionKind.Adjustment
                or JournalTransactionKind.CatalogueChange or JournalTransactionKind.Distribution or JournalTransactionKind.LedgerAdministration, "This transaction kind requires a positive assessment.");
        foreach (var pair in terms.Amounts) { Currency(pair.Key); Amount(pair.Value); }
        JournalConditionalDebits.Terms(terms);
        if (terms.Kind is JournalTransactionKind.Transfer or JournalTransactionKind.Charge or JournalTransactionKind.Refund
            or JournalTransactionKind.Deposit or JournalTransactionKind.Withdrawal)
            Require(terms.Amounts.Count == 1, "This transaction kind requires one currency.");
        if (terms.Kind == JournalTransactionKind.Refund)
        { Id(terms.OriginalTransactionId!); Require(terms.RefundSource != null && Enum.IsDefined(terms.RefundSource.Value), "Missing refund source."); }
        else Require(terms.OriginalTransactionId == null && terms.RefundSource == null, "Only refunds may link an original payment.");
    }
    internal static void Coin(CoinState coin)
    {
        Require(coin != null, "Missing coin state."); Id(coin.Id);
        Require(CurrencyCatalogue.IsItemId(coin.EntryId), "Invalid denomination reference.");
        Require(!string.IsNullOrEmpty(coin.Template) && coin.Template.Length <= 1024 * 1024, "Invalid stored coin template.");
        Amount(coin.Quantity); Amount(coin.UnitValue);
        Require(checked(coin.Quantity * coin.UnitValue) <= CurrencyMath.MaxValue, "Coin group exceeds the current value safeguard.");
    }
    internal static void Evidence(OperationEvidence evidence, string transactionId, string? requestId = null)
    {
        Require(evidence != null && Enum.IsDefined(evidence.Kind) && Enum.IsDefined(evidence.Outcome), "Invalid operation evidence.");
        Id(evidence.Id); Id(evidence.TransactionId); Id(evidence.RequestId); Feature(evidence.Origin); Hash(evidence.PayloadHash);
        Require(evidence.TransactionId == transactionId && (requestId == null || evidence.RequestId == requestId), "Evidence belongs to another request/transaction.");
    }
    internal static void Reservation(FundingReservation reservation)
    {
        Require(reservation != null && !reservation.Coins.IsDefaultOrEmpty, "Empty funding reservation."); Id(reservation.Id);
        var groups = new HashSet<(string, string, string)>();
        foreach (var coin in reservation.Coins)
        {
            Require(coin != null, "Missing reserved coin."); Id(coin.LedgerId); Currency(coin.Currency); Id(coin.GroupId);
            Amount(coin.Quantity); Amount(coin.UnitValue); Hash(coin.TemplateHash);
            Require(coin.AccountRevision >= 0 && groups.Add((coin.LedgerId, coin.Currency, coin.GroupId)), "Duplicate or invalid reserved group.");
            Require(checked(coin.Quantity * coin.UnitValue) <= CurrencyMath.MaxValue, "Reserved group value exceeds safeguard.");
        }
        if (reservation.Change != null)
            foreach (var pair in reservation.Change) { Currency(pair.Key); Amount(pair.Value); Require(reservation.Coins.Any(c => c.Currency == pair.Key), "Change has no reserved currency."); }
    }

    internal static void Movement(MoneyMovement movement, JournalTransactionKind kind, string transactionId, string requestId)
    {
        Require(movement != null && !movement.Postings.IsDefault && !movement.Coins.IsDefault && !movement.Evidence.IsDefault,
            "Missing financial movement collections.");
        Require(!movement.ExpectedAccounts.IsDefault, "Missing expected account versions."); Hash(movement.CatalogueHash);
        var expected = new HashSet<(string, string)>();
        foreach (var account in movement.ExpectedAccounts)
        {
            Require(account != null && account.LedgerRevision >= 0 && account.CurrencyRevision >= 0, "Invalid expected account version.");
            Id(account.LedgerId); Currency(account.Currency);
            Require(expected.Add((account.LedgerId, account.Currency)), "Duplicate expected account version.");
        }
        Require(movement.Postings.Length > 0 || movement.Coins.Length > 0 || kind == JournalTransactionKind.CatalogueChange,
            "Empty financial movement.");
        if (movement.Postings.Length == 0)
            Require(kind is JournalTransactionKind.CatalogueChange or JournalTransactionKind.Adjustment,
                "A payment must contain value postings; identity-only changes require an explicit adjustment/catalogue operation.");
        var legs = new Dictionary<(EndpointKind, string, string), long>();
        foreach (var posting in movement.Postings)
        {
            Require(posting != null, "Missing posting."); Endpoint(posting.Endpoint); Currency(posting.Currency);
            if (kind is JournalTransactionKind.Adjustment or JournalTransactionKind.CatalogueChange or JournalTransactionKind.Distribution)
                Require(posting.Endpoint.Kind != EndpointKind.Held, "Administrative movements cannot bypass held-fund delivery/refund accounting.");
            Require(posting.Delta != 0 && posting.Delta is >= -CurrencyMath.MaxValue and <= CurrencyMath.MaxValue, "Invalid posting amount.");
            Require(legs.TryAdd((posting.Endpoint.Kind, posting.Endpoint.Id, posting.Currency), posting.Delta), "Duplicate posting endpoint/currency.");
            if (posting.Endpoint.Kind == EndpointKind.System)
            {
                if (posting.Endpoint.Id == "adjustment") Require(kind == JournalTransactionKind.Adjustment, "Adjustment endpoint requires an explicit adjustment.");
                if (posting.Endpoint.Id == "valuation") Require(kind == JournalTransactionKind.CatalogueChange, "Valuation endpoint requires a catalogue change.");
                if (posting.Endpoint.Id is "fee" or "destroyed") Require(posting.Delta > 0, "A consumed-funds endpoint cannot fund an ordinary refund.");
                if (posting.Endpoint.Id == "destroyed") Require(kind is JournalTransactionKind.Distribution or JournalTransactionKind.Adjustment, "Destruction requires an explicit disposal/adjustment.");
            }
            if (posting.Endpoint.Kind == EndpointKind.Held && posting.Delta > 0)
                Require(posting.Endpoint.Id == transactionId, "Held credit belongs to another transaction.");
        }
        foreach (var group in movement.Postings.GroupBy(p => p.Currency))
            Require(group.Aggregate(0L, (sum, p) => checked(sum + p.Delta)) == 0, "Financial postings do not balance by currency.");
        var changes = new HashSet<(string, string, string)>(); var deltas = new Dictionary<(string, string), long>();
        foreach (var change in movement.Coins)
        {
            Require(change != null && (change.Before != null || change.After != null), "Empty coin mutation.");
            Id(change.LedgerId); Currency(change.Currency); Id(change.GroupId);
            Require(changes.Add((change.LedgerId, change.Currency, change.GroupId)), "Duplicate coin mutation.");
            if (change.Before != null) { Coin(change.Before); Require(change.Before.Id == change.GroupId, "Before group identity mismatch."); }
            if (change.After != null) { Coin(change.After); Require(change.After.Id == change.GroupId, "After group identity mismatch."); }
            long before = change.Before == null ? 0 : checked(change.Before.Quantity * change.Before.UnitValue);
            long after = change.After == null ? 0 : checked(change.After.Quantity * change.After.UnitValue);
            var key = (change.LedgerId, change.Currency); deltas[key] = checked(deltas.GetValueOrDefault(key) + after - before);
        }
        foreach (var pair in deltas)
            Require(pair.Value == legs.GetValueOrDefault((EndpointKind.Ledger, pair.Key.Item1, pair.Key.Item2)), "Coin mutation differs from its ledger posting.");
        foreach (var pair in legs.Where(p => p.Key.Item1 == EndpointKind.Ledger))
            Require(deltas.GetValueOrDefault((pair.Key.Item2, pair.Key.Item3)) == pair.Value, "Ledger posting lacks matching coin mutations.");
        Require(expected.SetEquals(deltas.Keys), "Coin mutations and expected account versions differ.");
        foreach (var proof in movement.Evidence) Evidence(proof, transactionId);
        foreach (var posting in movement.Postings.Where(p => p.Endpoint.Kind == EndpointKind.Inventory))
            Require(movement.Evidence.Any(e => e.Outcome == OperationOutcome.Completed && e.Kind ==
                (posting.Delta < 0 ? EvidenceKind.InventoryFunding : EvidenceKind.InventoryDelivery)), "Inventory movement lacks a completed adapter receipt.");
    }

    internal static void Event(JournalEvent entry)
    {
        Require(entry != null && entry.Sequence > 0 && Enum.IsDefined(entry.Kind) && entry.Payload != null, "Invalid journal event.");
        Id(entry.TransactionId); Id(entry.RequestId); Text(entry.Actor); Require(entry.Utc.Offset == TimeSpan.Zero, "Journal timestamps must be UTC.");
        switch (entry.Payload)
        {
            case TransactionOpened opened: Terms(opened.Terms); Require(opened.Terms.Kind == entry.Kind, "Opened transaction kind mismatch."); break;
            case ChargeRevised revised: Terms(revised.Terms); Text(revised.Reason); Require(entry.Kind == JournalTransactionKind.Charge && revised.Terms.Kind == entry.Kind, "Only charges support term revision."); break;
            case ChargeWaived waived:
                Text(waived.Reason); Require(entry.Kind == JournalTransactionKind.Charge, "Only an unfunded charge may be waived.");
                if (waived.Forgiveness is { } forgiveness)
                {
                    TaxForgiveness(forgiveness);
                    Require(forgiveness.Id == entry.RequestId && forgiveness.Actor == entry.Actor && forgiveness.Reason == waived.Reason,
                        "Tax forgiveness does not match its authorized request.");
                }
                break;
            case FundingReserved reserved: Reservation(reserved.Reservation); break;
            case ReservationReleased released: Id(released.ReservationId); Text(released.Reason); break;
            case ExternalPrepared prepared: Id(prepared.OperationId); Require(entry.Kind == JournalTransactionKind.ConditionalPayment, "Only conditional payments prepare domain actions."); break;
            case ExternalObserved observed: Evidence(observed.Evidence, entry.TransactionId); Require(observed.Evidence.Kind == EvidenceKind.DomainAction, "Expected domain action evidence."); break;
            case FundingCommitted funded:
                Require(entry.Kind is not (JournalTransactionKind.Adjustment or JournalTransactionKind.CatalogueChange or JournalTransactionKind.Distribution or JournalTransactionKind.LedgerAdministration), "Use the explicit adjustment/catalogue/distribution event.");
                Movement(funded.Movement, entry.Kind, entry.TransactionId, entry.RequestId);
                Require(funded.Movement.Postings.Where(p => p.Delta > 0).All(p => (p.Endpoint.Kind == EndpointKind.Held) == funded.HoldCredit), "Funding delivery flag differs from its credit postings.");
                if (funded.ReservationId != null) Id(funded.ReservationId);
                break;
            case HeldDelivered delivered:
            case BillingTreasuryResolved:
                var held = entry.Payload is HeldDelivered ordinary ? ordinary.Movement : ((BillingTreasuryResolved)entry.Payload).Movement;
                if (entry.Payload is BillingTreasuryResolved resolution)
                {
                    Require(entry.Kind == JournalTransactionKind.Charge, "Only recurring charges may resolve a held credit to the treasury.");
                    Text(resolution.Reason);
                }
                Movement(held, entry.Kind, entry.TransactionId, entry.RequestId);
                Require(held.Postings.Any(p => p.Delta < 0)
                    && held.Postings.Where(p => p.Delta < 0).All(p => p.Endpoint == new Endpoint(EndpointKind.Held, entry.TransactionId))
                    && held.Postings.Where(p => p.Delta > 0).All(p => p.Endpoint.Kind != EndpointKind.Held),
                    "Held delivery must debit only its own held funds.");
                break;
            case TransactionCancelled cancelled: Text(cancelled.Reason); break;
            case AttemptRejected rejected: Text(rejected.Code); Text(rejected.Reason); break;
            case ReviewRequired review: Text(review.Reason); break;
            case ReviewResolved resolved: Evidence(resolved.Evidence, entry.TransactionId); Text(resolved.Reason); break;
            case AdjustmentCommitted adjustment: Require(entry.Kind == JournalTransactionKind.Adjustment, "Adjustment event kind mismatch."); Text(adjustment.Reason); Movement(adjustment.Movement, entry.Kind, entry.TransactionId, entry.RequestId); break;
            case CatalogueCommitted catalogue:
                Require(entry.Kind == JournalTransactionKind.CatalogueChange, "Catalogue event kind mismatch.");
                Hash(catalogue.BeforeHash); Hash(catalogue.AfterHash); Text(catalogue.Reason);
                Require(JournalPersistence.CatalogueHash(catalogue.BeforeJson) == catalogue.BeforeHash
                    && JournalPersistence.CatalogueHash(catalogue.AfterJson) == catalogue.AfterHash
                    && catalogue.Movement.CatalogueHash == catalogue.BeforeHash, "Catalogue change lacks matching before/after definitions.");
                Movement(catalogue.Movement, entry.Kind, entry.TransactionId, entry.RequestId); break;
            case DistributionCommitted distribution: Require(entry.Kind == JournalTransactionKind.Distribution, "Distribution event kind mismatch."); Movement(distribution.Movement, entry.Kind, entry.TransactionId, entry.RequestId); break;
            case LedgerRegistered registered:
                Require(entry.Kind == JournalTransactionKind.LedgerAdministration && registered.Ledger != null, "Invalid ledger registration event.");
                Id(registered.Ledger.Id); Party(registered.Ledger.Owner);
                Require(registered.Ledger.Revision == 0 && !registered.Ledger.Closed && registered.Ledger.Owner.Kind != PartyKind.System
                    && registered.Ledger.DisposalSettings == null, "Invalid new ledger definition.");
                break;
            case LedgerStatusChanged status:
                Require(entry.Kind == JournalTransactionKind.LedgerAdministration && status.ExpectedRevision >= 0, "Invalid ledger status event.");
                Id(status.LedgerId); Text(status.Reason); break;
            case LedgerRecoveryRequested recovery:
                Require(entry.Kind == JournalTransactionKind.LedgerAdministration, "Invalid recovery audit event.");
                Id(recovery.Target); Reason(recovery.Reason); break;
            case EvidenceRecorded recorded: Evidence(recorded.Evidence, entry.TransactionId); break;
            case InventoryIntentRecorded planned:
                Require(entry.Kind is JournalTransactionKind.Transfer or JournalTransactionKind.Withdrawal or JournalTransactionKind.Deposit
                    or JournalTransactionKind.ConditionalPayment or JournalTransactionKind.Refund or JournalTransactionKind.Charge, "Unsupported inventory intent kind.");
                Text(planned.Input.Player); JournalConditionalDebits.InventoryInput(planned.Input); Hash(planned.Input.SlotsHash);
                Require(planned.Input.Kind is EvidenceKind.InventoryFunding or EvidenceKind.InventoryDelivery, "Unsupported inventory intent direction."); break;
            case InventoryIntentCancelled cancelled: Id(cancelled.OperationId); Text(cancelled.Reason); break;
            case CofferChanged changed:
                Require(entry.Kind == JournalTransactionKind.LedgerAdministration && changed.Change != null, "Invalid Coffer mutation kind.");
                JournalCofferValidation.Definition(changed.Change.After); if (changed.Change.Before != null) JournalCofferValidation.Definition(changed.Change.Before); break;
            case ConditionalDebitPosted debit:
                Require(entry.Kind == JournalTransactionKind.ConditionalPayment, "Invalid conditional debit kind."); Id(debit.DebitId);
                if (debit.Movement != null) Movement(debit.Movement, entry.Kind, entry.TransactionId, entry.RequestId);
                if (debit.Proof != null) Evidence(debit.Proof, entry.TransactionId);
                break;
            case ConditionalDebitReturned returned:
                Require(entry.Kind == JournalTransactionKind.ConditionalPayment, "Invalid conditional return kind."); Id(returned.DebitId);
                if (returned.Movement != null) Movement(returned.Movement, entry.Kind, entry.TransactionId, entry.RequestId);
                Evidence(returned.Proof, entry.TransactionId);
                break;
            case DissolutionApproved approval:
                Require(entry.Kind == JournalTransactionKind.LedgerAdministration, "Invalid dissolution approval kind.");
                Id(approval.Ledger);
                break;
            case DissolutionApprovalReleased release:
                Require(entry.Kind == JournalTransactionKind.LedgerAdministration, "Invalid dissolution release event.");
                Id(release.Ledger); Id(release.Approval); Text(release.Reason);
                break;
            case DissolutionSettingsChanged settings:
                Require(entry.Kind == JournalTransactionKind.LedgerAdministration && settings.ExpectedRevision >= 0 && settings.Settings != null,
                    "Invalid dissolution settings event.");
                Id(settings.Ledger);
                settings.Settings.Validate();
                break;
            case DissolutionPosted disposal:
                Require(entry.Kind == JournalTransactionKind.Distribution && !disposal.NewLedgers.IsDefault, "Invalid dissolution posting kind.");
                Id(disposal.Ledger);
                if (disposal.Approval == null)
                    Require(disposal.Movement == null && disposal.NewLedgers.IsEmpty, "Unapproved dissolution can only close an empty ledger.");
                else Id(disposal.Approval);
                foreach (var ledger in disposal.NewLedgers)
                {
                    Id(ledger.Id); Party(ledger.Owner);
                    Require(!ledger.Closed && !ledger.Frozen && ledger.Revision == 0 && ledger.DissolutionApproval == null && ledger.DisposalSettings == null
                        && ledger.Owner.Kind is PartyKind.Player or PartyKind.Server, "Invalid dissolution recipient ledger.");
                }
                if (disposal.Movement != null)
                {
                    Movement(disposal.Movement, entry.Kind, entry.TransactionId, entry.RequestId);
                    Require(disposal.Movement.Evidence.IsEmpty, "Dissolution ledger distribution has no native inventory evidence.");
                }
                break;
            default: throw new InvalidDataException("Unsupported journal payload.");
        }
    }

    internal static void Receipt(RequestReceipt receipt, long sequence)
    {
        Require(receipt != null && Enum.IsDefined(receipt.Outcome), "Invalid request receipt."); Id(receipt.Id); Id(receipt.TransactionId); Text(receipt.Actor); Hash(receipt.Fingerprint);
        Require(receipt.FirstSequence > 0 && receipt.LastSequence >= receipt.FirstSequence && receipt.LastSequence <= sequence, "Invalid request sequence range.");
    }

    internal static void Commit(JournalCommit commit)
    {
        Require(commit != null && !commit.Events.IsDefaultOrEmpty, "Empty journal commit.");
        JournalRequests.Match(commit.Request, commit.Receipt);
        Receipt(commit.Receipt, commit.Events[^1].Sequence);
        Require(commit.Receipt.FirstSequence == commit.Events[0].Sequence && commit.Receipt.LastSequence == commit.Events[^1].Sequence, "Commit/receipt range mismatch.");
        for (int i = 0; i < commit.Events.Length; i++)
        {
            var entry = commit.Events[i]; Event(entry);
            Require(entry.TransactionId == commit.Receipt.TransactionId && entry.RequestId == commit.Receipt.Id && entry.Actor == commit.Receipt.Actor,
                "Mixed requests in one commit.");
            if (i > 0) Require(entry.Sequence == checked(commit.Events[i - 1].Sequence + 1) && entry.Kind == commit.Events[0].Kind,
                "Commit has a sequence gap or mixed transaction kinds.");
        }
        if (commit.Receipt.Outcome != RequestOutcome.Accepted)
            Require(commit.Events.All(e => e.Payload is AttemptRejected or ReviewRequired), "Rejected/review request contains a financial change.");
    }

    private static void TaxForgiveness(ParcelTaxForgiveness forgiveness)
    {
        Id(forgiveness.Id); Text(forgiveness.Actor); Amount(forgiveness.Amount);
        Require(ParcelTaxData.ValidForgivenessReason(forgiveness.Reason) && double.IsFinite(forgiveness.GameDay) && forgiveness.GameDay >= 0,
            "Invalid tax forgiveness evidence.");
    }

    internal static void Summary(TransactionSummary summary, long sequence)
    {
        Require(summary != null, "Missing transaction summary."); Id(summary.Id); Terms(summary.OriginalTerms); Terms(summary.Terms);
        Require(summary.Revision > 0 && summary.LastSequence > 0 && summary.LastSequence <= sequence
            && summary.Terms.Kind == summary.OriginalTerms.Kind && summary.Terms.Origin == summary.OriginalTerms.Origin
            && summary.Terms.OriginalTransactionId == summary.OriginalTerms.OriginalTransactionId
            && summary.Terms.RefundSource == summary.OriginalTerms.RefundSource, "Invalid transaction summary revision/identity.");
        if (summary.Terms.Kind != JournalTransactionKind.Charge)
            Require(summary.OriginalChargeTerms == null, "Only a charge can retain revised terms.");
        if (summary.TreasuryResolutionReason != null)
        {
            Text(summary.TreasuryResolutionReason);
            Require(summary.Terms.Kind == JournalTransactionKind.Charge && summary.Terms.Origin.Service == "billing"
                && summary.Currencies.Values.Any(p => p.Delivered > 0 && p.AvailableHeld == 0), "Treasury resolution has no settled recurring charge.");
        }
        if (summary.Forgiveness is { } forgiveness)
        {
            TaxForgiveness(forgiveness);
            Require(summary.Cancelled && summary.CancellationReason == forgiveness.Reason
                && summary.Terms.Origin == new FeatureReference("billing", summary.Id) && summary.Terms.Kind == JournalTransactionKind.Charge
                && summary.Terms.Amounts.Count == 1 && summary.Terms.Amounts.Values.Single() == forgiveness.Amount,
                "Forgiveness must close the assessed recurring charge.");
        }
        Require(!summary.Evidence.IsDefault, "Missing retained adapter evidence.");
        if (summary.InventoryPlans != null)
        {
            Require(summary.Terms.Kind is JournalTransactionKind.Transfer or JournalTransactionKind.Withdrawal or JournalTransactionKind.Deposit
                or JournalTransactionKind.ConditionalPayment or JournalTransactionKind.Refund or JournalTransactionKind.Charge, "Invalid inventory plan transaction.");
            foreach (var pair in summary.InventoryPlans)
            {
                var plan = pair.Value; Id(pair.Key); Require(plan.Id == pair.Key, "Inventory intent identity differs."); Text(plan.Actor);
                var input = plan.Input; InventoryIntent(input);
                if (summary.Terms.Kind == JournalTransactionKind.Charge)
                    Require(summary.Terms.Origin == new FeatureReference("billing", summary.Id) && input.BillingBasis != null && input.DebitId == null
                        && plan.Actor == input.Player && input.Kind == EvidenceKind.InventoryFunding
                        && (plan.Cancelled || summary.Terms.Amounts.GetValueOrDefault(input.Currency) == input.Amount), "Carried bill intent differs from the charge.");
                else if (input.DebitId != null) JournalConditionalDebits.MatchIntent(summary, input);
                else Require(summary.Terms.Debits == null && summary.Terms.Amounts.Count == 1 && summary.Terms.Amounts.GetValueOrDefault(input.Currency) == input.Amount
                    && (input.Kind is EvidenceKind.InventoryFunding or EvidenceKind.InventoryDelivery)
                    && (input.Kind == EvidenceKind.InventoryFunding ? summary.Terms.Payer : summary.Terms.Payee) == new Party(PartyKind.Player, input.Player), "Inventory intent differs from transaction terms.");
                Require(!plan.Cancelled || !summary.Evidence.Any(e => e.Id == plan.Id && e.Outcome == OperationOutcome.Completed), "Cancelled inventory intent has completed evidence.");
            }
        }
        var evidenceIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var proof in summary.Evidence) { Evidence(proof, summary.Id); Require(evidenceIds.Add(proof.Id), "Duplicate retained evidence."); }
        Require(summary.NeedsReview || summary.Evidence.All(e => e.Outcome != OperationOutcome.Uncertain), "Uncertain adapter evidence requires review.");
        Require(summary.Currencies != null && summary.Currencies.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(summary.Terms.Amounts.Keys),
            "Summary currencies differ from current terms.");
        bool split = summary.Terms.Debits != null;
        JournalConditionalDebits.ValidateSummary(summary);
        foreach (var pair in summary.Currencies)
        {
            var p = pair.Value; Require(p != null && p.Assessed == summary.Terms.Amounts[pair.Key], "Assessment differs from current terms.");
            Require(split ? p.Collected >= 0 && checked(p.Collected + p.Reserved) <= p.Assessed : p.Collected == 0 || p.Collected == p.Assessed, "Invalid collected funding.");
            Require(split || p.Reserved == 0 || p.Reserved == p.Assessed, "Reservation must cover the full assessment.");
            Require(p.Delivered >= 0 && p.Delivered <= p.Collected && p.Reserved >= 0 && (split || p.Collected == 0 || p.Reserved == 0)
                && p.Refunded >= 0 && p.Refunded <= p.Collected && p.RefundedFromHeld >= 0 && p.RefundedFromHeld <= p.Refunded
                && p.PendingHeldRefunds >= 0 && p.PendingRecipientRefunds >= 0 && p.AvailableHeld >= 0
                && p.Refunded - p.RefundedFromHeld + p.PendingRecipientRefunds <= p.Delivered
                && checked(p.Refunded + p.PendingHeldRefunds + p.PendingRecipientRefunds) <= p.Collected,
                "Funding, delivery, reservations or refund limits disagree.");
        }
        Require(split || summary.Currencies.Values.Select(p => p.Collected > 0).Distinct().Count() <= 1
            && summary.Currencies.Values.Select(p => p.Reserved > 0).Distinct().Count() <= 1, "Multi-currency funding/reservation must be atomic.");
        bool reserved = summary.Currencies.Values.Any(p => p.Reserved > 0);
        bool funded = summary.Currencies.Values.Any(p => p.Collected > 0);
        if (!split && (reserved || funded) && summary.Terms.Kind is not (JournalTransactionKind.Adjustment or JournalTransactionKind.CatalogueChange or JournalTransactionKind.Distribution))
            Require(summary.FundingSource != null, "Funding source must be retained separately from liability.");
        if (summary.FundingSource != null)
        {
            Endpoint(summary.FundingSource);
            if (summary.FundingSource.Kind == EndpointKind.System)
                Require(summary.Terms.Kind is JournalTransactionKind.Adjustment or JournalTransactionKind.CatalogueChange or JournalTransactionKind.Distribution,
                    "Ordinary payments cannot use an administrative money source.");
            if (summary.FundingSource.Kind == EndpointKind.Inventory && funded)
                Require(summary.Evidence.Any(e => e.Kind == EvidenceKind.InventoryFunding && e.Outcome == OperationOutcome.Completed),
                    "Collected inventory funding lacks retained evidence.");
            if (summary.FundingSource.Kind == EndpointKind.Held)
                Require(summary.Terms.Kind == JournalTransactionKind.Refund && summary.Terms.RefundSource == RefundSource.HeldFunds
                    && summary.FundingSource.Id == summary.Terms.OriginalTransactionId, "Held funding must identify the original refundable transaction.");
        }
        Require(reserved == (summary.Reservation != null), "Reservation record and totals disagree.");
        if (summary.Reservation != null)
        {
            Reservation(summary.Reservation);
            var totals = summary.Reservation.Coins.GroupBy(c => c.Currency).ToDictionary(g => g.Key,
                g => g.Aggregate(0L, (sum, c) => checked(sum + checked(c.Quantity * c.UnitValue))));
            var assessed = split ? JournalConditionalDebits.Ledger(summary.Terms)?.Amounts : summary.Terms.Amounts;
            Require(assessed != null && totals.Count == assessed.Count && totals.All(p => assessed.ContainsKey(p.Key) && summary.Currencies.TryGetValue(p.Key, out var progress)
                && checked(progress.Reserved + (summary.Reservation.Change?.GetValueOrDefault(p.Key) ?? 0)) == p.Value), "Reserved coins differ from reserved value/change.");
            if (split) Require(summary.Currencies.All(p => p.Value.Reserved == assessed.GetValueOrDefault(p.Key)), "Reservation differs from the declared ledger debit.");
        }
        if (summary.Operation != null)
        {
            Id(summary.Operation.Id); Require(Enum.IsDefined(summary.Operation.Outcome) && summary.Terms.Kind == JournalTransactionKind.ConditionalPayment, "Invalid external operation.");
            if (summary.Operation.Outcome != OperationOutcome.Prepared)
            {
                Require(summary.Operation.Evidence != null, "Resolved external action lacks evidence."); Evidence(summary.Operation.Evidence, summary.Id);
                Require(summary.Operation.Evidence.Kind == EvidenceKind.DomainAction && summary.Operation.Evidence.Origin == summary.Terms.Origin
                    && summary.Operation.Evidence.Outcome == summary.Operation.Outcome, "Domain evidence disagrees with operation.");
            }
            else Require(summary.Operation.Evidence == null, "Prepared action already contains an outcome.");
        }
        if (summary.Terms.Kind == JournalTransactionKind.ConditionalPayment && summary.Currencies.Values.Any(p => p.Delivered > 0))
            Require(summary.Operation?.Outcome == OperationOutcome.Completed, "Conditional payment delivered without completed domain evidence.");
        if (summary.Terms.Kind == JournalTransactionKind.ConditionalPayment && funded && summary.FundingSource?.Kind == EndpointKind.Ledger)
            Require(summary.Operation?.Outcome == OperationOutcome.Completed, "Reserved ledger funding cannot be consumed before the domain action completes.");
        if (summary.Cancelled)
        {
            Text(summary.CancellationReason!);
            Require(summary.DebitStates?.Count is null or 0 && summary.Currencies.Values.All(p => p.Collected == 0 && p.Reserved == 0)
                && (summary.Operation == null || summary.Operation.Outcome == OperationOutcome.NotCompleted), "Funded or uncertain domain action cannot be cancelled as an unfunded request.");
        }
        else Require(summary.CancellationReason == null, "Unexpected cancellation reason.");
        if (summary.FinalizedUtc != null)
        {
            if (summary.Terms.Kind == JournalTransactionKind.ConditionalPayment && !summary.Cancelled)
                Require(summary.Operation?.Outcome is OperationOutcome.Completed or OperationOutcome.NotCompleted,
                    "Conditional finalization requires an established domain outcome, including zero-currency actions.");
            Require(!summary.NeedsReview && summary.Reservation == null && summary.Evidence.All(e => e.Outcome is OperationOutcome.Completed or OperationOutcome.NotCompleted)
                && (summary.InventoryPlans == null || summary.InventoryPlans.Values.All(p => p.Cancelled || summary.Evidence.Any(e => e.Id == p.Id && e.Outcome is OperationOutcome.Completed or OperationOutcome.NotCompleted)))
                && (summary.Cancelled || (split ? JournalConditionalDebits.Terminal(summary) : summary.Currencies.Values.All(p => p.Collected == p.Assessed && p.AvailableHeld == 0
                    && p.PendingHeldRefunds == 0 && p.PendingRecipientRefunds == 0)))
                && (summary.Operation == null || summary.Operation.Outcome is OperationOutcome.Completed or OperationOutcome.NotCompleted), "Unresolved transaction cannot be finalized/archived.");
        }
        if (summary.FinalizedUtc != null) Require(summary.FinalizedUtc.Value.Offset == TimeSpan.Zero, "Finalization must be UTC.");
        if (summary.Archive != null)
        {
            Archive(summary.Archive); Require(summary.Archive.ThroughSequence <= summary.LastSequence, "Archive points past the transaction.");
            if (summary.Archive.ThroughSequence == summary.LastSequence) Require(summary.FinalizedUtc != null, "Fully archived summary lacks finalization.");
        }
    }
    private static void InventoryIntent(JournalInventoryInput input)
    { JournalConditionalDebits.InventoryInput(input); Hash(input.SlotsHash); }

    internal static void Archive(ArchiveReference reference)
    { Require(reference != null, "Missing archive reference."); Id(reference.BatchId); Hash(reference.RecordHash); Hash(reference.BatchHash); Require(reference.ThroughSequence > 0, "Invalid archive sequence."); }
}
