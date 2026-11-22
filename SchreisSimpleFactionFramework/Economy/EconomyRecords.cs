using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FactionFramework;

public enum EconomyRight { View, Deposit, Withdraw, Pay, ManageCoffers }
public enum EconomyDisposal { Server, Destroy, Split }

public sealed class EconomyCoin
{
    [System.Text.Json.Serialization.JsonRequired] public string Id { get; set; } = Guid.NewGuid().ToString("N");
    [System.Text.Json.Serialization.JsonRequired] public string EntryId { get; set; } = "";
    [System.Text.Json.Serialization.JsonRequired] public string Template { get; set; } = "";
    [System.Text.Json.Serialization.JsonRequired] public long Quantity { get; set; }
    [System.Text.Json.Serialization.JsonRequired] public long UnitValue { get; set; }
}
public sealed class EconomyCurrency
{
    [System.Text.Json.Serialization.JsonRequired] public string Tag { get; set; } = "";
    [System.Text.Json.Serialization.JsonRequired] public List<EconomyCoin> Coins { get; set; } = new();
    public long Value => Coins.Aggregate(0L, (sum, c) => checked(sum + checked(c.Quantity * c.UnitValue)));
}
public sealed class EconomyLedger
{
    [System.Text.Json.Serialization.JsonRequired] public string Id { get; set; } = Guid.NewGuid().ToString("N");
    [System.Text.Json.Serialization.JsonRequired] public string OwnerKind { get; set; } = "";
    [System.Text.Json.Serialization.JsonRequired] public string OwnerId { get; set; } = "";
    [System.Text.Json.Serialization.JsonRequired] public bool Frozen { get; set; }
    public string FreezeReason { get; set; } = "";
    [System.Text.Json.Serialization.JsonRequired] public bool Closed { get; set; }
    [System.Text.Json.Serialization.JsonRequired] public EconomyDisposal Disposal { get; set; } = EconomyDisposal.Server;
    [System.Text.Json.Serialization.JsonRequired] public Dictionary<int, int> Shares { get; set; } = new(); // precedence -> hundredths of a percent
    [System.Text.Json.Serialization.JsonRequired] public List<EconomyCurrency> Currencies { get; set; } = new();
    public EconomyDissolution? Dissolution { get; set; }
}
public sealed class EconomyDissolution
{
    public TaxReceivableDisposition? TaxDisposition { get; set; }
    public string Basis { get; set; } = "";
    public string LeaderUid { get; set; } = "";
    public string ApprovedBy { get; set; } = "server";
    public string AcceptedUtc { get; set; } = "";
    public List<EconomyAllocation> Allocations { get; set; } = new();
}
public sealed class EconomyAllocation
{
    public string PlayerUid { get; set; } = "";
    public string Currency { get; set; } = "";
    public long Amount { get; set; }
}
public sealed class EconomyChange
{
    public string? BeforeEntryId { get; set; }
    public string LedgerId { get; set; } = "";
    public string Currency { get; set; } = "";
    public string GroupId { get; set; } = "";
    public string EntryId { get; set; } = "";
    public string Template { get; set; } = "";
    public long Before { get; set; }
    public long After { get; set; }
    public long UnitValue { get; set; }
    public long BeforeUnitValue { get; set; }
    public string? BeforeTemplate { get; set; }
}
public sealed class EconomyTransaction
{
    [System.Text.Json.Serialization.JsonRequired] public string Id { get; set; } = Guid.NewGuid().ToString("N");
    [System.Text.Json.Serialization.JsonRequired] public string Utc { get; set; } = DateTimeOffset.UtcNow.ToString("O");
    [System.Text.Json.Serialization.JsonRequired] public string Actor { get; set; } = "";
    [System.Text.Json.Serialization.JsonRequired] public string Operation { get; set; } = "";
    [System.Text.Json.Serialization.JsonRequired] public string Reason { get; set; } = "";
    [System.Text.Json.Serialization.JsonRequired] public List<string> LedgerIds { get; set; } = new();
    [System.Text.Json.Serialization.JsonRequired] public List<EconomyChange> Changes { get; set; } = new();
    public TransactionState State { get; set; }
    public string Outcome { get; set; } = "";
    public string? InventoryPlayerUid { get; set; }
    public string? Request { get; set; }
    public List<TransactionLeg> Legs { get; set; } = new();
    public CurrencyCredit? ParcelSale { get; set; }
    public ConditionalFee? Fee { get; set; }
    public TaxTransactionLink? Tax { get; set; }
    public List<RecurringChargeTerms>? ChargeHistory { get; set; }
    public WalletPaymentTerms? WalletPayment { get; set; }
    public string? FinalizedUtc { get; set; }
    // Transient aggregate evidence for an archived record; full coin changes remain in its JSON archive.
    internal IReadOnlyList<ArchivedLedgerDelta>? ArchivedDeltas { get; set; }
}

