using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

// Inactive listed-sale adapter. ParcelService owns land; this journal owns every
// reservation, debit, held balance, seller credit and linked refund.
internal sealed partial class JournalParcelAdapter(ICoreServerAPI api, ParcelService parcels, JournalCoordinator bank, JournalLedgerPolicy policy,
    JournalParcelPolicy rules, JournalParcelDomain domain, JournalCurrencyPlanner planner, JournalInventoryProvider inventory, Action<int> capacity, Action changed)
{
    private readonly PreviewStore<JournalParcelQuote> quotes = new(q => q.Order.Expires, q => q.Id, q => q.Order.Buyer);
    private readonly HashSet<string> pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> byBuyer = new(StringComparer.Ordinal);
    private Queue<string> retry = new();
    private DateTimeOffset nextRetry;
    // Internal observability/fault boundary; never exposed as configuration.
    internal Action<string>? Stage;
    private static Caller Server => new() { Type = EnumCallerType.Console, CallerPrivileges = [Privilege.controlserver] };
    private T Run<T>(Caller caller, System.Func<T> action)
    {
        long before = bank.Read().Sequence;
        try { return policy.Run(caller, action); } finally { if (bank.Read().Sequence != before) changed(); }
    }
    private IServerPlayer Online(string uid) => api.Server.Players.FirstOrDefault(p => p.PlayerUID == uid && p.ConnectionState == EnumClientState.Playing)
        ?? throw new InvalidOperationException("The buyer must be online for carried funds.");
    internal JournalParcelQuote Preview(Caller caller, string reference, Party recipient, string? source, DateTimeOffset utc)
        => Run(caller, () => {
            Require(utc.Offset == TimeSpan.Zero, "Preview timestamps must be UTC."); var buyer = caller.Player ?? throw new InvalidOperationException("Purchase requires a player."); _ = Online(buyer.PlayerUID);
            var parcel = parcels.Find(reference);
            if (parcel.OwnerKind == "unowned") return PreviewAcquisition(caller, parcel, recipient, source, utc);
            domain.Recipient(caller, recipient); var listing = parcel.SaleOffer ?? throw new InvalidOperationException("Parcel has no active sale listing.");
            var seller = new Party(listing.SellerKind == "player" ? PartyKind.Player : PartyKind.Faction, listing.SellerUid);
            var taxes = parcels.PreviewTaxTransfer(parcel.Id, JournalParcelDomain.Kind(recipient), recipient.Id);
            var order = new JournalParcelOrder(buyer.PlayerUID, parcel.Id, listing.Id, JournalPersistence.Hash(ParcelService.Fingerprint(parcel)), recipient,
                parcels.ResolveOwnerAccess(JournalParcelDomain.Kind(recipient), recipient.Id)!, JournalPersistence.Hash(parcels.DefaultPolicyFingerprint(JournalParcelDomain.Kind(recipient), recipient.Id)),
                taxes.Stamp, bank.Read().CatalogueHash, listing.Price.CurrencyId, listing.Price.BaseUnits, source, seller, utc.AddSeconds(60));
            string id = parcels.NewAliasedId(RecordAlias.ParcelBuy); policy.AuthorizeRequest(bank.Read(), JournalParcelPayments.Opening(id, order));
            CurrencySelection? payment = null;
            if (source == null)
            {
                inventory.RequireReadyForNew(buyer);
                _ = planner.Wallet(bank.Read(), buyer, order.Currency, order.Amount, out var selection);
                payment = selection;
            }
            else _ = planner.ParcelReservation(bank.Read(), id, source, order.Currency, order.Amount);
            return RememberQuote(id, order, payment, utc, parcel.Name);
        });
    private JournalParcelQuote RememberQuote(string id, JournalParcelOrder order, CurrencySelection? payment, DateTimeOffset utc, string? parcelName)
    {
        quotes.Prune(utc);
        quotes.RemoveWhere(q => q.Order.Buyer == order.Buyer && q.Order.Land?.Kind == order.Land?.Kind);
        var quote = new JournalParcelQuote(id, order, payment, parcelName);
        quotes[id] = quote;
        return quote;
    }

    internal void ForgetPreview(string token) => quotes.Remove(token);
    internal void ForgetPreviews(string buyer) => quotes.RemoveWhere(q => q.Order.Buyer == buyer);

    internal JournalParcelResult ConfirmBuy(Caller caller, string name, string code, DateTimeOffset utc)
    {
        var quote = quotes.Find(q => q.Order.Buyer == caller.Player?.PlayerUID && q.Order.Land == null && q.Order.Expires > utc);
        string token = ParcelBuyConfirmation.Match(name, code, quote?.ParcelName, quote?.Id);
        return Confirm(caller, token, utc, order => order.Land == null);
    }

    internal JournalParcelResult? Recorded(Caller caller, string token, JournalLandKind? land)
    {
        var read = bank.Read();
        if (read.Transaction(token) is not { Terms.Origin.Service: "parcelsale" or "parcelpurchase" }
            || read.Request(token)?.Actor != caller.Player?.PlayerUID)
            return null;
        return JournalParcelPayments.Order(read, token).Land?.Kind == land ? Result(token) : null;
    }

    internal JournalParcelResult Confirm(Caller caller, string token, DateTimeOffset utc, System.Func<JournalParcelOrder, bool>? match = null)
        => Run(caller, () => {
            if (bank.Read().Transaction(token) != null)
            {
                var known = JournalParcelPayments.Order(bank.Read(), token);
                Require(caller.Player?.PlayerUID == known.Buyer && (match == null || match(known)), "Confirmation belongs to another buyer or parcel operation.");
                return Result(token);
            }
            Require(quotes.TryMatch(token, token, EconomyService.Actor(caller), utc, out var quote)
                && (match == null || match(quote.Order)), "Purchase preview is missing, expired or belongs to another buyer or parcel operation.");
            quotes.Remove(token);
            var order = quote.Order; var opening = JournalParcelPayments.Opening(token, order); policy.AuthorizeRequest(bank.Read(), opening);
            if (order.Unowned) return ConfirmAcquisition(caller, quote, opening, utc);
            CurrencyInventoryPlan? native = null; FundingReservation? reservation = null;
            if (order.Source == null)
            {
                var buyer = Online(order.Buyer); inventory.RequireReadyForNew(buyer);
                native = planner.Wallet(bank.Read(), buyer, order.Currency, order.Amount, out var payment);
                ParcelBuyConfirmation.RequireSameTender(quote.CarriedPayment, payment);
            }
            else reservation = planner.ParcelReservation(bank.Read(), token, order.Source, order.Currency, order.Amount);
            capacity(7);
            bank.Submit(opening, 0, reservation == null ? [new TransactionOpened(JournalParcelPayments.Terms(bank.Read(), order)), new ExternalPrepared(JournalParcelPayments.IdFor(token, "domain"))]
                : [new TransactionOpened(JournalParcelPayments.Terms(bank.Read(), order)), new FundingReserved(reservation), new ExternalPrepared(JournalParcelPayments.IdFor(token, "domain"))], utc);
            Track(token);
            try
            {
                if (native != null) Native(caller, token, token, JournalParcelPayments.IdFor(token, "native-funding"), native, EvidenceKind.InventoryFunding, utc);
                Stage?.Invoke("before-domain");
                var proof = domain.Apply(caller, token); Stage?.Invoke("domain-receipt"); ObserveDomain(caller, token, proof, utc);
                return Finish(caller, token, utc);
            }
            catch (Exception error) { Track(token); return Result(token, error.Message); }
        });
    private JournalRequest Step(Caller caller, string tx, string action, string operation)
        => new(JournalParcelPayments.IdFor(operation, action), tx, EconomyService.Actor(caller), action, JournalLedgerAdapter.Json(new JournalInventoryStep(operation)));
    private void Submit(JournalRequest request, DateTimeOffset utc, params JournalPayload[] events)
    {
        if (bank.Read().Request(request.Id) == null) capacity(1);
        bank.Submit(request, bank.Read().Transaction(request.TransactionId)!.Revision, events.ToImmutableArray(), utc);
    }
    private void ObserveDomain(Caller caller, string root, OperationEvidence proof, DateTimeOffset utc)
    {
        Require(proof.Outcome is OperationOutcome.Completed or OperationOutcome.NotCompleted, "Parcel operation outcome requires review.");
        Submit(Step(caller, root, "parcel.domain", root), utc, new ExternalObserved(proof));
    }
    private void Native(Caller caller, string root, string tx, string op, CurrencyInventoryPlan plan, EvidenceKind kind, DateTimeOffset utc)
    {
        var order = JournalParcelPayments.Order(bank.Read(), root); var player = Online(order.Buyer); plan.ValidateUnchanged(); capacity(2);
        var raw = JournalInventoryPayments.Intent(op, tx, EconomyService.Actor(caller), player, order.Currency, order.Amount, kind, plan);
        var intent = raw; // The shared provider/checkpoint contract owns this technical action.
        Submit(intent, utc, new InventoryIntentRecorded(JournalLedgerAdapter.Input<JournalInventoryInput>(intent))); inventory.Prepare(caller, intent, player, plan);
        try { var proof = inventory.Apply(caller, op, player); SettleNative(caller, root, tx, proof, utc); }
        catch
        {
            var proof = inventory.Observe(caller, op, player);
            if (proof.Outcome == OperationOutcome.NotCompleted) CancelNative(caller, tx, op, player, utc);
            throw;
        }
    }
    private void SettleNative(Caller caller, string root, string tx, OperationEvidence proof, DateTimeOffset utc)
    {
        var order = JournalParcelPayments.Order(bank.Read(), root); bool refund = tx != root;
        var movement = JournalParcelPayments.InventoryMovement(bank.Read(), root, order, proof, refund);
        Submit(Step(caller, tx, refund ? "parcel.refund-deliver" : "parcel.native-fund", proof.Id), utc, new FundingCommitted(movement, !refund, null));
    }
    private void CancelNative(Caller caller, string tx, string op, IServerPlayer player, DateTimeOffset utc)
    {
        capacity(2); Submit(Step(caller, tx, "parcel.cancel-intent", op), utc, new InventoryIntentCancelled(op, "Uncompleted native attempt fenced before recovery."));
        var proof = inventory.Reconcile(caller, op, player); Submit(Step(caller, tx, "parcel.abort-proof", op), utc, new EvidenceRecorded(proof));
    }
    private void RecoverNative(Caller caller, string root, string tx, DateTimeOffset utc)
    {
        var t = bank.Read().Transaction(tx)!;
        foreach (var plan in t.InventoryPlans?.Values.ToArray() ?? [])
        {
            bool done = bank.Read().Transaction(tx)!.Currencies[plan.Input.Currency].Collected == plan.Input.Amount;
            IServerPlayer player;
            try { player = Online(plan.Input.Player); }
            catch (InvalidOperationException) when (done || plan.Cancelled && t.Evidence.Any(e => e.Id == plan.Id && e.Outcome == OperationOutcome.NotCompleted)) { continue; }
            if (plan.Cancelled || done) { inventory.Reconcile(caller, plan.Id, player); continue; }
            var proof = inventory.Observe(caller, plan.Id, player);
            if (proof.Outcome == OperationOutcome.Completed) SettleNative(caller, root, tx, proof, utc);
            else if (inventory.CanCancel(plan.Id, player)) CancelNative(caller, tx, plan.Id, player, utc);
            else throw new RecoveryRequiredException("Native purchase inventory requires review.");
        }
    }
    private JournalParcelResult Finish(Caller caller, string root, DateTimeOffset utc)
    {
        var order = JournalParcelPayments.Order(bank.Read(), root); var transaction = bank.Read().Transaction(root)!;
        if (transaction.Operation?.Outcome == OperationOutcome.Completed)
        {
            if (transaction.Reservation != null)
                Submit(Step(caller, root, "parcel.collect", root), utc, new FundingCommitted(planner.CollectReservation(bank.Read(), root), true, transaction.Reservation.Id));
            Stage?.Invoke("collected");
            if (bank.Read().Transaction(root)!.Currencies[order.Currency].AvailableHeld > 0)
            {
                domain.SellerAvailable(order.Seller, acceptedOwnership: true); var ledger = bank.Read().Ledger(order.Seller);
                if (ledger == null)
                {
                    capacity(1); string id = JournalParcelPayments.IdFor(root, "register-ledger");
                    bank.Submit(new(id, id, EconomyService.Actor(caller), "parcel.register-ledger", JournalLedgerAdapter.Json(new JournalParcelLink(root))), 0,
                        [new TransactionOpened(JournalParcelPolicy.RegistrationTerms(order, root, JournalParcelPolicy.SellerLedger(bank.Read(), order.Seller))), new LedgerRegistered(new(JournalParcelPolicy.SellerLedger(bank.Read(), order.Seller), order.Seller, 0, false, false))], utc);
                    ledger = bank.Read().Ledger(order.Seller)!;
                }
                Submit(Step(caller, root, "parcel.deliver", root), utc, new HeldDelivered(planner.ParcelDelivery(bank.Read(), root, ledger.Id, order.Currency, order.Amount)));
            }
        }
        else if (transaction.Operation?.Outcome == OperationOutcome.NotCompleted)
        {
            if (transaction.Currencies[order.Currency].Collected == 0 && !transaction.Cancelled)
            {
                var request = Step(caller, root, "parcel.cancel", root);
                if (transaction.Reservation == null) Submit(request, utc, new TransactionCancelled("Ownership did not commit."));
                else Submit(request, utc, new ReservationReleased(transaction.Reservation.Id, "Ownership did not commit."), new TransactionCancelled("Ownership did not commit."));
            }
            else if (transaction.Currencies[order.Currency].Refunded == 0) Refund(caller, root, utc);
        }
        Track(root); return Result(root);
    }
    private void Refund(Caller caller, string root, DateTimeOffset utc)
    {
        var order = JournalParcelPayments.Order(bank.Read(), root); var buyer = Online(order.Buyer); string refund = JournalParcelPayments.IdFor(root, "refund");
        if (bank.Read().Transaction(refund) == null)
        {
            inventory.RequireReadyForNew(buyer); _ = planner.InventoryCredit(bank.Read(), buyer, order.Currency, order.Amount); capacity(3);
            bank.Submit(new(refund, refund, EconomyService.Actor(caller), "parcel.refund-open", JournalLedgerAdapter.Json(new JournalParcelLink(root))), 0,
                [new TransactionOpened(JournalParcelPayments.RefundTerms(bank.Read(), root))], utc);
        }
        RecoverNative(caller, root, refund, utc);
        if (bank.Read().Transaction(refund)!.Currencies[order.Currency].Collected == order.Amount) return;
        inventory.RequireReadyForNew(buyer); var plan = planner.InventoryCredit(bank.Read(), buyer, order.Currency, order.Amount);
        Native(caller, root, refund, Guid.NewGuid().ToString("N"), plan, EvidenceKind.InventoryDelivery, utc);
    }
    internal JournalParcelResult Resume(Caller caller, string root, DateTimeOffset utc)
        => Run(caller, () => Recover(caller, root, utc));
    private JournalParcelResult Recover(Caller caller, string root, DateTimeOffset utc)
    {
        var order = JournalParcelPayments.Order(bank.Read(), root); JournalParcelPolicy.Participant(caller, order);
        if (order.Unowned) return RecoverAcquisition(caller, root, utc);
        try
        {
            RecoverNative(caller, root, root, utc);
            var transaction = bank.Read().Transaction(root)!;
            if (transaction.Operation?.Outcome == OperationOutcome.Prepared)
            {
                var proof = domain.Observe(root, cancelMissing: true); Stage?.Invoke("domain-receipt"); ObserveDomain(caller, root, proof, utc);
            }
            string refund = JournalParcelPayments.IdFor(root, "refund"); if (bank.Read().Transaction(refund) != null) RecoverNative(caller, root, refund, utc);
            return Finish(caller, root, utc);
        }
        catch (Exception error) { Track(root); return Result(root, error.Message); }
    }
    private JournalParcelResult Result(string root, string? detail = null)
    {
        var t = bank.Read().Transaction(root)!; var order = JournalParcelPayments.Order(bank.Read(), root);
        if (order.Unowned) return AcquisitionResult(t, detail);
        var p = t.Currencies[order.Currency];
        return new(root, t.NeedsReview ? JournalParcelStatus.Review : t.Cancelled ? JournalParcelStatus.Cancelled : p.Refunded == order.Amount ? JournalParcelStatus.Refunded
            : p.Delivered == order.Amount ? JournalParcelStatus.Completed : t.Reservation != null ? JournalParcelStatus.Reserved : p.Collected == order.Amount ? JournalParcelStatus.Held : JournalParcelStatus.Review, detail);
    }
    private void Track(string root)
    {
        var order = JournalParcelPayments.Order(bank.Read(), root);
        if (!byBuyer.TryGetValue(order.Buyer, out var ids)) byBuyer[order.Buyer] = ids = new(StringComparer.Ordinal); ids.Add(root);
        if (Result(root).Status is JournalParcelStatus.Completed or JournalParcelStatus.Cancelled or JournalParcelStatus.Refunded) pending.Remove(root); else pending.Add(root);
    }
    internal void Load()
    {
        domain.ValidateOpening();
        foreach (var transaction in bank.Snapshot().Transactions.Where(t => t.Terms.Origin.Service is "parcelsale" or "parcelrefund" or "parcelpurchase"))
        {
            string root = transaction.Terms.Kind == JournalTransactionKind.Refund ? transaction.Terms.OriginalTransactionId! : transaction.Id;
            var order = JournalParcelPayments.Order(bank.Read(), root);
            var expected = order.Unowned ? JournalParcelPayments.AcquisitionTerms(bank.Read(), root, order)
                : transaction.Id == root ? JournalParcelPayments.Terms(bank.Read(), order) : JournalParcelPayments.RefundTerms(bank.Read(), root);
            Require(JournalPersistence.Hash(expected) == JournalPersistence.Hash(transaction.Terms), "Purchase/refund context differs from accepted terms.");
            foreach (var plan in transaction.InventoryPlans?.Values.ToArray() ?? [])
            {
                var record = inventory.Find(plan.Id) ?? throw new RecoveryRequiredException("Missing purchase inventory evidence.");
                Require(record.Operation.Request.TransactionId == transaction.Id && record.Operation.Input == plan.Input && record.Operation.Request.Actor == plan.Actor, "Purchase inventory evidence differs from its intent.");
            }
            foreach (var evidence in transaction.Evidence) rules.Verify(evidence); Track(root);
        }
    }
    internal void RecoverPlayer(IServerPlayer player, DateTimeOffset utc)
    { foreach (var root in byBuyer.GetValueOrDefault(player.PlayerUID)?.ToArray() ?? []) Run(Server, () => Recover(Server, root, utc)); }
    internal void Pulse(DateTimeOffset utc)
    {
        if (retry.Count == 0) { if (utc < nextRetry) return; retry = new(pending); nextRetry = utc.AddMinutes(1); }
        if (retry.TryDequeue(out string? root)) Run(Server, () => Recover(Server, root, utc));
    }

    internal string[] TakePending(int maximum)
    {
        if (retry.Count == 0) retry = new(pending);
        var roots = new List<string>();
        while (roots.Count < maximum && retry.TryDequeue(out string? root))
            if (pending.Contains(root)) roots.Add(root);
        return roots.ToArray();
    }
}
