using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

// Explicit, inactive native provider. It neither submits transactions nor makes
// financial decisions. A future adapter must first obtain an accepted inventory
// intent from the central journal and verify these proofs in its IJournalPolicy.
internal sealed partial class JournalInventoryProvider : IDisposable
{
    private static readonly ConditionalWeakTable<object, JournalInventoryProvider> Owners = new();
    private static readonly object OwnershipGate = new();
    internal const string ReceiptPrefix = "factionframeworkJournalInventory:";
    private readonly ICoreServerAPI api;
    private readonly IJournalInventoryFiles files;
    private readonly System.Func<JournalReadView> read;
    private readonly Action ensureWritable;
    private readonly string world;
    private readonly int thread;
    private readonly Func<JournalSavedRoot?>? savedRoot;
    private readonly System.Func<string, byte[]?>? readPersistedPlayer;
    private readonly IJournalInventoryFiles? walletFiles;
    private readonly Dictionary<string, JournalInventoryRecord> records = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CurrencyInventoryPlan> prepared = new(StringComparer.Ordinal);
    private Exception? failure;
    private bool disposed, busy;
    internal JournalInventoryProvider(ICoreServerAPI api, System.Func<JournalReadView> read, Action ensureWritable, IJournalInventoryFiles? files = null,
        Func<JournalSavedRoot?>? savedRoot = null, System.Func<string, byte[]?>? readPersistedPlayer = null)
    {
        this.api = api; this.read = read ?? throw new ArgumentNullException(nameof(read)); this.ensureWritable = ensureWritable ?? throw new ArgumentNullException(nameof(ensureWritable));
        world = api.WorldManager.SaveGame.SavegameIdentifier; Text(world); thread = Environment.CurrentManagedThreadId;
        this.files = files ?? JournalInventoryFiles.ForWorld(api);
        this.savedRoot = savedRoot;
        this.readPersistedPlayer = readPersistedPlayer;
        if (readPersistedPlayer != null) walletFiles = JournalInventoryFiles.ForWallets(api);
        lock (OwnershipGate)
        { Require(!Owners.TryGetValue(api.WorldManager.SaveGame, out _), "An inventory provider already owns this world."); Owners.Add(api.WorldManager.SaveGame, this); }
        try
        {
            foreach (string id in this.files.Ids())
            {
                Id(id); var record = JournalInventoryCodec.Decode(this.files.Read(id));
                Require(record.Operation.World == world && record.Operation.Request.Id == id && records.TryAdd(id, record), "Wrong-world or duplicate inventory evidence.");
            }
        }
        catch { Dispose(); throw; }
    }
    private void Ready()
    {
        if (disposed) throw new ObjectDisposedException(nameof(JournalInventoryProvider));
        Require(Environment.CurrentManagedThreadId == thread, "Inventory provider must run on its owning server thread.");
        Require(api.ModLoader.GetModSystem<FactionFrameworkModSystem>()?.Economy == null, "The legacy economy writer is active.");
        if (failure != null) throw new JournalRecoveryException("Inventory evidence publication requires review; new operations are blocked.", failure);
        ensureWritable();
    }
    private T Run<T>(System.Func<T> action)
    {
        Ready(); Require(!busy, "Reentrant inventory operations are not allowed."); busy = true;
        try { return action(); } finally { busy = false; }
    }
    private static void Caller(Caller caller, JournalInventoryRecord record, IPlayer player, bool recovery = false)
    {
        Require(player?.Entity != null && player.PlayerUID == record.Operation.Input.Player, "Inventory participant does not match its recorded owner.");
        if (recovery && caller.HasPrivilege(Privilege.controlserver)) return;
        if (recovery && caller.Player?.PlayerUID == player.PlayerUID) return;
        if ((record.Operation.Input.Kind != EvidenceKind.InventoryDelivery && caller.Player?.PlayerUID != player.PlayerUID) || EconomyService.Actor(caller) != record.Operation.Request.Actor)
            throw new UnauthorizedAccessException("Inventory work requires the actual recorded player caller.");
    }
    private JournalInventoryRecord Record(string id)
    {
        Id(id); var record = records.GetValueOrDefault(id) ?? throw new InvalidOperationException("Unknown inventory evidence.");
        try
        {
            var disk = JournalInventoryCodec.Decode(files.Read(id));
            Require(JournalPersistence.Hash(disk) == JournalPersistence.Hash(record), "Inventory evidence changed outside its provider.");
        }
        catch (Exception error) { failure = error; throw; }
        return record;
    }
    private void Save(JournalInventoryRecord record)
    {
        JournalInventoryCodec.Validate(record); byte[] bytes = JournalInventoryCodec.Encode(record);
        byte[]? expected = records.TryGetValue(record.Operation.Request.Id, out var previous) ? JournalInventoryCodec.Encode(previous) : null;
        try { files.Write(record.Operation.Request.Id, expected, bytes); Require(files.Read(record.Operation.Request.Id).AsSpan().SequenceEqual(bytes), "Inventory evidence read-back mismatch."); }
        catch (Exception error) { failure = error; throw new JournalRecoveryException("Inventory evidence publication is uncertain; no financial outcome was inferred.", error); }
        records[record.Operation.Request.Id] = record;
    }
    private void Accepted(JournalInventoryRecord record, bool preparing)
    {
        var op = record.Operation; var state = read();
        Require(op.World == world && state.WorldId == world && state.CatalogueAt(op.CatalogueHash) != null
            && (!preparing || state.CatalogueHash == op.CatalogueHash), "Inventory evidence world/catalogue differs from the journal.");
        var receipt = state.Request(op.Request.Id) ?? throw new InvalidOperationException("Inventory intent is absent from the transaction journal.");
        _ = JournalRequests.Match(op.Request, receipt); Require(receipt.Outcome == RequestOutcome.Accepted, "Inventory intent was not accepted.");
        var transaction = state.Transaction(op.Request.TransactionId) ?? throw new InvalidOperationException("Inventory transaction is missing.");
        if (transaction.InventoryPlans != null)
        {
            Require(transaction.InventoryPlans.TryGetValue(op.Request.Id, out var intent) && intent.Actor == op.Request.Actor && intent.Input == op.Input,
                "Inventory plan is not registered in this transaction.");
            if (preparing) Require(!intent.Cancelled, "Inventory intent has been cancelled.");
        }
        var input = op.Input;
        if (input.DebitId != null)
        {
            JournalConditionalDebits.MatchIntent(transaction, input);
            Require(transaction.InventoryPlans?.ContainsKey(op.Request.Id) == true, "Conditional inventory intent was not registered.");
            if (preparing)
            {
                var debit = JournalConditionalDebits.Debit(transaction, input.DebitId);
                Require(!transaction.Cancelled && !transaction.NeedsReview && (input.Kind == EvidenceKind.InventoryFunding
                    ? transaction.Operation?.Outcome == OperationOutcome.Prepared && !JournalConditionalDebits.Posted(transaction, debit)
                    : transaction.Operation?.Outcome == OperationOutcome.NotCompleted
                        && transaction.DebitStates?.GetValueOrDefault(debit.Id) is { Returned: null }),
                    "Conditional inventory debit or return is no longer available.");
            }
            return;
        }
        if (transaction.Terms.Kind == JournalTransactionKind.Charge && transaction.Terms.Origin == new FeatureReference("billing", transaction.Id))
        {
            Require(transaction.InventoryPlans?.ContainsKey(op.Request.Id) == true && input.Kind == EvidenceKind.InventoryFunding
                && op.Request.Actor == input.Player && input.BillingBasis != null,
                "Carried bill payment does not match its registered funding intent.");
            if (preparing) Require(!transaction.Cancelled && !transaction.NeedsReview && transaction.Reservation == null
                && transaction.Terms.Amounts.GetValueOrDefault(input.Currency) == input.Amount
                && transaction.Currencies[input.Currency].Collected == 0, "This bill is no longer available for carried payment.");
            return;
        }
        Require(transaction.Terms.Kind is JournalTransactionKind.Transfer or JournalTransactionKind.Deposit or JournalTransactionKind.Withdrawal or JournalTransactionKind.ConditionalPayment or JournalTransactionKind.Refund
            && transaction.Terms.Amounts.Count == 1 && transaction.Terms.Amounts.GetValueOrDefault(input.Currency) == input.Amount,
            "Inventory intent does not match supported transaction terms.");
        Require((input.Kind == EvidenceKind.InventoryFunding ? transaction.Terms.Payer : transaction.Terms.Payee) == new Party(PartyKind.Player, input.Player), "Inventory side belongs to another party.");
        if (preparing)
        {
            Require(!transaction.Cancelled && !transaction.NeedsReview, "Inventory transaction is cancelled or under review.");
            var progress = transaction.Currencies[input.Currency];
            bool heldRefund = transaction.Terms.Kind == JournalTransactionKind.Refund && transaction.Terms.RefundSource == RefundSource.HeldFunds;
            Require(input.Kind == EvidenceKind.InventoryFunding ? !heldRefund && progress.Collected == 0 && transaction.Reservation == null
                : progress.AvailableHeld >= input.Amount || heldRefund && progress.Collected == 0,
                "Inventory operation has already been funded or has no held funds to deliver.");
        }
    }
    private void ValidateCurrency(JournalInventoryRecord record)
    {
        var op = record.Operation;
        string json = read().CatalogueAt(op.CatalogueHash) ?? throw new InvalidDataException("Missing historical inventory catalogue.");
        var catalogue = JsonSerializer.Deserialize<CurrencyCatalogue>(json) ?? throw new InvalidDataException("Missing catalogue.");
        if (op.Input.DebitId != null)
        {
            var transaction = read().Transaction(op.Request.TransactionId)!;
            var debit = JournalConditionalDebits.Debit(transaction, op.Input.DebitId);
            var actual = JournalConditionalInventory.ValueDelta(api.World, catalogue, op.Slots,
                op.Input.Kind == EvidenceKind.InventoryFunding, transaction.Terms.Origin.Service == JournalGameplayFees.Origin);
            Require(actual.SequenceEqual(debit.Amounts), "Inventory changes differ from the declared currency values.");
            return;
        }
        catalogue.Validate();
        Require(catalogue.Currencies.TryGetValue(op.Input.Currency, out var currency), "Inventory currency is unknown.");
        var root = read().Transaction(op.Request.TransactionId);
        // Exact withdrawals verify the stored group even after its denomination is disabled.
        var exact = root?.Terms is { Origin.Service: "inventory", Kind: JournalTransactionKind.Withdrawal, ContextJson: not null }
            && op.Input.Kind == EvidenceKind.InventoryDelivery ? JournalInventoryPayments.Order(read(), root.Id).Coin : null;
        Require(exact != null || currency.Enabled, "Inventory currency is disabled.");
        var entries = currency.OrderedItems().Where(i => exact == null ? i.Enabled : i.Id == exact.EntryId).ToArray();
        long Value(string? image)
        {
            if (image == null) return 0;
            var stack = CurrencyInventoryPlan.Decode(image, api.World)!;
            var matches = entries.Where(i => CurrencyService.Matches(i, stack)).ToArray();
            Require(matches.Length == 1 && stack.StackSize <= stack.Collectible.MaxStackSize, "Inventory plan contains an ambiguous, oversized or non-currency stack.");
            return checked(stack.StackSize * matches[0].BaseUnits!.Value);
        }
        long difference = op.Slots.Aggregate(0L, (sum, slot) => checked(sum + Value(slot.After) - Value(slot.Before)));
        Require(difference == (op.Input.Kind == EvidenceKind.InventoryFunding ? -op.Input.Amount : op.Input.Amount), "Inventory value change differs from its accepted intent.");
    }
    private static string Marker(JournalInventoryRecord record, bool applied) => JournalPersistence.Hash(new { record.Hash, applied });
    private static string? Receipt(IPlayer player, JournalInventoryRecord record) => player.Entity.Attributes.GetString(ReceiptPrefix + record.Operation.Request.Id, null);
    private static void SetReceipt(IPlayer player, JournalInventoryRecord record, bool applied) => player.Entity.Attributes.SetString(ReceiptPrefix + record.Operation.Request.Id, Marker(record, applied));
    private static OperationEvidence Proof(JournalInventoryRecord record) => new(record.Operation.Request.Id, record.Operation.Request.TransactionId,
        record.Operation.Request.Id, record.Operation.Input.Kind, new("inventory", record.Operation.Request.Id), record.Stage switch {
            JournalInventoryStage.Prepared => OperationOutcome.Prepared, JournalInventoryStage.Applied => OperationOutcome.Completed,
            JournalInventoryStage.Restored => OperationOutcome.NotCompleted, _ => OperationOutcome.Uncertain }, record.Hash);
    private JournalInventoryDecision Decision(JournalInventoryRecord record)
    {
        var op = record.Operation; var transaction = read().Transaction(op.Request.TransactionId);
        if (transaction == null) return JournalInventoryDecision.Unresolved;
        if (read().Request(op.Request.Id) == null)
            return HasRecordedWalletCompletion(record, transaction) ? JournalInventoryDecision.Completed : JournalInventoryDecision.Unresolved;
        Accepted(record, false);
        var proof = transaction.Evidence.SingleOrDefault(e => e.Id == op.Request.Id);
        if (transaction.InventoryPlans?.GetValueOrDefault(op.Request.Id)?.Cancelled == true)
        { Require(proof?.Outcome != OperationOutcome.Completed, "Cancelled inventory plan has completed evidence."); return JournalInventoryDecision.Cancelled; }
        if (proof != null)
        {
            Require(proof == (Proof(record) with { Outcome = proof.Outcome }), "Journal and inventory evidence disagree.");
            if (op.Input.DebitId is { } debitId)
            {
                var debit = transaction.DebitStates?.GetValueOrDefault(debitId);
                var accepted = op.Input.Kind == EvidenceKind.InventoryFunding ? debit?.Posted : debit?.Returned;
                return !transaction.NeedsReview && accepted == proof ? JournalInventoryDecision.Completed : JournalInventoryDecision.Unresolved;
            }
            var progress = transaction.Currencies[op.Input.Currency];
            if (!transaction.NeedsReview && proof.Outcome == OperationOutcome.Completed &&
                (op.Input.Kind == EvidenceKind.InventoryFunding ? progress.Collected == op.Input.Amount && transaction.FundingSource == new Endpoint(EndpointKind.Inventory, op.Input.Player)
                    : progress.Delivered == op.Input.Amount)) return JournalInventoryDecision.Completed;
            if (proof.Outcome == OperationOutcome.NotCompleted && (op.Input.Kind == EvidenceKind.InventoryFunding ? progress.Collected == 0 : progress.Delivered == 0))
                return JournalInventoryDecision.Cancelled;
        }
        if (transaction.Cancelled && transaction.Currencies.Values.All(p => p.Collected == 0)) return JournalInventoryDecision.Cancelled;
        return JournalInventoryDecision.Unresolved;
    }
    internal OperationEvidence Prepare(Caller caller, JournalRequest request, IPlayer player, CurrencyInventoryPlan inventory)
        => Run(() => {
            var input = JsonSerializer.Deserialize<JournalInventoryInput>(request.PayloadJson, JournalInventoryCodec.Options) ?? throw new InvalidDataException("Missing inventory input.");
            inventory.ValidateUnchanged(); var rows = inventory.Records();
            Require(rows.All(r => r.PlayerUid == player.PlayerUID), "Only one player's carried inventory may be prepared.");
            var op = new JournalInventoryOperation(1, world, request, input, read().CatalogueHash,
                rows.Select(r => new JournalInventorySlot(r.Inventory, r.Index, r.Before, r.After)).ToImmutableArray())
                { CrashFence = CaptureCrashFence(request, input) };
            var record = new JournalInventoryRecord(op, JournalPersistence.Hash(op), JournalInventoryStage.Prepared, null);
            JournalInventoryCodec.Validate(record); Caller(caller, record, player);
            if (records.ContainsKey(request.Id))
            { var existing = Record(request.Id); Require(existing.Hash == record.Hash, "Inventory request already has another slot plan."); return Proof(existing); }
            Accepted(record, true); ValidateCurrency(record);
            Require(records.Values.Count(r => r.Operation.Input.Player == player.PlayerUID) < 4096, "Inventory receipt retention safeguard reached; maintenance support is required before more operations.");
            RequireReadyForNew(player);
            Require(Receipt(player, record) == null, "An unexplained player receipt already exists.");
            Save(record); prepared.Add(request.Id, inventory); return Proof(record);
        });
    internal OperationEvidence Apply(Caller caller, string id, IPlayer player)
        => Run(() => {
            var record = Record(id); Caller(caller, record, player); Accepted(record, record.Stage == JournalInventoryStage.Prepared);
            if (record.Stage == JournalInventoryStage.Applied)
            { Require(Receipt(player, record) == Marker(record, true), "Applied inventory receipt is missing or inconsistent."); return Proof(record); }
            Require(record.Stage == JournalInventoryStage.Prepared && prepared.TryGetValue(id, out _), "Inventory plan cannot be reapplied; reconcile its journal outcome.");
            var plan = prepared[id];
            Require(JournalPersistence.Hash(plan.Records().Select(r => new JournalInventorySlot(r.Inventory, r.Index, r.Before, r.After)).ToImmutableArray()) == JournalPersistence.Hash(record.Operation.Slots), "Prepared inventory plan changed.");
            Require(Receipt(player, record) == null, "Inventory receipt changed before application.");
            ValidateCurrency(record);
            try { plan.Apply(); VerifySlots(record, player, after: true); }
            catch (Exception error)
            {
                try { plan.Restore(); VerifySlots(record, player, after: false); SetReceipt(player, record, false); Save(record with { Stage = JournalInventoryStage.Restored, Reason = error.Message }); }
                catch (Exception restore) { Review(record, "Inventory application/restoration requires review: " + restore.Message); }
                finally { plan.Notify(api); prepared.Remove(id); }
                throw new JournalRecoveryException("Inventory application failed; inspect the provider outcome before recording a financial decision.", error);
            }
            // If receipt/publication fails after the native write, never pretend it was rolled back.
            try { SetReceipt(player, record, true); Save(record with { Stage = JournalInventoryStage.Applied }); }
            catch (Exception error) { failure ??= error; throw new JournalRecoveryException("Inventory was applied but its evidence needs recovery.", error); }
            finally { plan.Notify(api); prepared.Remove(id); }
            return Proof(records[id]);
        });
    private ItemSlot Slot(IPlayer player, JournalInventorySlot row)
    {
        var inventory = player.InventoryManager.GetOwnInventory(row.Inventory);
        Require(inventory != null && row.Index < inventory.Count && inventory[row.Index] != null && inventory[row.Index] is not ItemSlotBackpack, "Recovery inventory layout is unavailable or changed.");
        if (row.Inventory == "mouse") Require(ReferenceEquals(inventory[row.Index], player.InventoryManager.MouseItemSlot), "Cursor snapshot does not resolve to the player's actual cursor.");
        return inventory![row.Index]!;
    }
    private void VerifySlots(JournalInventoryRecord record, IPlayer player, bool after)
    {
        foreach (var row in record.Operation.Slots)
            Require(CurrencyInventoryPlan.Encode(Slot(player, row).Itemstack) == (after ? row.After : row.Before), "Native inventory differs from its expected image.");
    }
    private void Review(JournalInventoryRecord record, string reason)
    {
        if (failure == null) Save(record with { Stage = JournalInventoryStage.Review, Reason = reason });
        throw new JournalRecoveryException(reason);
    }
    internal OperationEvidence Reconcile(Caller caller, string id, IPlayer player)
        => Run(() => {
            var record = Record(id); Caller(caller, record, player, recovery: true);
            try
            {
                ValidateCurrency(record);
                var decision = Decision(record); Require(decision != JournalInventoryDecision.Unresolved, "The transaction journal has no settled inventory outcome; no inventory was overwritten.");
                bool applied = decision == JournalInventoryDecision.Completed; string? receipt = Receipt(player, record);
                if (receipt != null)
                {
                    Require(receipt == Marker(record, applied), "Player receipt contradicts the journal outcome; no inventory was overwritten.");
                    if (record.Stage == (applied ? JournalInventoryStage.Applied : JournalInventoryStage.Restored)) return Proof(record);
                }
                else
                {
                    // Validate every slot and resolve every target before the first write.
                    var rows = record.Operation.Slots.Select(row => (Row: row, Slot: Slot(player, row), Target: CurrencyInventoryPlan.Decode(applied ? row.After : row.Before, api.World))).ToArray();
                    foreach (var row in rows)
                    {
                        string? current = CurrencyInventoryPlan.Encode(row.Slot.Itemstack);
                        Require(current == row.Row.Before || current == row.Row.After, "Unknown recovery slot image; no inventory was overwritten.");
                        Require(row.Target == null || row.Target.StackSize <= Math.Min(row.Target.Collectible.MaxStackSize, row.Slot.MaxSlotStackSize)
                            && row.Slot.CanHold(new DummySlot(row.Target)), "Recovery slot cannot hold its recorded stack.");
                    }
                    foreach (var row in rows)
                    {
                        string? current = CurrencyInventoryPlan.Encode(Slot(player, row.Row).Itemstack);
                        Require(ReferenceEquals(Slot(player, row.Row), row.Slot) && (current == row.Row.Before || current == row.Row.After), "Inventory changed during reconciliation.");
                        row.Slot.Itemstack = row.Target;
                    }
                    VerifySlots(record, player, applied); SetReceipt(player, record, applied);
                    foreach (var row in rows) try { row.Slot.MarkDirty(); } catch (Exception error) { api.Logger.Warning("[FactionFramework] Inventory refresh pending: " + error.Message); }
                }
                record = record with { Stage = applied ? JournalInventoryStage.Applied : JournalInventoryStage.Restored, Reason = "Reconciled from the transaction journal and player evidence." };
                Save(record); prepared.Remove(id); return Proof(record);
            }
            catch (Exception error) { Review(record, error.Message); throw; }
        });
    // Establish the native outcome from a persistent receipt without deciding
    // whether the financial transaction succeeded. This breaks the recovery
    // dependency cycle: a coordinator can verify the observation before settlement.
    internal OperationEvidence Observe(Caller caller, string id, IPlayer player)
        => Run(() => {
            var record = Record(id); Caller(caller, record, player, recovery: true); Accepted(record, false); ValidateCurrency(record);
            string? receipt = Receipt(player, record);
            if (receipt == Marker(record, true)) record = record with { Stage = JournalInventoryStage.Applied, Reason = "Native completion established from the persistent player receipt." };
            else if (receipt == Marker(record, false)) record = record with { Stage = JournalInventoryStage.Restored, Reason = "Native restoration established from the persistent player receipt." };
            else record = record with { Stage = JournalInventoryStage.Review, Reason = "No matching persistent player receipt establishes the native outcome." };
            Save(record); return Proof(record);
        });
    internal void VerifyEvidence(OperationEvidence evidence)
    {
        Ready(); Require(!busy, "Inventory evidence cannot be consumed during a native mutation.");
        var record = Record(evidence.Id);
        if (evidence.RequestId == evidence.TransactionId && evidence == WalletCompletionProof(record)
            && read().Transaction(evidence.TransactionId) is { } recovered && HasRecordedWalletCompletion(record, recovered))
        {
            ValidateCurrency(record);
            return;
        }
        Accepted(record, false); ValidateCurrency(record);
        Require(evidence == Proof(record), "Inventory proof differs from the provider's verified outcome.");
        if (evidence.Outcome is OperationOutcome.Completed or OperationOutcome.NotCompleted)
        {
            bool applied = evidence.Outcome == OperationOutcome.Completed;
            if (Decision(record) != (applied ? JournalInventoryDecision.Completed : JournalInventoryDecision.Cancelled))
            {
                var player = api.Server.Players.FirstOrDefault(p => p.PlayerUID == record.Operation.Input.Player && p.ConnectionState == EnumClientState.Playing);
                Require(player != null && Receipt(player, record) == Marker(record, applied), "Inventory outcome proof requires a matching live player receipt or settled journal evidence.");
            }
        }
    }
    internal ImmutableArray<JournalInventoryRecord> Operations(string? player = null)
    { Ready(); return records.Values.Where(r => player == null || r.Operation.Input.Player == player).ToImmutableArray(); }
    internal JournalInventoryRecord? Find(string id) { Ready(); return records.ContainsKey(id) ? Record(id) : null; }
    internal void RequireReadyForNew(IPlayer player)
    {
        Ready();
        if (savedRoot != null) Require(savedRoot() != null, "The first journal world save is pending. Retry after it finishes.");
        Require(!walletRollbacks.ContainsKey(player.PlayerUID) && !walletCompletions.Any(id =>
                wallets[id].Order is { } order && (order.Player == player.PlayerUID || order.Target == player.PlayerUID)),
            "An interrupted carried payment is waiting for recovery.");
        foreach (var old in records.Values.Where(r => r.Operation.Input.Player == player.PlayerUID))
            Require(IsWalletRecoveryReceipt(old) && wallets[old.Operation.Request.TransactionId].Status != JournalWalletRecoveryStatus.CompleteFromReceipts
                || (old.UnpublishedRollback ? Receipt(player, old) == Marker(old, false)
                : old.Stage == JournalInventoryStage.Restored || old.Stage == JournalInventoryStage.Applied && Decision(old) == JournalInventoryDecision.Completed
                    && Receipt(player, old) == Marker(old, true)), "An earlier inventory operation must be reconciled first.");
    }
    internal bool CanCancel(string id, IPlayer player)
    {
        Ready(); var record = Record(id); Require(record.Operation.Input.Player == player.PlayerUID, "Wrong cancellation participant.");
        string? receipt = Receipt(player, record);
        if (receipt == Marker(record, true)) return false;
        if (receipt != null) return receipt == Marker(record, false);
        return record.Operation.Slots.All(row => { string? current = CurrencyInventoryPlan.Encode(Slot(player, row).Itemstack); return current == row.Before || current == row.After; });
    }
    public void Dispose()
    {
        if (disposed) return;
        Require(Environment.CurrentManagedThreadId == thread && !busy, "Dispose inventory providers on their owning thread outside a mutation.");
        lock (OwnershipGate) if (Owners.TryGetValue(api.WorldManager.SaveGame, out var owner) && ReferenceEquals(owner, this)) Owners.Remove(api.WorldManager.SaveGame);
        prepared.Clear(); disposed = true;
    }
}
