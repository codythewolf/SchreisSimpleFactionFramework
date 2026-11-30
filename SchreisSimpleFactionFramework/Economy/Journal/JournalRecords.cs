using System;
using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace FactionFramework.EconomyJournal;

// Production replacement contracts. No startup service writes this format yet.
internal enum JournalTransactionKind { Transfer, Charge, ConditionalPayment, Refund, Deposit, Withdrawal, Adjustment, CatalogueChange, Distribution, LedgerAdministration }
internal enum PartyKind { Player, Faction, Server, System }
internal enum EndpointKind { Ledger, Inventory, Held, System }
internal enum RequestOutcome { Accepted, Rejected, Review }
internal enum OperationOutcome { Prepared, Completed, NotCompleted, Uncertain }
internal enum RefundSource { HeldFunds, Recipient }
internal enum EvidenceKind { InventoryFunding, InventoryDelivery, DomainAction, CatalogueConfiguration, AdministratorDecision }

internal sealed record Party(PartyKind Kind, string Id);
internal sealed record Endpoint(EndpointKind Kind, string Id);
internal sealed record FeatureReference(string Service, string RecordId);
internal sealed record ArchiveReference(string BatchId, string RecordHash, string BatchHash, long ThroughSequence);

internal sealed record TransactionTerms(JournalTransactionKind Kind, FeatureReference Origin, Party Payer, Party Payee,
    ImmutableSortedDictionary<string, long> Amounts, string? OriginalTransactionId, RefundSource? RefundSource)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ContextJson { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ImmutableArray<ConditionalDebit>? Debits { get; init; }
}
internal sealed record JournalInventoryIntent(string Id, string Actor, JournalInventoryInput Input, bool Cancelled);

internal sealed record CoinState(string Id, string EntryId, string Template, long Quantity, long UnitValue);
internal sealed record LedgerDefinition(string Id, Party Owner, long Revision, bool Frozen, bool Closed)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? DissolutionApproval { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public JournalDisposalSettings? DisposalSettings { get; init; }
}
internal sealed record CurrencyAccount(string LedgerId, string Currency, long Revision, ImmutableSortedDictionary<string, CoinState> Coins);
internal sealed record AccountHeader(string LedgerId, string Currency, long Revision);
internal sealed record AccountCoin(string LedgerId, string Currency, CoinState Coin);
internal sealed record HistoricalCatalogue(string Hash, string Json);
internal sealed record MoneyPosting(Endpoint Endpoint, string Currency, long Delta);
internal sealed record CoinChange(string LedgerId, string Currency, string GroupId, CoinState? Before, CoinState? After);
internal sealed record AccountExpectation(string LedgerId, string Currency, long LedgerRevision, long CurrencyRevision);

// A receipt reference is evidence to verify with its owning adapter, not an authorization token.
internal sealed record OperationEvidence(string Id, string TransactionId, string RequestId, EvidenceKind Kind,
    FeatureReference Origin, OperationOutcome Outcome, string PayloadHash);
internal sealed record ExternalOperation(string Id, OperationOutcome Outcome, OperationEvidence? Evidence);
internal sealed record ReservedCoin(string LedgerId, string Currency, string GroupId, long Quantity,
    long UnitValue, string TemplateHash, long AccountRevision);
internal sealed record FundingReservation(string Id, ImmutableArray<ReservedCoin> Coins)
{
    // Whole coins may exceed the charge. Reserve those exact coins and bind the
    // known change; collection still posts only the net assessed amount.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ImmutableSortedDictionary<string, long>? Change { get; init; }
}
internal sealed record MoneyMovement(ImmutableArray<MoneyPosting> Postings, ImmutableArray<CoinChange> Coins,
    ImmutableArray<OperationEvidence> Evidence, ImmutableArray<AccountExpectation> ExpectedAccounts, string CatalogueHash);

// Gross figures remain historical. Refunding delivered funds does not erase the delivery.
internal sealed record CurrencyProgress(long Assessed, long Collected, long Delivered, long Reserved,
    long Refunded, long RefundedFromHeld, long PendingHeldRefunds, long PendingRecipientRefunds)
{
    [JsonIgnore] internal long AvailableHeld => checked(Collected - Delivered - RefundedFromHeld - PendingHeldRefunds);
}

