using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

// Not wired to live services. A real authorization/provider policy is mandatory;
// the coordinator never performs inventory, parcel or other external side effects.
internal sealed class JournalCoordinator
{
    private readonly object gate = new();
    private readonly IJournalStorage storage;
    private readonly IJournalPolicy policy;
    private readonly JournalWriter writer;
    private JournalArchives? archives;
    private JournalState state;
    private JournalCoordinator(IJournalStorage storage, IJournalPolicy policy, JournalState state, JournalWriter writer)
    { this.storage = storage; this.policy = policy ?? throw new ArgumentNullException(nameof(policy)); this.state = state; this.writer = writer; }
    internal JournalReadView Read() { lock (gate) return new(state); }
    internal JournalBillingCalendarState? ReadBillingCalendar()
    {
        lock (gate) return writer.Manifest.BillingCalendar is { } page
            ? JournalPersistence.ReadBillingCalendar(state.WorldId, page, storage.Read(page.Key)) : null;
    }
    internal void SaveBillingCalendar(JournalBillingCalendarState calendar)
    {
        lock (gate)
        {
            storage.EnsureReady();
            writer.SaveBillingCalendar(calendar);
        }
    }
    internal EconomyCheckpoint Snapshot() { lock (gate) return state.Snapshot(); }
    internal bool IsCheckpointing { get { lock (gate) return writer.IsCheckpointing; } }
    internal JournalManifest Manifest { get { lock (gate) return writer.Manifest; } }

