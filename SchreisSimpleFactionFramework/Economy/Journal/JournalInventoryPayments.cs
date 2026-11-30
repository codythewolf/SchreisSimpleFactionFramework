using System;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal enum JournalInventoryOrderKind { Wallet, Withdrawal, Deposit }
internal enum JournalInventoryPaymentStatus { Completed, Held, Cancelled, Review }
internal sealed record JournalInventoryOrder(JournalInventoryOrderKind Kind, string Player, string Target, string Currency, long Amount, CoinState? Coin)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] public bool Cursor { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public long? QuantityArgument { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? CofferId { get; init; }
}
internal sealed record JournalInventoryStep(string Operation);
internal sealed record JournalInventoryPaymentResult(string Id, JournalInventoryPaymentStatus Status, string? Detail = null);

internal static class JournalInventoryPayments
{
    internal const string WalletCompletionAction = "inventory.complete-wallet";
    internal static string IdFor(string id, string purpose) => JournalPersistence.Hash(new { id, purpose })[..32].ToLowerInvariant();
    internal static JournalInventoryOrder Order(JournalReadView read, string id)
    {
        var transaction = read.Transaction(id) ?? throw new InvalidOperationException("Unknown inventory payment.");
        Require(transaction.Terms.Origin == new FeatureReference("inventory", id) && transaction.Terms.ContextJson != null, "Not an inventory payment root.");
        var order = JsonSerializer.Deserialize<JournalInventoryOrder>(transaction.Terms.ContextJson, JournalLedgerAdapter.InputOptions) ?? throw new InvalidOperationException("Missing inventory business input.");
        var receipt = read.Request(id) ?? throw new InvalidOperationException("Missing inventory business receipt.");
        var request = receipt.Actor != "server" ? RootRequest(id, order)
            : transaction.Cancelled ? WalletRollbackRequest(id, order) : WalletCompletionRequest(id, order);
        JournalRequests.Match(request, receipt);
        return order;
    }
    internal static JournalRequest RootRequest(string id, JournalInventoryOrder order) => new(id, id, order.Player, "inventory.open", JournalLedgerAdapter.Json(order));
    internal static JournalRequest WalletRollbackRequest(string id, JournalInventoryOrder order) => new(id, id, "server", "inventory.rollback-wallet", JournalLedgerAdapter.Json(order));
    internal static JournalRequest WalletCompletionRequest(string id, JournalInventoryOrder order)
        => new(id, id, "server", WalletCompletionAction, JournalLedgerAdapter.Json(order));
    internal static MoneyMovement WalletCompletionMovement(JournalReadView read, JournalInventoryOrder order, ImmutableArray<OperationEvidence> evidence)
        => new([new(new(EndpointKind.Inventory, order.Player), order.Currency, -order.Amount),
            new(new(EndpointKind.Inventory, order.Target), order.Currency, order.Amount)], [], evidence, [], read.CatalogueHash);
    internal static JournalRequest Intent(string id, string root, string actor, IPlayer player, string currency, long amount, EvidenceKind kind, CurrencyInventoryPlan plan)
    {
        var slots = plan.Records().Select(r => new JournalInventorySlot(r.Inventory, r.Index, r.Before, r.After)).ToImmutableArray();
        var input = new JournalInventoryInput(player.PlayerUID, currency, amount, kind, JournalPersistence.Hash(slots));
        return new(id, root, actor, "inventory.prepare", JournalInventoryCodec.Input(input));
    }
    internal static MoneyMovement InventoryMovement(JournalReadView read, string root, JournalInventoryOrder order, OperationEvidence proof)
    {
        bool funding = proof.Kind == EvidenceKind.InventoryFunding;
        return new([new(new(funding ? EndpointKind.Inventory : EndpointKind.Held, funding ? order.Player : root), order.Currency, -order.Amount),
            new(new(funding ? EndpointKind.Held : EndpointKind.Inventory, funding ? root : order.Kind == JournalInventoryOrderKind.Wallet ? order.Target : order.Player), order.Currency, order.Amount)],
            [], [proof], [], read.CatalogueHash);
    }
}

// Called only through JournalLedgerPolicy's bound actual-caller scope. Unknown
// domain providers remain denied; this policy authorizes the native money flows.
internal sealed class JournalInventoryPaymentPolicy(ICoreServerAPI api, JournalCurrencyPlanner planner,
    System.Func<JournalInventoryProvider> provider, Action<Caller, LedgerDefinition, EconomyRight> ledgerRight)
{
    internal Action<Caller, JournalInventoryOrder>? CofferAccess { get; set; }
    private static void Participant(Caller actual, JournalInventoryOrder order, bool delivery)
    {
        if (actual.HasPrivilege(Privilege.controlserver)) return;
        string? uid = actual.Player?.PlayerUID;
        if (uid != order.Player && !(delivery && order.Kind == JournalInventoryOrderKind.Wallet && uid == order.Target))
            throw new UnauthorizedAccessException("Only the recorded payer, recipient or administrator may resume this inventory payment.");
    }
    internal void AuthorizeResume(Caller actual, JournalInventoryOrder order) => Participant(actual, order, true);
    private static JournalInventoryIntent Plan(JournalReadView state, string root, string id)
        => state.Transaction(root)?.InventoryPlans?.GetValueOrDefault(id) ?? throw new InvalidOperationException("Unknown inventory intent.");
    internal IServerPlayer Online(string uid) => api.Server.Players.FirstOrDefault(p => p.PlayerUID == uid && p.ConnectionState == EnumClientState.Playing)
        ?? throw new InvalidOperationException("Inventory participant must be online and playing.");
    internal TransactionTerms Terms(JournalReadView state, string id, JournalInventoryOrder order)
    {
        var person = new Party(PartyKind.Player, order.Player);
        var ledgerOwner = order.Kind == JournalInventoryOrderKind.Wallet ? null : (state.Ledger(order.Target) ?? throw new InvalidOperationException("Unknown ledger.")).Owner;
        var payer = order.Kind == JournalInventoryOrderKind.Withdrawal ? ledgerOwner! : person;
        var payee = order.Kind == JournalInventoryOrderKind.Wallet ? new Party(PartyKind.Player, order.Target) : order.Kind == JournalInventoryOrderKind.Deposit ? ledgerOwner! : person;
        return new(order.Kind == JournalInventoryOrderKind.Wallet ? JournalTransactionKind.Transfer : order.Kind == JournalInventoryOrderKind.Deposit ? JournalTransactionKind.Deposit : JournalTransactionKind.Withdrawal,
            new("inventory", id), payer, payee, ImmutableSortedDictionary<string, long>.Empty.WithComparers(StringComparer.Ordinal).Add(order.Currency, order.Amount), null, null)
            { ContextJson = JournalLedgerAdapter.Json(order) };
    }
    internal void Authorize(Caller actual, JournalReadView state, JournalRequest request)
    {
        if (request.Action == JournalInventoryPayments.WalletCompletionAction)
        {
            Require(actual.Type == EnumCallerType.Console && actual.HasPrivilege(Privilege.controlserver)
                && request.Id == request.TransactionId && state.Transaction(request.Id) == null && provider().CanCompleteWallet(request),
                "Wallet completion requires saved proof for both sides of the original payment.");
            return;
        }
        if (request.Action == "inventory.rollback-wallet")
        {
            Require(actual.Type == EnumCallerType.Console && actual.HasPrivilege(Privilege.controlserver)
                && request.Id == request.TransactionId && state.Transaction(request.Id) == null && provider().CanCancelWallet(request),
                "A verified and saved carried-payment rollback is required.");
            return;
        }
        if (request.Action == "inventory.open")
        {
            var order = JournalLedgerAdapter.Input<JournalInventoryOrder>(request); Require(Enum.IsDefined(order.Kind) && request.Id == request.TransactionId, "Invalid inventory root.");
            Require(actual.Player?.PlayerUID == order.Player && request.Actor == order.Player, "Inventory opening requires its actual player caller.");
            Amount(order.Amount); Currency(order.Currency); _ = Online(order.Player);
            if (order.Kind == JournalInventoryOrderKind.Wallet)
                Require(order.Player != order.Target && order.Coin == null && !order.Cursor && order.CofferId == null && api.PlayerData.GetPlayerDataByUid(order.Target) != null, "Invalid wallet recipient or coin selection.");
            else
            {
                var ledger = state.Ledger(order.Target) ?? throw new InvalidOperationException("Unknown ledger."); ledgerRight(actual, ledger, order.Kind == JournalInventoryOrderKind.Deposit ? EconomyRight.Deposit : EconomyRight.Withdraw);
                Require(order.Coin != null && checked(order.Coin.Quantity * order.Coin.UnitValue) == order.Amount, "Invalid withdrawal group value.");
                planner.ValidateCoin(state, order.Currency, order.Coin);
            }
            if (order.CofferId != null) (CofferAccess ?? throw new UnauthorizedAccessException("Coffer adapter is not enabled."))(actual, order);
            return;
        }
        string root = request.Action == "inventory.refund" ? JournalLedgerAdapter.Input<JournalInventoryStep>(request).Operation : request.TransactionId;
        var data = JournalInventoryPayments.Order(state, root); Participant(actual, data, request.Action is not "inventory.fund" and not "inventory.cancel-root");
        var transaction = state.Transaction(root)!;
        if (request.Action == "inventory.prepare")
        {
            var input = JournalLedgerAdapter.Input<JournalInventoryInput>(request); Require(!transaction.Cancelled && !transaction.NeedsReview, "Inventory payment is unavailable.");
            bool funding = input.Kind == EvidenceKind.InventoryFunding;
            Require(input.Currency == data.Currency && input.Amount == data.Amount && input.Player == (funding ? data.Player : data.Kind == JournalInventoryOrderKind.Wallet ? data.Target : data.Player), "Inventory intent differs from the payment.");
            Require(funding ? data.Kind is JournalInventoryOrderKind.Wallet or JournalInventoryOrderKind.Deposit && request.Id == JournalInventoryPayments.IdFor(root, "funding") && transaction.Currencies[data.Currency].Collected == 0
                : input.Kind == EvidenceKind.InventoryDelivery && transaction.Currencies[data.Currency].AvailableHeld == data.Amount, "Inventory intent has no available funding/delivery.");
            if (funding) Participant(actual, data, false);
            return;
        }
        if (request.Action == "inventory.deposit-credit")
        { Require(data.Kind == JournalInventoryOrderKind.Deposit && transaction.Currencies[data.Currency].AvailableHeld == data.Amount, "Deposit has no available held funds."); return; }
        if (request.Action == "inventory.refund")
        {
            Require(data.Kind == JournalInventoryOrderKind.Withdrawal && request.Id == request.TransactionId && request.Id == JournalInventoryPayments.IdFor(root, "refund")
                && transaction.Currencies[data.Currency].AvailableHeld == data.Amount && (transaction.InventoryPlans == null || transaction.InventoryPlans.Values.All(p => p.Cancelled)), "Withdrawal refund requires all native attempts to be cancelled and funds still held.");
            return;
        }
        if (request.Action == "inventory.cancel-root")
        { Require(data.Kind is JournalInventoryOrderKind.Wallet or JournalInventoryOrderKind.Deposit && transaction.Currencies[data.Currency].Collected == 0 && (transaction.InventoryPlans == null || transaction.InventoryPlans.Values.All(p => p.Cancelled)), "Funded inventory payment cannot be cancelled."); return; }
        var step = JournalLedgerAdapter.Input<JournalInventoryStep>(request); var plan = Plan(state, root, step.Operation);
        if (plan.Input.Kind == EvidenceKind.InventoryFunding) Participant(actual, data, false);
        switch (request.Action)
        {
            case "inventory.fund": Require(!plan.Cancelled && plan.Input.Kind == EvidenceKind.InventoryFunding, "Invalid native funding intent."); break;
            case "inventory.deliver": Require(!plan.Cancelled && plan.Input.Kind == EvidenceKind.InventoryDelivery, "Invalid native delivery intent."); break;
            case "inventory.cancel-intent": Require(!plan.Cancelled && provider().CanCancel(plan.Id, Online(plan.Input.Player)), "Native completion or unknown snapshots prevent cancellation."); break;
            case "inventory.abort-proof": Require(plan.Cancelled, "Inventory intent must be cancelled before its restoration proof is recorded."); break;
            default: throw new UnauthorizedAccessException("Unknown inventory payment action.");
        }
    }
    internal void Commit(Caller actual, JournalReadView state, JournalCommit commit)
    {
        Authorize(actual, state, commit.Request); var request = commit.Request; var events = commit.Events;
        if (request.Action == JournalInventoryPayments.WalletCompletionAction)
        {
            var order = JournalLedgerAdapter.Input<JournalInventoryOrder>(request);
            Require(events.Length == 2 && events[0].Payload is TransactionOpened recovered
                && JournalPersistence.Hash(recovered.Terms) == JournalPersistence.Hash(Terms(state, request.Id, order))
                && events[1].Payload is FundingCommitted { HoldCredit: false, ReservationId: null },
                "Invalid recovered wallet payment events.");
            return;
        }
        if (request.Action == "inventory.rollback-wallet")
        {
            var order = JournalLedgerAdapter.Input<JournalInventoryOrder>(request);
            Require(events.Length == 2 && events[0].Payload is TransactionOpened restored
                && JournalPersistence.Hash(restored.Terms) == JournalPersistence.Hash(Terms(state, request.Id, order))
                && events[1].Payload == new TransactionCancelled(provider().WalletCancellationReason(request.Id)),
                "Invalid carried-payment rollback events.");
            return;
        }
        if (request.Action == "inventory.open")
        {
            var order = JournalLedgerAdapter.Input<JournalInventoryOrder>(request);
            Require(events[0].Payload is TransactionOpened opened && JournalPersistence.Hash(opened.Terms) == JournalPersistence.Hash(Terms(state, request.Id, order)), "Inventory root terms differ from business input.");
            bool cancelled = events.Length == 3 && events[1].Payload is AttemptRejected && events[2].Payload is TransactionCancelled;
            Require(cancelled || order.Kind is JournalInventoryOrderKind.Wallet or JournalInventoryOrderKind.Deposit && events.Length == 1
                || order.Kind == JournalInventoryOrderKind.Withdrawal && events.Length == 2 && events[1].Payload is FundingCommitted { HoldCredit: true, ReservationId: null }, "Unsupported inventory opening actions.");
            return;
        }
        if (request.Action == "inventory.refund")
        {
            string root = JournalLedgerAdapter.Input<JournalInventoryStep>(request).Operation; var original = state.Transaction(root)!; var order = JournalInventoryPayments.Order(state, root);
            var terms = new TransactionTerms(JournalTransactionKind.Refund, new("inventory", root), original.Terms.Payee, original.Terms.Payer, original.Terms.Amounts, root, RefundSource.HeldFunds);
            Require(events.Length == 2 && events[0].Payload is TransactionOpened opened && JournalPersistence.Hash(opened.Terms) == JournalPersistence.Hash(terms)
                && events[1].Payload is FundingCommitted { HoldCredit: false, ReservationId: null }, "Invalid withdrawal refund."); return;
        }
        Require(events.Length == 1, "Inventory stage must contain exactly one action.");
        bool valid = request.Action switch {
            "inventory.prepare" => events[0].Payload is InventoryIntentRecorded p && p.Input == JournalLedgerAdapter.Input<JournalInventoryInput>(request),
            "inventory.fund" => events[0].Payload is FundingCommitted { HoldCredit: true, ReservationId: null },
            "inventory.deliver" => events[0].Payload is HeldDelivered,
            "inventory.deposit-credit" => events[0].Payload is HeldDelivered,
            "inventory.cancel-intent" => events[0].Payload is InventoryIntentCancelled c && c.OperationId == JournalLedgerAdapter.Input<JournalInventoryStep>(request).Operation,
            "inventory.abort-proof" => events[0].Payload is EvidenceRecorded { Evidence.Outcome: OperationOutcome.NotCompleted } e && e.Evidence.Id == JournalLedgerAdapter.Input<JournalInventoryStep>(request).Operation,
            "inventory.cancel-root" => events[0].Payload is TransactionCancelled,
            _ => false };
        Require(valid, "Inventory stage payload differs from its authorized action.");
    }
    internal void Movement(JournalReadView state, JournalRequest request, MoneyMovement movement)
    {
        MoneyMovement expected;
        if (request.Action == JournalInventoryPayments.WalletCompletionAction)
            expected = JournalInventoryPayments.WalletCompletionMovement(state, JournalLedgerAdapter.Input<JournalInventoryOrder>(request),
                provider().WalletCompletionProofs(request.Id));
        else if (request.Action == "inventory.open")
        { var order = JournalLedgerAdapter.Input<JournalInventoryOrder>(request); expected = planner.WithdrawToHeld(state, order.Target, request.TransactionId, order.Currency, order.Coin!); }
        else if (request.Action == "inventory.refund")
        { string root = JournalLedgerAdapter.Input<JournalInventoryStep>(request).Operation; expected = planner.RefundWithdrawal(state, root, JournalInventoryPayments.Order(state, root)); }
        else if (request.Action == "inventory.deposit-credit") expected = planner.DepositHeld(state, request.TransactionId, JournalInventoryPayments.Order(state, request.TransactionId));
        else
        {
            var order = JournalInventoryPayments.Order(state, request.TransactionId); var step = JournalLedgerAdapter.Input<JournalInventoryStep>(request);
            Require(movement.Evidence.Length == 1 && movement.Evidence[0].Id == step.Operation && movement.Evidence[0].Outcome == OperationOutcome.Completed
                && movement.Evidence[0].Kind == (request.Action == "inventory.fund" ? EvidenceKind.InventoryFunding : EvidenceKind.InventoryDelivery), "Inventory movement lacks its exact completed receipt.");
            expected = JournalInventoryPayments.InventoryMovement(state, request.TransactionId, order, movement.Evidence[0]);
            if (order.Kind == JournalInventoryOrderKind.Deposit)
                planner.VerifyDepositDebit((provider().Find(step.Operation) ?? throw new InvalidOperationException("Missing native deposit evidence.")).Operation, order);
        }
        Require(JournalPersistence.Hash(expected) == JournalPersistence.Hash(movement), "Inventory movement differs from the verified payment plan.");
    }
}
