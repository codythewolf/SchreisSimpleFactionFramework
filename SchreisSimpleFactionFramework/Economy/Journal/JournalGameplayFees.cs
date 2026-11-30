using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json.Serialization;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal enum GameplayFeeKind { FoundFaction, FoundInfluence, RelocateInfluence, AcquireCoffer }

internal sealed record GameplayFeeOrder(GameplayFeeKind Kind, string Actor, string Reference, string? Faction,
    string? Ledger, string Catalogue, string? Slots, ImmutableSortedDictionary<string, long> Carried,
    ImmutableSortedDictionary<string, long> Price)
{
    [JsonIgnore] internal ImmutableSortedDictionary<string, long> Stored => Ledger != null ? Price
        : ImmutableSortedDictionary<string, long>.Empty.WithComparers(StringComparer.Ordinal);
}

internal sealed class JournalGameplayFees(ICoreServerAPI api, FactionService factions, JournalCoordinator bank,
    JournalLedgerPolicy policy, JournalCurrencyPlanner planner, JournalInventoryProvider inventory, Action<int> capacity, Action changed)
{
    internal const string Origin = "gameplay-fee";
    private static readonly Party FeeRecipient = new(PartyKind.System, "fee");
    private readonly HashSet<string> pending = new(StringComparer.Ordinal);
    private GameplayFeeOrder? opening;
    private DateTimeOffset nextRetry;
    internal Action<string>? Stage;
    private sealed class PayerOfflineException() : InvalidOperationException("The fee payer must be online for inventory recovery.");

    internal static bool Handles(JournalReadView read, JournalRequest request) =>
        request.Action.StartsWith("fee.", StringComparison.Ordinal)
        || request.Action == "inventory.prepare" && read.Transaction(request.TransactionId)?.Terms.Origin.Service == Origin;

    internal void RequireInventory(IPlayer player) => inventory.RequireReadyForNew(player);
    internal string CatalogueFingerprint => bank.Read().CatalogueHash;
    internal string FormatAmount(string tag, long amount) => planner.FormatAmount(bank.Read(), tag, amount);
    internal CurrencyDefinition ResolveCurrency(string tag) => CurrencyService.Resolve(api.World, planner.Catalogue(bank.Read()), tag);
    internal CurrencyCost? FoundingCost(string type) => planner.Catalogue(bank.Read()).FoundingCosts.TryGetValue(type, out var cost)
        ? new CurrencyCost { CurrencyId = cost.CurrencyId, BaseUnits = cost.BaseUnits } : null;

    internal CurrencySelection PrepareWallet(CurrencyInventoryPlan plan, IPlayer player, CurrencyCost fee)
        => planner.ApplyWallet(bank.Read(), player, fee.CurrencyId, fee.BaseUnits, plan);

    internal LedgerDefinition ResolveLedger(Caller caller, string reference, IReadOnlyList<CurrencyCost> costs, string operation)
    {
        var read = bank.Read();
        Require(costs.Count != 0, "There is no currency charge; omit the ledger option.");
        var ledger = read.Ledger(reference);
        if (ledger == null)
        {
            Party owner = JournalLedgerReference.Owner(api, caller, factions.ReadEconomy().FactionSnapshot, reference);
            ledger = read.Ledger(owner) ?? throw new InvalidOperationException("The funding ledger has no stored balance.");
        }
        policy.RequireLedgerRight(caller, ledger, EconomyRight.Pay);
        Require(ledger.DissolutionApproval == null, "Ledger is reserved for dissolution.");
        var amounts = Amounts(costs);
        foreach (var currency in amounts.Keys) policy.BillingCalendar?.RequireFundsAvailable(ledger.Owner, currency);
        _ = planner.ReserveFee(read, operation, ledger.Id, amounts);
        return ledger;
    }

    internal long FactionBalance(string faction, string currency)
    {
        var read = bank.Read();
        var ledger = read.Ledger(new Party(PartyKind.Faction, faction));
        return ledger == null ? 0 : read.Balance(ledger.Id, currency);
    }

    internal bool IsDissolving(string faction) =>
        bank.Read().Ledger(new Party(PartyKind.Faction, faction))?.DissolutionApproval != null;

    internal string ReceiptHash(string id) => JournalPersistence.Hash(Order(bank.Read(), id));

    internal FactionOperationResult AcquireCoffer(Caller caller, EconomyConfig config, DateTimeOffset utc)
    {
        try
        {
            config.Validate();
            var player = caller.Player ?? throw new InvalidOperationException("Coffer acquisition requires a player inventory.");
            string id = Guid.NewGuid().ToString("N");
            var plan = EconomyService.PrepareCofferAcquisition(api.World, player, config, (inventoryPlan, fee) => PrepareWallet(inventoryPlan, player, fee));
            return Execute(caller, id, GameplayFeeKind.AcquireCoffer, id, null, null,
                config.CofferCost == null ? [] : [config.CofferCost], plan, () => FactionOperationResult.Success("Unassigned Coffer received."), utc);
        }
        catch (Exception error) { return FactionOperationResult.Error(error.Message); }
    }

    internal FactionOperationResult Execute(Caller caller, string id, GameplayFeeKind kind, string reference, string? faction,
        string? ledger, IReadOnlyList<CurrencyCost> costs, CurrencyInventoryPlan plan,
        System.Func<FactionOperationResult> apply, DateTimeOffset utc)
    {
        try
        {
            return Run(caller, () =>
            {
                var player = Online(caller.Player?.PlayerUID ?? throw new InvalidOperationException("A fee needs its player."));
                var read = bank.Read();
                Id(id); Id(reference);
                Require(kind switch
                {
                    GameplayFeeKind.FoundFaction or GameplayFeeKind.AcquireCoffer => id == reference && faction == null && ledger == null,
                    GameplayFeeKind.FoundInfluence or GameplayFeeKind.RelocateInfluence => faction != null,
                    _ => false
                }, "Invalid gameplay fee action.");
                if (faction != null) Id(faction);
                if (read.Transaction(id) != null)
                {
                    var previous = Order(read, id);
                    Require(previous.Actor == player.PlayerUID && previous.Kind == kind && previous.Reference == reference
                        && previous.Faction == faction && previous.Ledger == ledger && previous.Price.SequenceEqual(Amounts(costs)),
                        "Fee request differs from its recorded action.");
                    return Recover(caller, id, utc);
                }
                RequireInventory(player);
                plan.ValidateUnchanged();
                var slots = JournalConditionalInventory.Slots(plan);
                Require(kind is GameplayFeeKind.FoundInfluence or GameplayFeeKind.RelocateInfluence || !slots.IsEmpty,
                    "The charter or Coffer grant is missing from its inventory plan.");
                var carried = JournalConditionalInventory.ValueDelta(api.World, planner.Catalogue(read), slots, funding: true, includesItemOutput: true);
                var configured = Amounts(costs);
                Require(ledger != null || configured.All(pair => carried.GetValueOrDefault(pair.Key) >= pair.Value),
                    "The carried plan does not pay the configured fee.");
                var order = new GameplayFeeOrder(kind, player.PlayerUID, reference, faction, ledger, read.CatalogueHash,
                    slots.IsEmpty ? null : JournalPersistence.Hash(slots), carried, configured);
                if (ledger != null) _ = ResolveLedger(caller, ledger, costs, id);
                capacity(8);
                opening = order;
                try { Submit(new(id, id, order.Actor, "fee.open", JournalLedgerAdapter.Json(order)), utc, Opening(read, id, order)); }
                finally { opening = null; }
                pending.Add(id);
                if (order.Slots != null) ApplyNative(caller, id, player, plan, EvidenceKind.InventoryFunding, utc);
                Stage?.Invoke("before-action");
                var result = apply();
                Stage?.Invoke("after-action");
                if (result.RequiresRecovery) return Recovery(id, result.Message);
                var proof = Observe(id);
                Require(!result.Succeeded || proof.Outcome == OperationOutcome.Completed, "The action reported success without its durable receipt.");
                Finish(caller, id, proof, utc);
                return proof.Outcome == OperationOutcome.Completed ? FactionOperationResult.Success(result.Message)
                    : FactionOperationResult.Error(result.Message);
            });
        }
        catch (Exception error)
        {
            return pending.Contains(id) || RecoveryRequiredException.Contains(error)
                ? Recovery(id, error.Message) : FactionOperationResult.Error(error.Message);
        }
    }

    internal FactionOperationResult? Replay(Caller caller, string id, string faction, DateTimeOffset utc)
    {
        var recorded = bank.Read().Transaction(id);
        if (recorded?.Terms.Origin.Service != Origin) return null;
        var order = Order(bank.Read(), id);
        if (order.Actor != caller.Player?.PlayerUID || order.Faction != faction) return null;
        try { return Run(caller, () => Recover(caller, id, utc)); }
        catch (Exception error) { return Recovery(id, error.Message); }
    }

    private static FactionOperationResult Recovery(string id, string message)
        => FactionOperationResult.RecoveryRequired($"Gameplay fee {id} awaits reconciliation. {message}");

    private static ImmutableSortedDictionary<string, long> Amounts(IEnumerable<CurrencyCost> costs)
        => costs.ToImmutableSortedDictionary(cost => cost.CurrencyId, cost => cost.BaseUnits, StringComparer.Ordinal);

    private ImmutableArray<JournalPayload> Opening(JournalReadView read, string id, GameplayFeeOrder order)
    {
        var debits = ImmutableArray.CreateBuilder<ConditionalDebit>();
        var payer = new Party(PartyKind.Player, order.Actor);
        if (order.Slots != null)
            debits.Add(new(IdFor(id, "carried"), new(EndpointKind.Inventory, order.Actor), payer, order.Carried));
        if (order.Ledger != null)
        {
            var ledger = read.Ledger(order.Ledger) ?? throw new InvalidOperationException("Unknown funding ledger.");
            debits.Add(new(IdFor(id, "ledger"), new(EndpointKind.Ledger, ledger.Id), ledger.Owner, order.Stored));
        }
        var totals = debits.SelectMany(debit => debit.Amounts).GroupBy(pair => pair.Key)
            .ToImmutableSortedDictionary(group => group.Key, group => group.Sum(pair => pair.Value), StringComparer.Ordinal);
        var terms = new TransactionTerms(JournalTransactionKind.ConditionalPayment, new(Origin, order.Reference), payer, FeeRecipient, totals, null, null)
            { Debits = debits.ToImmutable(), ContextJson = JournalLedgerAdapter.Json(order) };
        var prepared = new ExternalPrepared(IdFor(id, "action"));
        return order.Ledger == null ? [new TransactionOpened(terms), prepared]
            : [new TransactionOpened(terms), new FundingReserved(planner.ReserveFee(read, id, order.Ledger, order.Stored)), prepared];
    }

    internal static GameplayFeeOrder Order(JournalReadView read, string root)
    {
        var transaction = read.Transaction(root) ?? throw new InvalidOperationException("Unknown gameplay fee.");
        Require(transaction.Terms.Origin.Service == Origin && transaction.Terms.Kind == JournalTransactionKind.ConditionalPayment,
            "Transaction is not a gameplay fee.");
        var order = JournalLedgerAdapter.Input<GameplayFeeOrder>(new(root, root, "", "", transaction.Terms.ContextJson!));
        Require(transaction.Terms.Origin.RecordId == order.Reference && transaction.Terms.Payer == new Party(PartyKind.Player, order.Actor),
            "Gameplay fee terms differ from their action.");
        return order;
    }

    private static string IdFor(string root, string purpose) => JournalInventoryPayments.IdFor(root, "gameplay-fee-" + purpose);
    private static Caller Server => new() { Type = EnumCallerType.Console, CallerPrivileges = [Privilege.controlserver] };
    private IServerPlayer? FindOnline(string uid)
        => api.Server.Players.FirstOrDefault(p => p.PlayerUID == uid && p.ConnectionState == EnumClientState.Playing);
    private IServerPlayer Online(string uid) => FindOnline(uid) ?? throw new PayerOfflineException();
    private T Run<T>(Caller caller, System.Func<T> action)
    {
        long sequence = bank.Read().Sequence;
        try { return policy.Run(caller, action); }
        finally { if (bank.Read().Sequence != sequence) changed(); }
    }
    private void Submit(JournalRequest request, DateTimeOffset utc, ImmutableArray<JournalPayload> payloads)
    {
        capacity(1);
        bank.Submit(request, bank.Read().Transaction(request.TransactionId)?.Revision ?? 0, payloads, utc);
    }
    private void Step(Caller caller, string root, string action, string input, JournalPayload payload, DateTimeOffset utc)
        => Submit(new(IdFor(root, action + input), root, EconomyService.Actor(caller), action, JournalLedgerAdapter.Json(input)), utc, [payload]);

    private void ApplyNative(Caller caller, string root, IPlayer player, CurrencyInventoryPlan plan, EvidenceKind direction, DateTimeOffset utc)
    {
        capacity(2);
        var debit = JournalConditionalDebits.Inventory(bank.Read().Transaction(root)!.Terms)!;
        var input = new JournalInventoryInput(player.PlayerUID, "", 0, direction, JournalPersistence.Hash(JournalConditionalInventory.Slots(plan)))
            { DebitId = debit.Id };
        string id = Guid.NewGuid().ToString("N");
        var request = new JournalRequest(id, root, EconomyService.Actor(caller), "inventory.prepare", JournalInventoryCodec.Input(input));
        Submit(request, utc, [new InventoryIntentRecorded(input)]);
        inventory.Prepare(caller, request, player, plan);
        RecordNative(caller, root, inventory.Apply(caller, id, player), utc);
    }

    private void RecordNative(Caller caller, string root, OperationEvidence proof, DateTimeOffset utc)
        => Step(caller, root, "fee.native", proof.Id, NativePayload(bank.Read(), root, proof), utc);

    private static JournalPayload NativePayload(JournalReadView read, string root, OperationEvidence proof)
    {
        var debit = JournalConditionalDebits.Inventory(read.Transaction(root)!.Terms)!;
        var movement = JournalConditionalDebits.InventoryMovement(read, root, debit, proof);
        return proof.Kind == EvidenceKind.InventoryFunding
            ? new ConditionalDebitPosted(debit.Id, movement, proof) : new ConditionalDebitReturned(debit.Id, movement, proof);
    }

    private OperationEvidence Observe(string root)
    {
        var read = bank.Read();
        var order = Order(read, root);
        var transaction = read.Transaction(root)!;
        bool committed = order.Kind switch
        {
            GameplayFeeKind.FoundFaction => factions.HasCompletedFoundingTransaction(root),
            GameplayFeeKind.FoundInfluence or GameplayFeeKind.RelocateInfluence =>
                factions.HasJournalInfluenceOutcome(root, order.Kind == GameplayFeeKind.FoundInfluence ? "found" : "relocate",
                    order.Faction!, order.Reference, order.Actor, order.Ledger, order.Price, JournalPersistence.Hash(order)),
            GameplayFeeKind.AcquireCoffer => JournalConditionalDebits.Posted(transaction, JournalConditionalDebits.Inventory(transaction.Terms)!),
            _ => throw new InvalidOperationException("Unknown gameplay fee action.")
        };
        var outcome = committed ? OperationOutcome.Completed : OperationOutcome.NotCompleted;
        return new(IdFor(root, "action"), root, root, EvidenceKind.DomainAction, transaction.Terms.Origin, outcome,
            JournalPersistence.Hash(new { order, outcome }));
    }

    private CurrencyInventoryPlan ReturnPlan(TransactionSummary transaction, IPlayer player)
    {
        var debit = JournalConditionalDebits.Inventory(transaction.Terms)!;
        var proof = transaction.DebitStates?.GetValueOrDefault(debit.Id)?.Posted
            ?? throw new RecoveryRequiredException("The original fee inventory receipt is missing.");
        var original = inventory.Find(proof.Id) ?? throw new RecoveryRequiredException("The original fee inventory slots are missing.");
        var plan = new CurrencyInventoryPlan(api.World);
        foreach (var row in original.Operation.Slots)
        {
            var container = player.InventoryManager.GetOwnInventory(row.Inventory);
            var slot = container != null && row.Index < container.Count ? container[row.Index] : null;
            Require(slot != null && slot is not ItemSlotBackpack, "The original fee inventory layout is unavailable.");
            plan.Replace(player, slot, row.After, row.Before);
        }
        return plan;
    }

    private void Finish(Caller caller, string root, OperationEvidence proof, DateTimeOffset utc)
    {
        var transaction = bank.Read().Transaction(root)!;
        if (transaction.Operation?.Outcome == OperationOutcome.Prepared)
            Step(caller, root, "fee.outcome", root, new ExternalObserved(proof), utc);
        transaction = bank.Read().Transaction(root)!;
        if (proof.Outcome == OperationOutcome.Completed)
        {
            if (transaction.Reservation != null)
                Step(caller, root, "fee.collect", root,
                    new ConditionalDebitPosted(JournalConditionalDebits.Ledger(transaction.Terms)!.Id,
                        planner.CollectReservation(bank.Read(), root), null), utc);
            transaction = bank.Read().Transaction(root)!;
            if (transaction.Currencies.Values.Any(value => value.AvailableHeld > 0))
                Step(caller, root, "fee.deliver", root, new HeldDelivered(JournalConditionalDebits.FeeDelivery(bank.Read(), transaction)), utc);
        }
        else
        {
            if (transaction.Reservation is { } held)
                Step(caller, root, "fee.release", root, new ReservationReleased(held.Id, "Gameplay action did not commit."), utc);
            var debit = JournalConditionalDebits.Inventory(transaction.Terms);
            if (debit != null && transaction.DebitStates?.GetValueOrDefault(debit.Id) is { Returned: null })
            {
                var player = Online(debit.Source.Id);
                ApplyNative(caller, root, player, ReturnPlan(transaction, player), EvidenceKind.InventoryDelivery, utc);
            }
            else if (!transaction.Cancelled && transaction.DebitStates?.Count is null or 0)
                Step(caller, root, "fee.cancel", root, new TransactionCancelled("Gameplay action did not commit."), utc);
        }
        pending.Remove(root);
    }

    private FactionOperationResult Recover(Caller caller, string root, DateTimeOffset utc)
    {
        var transaction = bank.Read().Transaction(root)!;
        foreach (var intent in transaction.InventoryPlans?.Values.ToArray() ?? [])
        {
            var recorded = transaction.Evidence.SingleOrDefault(proof => proof.Id == intent.Id);
            var player = FindOnline(intent.Input.Player);
            // Settled native evidence remains authoritative while its owner is
            // offline. Slot reconciliation still runs when the player returns.
            if (player == null && recorded != null)
            {
                inventory.VerifyEvidence(recorded);
                continue;
            }
            if (player == null) throw new PayerOfflineException();
            if (recorded != null || intent.Cancelled)
            {
                var proof = inventory.Reconcile(caller, intent.Id, player);
                if (recorded == null) Step(caller, root, "fee.abort-proof", intent.Id, new EvidenceRecorded(proof), utc);
                continue;
            }
            if (inventory.CanCancel(intent.Id, player))
            {
                Step(caller, root, "fee.abort", intent.Id, new InventoryIntentCancelled(intent.Id, "Uncompleted inventory attempt fenced."), utc);
                var cancelled = inventory.Reconcile(caller, intent.Id, player);
                Step(caller, root, "fee.abort-proof", intent.Id, new EvidenceRecorded(cancelled), utc);
            }
            else
            {
                var observed = inventory.Observe(caller, intent.Id, player);
                Require(observed.Outcome == OperationOutcome.Completed, "Fee inventory evidence requires review.");
                RecordNative(caller, root, observed, utc);
            }
        }
        var outcome = Observe(root);
        if (!transaction.Cancelled) Finish(caller, root, outcome, utc);
        return outcome.Outcome == OperationOutcome.Completed
            ? FactionOperationResult.Success($"Gameplay action and fee already completed. Transaction {root}.")
            : FactionOperationResult.Error($"Gameplay action did not complete. Any applied fee was restored. Transaction {root}.");
    }

    internal FactionOperationResult RecoverForAdministrator(Caller caller, string root, DateTimeOffset utc)
    {
        JournalRuntime.RequireAdministrator(caller);
        return Run(Server, () => Recover(Server, root, utc));
    }

    internal void Load(IEnumerable<TransactionSummary> transactions)
    {
        var read = bank.Read();
        foreach (var transaction in transactions.Where(t => t.Terms.Origin.Service == Origin))
        {
            _ = Order(read, transaction.Id);
            foreach (var intent in transaction.InventoryPlans?.Values.ToArray() ?? [])
            {
                var record = inventory.Find(intent.Id);
                Require(record != null && record.Operation.Input == intent.Input && record.Operation.Request.TransactionId == transaction.Id,
                    "Gameplay fee inventory evidence is missing or mismatched.");
            }
            foreach (var evidence in transaction.Evidence) Verify(evidence);
            if (transaction.FinalizedUtc == null) pending.Add(transaction.Id);
        }
        foreach (string id in factions.JournalInfluenceOutcomes())
            Require(Observe(id).Outcome == OperationOutcome.Completed, "An SoI action is missing its journal fee.");
    }

    internal void RecoverPlayer(IServerPlayer player, DateTimeOffset utc)
    {
        var roots = inventory.Operations(player.PlayerUID).Select(record => record.Operation.Request.TransactionId)
            .Where(root => bank.Read().Transaction(root)?.Terms.Origin.Service == Origin)
            .Concat(pending.Where(root => Order(bank.Read(), root).Actor == player.PlayerUID)).Distinct().ToArray();
        foreach (var root in roots) Run(Server, () => Recover(Server, root, utc));
    }

    internal void Pulse(DateTimeOffset utc)
    {
        if (pending.Count == 0 || utc < nextRetry) return;
        nextRetry = utc.AddSeconds(5);
        foreach (string root in pending.ToArray())
        {
            try { Run(Server, () => Recover(Server, root, utc)); }
            catch (PayerOfflineException) { }
            catch (Exception error) { api.Logger.Warning("[FactionFramework] " + Recovery(root, error.Message).Message); }
        }
    }

    internal void Authorize(Caller caller, JournalReadView read, JournalRequest request)
    {
        if (request.Action == "fee.open")
        {
            Require(opening != null && caller.Player?.PlayerUID == opening.Actor && request.Id == request.TransactionId
                && request.PayloadJson == JournalLedgerAdapter.Json(opening) && read.CatalogueHash == opening.Catalogue,
                "Only the validated gameplay action may open its fee.");
            return;
        }
        var transaction = read.Transaction(request.TransactionId)!;
        var order = Order(read, request.TransactionId);
        Require(caller.Type == EnumCallerType.Console && caller.HasPrivilege(Privilege.controlserver)
            || caller.Player?.PlayerUID == order.Actor, "Fee recovery requires its payer or the server.");
        if (request.Action != "inventory.prepare") return;
        var input = JournalLedgerAdapter.Input<JournalInventoryInput>(request);
        var debit = JournalConditionalDebits.Inventory(transaction.Terms);
        Require(debit != null && input.DebitId == debit.Id && input.Player == order.Actor
            && !(transaction.InventoryPlans?.Values.Any(intent => !intent.Cancelled && intent.Input.Kind == input.Kind) ?? false),
            "Fee inventory intent differs from its authorized action or is already active.");
        var expected = input.Kind == EvidenceKind.InventoryFunding && transaction.Operation?.Outcome == OperationOutcome.Prepared
            ? order.Slots : transaction.Operation?.Outcome == OperationOutcome.NotCompleted && input.Kind == EvidenceKind.InventoryDelivery
                ? JournalPersistence.Hash(JournalConditionalInventory.Slots(ReturnPlan(transaction, Online(input.Player)))) : null;
        Require(expected != null && input.SlotsHash == expected, "Fee inventory slots differ from the approved plan.");
    }

    internal void ValidateCommit(JournalReadView read, JournalCommit commit)
    {
        var request = commit.Request;
        if (request.Action == "fee.open")
        {
            Require(JournalPersistence.Hash(commit.Events.Select(entry => entry.Payload).ToImmutableArray())
                == JournalPersistence.Hash(Opening(read, request.Id, opening!)), "Invalid fee opening.");
            return;
        }
        Require(commit.Events.Length == 1, "A fee stage contains one action.");
        var transaction = read.Transaction(request.TransactionId)!;
        var payload = commit.Events[0].Payload;
        string input = request.Action == "inventory.prepare" ? request.Id : JournalLedgerAdapter.Input<string>(request);
        bool failed = transaction.Operation?.Outcome == OperationOutcome.NotCompleted;
        bool completed = transaction.Operation?.Outcome == OperationOutcome.Completed;
        bool valid = request.Action switch
        {
            "inventory.prepare" => payload is InventoryIntentRecorded intent && intent.Input == JournalLedgerAdapter.Input<JournalInventoryInput>(request),
            "fee.native" => payload is ConditionalDebitPosted { Proof: { } debitProof } && NativeMatches(debitProof)
                || payload is ConditionalDebitReturned returned && NativeMatches(returned.Proof),
            "fee.outcome" => payload is ExternalObserved observed && observed.Evidence == Observe(transaction.Id),
            "fee.collect" => completed && transaction.Reservation != null && payload is ConditionalDebitPosted { Proof: null } collected
                && collected.DebitId == JournalConditionalDebits.Ledger(transaction.Terms)?.Id,
            "fee.deliver" => completed && payload is HeldDelivered,
            "fee.release" => failed && payload is ReservationReleased release && release.ReservationId == transaction.Reservation?.Id,
            "fee.cancel" => failed && payload is TransactionCancelled && (transaction.DebitStates?.Count is null or 0)
                && transaction.Reservation == null && (transaction.InventoryPlans?.Values.All(plan => plan.Cancelled) ?? true),
            "fee.abort" => payload is InventoryIntentCancelled abort && abort.OperationId == input
                && inventory.CanCancel(input, Online(Order(read, transaction.Id).Actor)),
            "fee.abort-proof" => payload is EvidenceRecorded { Evidence.Outcome: OperationOutcome.NotCompleted } cancelled
                && cancelled.Evidence.Id == input && transaction.InventoryPlans?.GetValueOrDefault(input)?.Cancelled == true,
            _ => false
        };
        Require(valid, "Invalid fee stage or evidence.");

        bool NativeMatches(OperationEvidence proof) => proof.Id == input && proof.Outcome == OperationOutcome.Completed
            && proof.TransactionId == transaction.Id && JournalPersistence.Hash<JournalPayload>(payload)
            == JournalPersistence.Hash<JournalPayload>(NativePayload(read, transaction.Id, proof));
    }

    internal void ValidateMovement(JournalReadView read, JournalRequest request, MoneyMovement actual)
    {
        var transaction = read.Transaction(request.TransactionId)!;
        var expected = request.Action switch
        {
            "fee.collect" => planner.CollectReservation(read, transaction.Id),
            "fee.deliver" => JournalConditionalDebits.FeeDelivery(read, transaction),
            "fee.native" => JournalConditionalDebits.InventoryMovement(read, transaction.Id,
                JournalConditionalDebits.Inventory(transaction.Terms)!, actual.Evidence.Single()),
            _ => throw new InvalidOperationException("Unexpected gameplay fee movement.")
        };
        Require(JournalPersistence.Hash(actual) == JournalPersistence.Hash(expected), "Gameplay fee movement differs from its approved postings.");
    }

    internal void Verify(OperationEvidence proof)
    {
        if (proof.Kind == EvidenceKind.DomainAction)
            Require(proof == Observe(proof.TransactionId), "Gameplay fee has no matching durable action receipt.");
        else inventory.VerifyEvidence(proof);
    }
}
