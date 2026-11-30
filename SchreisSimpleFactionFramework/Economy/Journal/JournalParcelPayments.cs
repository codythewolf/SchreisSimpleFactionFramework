using System;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using static FactionFramework.EconomyJournal.JournalValidation;

namespace FactionFramework.EconomyJournal;

internal sealed record JournalParcelOrder(string Buyer, string Parcel, string Listing, string Snapshot, Party Recipient,
    string Access, string Policy, string Taxes, string Catalogue, string Currency, long Amount, string? Source, Party Seller, DateTimeOffset Expires)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<JournalItemRequirement>? Requirements { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableSortedDictionary<string, long>? InventoryAmounts { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public JournalLandOrder? Land { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] internal bool Unowned => Requirements != null;
}
internal sealed record JournalParcelLink(string Root);
internal sealed record JournalParcelQuote(string Id, JournalParcelOrder Order, CurrencySelection? CarriedPayment = null);
internal enum JournalParcelStatus { Completed, Reserved, Held, Refunded, Cancelled, Review }
internal sealed record JournalParcelResult(string Id, JournalParcelStatus Status, string? Detail = null);

internal static class JournalParcelPayments
{
    internal static string IdFor(string root, string purpose) => JournalInventoryPayments.IdFor(root, "parcel-" + purpose);
    internal static JournalRequest Opening(string id, JournalParcelOrder order) => new(id, id, order.Buyer, "parcel.open", JournalLedgerAdapter.Json(order));
    internal static JournalParcelOrder Order(JournalReadView read, string id)
    {
        var transaction = read.Transaction(id) ?? throw new InvalidOperationException("Unknown parcel payment.");
        Require(transaction.Terms.Kind == JournalTransactionKind.ConditionalPayment && transaction.Terms.Origin.Service is "parcelsale" or "parcelpurchase"
            && transaction.Terms.ContextJson != null, "Not a parcel purchase.");
        var order = JsonSerializer.Deserialize<JournalParcelOrder>(transaction.Terms.ContextJson, JournalLedgerAdapter.InputOptions) ?? throw new InvalidOperationException("Missing parcel purchase context.");
        JournalRequests.Match(Opening(id, order), read.Request(id)!); return order;
    }
    internal static TransactionTerms Terms(JournalReadView read, JournalParcelOrder order)
        => new(JournalTransactionKind.ConditionalPayment, new(order.Unowned ? "parcelpurchase" : "parcelsale", order.Parcel),
            order.Source == null ? new(PartyKind.Player, order.Buyer) : (read.Ledger(order.Source) ?? throw new InvalidOperationException("Missing purchase source.")).Owner,
            order.Seller, Amounts(order), null, null) { ContextJson = JournalLedgerAdapter.Json(order) };
    private static ImmutableSortedDictionary<string, long> Amounts(JournalParcelOrder order)
        => order.Amount == 0 ? ImmutableSortedDictionary<string, long>.Empty.WithComparers(StringComparer.Ordinal)
            : ImmutableSortedDictionary<string, long>.Empty.WithComparers(StringComparer.Ordinal).Add(order.Currency, order.Amount);
    internal static TransactionTerms AcquisitionTerms(JournalReadView read, string root, JournalParcelOrder order)
    {
        var parts = ImmutableArray.CreateBuilder<ConditionalDebit>();
        if (order.InventoryAmounts!.Count > 0 || order.Requirements!.Value.Any(r => r.Consume))
            parts.Add(new(IdFor(root, "inventory-debit"), new(EndpointKind.Inventory, order.Buyer), new(PartyKind.Player, order.Buyer), order.InventoryAmounts));
        if (order.Source is { } ledger)
            parts.Add(new(IdFor(root, "ledger-debit"), new(EndpointKind.Ledger, ledger), read.Ledger(ledger)!.Owner, Amounts(order)));
        var amounts = ImmutableSortedDictionary.CreateBuilder<string, long>(StringComparer.Ordinal);
        foreach (var pair in parts.SelectMany(p => p.Amounts)) amounts[pair.Key] = checked(amounts.GetValueOrDefault(pair.Key) + pair.Value);
        return Terms(read, order) with { Amounts = amounts.ToImmutable(), Debits = parts.ToImmutable() };
    }
    internal static TransactionTerms RefundTerms(JournalReadView read, string root)
    {
        var original = read.Transaction(root)!; var order = Order(read, root);
        return new(JournalTransactionKind.Refund, new("parcelrefund", root), original.Terms.Payee, new(PartyKind.Player, order.Buyer), original.Terms.Amounts, root, RefundSource.HeldFunds)
            { ContextJson = JournalLedgerAdapter.Json(new JournalParcelLink(root)) };
    }
    internal static MoneyMovement InventoryMovement(JournalReadView read, string root, JournalParcelOrder order, OperationEvidence proof, bool refund)
        => new([new(new(refund ? EndpointKind.Held : EndpointKind.Inventory, refund ? root : order.Buyer), order.Currency, -order.Amount),
            new(new(refund ? EndpointKind.Inventory : EndpointKind.Held, refund ? order.Buyer : root), order.Currency, order.Amount)], [], [proof], [], read.CatalogueHash);
}

internal sealed partial class JournalParcelDomain(ICoreServerAPI api, ParcelService parcels, System.Func<JournalReadView> read,
    System.Func<string, FactionRecord?> factions, System.Func<JournalLandKind, ParcelWildernessConfig>? landPolicy = null)
{
    internal void Recipient(Caller caller, Party recipient, bool unowned = false)
    {
        Party(recipient); string uid = caller.Player?.PlayerUID ?? throw new UnauthorizedAccessException("Purchase requires a player.");
        if (recipient.Kind == PartyKind.Player) Require(recipient.Id == uid, "Buy personal land for yourself.");
        else
        {
            Require(recipient.Kind == PartyKind.Faction, "Invalid land recipient.");
            var faction = factions(recipient.Id) ?? throw new InvalidOperationException("Unknown faction."); FactionAuthorization.RequireAvailable(faction);
            Require(faction.LeaderUid == uid || unowned && caller.HasPrivilege(Privilege.controlserver),
                "Purchasing for a faction requires its current Leader or administrator authority where allowed.");
        }
    }
    internal void SellerAvailable(Party seller, bool acceptedOwnership = false)
    {
        // After ownership is proven, the accepted creditor UID is sufficient to
        // create its ledger. Offline player-data caches need not contain it.
        // This does not create a native player or reopen a closed ledger.
        if (seller.Kind == PartyKind.Player) Require(acceptedOwnership || api.PlayerData.GetPlayerDataByUid(seller.Id) != null, "Seller player record is unavailable.");
        else
        {
            Require(seller.Kind == PartyKind.Faction, "Invalid parcel seller.");
            FactionAuthorization.RequireAvailable(factions(seller.Id) ?? throw new InvalidOperationException("Seller faction is unavailable."));
        }
    }
    internal string ValidateLive(Caller caller, JournalParcelOrder order)
    {
        Require(caller.Player?.PlayerUID == order.Buyer && order.Expires >= DateTimeOffset.UtcNow, "Sale preview expired or belongs to another buyer.");
        if (order.Land != null) return ValidateLand(caller, order).Snapshot;
        Recipient(caller, order.Recipient, order.Unowned); parcels.EnsurePurchaseReady();
        var parcel = parcels.Find(order.Parcel);
        string snapshot = ParcelService.Fingerprint(parcel);
        Require(!parcel.IsDraft && JournalPersistence.Hash(snapshot) == order.Snapshot, "Parcel changed after preview.");
        if (order.Unowned)
        {
            var offer = parcel.PurchaseOffer;
            Require(parcel.OwnerKind == "unowned" && order.Listing == parcel.Id && offer is { Enabled: true, PriceConfigured: true }
                && (offer.Cost?.CurrencyId ?? "") == order.Currency && (offer.Cost?.BaseUnits ?? 0) == order.Amount
                && order.Seller == new Party(PartyKind.System, "fee")
                && offer.Requirements.Select(r => new JournalItemRequirement(r.ItemCode, r.Quantity, r.Consume)).SequenceEqual(order.Requirements!.Value),
                "Unowned parcel offer changed after preview.");
        }
        else
        {
            SellerAvailable(order.Seller);
            var listing = parcel.SaleOffer ?? throw new InvalidOperationException("Sale listing is no longer active.");
            Require(listing.Id == order.Listing && listing.Price.CurrencyId == order.Currency && listing.Price.BaseUnits == order.Amount
                && listing.SellerKind == Kind(order.Seller) && listing.SellerUid == order.Seller.Id
                && !(order.Seller.Kind == PartyKind.Player && order.Seller.Id == order.Buyer), "Parcel listing or ownership changed after preview.");
        }
        Require(parcels.ResolveOwnerAccess(Kind(order.Recipient), order.Recipient.Id) == order.Access
            && JournalPersistence.Hash(parcels.DefaultPolicyFingerprint(Kind(order.Recipient), order.Recipient.Id)) == order.Policy, "Recipient leadership or policy changed.");
        Require(!parcels.ProtectionStatus(order.Parcel).StartsWith("blocked:", StringComparison.Ordinal), "Native parcel protection requires review.");
        parcels.RequireTaxTransferDisclosure(order.Parcel, Kind(order.Recipient), order.Recipient.Id, order.Taxes);
        Require(read().CatalogueHash == order.Catalogue, "Accepted currency catalogue changed after preview.");
        return snapshot;
    }
    internal static string Kind(Party party) => party.Kind == PartyKind.Player ? "player" : "faction";
    private ParcelJournalReceipt Prepare(string root)
    {
        var order = JournalParcelPayments.Order(read(), root); var transaction = read().Transaction(root)!;
        Require(transaction.Operation?.Id == JournalParcelPayments.IdFor(root, "domain"), "Parcel action has no accepted journal intent.");
        return parcels.PrepareJournalTransfer(root, read().WorldId, JournalPersistence.Hash(order));
    }
    internal OperationEvidence Observe(string root, bool cancelMissing = false)
    {
        var receipt = Prepare(root);
        if (receipt.Outcome == OperationOutcome.Prepared && cancelMissing)
            receipt = parcels.CancelJournalTransfer(root, receipt.World, receipt.OrderHash, "No committed ownership receipt; the prepared operation was fenced against later execution.");
        return Proof(root, receipt);
    }
    internal OperationEvidence Apply(Caller caller, string root)
    {
        var receipt = Prepare(root); if (receipt.Outcome != OperationOutcome.Prepared) return Proof(root, receipt);
        var order = JournalParcelPayments.Order(read(), root); var transaction = read().Transaction(root)!;
        bool protectedFunding = order.Unowned
            ? (JournalConditionalDebits.Inventory(transaction.Terms) is not { } inventory || JournalConditionalDebits.Posted(transaction, inventory))
                && (order.Source == null || transaction.Reservation != null)
            : order.Source == null ? transaction.Currencies[order.Currency].Collected == order.Amount : transaction.Reservation != null;
        Require(transaction.Operation?.Outcome == OperationOutcome.Prepared && protectedFunding, "Purchase funding is not protected.");
        try
        {
            string snapshot = ValidateLive(caller, order);
            if (order.Unowned)
            {
                var player = caller.Player!;
                var kept = new CurrencyInventoryPlan(api.World);
                kept.Include(player);
                foreach (var item in order.Requirements!.Value.Where(r => !r.Consume))
                    kept.Reserve(player, stack => stack.Item?.Code.ToString() == item.Code, item.Quantity);
                kept.ValidateUnchanged();
            }
            var result = order.Land == null
                ? parcels.TransferOwnership(order.Parcel, snapshot, Kind(order.Recipient), order.Recipient.Id, order.Access, order.Buyer, order.Taxes, root, journalReceipt: receipt)
                : CommitLand(caller, root, order, receipt);
            if (result.RequiresRecovery) throw new RecoveryRequiredException(result.Message);
            return Observe(root, cancelMissing: !result.Succeeded);
        }
        catch (Exception error) when (!RecoveryRequiredException.Contains(error))
        { return Proof(root, parcels.CancelJournalTransfer(root, receipt.World, receipt.OrderHash, error.Message)); }
    }
    private OperationEvidence Proof(string root, ParcelJournalReceipt receipt) => new(JournalParcelPayments.IdFor(root, "domain"), root, root,
        EvidenceKind.DomainAction, read().Transaction(root)!.Terms.Origin, receipt.Outcome, JournalPersistence.Hash(receipt));
    internal void Verify(OperationEvidence proof)
    {
        var receipt = parcels.JournalReceipt(proof.TransactionId) ?? throw new RecoveryRequiredException("Missing durable parcel receipt.");
        Require(receipt.World == read().WorldId && receipt.OrderHash == JournalPersistence.Hash(JournalParcelPayments.Order(read(), proof.TransactionId)), "Parcel receipt terms differ.");
        var expected = Proof(proof.TransactionId, receipt);
        Require(expected == proof && proof.Outcome is OperationOutcome.Completed or OperationOutcome.NotCompleted, "Parcel ownership proof is missing or differs from its durable receipt.");
    }
    internal void ValidateOpening()
    {
        foreach (var receipt in parcels.Snapshot().JournalTransfers ?? Enumerable.Empty<ParcelJournalReceipt>())
        {
            var order = JournalParcelPayments.Order(read(), receipt.Id);
            Require(receipt.World == read().WorldId && receipt.OrderHash == JournalPersistence.Hash(order), "Orphan, wrong-world or mismatched parcel receipt.");
        }
    }
}