public sealed record WalletPaymentTerms(string RecipientUid, string Currency, long Amount);

public sealed record TaxTransactionLink(string BillId, string? FundingId = null, string? DeliveredUtc = null, bool WasHeld = false);
public sealed record RecurringChargeTerms(string Kind, long DueDay, string PayerKind, string PayerId, string CreditorId, string Currency, long Amount);

public sealed record ConditionalFee(string Kind, string ReferenceId, List<CurrencyCost> Costs, string? LedgerId, string? FactionId = null);

[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<TransactionState>))]
public enum TransactionState { Posted, Pending, Rejected, Review, Held }

public sealed record TransactionLeg(string Endpoint, string Currency, long Delta);
public sealed class EconomyCoffer
{
    [System.Text.Json.Serialization.JsonRequired] public string Id { get; set; } = Guid.NewGuid().ToString("N");
    [System.Text.Json.Serialization.JsonRequired] public string LedgerId { get; set; } = "";
    [System.Text.Json.Serialization.JsonRequired] public string Currency { get; set; } = "";
    [System.Text.Json.Serialization.JsonRequired] public bool Invalidated { get; set; }
    [System.Text.Json.Serialization.JsonRequired] public int? X { get; set; }
    [System.Text.Json.Serialization.JsonRequired] public int? Y { get; set; }
    [System.Text.Json.Serialization.JsonRequired] public int? Z { get; set; }
    [System.Text.Json.Serialization.JsonRequired] public int Dimension { get; set; }
}
public sealed class EconomyCatalogueIntent
{
    public string TransactionId { get; set; } = Guid.NewGuid().ToString("N");
    public string Before { get; set; } = "";
    public string After { get; set; } = "";
    public string Actor { get; set; } = "server";
}
public sealed partial class EconomyWorldData
{
    [System.Text.Json.Serialization.JsonRequired] public int SchemaVersion { get; set; } = 1;
    [System.Text.Json.Serialization.JsonRequired] public string Catalogue { get; set; } = "";
    public long Revision { get; set; }
    public EconomyCatalogueIntent? CatalogueIntent { get; set; }
    public List<EconomyParcelPayment> ParcelPayments { get; set; } = new();
    [System.Text.Json.Serialization.JsonRequired] public List<EconomyLedger> Ledgers { get; set; } = new();
    [System.Text.Json.Serialization.JsonRequired] public List<EconomyCoffer> Coffers { get; set; } = new();
    [System.Text.Json.Serialization.JsonRequired] public List<EconomyTransaction> Transactions { get; set; } = new();
    public List<EconomyArchiveBatch> ArchiveBatches { get; set; } = new();
    public List<EconomyArchiveReceipt> ArchivedTransactions { get; set; } = new();
    [System.Text.Json.Serialization.JsonIgnore]
    internal IEnumerable<EconomyTransaction> TransactionEvidence => Transactions.Concat(ArchivedTransactions.Select(r => r.Evidence));
    public EconomyWorldData Copy() => EconomyCopies.World(this);
    public void Validate()
    {
        if (SchemaVersion != 1 || Revision < 0 || Ledgers == null || Coffers == null || Transactions == null || Catalogue == null)
            throw new InvalidOperationException("Invalid economy register. Data preserved.");
        var ids = new HashSet<string>(); var owners = new HashSet<string>();
        foreach (var l in Ledgers)
        {
            if (!Guid.TryParseExact(l.Id, "N", out _) || !ids.Add(l.Id) || l.OwnerKind is not ("player" or "faction" or "server")
                || string.IsNullOrWhiteSpace(l.OwnerId) || (l.OwnerKind == "server" && l.OwnerId != "server") || !owners.Add(l.OwnerKind + ":" + l.OwnerId) || !Enum.IsDefined(l.Disposal)
                || l.Shares == null || l.Shares.Any(p => p.Value < 1 || p.Value > 10000) || l.Shares.Values.Sum(v => (long)v) > 10000
                || l.Currencies == null || l.Currencies.Select(c => c.Tag).Distinct().Count() != l.Currencies.Count)
                throw new InvalidOperationException("Invalid economy ledger.");
            var groups = new HashSet<string>();
            foreach (var c in l.Currencies)
            {
                if (!CurrencyCatalogue.IsId(c.Tag) || c.Coins == null || c.Coins.Count > 100000 || c.Value > CurrencyMath.MaxValue)
                    throw new InvalidOperationException("Invalid currency holdings or technical value/group limit exceeded.");
                foreach (var g in c.Coins)
                    if (!Guid.TryParseExact(g.Id, "N", out _) || !groups.Add(g.Id) || !CurrencyCatalogue.IsItemId(g.EntryId)
                        || string.IsNullOrEmpty(g.Template) || g.Template.Length > 1024 * 1024 || g.Quantity < 1 || g.Quantity > CurrencyMath.MaxValue || g.UnitValue < 1 || g.UnitValue > CurrencyMath.MaxValue)
                        throw new InvalidOperationException("Invalid stored coin group.");
            }
            if (l.Closed && (l.Dissolution != null || l.Currencies.Any(c => c.Coins.Count > 0))) throw new InvalidOperationException("Closed ledgers must have no holdings.");
            if (l.Dissolution != null && (string.IsNullOrEmpty(l.Dissolution.Basis) || string.IsNullOrWhiteSpace(l.Dissolution.LeaderUid) || string.IsNullOrWhiteSpace(l.Dissolution.ApprovedBy)
                || l.Dissolution.TaxDisposition is { } disposition && !Enum.IsDefined(disposition)
                || !DateTimeOffset.TryParse(l.Dissolution.AcceptedUtc, out _) || l.Dissolution.Allocations == null
                || l.Dissolution.Allocations.Any(a => string.IsNullOrWhiteSpace(a.PlayerUid) || !CurrencyCatalogue.IsId(a.Currency) || a.Amount < 1 || a.Amount > CurrencyMath.MaxValue)))
                throw new InvalidOperationException("Invalid fund disposal approval.");
        }
        var links = new HashSet<string>(); var cofferIds = new HashSet<string>();
        if (ParcelPayments == null) throw new InvalidOperationException("Missing parcel payment reservations.");
        var payments = new HashSet<string>(); var reserved = new HashSet<string>();
        foreach (var p in ParcelPayments)
        {
            if (p == null || !Guid.TryParseExact(p.Id, "N", out _) || !payments.Add(p.Id) || !ids.Contains(p.LedgerId)
                || !Guid.TryParseExact(p.ParcelId, "N", out _) || string.IsNullOrWhiteSpace(p.Actor) || string.IsNullOrWhiteSpace(p.RecipientOwner)
                || p.Kind is not ("parcelpurchase" or "parcelsale" or "wilderness" or "expansion")
                || p.State is not ("pending" or "complete" or "cancelled") || p.Before == null || p.Cost == null
                || !CurrencyCatalogue.IsId(p.Cost.CurrencyId) || p.Cost.BaseUnits < 1 || p.Cost.BaseUnits > CurrencyMath.MaxValue
                || (p.State == "pending" ? !reserved.Add(p.LedgerId) || Ledgers.Single(l => l.Id == p.LedgerId).Closed : p.Before.Count != 0))
                throw new InvalidOperationException("Invalid parcel payment reservation.");
            if (p.State == "pending")
            {
                var prior = JsonSerializer.Deserialize<EconomyLedger>(JsonSerializer.Serialize(Ledgers.Single(l => l.Id == p.LedgerId)))!;
                prior.Currencies = p.Before;
                new EconomyWorldData { Ledgers = new() { prior } }.Validate();
                long beforeValue = p.Before.SingleOrDefault(c => c.Tag == p.Cost.CurrencyId)?.Value ?? 0;
                long afterValue = Ledgers.Single(l => l.Id == p.LedgerId).Currencies.SingleOrDefault(c => c.Tag == p.Cost.CurrencyId)?.Value ?? 0;
                if (beforeValue - afterValue != p.Cost.BaseUnits) throw new InvalidOperationException("Reserved parcel payment value differs from its debit.");
            }
        }
        foreach (var c in Coffers)
            if (!Guid.TryParseExact(c.Id, "N", out _) || !cofferIds.Add(c.Id) || !ids.Contains(c.LedgerId) || !CurrencyCatalogue.IsId(c.Currency)
                || (c.X.HasValue != c.Y.HasValue || c.X.HasValue != c.Z.HasValue) || (!c.Invalidated && (Ledgers.Single(l => l.Id == c.LedgerId).Closed || !links.Add(c.LedgerId + ":" + c.Currency))))
                throw new InvalidOperationException("Invalid or duplicate Coffer reservation.");
        var txids = new HashSet<string>();
        ValidateArchives();
        foreach (var t in Transactions)
            if (!Guid.TryParseExact(t.Id, "N", out _) || !txids.Add(t.Id) || string.IsNullOrWhiteSpace(t.Actor) || string.IsNullOrWhiteSpace(t.Operation)
                || t.Reason == null || !DateTimeOffset.TryParse(t.Utc, out _) || t.LedgerIds == null || t.LedgerIds.Any(id => !ids.Contains(id)) || t.Changes == null
                || t.FinalizedUtc != null && !DateTimeOffset.TryParse(t.FinalizedUtc, out _)
                || !Enum.IsDefined(t.State) || t.Outcome == null || t.Legs == null
                || (t.ParcelSale == null && t.Fee == null && t.Tax == null && t.State != TransactionState.Posted && (t.Changes.Count != 0 || t.Legs.Count != 0))
                || t.State == TransactionState.Held && t.ParcelSale == null && t.Tax == null
                || t.Tax != null && (t.Fee != null || t.ParcelSale != null || !ParcelTaxData.IsId(t.Tax.BillId))
                || t.ChargeHistory != null && (t.ChargeHistory.Count == 0 || t.ChargeHistory[0]?.Amount < 1
                    || t.Operation is not ("tax-charge" or "tax-collected") || t.ChargeHistory.Any(c => c == null
                        || c.Kind is not ("parcel" or "maintenance" or "membership" or "upkeep")
                        || c.DueDay < 0 || c.PayerKind is not ("player" or "faction") || string.IsNullOrWhiteSpace(c.PayerId)
                        || !ParcelTaxData.IsPolicyOwner(c.CreditorId) || !CurrencyCatalogue.IsId(c.Currency) || c.Amount is < 0 or > CurrencyMath.MaxValue)
                    || t.Operation == "tax-charge" && (t.Tax != null || t.State != (t.ChargeHistory[^1].Amount == 0 ? TransactionState.Rejected : TransactionState.Pending)))
                || t.Legs.Any(leg => leg == null || string.IsNullOrWhiteSpace(leg.Endpoint)
                    || !CurrencyCatalogue.IsId(leg.Currency) || leg.Delta == 0)
                || t.Changes.Any(c => c == null || !t.LedgerIds.Contains(c.LedgerId) || !CurrencyCatalogue.IsId(c.Currency) || !Guid.TryParseExact(c.GroupId, "N", out _)
                    || !CurrencyCatalogue.IsItemId(c.EntryId) || string.IsNullOrEmpty(c.Template) || c.Before < 0 || c.After < 0 || c.UnitValue < 1 || c.BeforeUnitValue < 0))
                throw new InvalidOperationException("Invalid economy transaction history.");
        foreach (var sale in TransactionEvidence.Where(t => t.ParcelSale != null))
        {
            var credit = sale.ParcelSale!;
            credit.Validate();
            var reservation = ParcelPayments.SingleOrDefault(p => p.Id == sale.Id);
            var reservationState = sale.State switch
            {
                TransactionState.Pending => "pending",
                TransactionState.Rejected => "cancelled",
                _ => "complete"
            };
            string escrow = "escrow:" + sale.Id;
            long held = sale.State == TransactionState.Held || sale.State == TransactionState.Pending && reservation != null
                ? credit.BaseUnits : 0;
            int expectedLegs = sale.State switch
            {
                TransactionState.Posted => 4,
                TransactionState.Held => 2,
                TransactionState.Pending when reservation != null => 2,
                TransactionState.Rejected when reservation != null => 4,
                _ => 0
            };
            if (sale.Operation != "parcelsale" || credit.Id != sale.Id || credit.BuyerUid != sale.Actor
                || credit.Delivery != "ledger" || credit.PayoutState != "pending" || sale.State == TransactionState.Review
                || reservation != null && (reservation.Kind != "parcelsale" || reservation.Actor != sale.Actor
                    || reservation.ParcelId != credit.ParcelId || reservation.State != reservationState
                    || reservation.Cost.CurrencyId != credit.CurrencyTag || reservation.Cost.BaseUnits != credit.BaseUnits)
                || sale.Legs.Count != expectedLegs || sale.Legs.Count(l => l.Endpoint == escrow) != expectedLegs / 2
                || sale.Legs.Any(l => l.Currency != credit.CurrencyTag || l.Delta != credit.BaseUnits && l.Delta != -credit.BaseUnits)
                || sale.Legs.Sum(l => l.Delta) != 0 || sale.Legs.Where(l => l.Endpoint == escrow).Sum(l => l.Delta) != held)
                throw new InvalidOperationException("Invalid authoritative parcel sale.");
        }
        if (CatalogueIntent is { } intent && !Transactions.Any(t => t.Id == intent.TransactionId
            && t.Operation == "catalogue-prepared" && t.State == TransactionState.Pending))
            throw new InvalidOperationException("Catalogue intent is missing its pending transaction.");
        foreach (var entry in TransactionEvidence.Where(t => t.Fee != null))
            TransactionService.ValidateFee(entry, ParcelPayments);
        foreach (var entry in TransactionEvidence.Where(t => t.WalletPayment != null || t.Operation == "wallet-payment"))
            TransactionService.ValidateWalletPayment(entry);
        ValidateTaxPayments();
    }
}
