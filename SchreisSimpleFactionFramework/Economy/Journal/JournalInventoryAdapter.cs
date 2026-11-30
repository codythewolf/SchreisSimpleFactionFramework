using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

// Inactive orchestration: every balance movement is submitted to the one journal.
internal sealed class JournalInventoryAdapter(JournalCoordinator bank, JournalLedgerPolicy policy, JournalCurrencyPlanner planner,
    JournalInventoryProvider provider, JournalInventoryPaymentPolicy rules, Action<int> capacity, Action changed)
{
    private readonly Dictionary<string, HashSet<string>> byPlayer = new(StringComparer.Ordinal);
    private readonly HashSet<string> pending = new(StringComparer.Ordinal);
    private Queue<string> retry = new();
    private DateTimeOffset nextRetry;
    private static Caller Server => new() { Type = EnumCallerType.Console, CallerPrivileges = [Privilege.controlserver] };
    private void Track(string id)
    {
        var order = JournalInventoryPayments.Order(bank.Read(), id);
        foreach (string uid in order.Kind == JournalInventoryOrderKind.Wallet ? new[] { order.Player, order.Target } : new[] { order.Player })
        { if (!byPlayer.TryGetValue(uid, out var ids)) byPlayer[uid] = ids = new(StringComparer.Ordinal); ids.Add(id); }
        var result = Result(id); if (result.Status is JournalInventoryPaymentStatus.Completed or JournalInventoryPaymentStatus.Cancelled) pending.Remove(id); else pending.Add(id);
    }
    internal void Load()
    {
        var snapshot = bank.Snapshot();
        foreach (var transaction in snapshot.Transactions.Where(t => t.Terms.Origin.Service == "inventory" && t.Terms.Kind != JournalTransactionKind.Refund))
        {
            var order = JournalInventoryPayments.Order(bank.Read(), transaction.Id);
            Require(JournalPersistence.Hash(transaction.Terms) == JournalPersistence.Hash(rules.Terms(bank.Read(), transaction.Id, order)), "Inventory root terms are inconsistent.");
            if (transaction.InventoryPlans != null) foreach (var plan in transaction.InventoryPlans.Values)
            {
                var record = provider.Find(plan.Id) ?? throw new InvalidOperationException("Required inventory provider evidence is missing.");
                Require(record.Operation.Request.TransactionId == transaction.Id && record.Operation.Input == plan.Input && record.Operation.Request.Actor == plan.Actor, "Inventory intent and provider evidence disagree.");
            }
            foreach (var evidence in transaction.Evidence) provider.VerifyEvidence(evidence);
            Track(transaction.Id);
        }
        provider.LoadCrashRecovery();
    }
    private T Run<T>(Caller caller, System.Func<T> action)
    {
        long before = bank.Read().Sequence;
        try { return policy.Run(caller, action); } finally { if (bank.Read().Sequence != before) changed(); }
    }
    private JournalInventoryPaymentResult Result(string id, string? detail = null)
    {
        var t = bank.Read().Transaction(id)!; var order = JournalInventoryPayments.Order(bank.Read(), id); var progress = t.Currencies[order.Currency];
        return new(id, t.NeedsReview ? JournalInventoryPaymentStatus.Review : t.Cancelled || progress.Refunded == order.Amount ? JournalInventoryPaymentStatus.Cancelled
            : progress.Delivered == order.Amount ? JournalInventoryPaymentStatus.Completed : progress.Collected == order.Amount ? JournalInventoryPaymentStatus.Held : JournalInventoryPaymentStatus.Review, detail);
    }
    private static string Player(Caller caller) => caller.Player?.PlayerUID ?? throw new InvalidOperationException("This operation requires a player.");
    internal (CurrencySelection Selection, string Catalogue) PreviewPay(Caller caller, string recipient, string currency, long amount)
    {
        string uid = Player(caller);
        Require(uid != recipient, "Source and recipient must differ.");
        var payer = rules.Online(uid);
        var payee = rules.Online(recipient);
        provider.RequireReadyForNew(payer);
        provider.RequireReadyForNew(payee);
        var read = bank.Read();
        _ = planner.Wallet(read, payer, currency, amount, out var selection);
        _ = planner.InventoryCredit(read, payee, currency, amount);
        return (selection, read.CatalogueHash);
    }

    internal JournalInventoryPaymentResult? RecordedWalletPayment(Caller caller, string id)
    {
        string uid = Player(caller);
        var read = bank.Read();
        return read.Transaction(id) is { Terms.Kind: JournalTransactionKind.Transfer } transaction
            && transaction.Terms.Origin == new FeatureReference("inventory", id)
            && transaction.Terms.Payer == new Party(PartyKind.Player, uid)
            && transaction.Terms.ContextJson != null
            && JournalInventoryPayments.Order(read, id).Kind == JournalInventoryOrderKind.Wallet
                ? Result(id, transaction.CancellationReason)
                : provider.HasWalletRecovery(id, uid) ? new(id, JournalInventoryPaymentStatus.Review, "Waiting for recovery of the interrupted payment.") : null;
    }

    internal void ValidateDeposit(Caller caller, string id, string currency, long? quantity)
        => _ = planner.CaptureDeposit(bank.Read(), id, rules.Online(Player(caller)), currency, quantity, cursor: false);

    internal JournalInventoryPaymentResult Pay(Caller caller, string id, string recipient, string currency, long amount, DateTimeOffset utc)
        => Open(caller, id, JournalInventoryOrderKind.Wallet, recipient, currency, amount, null, 0, utc);
    internal JournalInventoryPaymentResult Withdraw(Caller caller, string id, string ledger, string currency, string group, long quantity, DateTimeOffset utc)
        => Open(caller, id, JournalInventoryOrderKind.Withdrawal, ledger, currency, 0, group, quantity, utc);
    internal JournalInventoryPaymentResult Deposit(Caller caller, string id, string ledger, string currency, long? quantity, DateTimeOffset utc)
        => Open(caller, id, JournalInventoryOrderKind.Deposit, ledger, currency, 0, null, 0, utc, requested: quantity);
    internal JournalInventoryPaymentResult CofferDeposit(Caller caller, string id, string ledger, string currency, long quantity, string coffer, DateTimeOffset utc)
        => Open(caller, id, JournalInventoryOrderKind.Deposit, ledger, currency, 0, null, 0, utc, true, quantity, coffer);
    internal JournalInventoryPaymentResult CofferWithdraw(Caller caller, string id, string ledger, string currency, string group, long quantity, bool cursor, string coffer, DateTimeOffset utc)
        => Open(caller, id, JournalInventoryOrderKind.Withdrawal, ledger, currency, 0, group, quantity, utc, cursor, coffer: coffer);
    private JournalInventoryPaymentResult Open(Caller caller, string id, JournalInventoryOrderKind kind, string target, string currency, long amount, string? group, long quantity, DateTimeOffset utc,
        bool cursor = false, long? requested = null, string? coffer = null)
        => Run(caller, () => {
            Id(id); string uid = Player(caller);
            if (bank.Read().Transaction(id) != null)
            {
                var existing = JournalInventoryPayments.Order(bank.Read(), id);
                Require(existing.Kind == kind && existing.Player == uid && existing.Target == target && existing.Currency == currency
                    && existing.Cursor == cursor && existing.CofferId == coffer
                    && (kind == JournalInventoryOrderKind.Wallet ? existing.Amount == amount : kind == JournalInventoryOrderKind.Deposit ? existing.QuantityArgument == requested
                        : existing.Coin?.Id == group && existing.Coin!.Quantity == quantity), "Inventory request ID belongs to different business input.");
                return Result(id); // A duplicate never replays a native operation.
            }
            CoinState? coin = null;
            if (kind == JournalInventoryOrderKind.Withdrawal)
            {
                Amount(quantity); var stored = bank.Read().Account(target, currency)?.Coins.GetValueOrDefault(group!) ?? throw new InvalidOperationException("Unknown withdrawal group.");
                coin = stored with { Quantity = quantity }; amount = checked(quantity * coin.UnitValue);
            }
            if (kind == JournalInventoryOrderKind.Deposit)
            { coin = planner.CaptureDeposit(bank.Read(), id, rules.Online(uid), currency, requested, cursor); amount = checked(coin.Quantity * coin.UnitValue); }
            var order = new JournalInventoryOrder(kind, uid, target, currency, amount, coin) { Cursor = cursor, QuantityArgument = requested, CofferId = coffer }; var request = JournalInventoryPayments.RootRequest(id, order);
            policy.AuthorizeRequest(bank.Read(), request); var payer = rules.Online(uid);
            CurrencyInventoryPlan? debit = null, credit = null;
            try
            {
                if (kind is JournalInventoryOrderKind.Wallet or JournalInventoryOrderKind.Deposit) provider.RequireReadyForNew(payer);
                provider.RequireReadyForNew(rules.Online(kind == JournalInventoryOrderKind.Wallet ? target : uid));
                if (kind == JournalInventoryOrderKind.Wallet) debit = planner.Wallet(bank.Read(), payer, currency, amount);
                if (kind == JournalInventoryOrderKind.Deposit) debit = planner.Deposit(bank.Read(), payer, order);
                else credit = planner.InventoryCredit(bank.Read(), rules.Online(kind == JournalInventoryOrderKind.Wallet ? target : uid), currency, amount, coin, cursor);
            }
            catch (Exception error) when (error is InvalidOperationException or System.IO.InvalidDataException)
            {
                capacity(1); bank.Submit(request, 0, [new TransactionOpened(rules.Terms(bank.Read(), id, order)), new AttemptRejected("preparation", error.Message), new TransactionCancelled(error.Message)], utc);
                Track(id); return Result(id, error.Message);
            }
            capacity(kind == JournalInventoryOrderKind.Wallet ? 5 : kind == JournalInventoryOrderKind.Deposit ? 4 : 3);
            var opening = new TransactionOpened(rules.Terms(bank.Read(), id, order));
            bank.Submit(request, 0, kind != JournalInventoryOrderKind.Withdrawal ? [opening]
                : [opening, new FundingCommitted(planner.WithdrawToHeld(bank.Read(), target, id, currency, coin!), true, null)], utc);
            Track(id);
            try
            {
                if (kind == JournalInventoryOrderKind.Wallet)
                    provider.PrepareWallet(request, payer, debit!, rules.Online(target), credit!);
                if (debit != null)
                {
                    string op = JournalInventoryPayments.IdFor(id, "funding");
                    Native(caller, id, op, payer, debit, EvidenceKind.InventoryFunding, utc);
                }
                return Deliver(caller, id, JournalInventoryPayments.IdFor(id, "delivery"), credit!, utc);
            }
            catch (Exception error)
            {
                var t = bank.Read().Transaction(id)!;
                if (t.Currencies[currency].Collected == 0 && t.InventoryPlans?.Values.All(p => p.Cancelled) == true)
                    Submit(Step(caller, id, "inventory.cancel-root", id), new TransactionCancelled("Native funding was restored."), utc);
                Track(id); return Result(id, error.Message);
            }
        });
    private JournalRequest Step(Caller caller, string id, string action, string operation, string? requestId = null)
        => new(requestId ?? JournalInventoryPayments.IdFor(operation, action), id, EconomyService.Actor(caller), action, JournalLedgerAdapter.Json(new JournalInventoryStep(operation)));
    private void Submit(JournalRequest request, JournalPayload payload, DateTimeOffset utc)
    {
        if (bank.Read().Request(request.Id) == null) capacity(1);
        bank.Submit(request, bank.Read().Transaction(request.TransactionId)!.Revision, [payload], utc);
    }
    private void Native(Caller caller, string root, string operation, IServerPlayer player, CurrencyInventoryPlan plan, EvidenceKind kind, DateTimeOffset utc)
    {
        var order = JournalInventoryPayments.Order(bank.Read(), root); plan.ValidateUnchanged();
        capacity(2); // Intent and settlement must fit before a native mutation.
        var intent = JournalInventoryPayments.Intent(operation, root, EconomyService.Actor(caller), player, order.Currency, order.Amount, kind, plan);
        Submit(intent, new InventoryIntentRecorded(JournalLedgerAdapter.Input<JournalInventoryInput>(intent)), utc);
        provider.Prepare(caller, intent, player, plan);
        try { var proof = provider.Apply(caller, operation, player); Settle(caller, root, proof, utc); }
        catch
        {
            var proof = provider.Observe(caller, operation, player);
            if (proof.Outcome == OperationOutcome.NotCompleted) CancelIntent(caller, root, operation, player, utc);
            throw;
        }
    }
    private void Settle(Caller caller, string root, OperationEvidence proof, DateTimeOffset utc)
    {
        var order = JournalInventoryPayments.Order(bank.Read(), root);
        var movement = JournalInventoryPayments.InventoryMovement(bank.Read(), root, order, proof);
        Submit(Step(caller, root, proof.Kind == EvidenceKind.InventoryFunding ? "inventory.fund" : "inventory.deliver", proof.Id),
            proof.Kind == EvidenceKind.InventoryFunding ? new FundingCommitted(movement, true, null) : new HeldDelivered(movement), utc);
    }
    private void CancelIntent(Caller caller, string root, string operation, IServerPlayer player, DateTimeOffset utc)
    {
        capacity(2);
        Submit(Step(caller, root, "inventory.cancel-intent", operation), new InventoryIntentCancelled(operation, "Unsettled native attempt cancelled before retry."), utc);
        var proof = provider.Reconcile(caller, operation, player);
        Submit(Step(caller, root, "inventory.abort-proof", operation), new EvidenceRecorded(proof), utc);
    }
    private JournalInventoryPaymentResult Deliver(Caller caller, string root, string operation, CurrencyInventoryPlan? plan, DateTimeOffset utc)
    {
        var order = JournalInventoryPayments.Order(bank.Read(), root);
        if (order.Kind == JournalInventoryOrderKind.Deposit)
        {
            Submit(Step(caller, root, "inventory.deposit-credit", root), new HeldDelivered(planner.DepositHeld(bank.Read(), root, order)), utc);
            Track(root); return Result(root);
        }
        var player = rules.Online(order.Kind == JournalInventoryOrderKind.Wallet ? order.Target : order.Player);
        provider.RequireReadyForNew(player);
        plan ??= planner.InventoryCredit(bank.Read(), player, order.Currency, order.Amount, order.Coin, order.Cursor);
        Native(caller, root, operation, player, plan, EvidenceKind.InventoryDelivery, utc); Track(root); return Result(root);
    }
    internal JournalInventoryPaymentResult RetryDelivery(Caller caller, string root, DateTimeOffset utc)
        => Run(caller, () => Resume(caller, root, utc));
    private JournalInventoryPaymentResult Resume(Caller caller, string root, DateTimeOffset utc)
    {
        var order = JournalInventoryPayments.Order(bank.Read(), root); rules.AuthorizeResume(caller, order);
        try
        {
            var transaction = bank.Read().Transaction(root)!;
            foreach (var intent in transaction.InventoryPlans?.Values.ToArray() ?? [])
            {
                IServerPlayer player;
                try { player = rules.Online(intent.Input.Player); } catch (InvalidOperationException) { continue; }
                if (intent.Cancelled) { provider.Reconcile(caller, intent.Id, player); continue; }
                var progress = bank.Read().Transaction(root)!.Currencies[order.Currency];
                bool done = intent.Input.Kind == EvidenceKind.InventoryFunding ? progress.Collected == order.Amount : progress.Delivered == order.Amount;
                if (done)
                {
                    if (caller.HasPrivilege(Privilege.controlserver) || caller.Player?.PlayerUID == intent.Input.Player) provider.Reconcile(caller, intent.Id, player);
                    continue;
                }
                var observation = provider.Observe(caller, intent.Id, player);
                if (observation.Outcome == OperationOutcome.Completed) Settle(caller, root, observation, utc);
                else if (provider.CanCancel(intent.Id, player)) CancelIntent(caller, root, intent.Id, player, utc);
                else return new(root, JournalInventoryPaymentStatus.Review, "Native inventory evidence requires review.");
            }
            var status = Result(root);
            if (status.Status is JournalInventoryPaymentStatus.Completed or JournalInventoryPaymentStatus.Cancelled) { Track(root); return status; }
            transaction = bank.Read().Transaction(root)!;
            if (transaction.Currencies[order.Currency].Collected == 0)
            {
                if (transaction.InventoryPlans?.Values.Any(p => !p.Cancelled) == true) return status;
                Submit(Step(caller, root, "inventory.cancel-root", root), new TransactionCancelled("Unfunded native request closed after recovery."), utc);
                Track(root); return Result(root);
            }
            return Deliver(caller, root, Guid.NewGuid().ToString("N"), null, utc);
        }
        catch (Exception error) { Track(root); return Result(root, error.Message); }
    }
    internal JournalInventoryPaymentResult RefundWithdrawal(Caller caller, string root, DateTimeOffset utc)
        => Run(caller, () => {
            var order = JournalInventoryPayments.Order(bank.Read(), root); rules.AuthorizeResume(caller, order);
            if (Result(root).Status == JournalInventoryPaymentStatus.Cancelled) return Result(root);
            foreach (var intent in bank.Read().Transaction(root)!.InventoryPlans?.Values.Where(p => !p.Cancelled).ToArray() ?? [])
                CancelIntent(caller, root, intent.Id, rules.Online(intent.Input.Player), utc);
            string id = JournalInventoryPayments.IdFor(root, "refund"); capacity(1);
            var original = bank.Read().Transaction(root)!;
            var terms = new TransactionTerms(JournalTransactionKind.Refund, new("inventory", root), original.Terms.Payee, original.Terms.Payer, original.Terms.Amounts, root, RefundSource.HeldFunds);
            bank.Submit(new(id, id, EconomyService.Actor(caller), "inventory.refund", JournalLedgerAdapter.Json(new JournalInventoryStep(root))), 0,
                [new TransactionOpened(terms), new FundingCommitted(planner.RefundWithdrawal(bank.Read(), root, order), false, null)], utc);
            Track(root); return Result(root);
        });
    internal void RecoverPlayer(IServerPlayer player, DateTimeOffset utc)
    {
        foreach (string root in byPlayer.GetValueOrDefault(player.PlayerUID)?.ToArray() ?? [])
            Run(Server, () => Resume(Server, root, utc));
    }
    internal void Pulse(DateTimeOffset utc)
    {
        provider.SettleWalletCompletions((id, order) => Run(Server, () =>
        {
            capacity(1);
            var state = bank.Read();
            var movement = JournalInventoryPayments.WalletCompletionMovement(state, order, provider.WalletCompletionProofs(id));
            bank.Submit(JournalInventoryPayments.WalletCompletionRequest(id, order), 0,
                [new TransactionOpened(rules.Terms(state, id, order)), new FundingCommitted(movement, false, null)], utc);
            Track(id);
            return true;
        }));
        provider.SettleWalletRecoveries((id, order) => Run(Server, () =>
        {
            capacity(1);
            bank.Submit(JournalInventoryPayments.WalletRollbackRequest(id, order), 0,
                [new TransactionOpened(rules.Terms(bank.Read(), id, order)), new TransactionCancelled(provider.WalletCancellationReason(id))], utc);
            Track(id);
            return true;
        }));
        if (retry.Count == 0)
        { if (utc < nextRetry) return; retry = new(pending); nextRetry = utc.AddMinutes(1); }
        if (retry.TryDequeue(out string? root)) Run(Server, () => Resume(Server, root, utc));
    }
}