internal sealed record TransactionSummary(string Id, TransactionTerms? OriginalChargeTerms, TransactionTerms Terms,
    long Revision, long LastSequence, ImmutableSortedDictionary<string, CurrencyProgress> Currencies,
    Endpoint? FundingSource, FundingReservation? Reservation, ExternalOperation? Operation, ImmutableArray<OperationEvidence> Evidence,
    bool Cancelled, string? CancellationReason,
    bool NeedsReview, DateTimeOffset? FinalizedUtc, ArchiveReference? Archive)
{
    // Only charges can revise terms. Keep their original terms once, on first revision;
    // ordinary completed receipts do not duplicate an identical terms document.
    [JsonIgnore] internal TransactionTerms OriginalTerms => OriginalChargeTerms ?? Terms;
    [JsonRequired] public bool AdministrativeEffectCommitted { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ImmutableSortedDictionary<string, JournalInventoryIntent>? InventoryPlans { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ImmutableSortedDictionary<string, ConditionalDebitState>? DebitStates { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? TreasuryResolutionReason { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ParcelTaxForgiveness? Forgiveness { get; init; }
}

internal sealed record RequestReceipt(string Id, string TransactionId, string Actor, string Fingerprint,
    long FirstSequence, long LastSequence, RequestOutcome Outcome);
internal sealed record JournalRequest(string Id, string TransactionId, string Actor, string Action, string PayloadJson);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$event")]
[JsonDerivedType(typeof(TransactionOpened), "opened")]
[JsonDerivedType(typeof(ChargeRevised), "charge-revised")]
[JsonDerivedType(typeof(ChargeWaived), "charge-waived")]
[JsonDerivedType(typeof(FundingReserved), "reserved")]
[JsonDerivedType(typeof(ReservationReleased), "reservation-released")]
[JsonDerivedType(typeof(ExternalPrepared), "external-prepared")]
[JsonDerivedType(typeof(ExternalObserved), "external-observed")]
[JsonDerivedType(typeof(FundingCommitted), "funded")]
[JsonDerivedType(typeof(HeldDelivered), "held-delivered")]
[JsonDerivedType(typeof(BillingTreasuryResolved), "billing-treasury-resolved")]
[JsonDerivedType(typeof(TransactionCancelled), "cancelled")]
[JsonDerivedType(typeof(AttemptRejected), "attempt-rejected")]
[JsonDerivedType(typeof(ReviewRequired), "review-required")]
[JsonDerivedType(typeof(ReviewResolved), "review-resolved")]
[JsonDerivedType(typeof(AdjustmentCommitted), "adjusted")]
[JsonDerivedType(typeof(CatalogueCommitted), "catalogue-committed")]
[JsonDerivedType(typeof(DistributionCommitted), "distributed")]
[JsonDerivedType(typeof(LedgerRegistered), "ledger-registered")]
[JsonDerivedType(typeof(LedgerStatusChanged), "ledger-status")]
[JsonDerivedType(typeof(LedgerRecoveryRequested), "ledger-recovery-requested")]
[JsonDerivedType(typeof(EvidenceRecorded), "evidence-recorded")]
[JsonDerivedType(typeof(InventoryIntentRecorded), "inventory-intent")]
[JsonDerivedType(typeof(InventoryIntentCancelled), "inventory-intent-cancelled")]
[JsonDerivedType(typeof(CofferChanged), "coffer-changed")]
[JsonDerivedType(typeof(ConditionalDebitPosted), "conditional-debit")]
[JsonDerivedType(typeof(ConditionalDebitReturned), "conditional-return")]
[JsonDerivedType(typeof(DissolutionApproved), "dissolution-approved")]
[JsonDerivedType(typeof(DissolutionApprovalReleased), "dissolution-released")]
[JsonDerivedType(typeof(DissolutionSettingsChanged), "dissolution-settings")]
[JsonDerivedType(typeof(DissolutionPosted), "dissolution-posted")]
internal abstract record JournalPayload;
internal sealed record TransactionOpened(TransactionTerms Terms) : JournalPayload;
internal sealed record ChargeRevised(TransactionTerms Terms, string Reason) : JournalPayload;
internal sealed record ChargeWaived(string Reason) : JournalPayload
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ParcelTaxForgiveness? Forgiveness { get; init; }
}
internal sealed record FundingReserved(FundingReservation Reservation) : JournalPayload;
internal sealed record ReservationReleased(string ReservationId, string Reason) : JournalPayload;
internal sealed record ExternalPrepared(string OperationId) : JournalPayload;
internal sealed record ExternalObserved(OperationEvidence Evidence) : JournalPayload;
internal sealed record FundingCommitted(MoneyMovement Movement, bool HoldCredit, string? ReservationId) : JournalPayload;
internal sealed record HeldDelivered(MoneyMovement Movement) : JournalPayload;
internal sealed record BillingTreasuryResolved(MoneyMovement Movement, string Reason) : JournalPayload;
internal sealed record TransactionCancelled(string Reason) : JournalPayload;
internal sealed record AttemptRejected(string Code, string Reason) : JournalPayload;
internal sealed record ReviewRequired(string Reason) : JournalPayload;
internal sealed record ReviewResolved(OperationEvidence Evidence, string Reason) : JournalPayload;
internal sealed record AdjustmentCommitted(MoneyMovement Movement, string Reason) : JournalPayload;
internal sealed record CatalogueCommitted(string BeforeHash, string AfterHash, string BeforeJson, string AfterJson, MoneyMovement Movement, string Reason) : JournalPayload;
internal sealed record DistributionCommitted(MoneyMovement Movement) : JournalPayload;
internal sealed record LedgerRegistered(LedgerDefinition Ledger) : JournalPayload;
internal sealed record LedgerStatusChanged(string LedgerId, long ExpectedRevision, bool Frozen, bool Closed, string Reason) : JournalPayload;
internal sealed record LedgerRecoveryRequested(string Target, string Reason) : JournalPayload;
internal sealed record EvidenceRecorded(OperationEvidence Evidence) : JournalPayload;
internal sealed record InventoryIntentRecorded(JournalInventoryInput Input) : JournalPayload;
internal sealed record InventoryIntentCancelled(string OperationId, string Reason) : JournalPayload;

internal sealed record JournalEvent(long Sequence, string TransactionId, string RequestId, string Actor,
    DateTimeOffset Utc, JournalTransactionKind Kind, JournalPayload Payload);
internal sealed record JournalCommit(JournalRequest Request, RequestReceipt Receipt, ImmutableArray<JournalEvent> Events);

internal sealed record EconomyCheckpoint(string WorldId, long Sequence, string CatalogueJson, ImmutableArray<LedgerDefinition> Ledgers,
    ImmutableArray<CurrencyAccount> Accounts, ImmutableArray<TransactionSummary> Transactions,
    ImmutableArray<RequestReceipt> Requests, ImmutableArray<ArchiveReference> Archives)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ImmutableSortedDictionary<string, JournalCofferDefinition>? Coffers { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ImmutableSortedDictionary<string, string>? CatalogueHistory { get; init; }
}