    internal static JournalCoordinator Create(IJournalStorage storage, IJournalPolicy policy, EconomyCheckpoint opening,
        bool legacyFinancialDataExists, JournalWriterLimits? limits = null, IJournalArchiveFiles? archiveFiles = null)
    {
        if (policy == null) throw new ArgumentNullException(nameof(policy)); storage.EnsureReady();
        Require(storage.Read(JournalPersistence.RootKey) == null, "Journal already exists; open it instead.");
        Require(!legacyFinancialDataExists && opening.Sequence == 0 && opening.Transactions.IsEmpty && opening.Requests.IsEmpty
            && opening.Archives.IsEmpty && (opening.Coffers == null || opening.Coffers.IsEmpty)
            && (opening.CatalogueHistory == null || opening.CatalogueHistory.IsEmpty)
            && opening.Accounts.All(a => a.Coins.IsEmpty), "Fresh initialization cannot replace old funds/history or issue unrecorded money.");
        var state = JournalState.Load(opening);
        var manifest = new JournalManifest(JournalPersistence.Schema, state.WorldId, 0, 0, state.CatalogueHash, [], [], null);
        var writer = new JournalWriter(storage, state.WorldId, manifest, null, limits ?? new(), archiveFiles == null ? null : new(state.WorldId, archiveFiles)); writer.Initialize(state);
        return new(storage, policy, state, writer) { archives = archiveFiles == null ? null : new(state.WorldId, archiveFiles) };
    }
    internal static JournalCoordinator Open(IJournalStorage storage, IJournalPolicy policy, string world, JournalWriterLimits? limits = null, IJournalArchiveFiles? archiveFiles = null)
    {
        if (policy == null) throw new ArgumentNullException(nameof(policy)); storage.EnsureReady();
        byte[]? root = storage.Read(JournalPersistence.RootKey); var manifest = JournalPersistence.DecodeManifest(world, root);
        var loaded = JournalPersistence.Load(world, root, storage.Read); var state = JournalState.Load(loaded.Checkpoint);
        foreach (var commit in loaded.Commits) state = JournalReducer.Apply(state, commit);
        return new(storage, policy, state, new(storage, world, manifest, root, limits ?? new(), archiveFiles == null ? null : new(world, archiveFiles)))
            { archives = archiveFiles == null ? null : new(world, archiveFiles) };
    }
    internal RequestReceipt Submit(JournalRequest request, long expectedTransactionRevision, ImmutableArray<JournalPayload> payloads,
        DateTimeOffset utc, RequestOutcome outcome = RequestOutcome.Accepted)
    {
        lock (gate)
        {
            storage.EnsureReady(); _ = JournalRequests.Fingerprint(request); policy.AuthorizeRequest(new(state), request);
            if (state.Requests.TryGetValue(request.Id, out var receipt)) return JournalRequests.Match(request, receipt);
            Require(!payloads.IsDefaultOrEmpty, "No journal actions supplied.");
            long actual = state.Transactions.GetValueOrDefault(request.TransactionId)?.Revision ?? 0;
            Require(actual == expectedTransactionRevision, "Transaction revision changed while the action was prepared.");
            JournalTransactionKind kind = payloads[0] is TransactionOpened opened ? opened.Terms.Kind
                : state.Transactions.TryGetValue(request.TransactionId, out var existing) ? existing.Terms.Kind : throw new System.IO.InvalidDataException("Transaction must be opened first.");
            var events = payloads.Select((p, i) => new JournalEvent(checked(state.Sequence + i + 1), request.TransactionId, request.Id, request.Actor, utc, kind, p)).ToImmutableArray();
            var result = new RequestReceipt(request.Id, request.TransactionId, request.Actor, JournalRequests.Fingerprint(request), events[0].Sequence, events[^1].Sequence, outcome);
            var commit = new JournalCommit(request, result, events); Commit(commit); policy.AuthorizeCommit(new(state), commit);
            var candidate = JournalReducer.Apply(state, commit, (intermediate, entry) =>
            {
                var movement = MovementFor(entry.Payload);
                if (movement != null) policy.ValidateMovement(new(intermediate), entry, movement);
                foreach (var evidence in EvidenceFor(entry.Payload)) policy.VerifyEvidence(new(intermediate), entry, evidence);
            });
            writer.Append(commit); state = candidate;
            return result;
        }
    }
    internal bool BeginCheckpoint()
    {
        lock (gate)
        {
            storage.EnsureReady(); if (writer.IsCheckpointing) throw new InvalidOperationException("Checkpoint already running.");
            if (writer.Manifest.CheckpointSequence == state.Sequence) return false;
            writer.Begin(state); return true;
        }
    }
    internal bool StepCheckpoint() { lock (gate) return writer.Step(); }
    internal IEnumerable<JournalCommit> AuditHistory(string? transaction = null, IReadOnlySet<string>? transactions = null)
    { lock (gate) return writer.History(transaction, transactions); }
    internal JournalArchiveResult CompactHistory(string actor, DateTimeOffset utc, JournalArchiveLimits? bounds = null, bool preview = false)
    {
        lock (gate)
        {
            storage.EnsureReady(); Text(actor); policy.AuthorizeMaintenance(new(state), actor, "archive");
            return writer.Compact(state, actor, utc, bounds ?? new(), transaction => policy.CanArchive(new(state), transaction), preview);
        }
    }
    internal JournalRetirementResult PrepareRetirement(string actor, int maxPages = 128, int maxBytes = 8 * 1024 * 1024)
    {
        lock (gate)
        {
            storage.EnsureReady(); Text(actor); policy.AuthorizeMaintenance(new(state), actor, "retire");
            Require(!writer.IsCheckpointing && storage is WorldSaveJournalStore, "Finish checkpointing and provide a native save buffer before retirement.");
            return ((WorldSaveJournalStore)storage).PrepareRetirement(state.WorldId, archives, maxPages, maxBytes);
        }
    }
    private static IEnumerable<OperationEvidence> EvidenceFor(JournalPayload payload) => payload switch
    {
        FundingCommitted p => p.Movement.Evidence,
        HeldDelivered p => p.Movement.Evidence,
        BillingTreasuryResolved p => p.Movement.Evidence,
        AdjustmentCommitted p => p.Movement.Evidence,
        CatalogueCommitted p => p.Movement.Evidence,
        DistributionCommitted p => p.Movement.Evidence,
        ExternalObserved p => new[] { p.Evidence },
        EvidenceRecorded p => new[] { p.Evidence },
        ReviewResolved p => new[] { p.Evidence },
        ConditionalDebitPosted { Proof: { } proof } => new[] { proof },
        ConditionalDebitReturned p => new[] { p.Proof },
        _ => Array.Empty<OperationEvidence>()
    };
    internal static MoneyMovement? MovementFor(JournalPayload payload) => payload switch {
        FundingCommitted p => p.Movement, HeldDelivered p => p.Movement, BillingTreasuryResolved p => p.Movement, AdjustmentCommitted p => p.Movement,
        CatalogueCommitted p => p.Movement, DistributionCommitted p => p.Movement,
        DissolutionPosted p => p.Movement,
        ConditionalDebitPosted p => p.Movement, ConditionalDebitReturned p => p.Movement, _ => null };
}
